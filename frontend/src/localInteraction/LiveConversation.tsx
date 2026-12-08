// Gemini Live ile gerçek zamanlı sesli sohbet. Model araç istediğinde sunucu çalıştırır ve sonucu geri gönderir.
import { useEffect, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import type { LiveServerMessage, Session } from '@google/genai';
import { api, errorText } from '../api';
import { t } from '../i18n';
import { base64ToFloat, captureWorklet, pcmToBase64, Player } from './liveAudio';

type Status = { available: boolean; allowed: boolean; model: string };
type Grant = { token: string; model: string; expiresAt: string };
type Line = { who: 'user' | 'assistant' | 'tool'; text: string; done: boolean };
type Phase = 'idle' | 'connecting' | 'listening' | 'speaking' | 'tool' | 'ended';
type Live = { session?: Session; stream?: MediaStream; capture?: AudioContext; playback?: AudioContext; player?: Player; timer?: number };

const toolNames: Record<string, string> = {
  get_sales_summary: 'Sales summary', get_top_products: 'Top selling products', get_order_status_summary: 'Order status',
  get_low_stock_products: 'Low stock products', get_out_of_stock_products: 'Out of stock products', get_top_customers: 'Top customers',
  get_inventory_overview: 'Inventory overview', get_pending_orders: 'Pending orders', get_stock_risk: 'Stock coverage estimate',
};

/** Real-time, interruptible voice conversation with Gemini Live. Report figures come from the ERP through the API. */
export function LiveConversation() {
  const status = useQuery({ queryKey: ['live-voice-status'], queryFn: ({ signal }) => api<Status>('/ai/live/status', { signal }, 'json', false), retry: false, staleTime: 30000 });
  const [phase, setPhase] = useState<Phase>('idle');
  const [lines, setLines] = useState<Line[]>([]);
  const [error, setError] = useState('');
  const live = useRef<Live>({});
  const phaseRef = useRef<Phase>('idle');
  const move = (value: Phase) => { phaseRef.current = value; setPhase(value); };

  useEffect(() => () => end(), []);
  const bottom = useRef<HTMLDivElement>(null);
  useEffect(() => { bottom.current?.scrollIntoView({ block: 'nearest', behavior: 'smooth' }); }, [lines]);

  function append(who: Line['who'], text: string) {
    setLines(previous => {
      const last = previous.at(-1);
      if (last && last.who === who && !last.done) return [...previous.slice(0, -1), { ...last, text: last.text + text }];
      return [...previous.slice(-39), { who, text, done: who === 'tool' }];
    });
  }
  const finishTurn = () => setLines(previous => previous.map(line => line.done ? line : { ...line, done: true }));

  // Oturumu, mikrofonu ve ses çalmayı kapatır.
  function end(message?: string) {
    const current = live.current;
    live.current = {};
    window.clearInterval(current.timer);
    try { current.session?.close(); } catch { /* already closed */ }
    current.stream?.getTracks().forEach(track => track.stop());
    current.player?.clear();
    void current.capture?.close().catch(() => { });
    void current.playback?.close().catch(() => { });
    if (message) setError(message);
    if (phaseRef.current !== 'idle') move('ended');
  }

  // Gemini'den gelen ses, metin ve araç çağrısı mesajlarını işler.
  async function onMessage(message: LiveServerMessage) {
    const current = live.current;
    if (message.toolCall?.functionCalls?.length) {
      move('tool');
      const responses = await Promise.all(message.toolCall.functionCalls.map(async call => {
        append('tool', t(toolNames[call.name ?? ''] ?? 'Report query'));
        try {
          const result = await api<unknown>('/ai/live/tool', { method: 'POST', body: JSON.stringify({ name: call.name, args: call.args ?? {} }) });
          return { id: call.id, name: call.name, response: { result } };
        } catch (err) {
          return { id: call.id, name: call.name, response: { error: errorText(err) } };
        }
      }));
      if (live.current === current) current.session?.sendToolResponse({ functionResponses: responses });
      return;
    }
    const content = message.serverContent;
    if (!content) {
      if (message.goAway) end(t('The live conversation reached its time limit. Start it again to continue.'));
      return;
    }
    if (content.interrupted) current.player?.clear();
    if (content.inputTranscription?.text) append('user', content.inputTranscription.text);
    if (content.outputTranscription?.text) append('assistant', content.outputTranscription.text);
    for (const part of content.modelTurn?.parts ?? []) {
      if (part.inlineData?.data && current.player) { current.player.play(base64ToFloat(part.inlineData.data)); move('speaking'); }
    }
    if (content.turnComplete) finishTurn();
  }

  // Sunucudan kısa ömürlü anahtar alıp canlı oturumu başlatır.
  async function start() {
    if (phaseRef.current !== 'idle' && phaseRef.current !== 'ended') return;
    setError('');
    setLines([]);
    move('connecting');
    // Audio contexts are created inside the tap, so phones allow playback without another touch.
    const current: Live = { playback: new AudioContext({ sampleRate: 24000 }), capture: new AudioContext() };
    live.current = current;
    try {
      await Promise.all([current.playback!.resume(), current.capture!.resume()]);
      current.player = new Player(current.playback!);
      if (!navigator.mediaDevices?.getUserMedia || !window.AudioWorkletNode) throw new Error('localMicrophoneUnavailable');
      current.stream = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true, channelCount: 1 } });
      const grant = await api<Grant>('/ai/live/session', { method: 'POST' });
      const { GoogleGenAI } = await import('@google/genai');
      const ai = new GoogleGenAI({ apiKey: grant.token, httpOptions: { apiVersion: 'v1alpha' } });
      current.session = await ai.live.connect({ model: grant.model, config: {}, callbacks: {
        onmessage: message => { void onMessage(message); },
        onerror: () => { if (live.current === current) end(t('The live connection failed. Check the internet connection and try again.')); },
        onclose: event => { if (live.current === current) end(event.code === 1000 ? undefined : t('The live connection closed. Start it again to continue.')); },
      } });
      if (live.current !== current) { current.session.close(); return; }
      const module = URL.createObjectURL(new Blob([captureWorklet], { type: 'text/javascript' }));
      await current.capture!.audioWorklet.addModule(module);
      URL.revokeObjectURL(module);
      const node = new AudioWorkletNode(current.capture!, 'demoerp-capture');
      node.port.onmessage = ({ data }: MessageEvent<ArrayBuffer>) => {
        if (live.current !== current) return;
        current.session?.sendRealtimeInput({ audio: { data: pcmToBase64(new Int16Array(data)), mimeType: 'audio/pcm;rate=16000' } });
      };
      current.capture!.createMediaStreamSource(current.stream).connect(node);
      // A worklet only runs while connected towards the destination; a muted gain keeps the microphone silent.
      const mute = current.capture!.createGain();
      mute.gain.value = 0;
      node.connect(mute).connect(current.capture!.destination);
      move('listening');
      current.timer = window.setInterval(() => {
        if (live.current === current && phaseRef.current === 'speaking' && !current.player?.speaking) move('listening');
      }, 250);
    } catch (err) {
      if (live.current !== current) return;
      end(err instanceof DOMException && err.name === 'NotAllowedError' ? t('localMicrophoneDenied') : errorText(err));
    }
  }

  if (status.isPending) return <p role="status">{t('Loading…')}</p>;
  if (!status.data?.available) return <p className="notice">{t('Live chat is not configured. Set GEMINI_API_KEY on the backend to enable it.')}</p>;
  if (!status.data.allowed) return <p className="notice">{t('Live chat is available to managers and administrators.')}</p>;
  const active = phase !== 'idle' && phase !== 'ended';
  const label = { idle: 'Tap the microphone to start talking', ended: 'Conversation ended', connecting: 'Connecting…', listening: 'Listening — speak any time',
    speaking: 'Speaking — you can interrupt', tool: 'Reading ERP report' }[phase];
  const orb = { idle: 'bg-emerald-700 text-white', ended: 'bg-emerald-700 text-white', connecting: 'bg-slate-400 text-white',
    listening: 'bg-emerald-600 text-white ring-8 ring-emerald-100 animate-pulse', speaking: 'bg-emerald-500 text-white ring-[14px] ring-emerald-200',
    tool: 'bg-amber-500 text-white ring-8 ring-amber-100' }[phase];
  const examples = ['How much did we sell this month?', 'Which products are running low on stock?', 'How many orders are waiting for confirmation?', 'What were our best-selling products in the last 30 days?'];
  return <div className="grid gap-6 xl:grid-cols-[minmax(0,1fr)_320px]">
    <section className="panel flex min-h-[60vh] flex-col gap-5" aria-label={t('Live voice conversation')}>
      <div className="flex flex-col items-center gap-4 py-6 text-center">
        <button type="button" onClick={() => active ? end() : void start()} disabled={phase === 'connecting'} aria-pressed={active}
          className={`flex h-36 w-36 flex-col items-center justify-center gap-2 rounded-full shadow-lg transition-all disabled:opacity-70 ${orb}`}>
          <svg viewBox="0 0 24 24" width="44" height="44" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
            {active ? <path d="M7 7h10v10H7z" /> : <path d="M12 3a3 3 0 0 1 3 3v6a3 3 0 0 1-6 0V6a3 3 0 0 1 3-3z M5 11a7 7 0 0 0 14 0 M12 18v3 M8 21h8" />}
          </svg>
          <span className="text-sm font-semibold">{t(active ? 'End conversation' : 'Start conversation')}</span>
        </button>
        <p role="status" data-live-phase={phase} className="min-h-6 text-base font-medium text-emerald-800">{t(label)}</p>
      </div>
      <div className="flex-1 overflow-y-auto rounded-lg border border-slate-100 p-3" style={{ maxHeight: '50vh' }}>
        {lines.length ? <ol className="space-y-2" aria-label={t('Conversation transcript')}>
          {lines.map((line, index) => <li key={index} data-live-line={line.who} className={line.who === 'user' ? 'ml-8 rounded-lg bg-slate-100 p-3'
            : line.who === 'tool' ? 'text-center text-xs text-slate-500' : 'mr-8 rounded-lg bg-emerald-50 p-3'}>
            {line.who !== 'tool' && <span className="mb-1 block text-xs font-semibold text-slate-500">{t(line.who === 'user' ? 'You' : 'Assistant')}</span>}
            {line.who === 'tool' ? '⟳ ' + line.text : line.text}</li>)}
        </ol> : <p className="py-8 text-center text-sm text-slate-500">{t('What you say and what the assistant answers appears here.')}</p>}
        <div ref={bottom} />
      </div>
      {error && <p role="alert" className="error-box">{error}</p>}
    </section>
    <aside className="space-y-6">
      <section className="panel space-y-3"><h2 className="font-semibold">{t('Try asking')}</h2>
        <ul className="space-y-2 text-sm">{examples.map(example => <li key={example} className="rounded-lg bg-slate-50 p-3">“{t(example)}”</li>)}</ul></section>
      <section className="panel space-y-2 text-sm text-slate-600"><h2 className="font-semibold text-slate-900">{t('Good to know')}</h2>
        <p>{t('Speak naturally; you can interrupt the answer at any time.')}</p>
        <p>{t('Figures come only from ERP reports you are allowed to read. Voice cannot create or change records.')}</p>
        <p>{t('Your voice and the report answers are sent to Google Gemini. Do not use real confidential data on the free tier.')}</p>
        <p>{t('A conversation lasts up to 15 minutes. Headphones prevent the assistant from hearing itself.')}</p></section>
    </aside>
  </div>;
}
