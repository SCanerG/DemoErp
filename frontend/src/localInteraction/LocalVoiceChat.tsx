// Yerel canlı sohbet: mikrofonu dinler, konuşmayı sunucuda yazıya çevirtir, soruyu gönderir ve cevabı yazılı
// gösterir.
// Üç mod vardır: yalnız CPU, CPU + GPU ve CPU + GPU + Düşünme.
import { useEffect, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { api, apiLines, errorText } from '../api';
import { followCommentary, followJob, jobText, submitJob, type AiJob } from '../aiQueue';
import { t } from '../i18n';
import { AiResponseText } from '../AiResponseText';
import { FactsView, type Fact } from './FactsView';
import { EnergyVad, rootMeanSquare } from './vad';
import { waveFromRecording } from './VoiceControls';

type Answer = { answer: string; responseKind?: string; compute?: Compute | null; sources: { name: string; label: string; reportPath: string; parameters?: Record<string, unknown> }[]; facts?: Fact[] | null; commentary?: string | null; commentaryPending?: boolean };
type Compute = 'cpu' | 'gpu';
type Mode = Compute | 'think';
// dataSeconds: rapor verisinin ekrana geldiği an; seconds: yorum dahil toplam süre.
type Turn = { key: string; question: string; answer?: Answer; error?: string; seconds?: number; dataSeconds?: number; compute: Mode; node?: string | null; heard?: Heard };
// Ses tanıma sonucu: hangi işlemcide ve kaç milisaniyede yazıya çevrildiği.
type Heard = { text: string; milliseconds: number; compute: Compute; gpuFallback?: boolean; node?: string | null };
type Node = { name: string; priority: number; fast: boolean; think: boolean; online: boolean; running: number };
// Sayfa yenilenirse bekleyen soruya yeniden bağlanmak için tarayıcıda saklanan bilgi.
const pendingKey = 'demoerp.local-chat.pending';
type Pending = { job: AiJob; question: string; compute: Mode; started: number; key?: string };
// Düşünme modunda ekranda gösterilen "çağrılan fonksiyon" satırını üretir.
const callText = (source: Answer['sources'][number]) => `${source.name}(${Object.entries(source.parameters ?? {})
  .filter(([, value]) => value !== null && value !== false).map(([key, value]) => `${key}: ${String(value).slice(0, key.endsWith('Date') ? 10 : 60)}`).join(', ')})`;
const modeLabel: Record<Mode, string> = { cpu: 'CPU only', gpu: 'CPU + GPU', think: 'CPU + GPU + Thinking' };
const speechLabel: Record<Compute, string> = { cpu: 'Speech on CPU', gpu: 'Speech on GPU' };
// Konuşma bittikten sonra beklenen sessizlik (ms). Kısa tutulması cevabı hızlandırır.
const endOfSpeechMs = 700;
type Phase = 'idle' | 'listening' | 'transcribing' | 'thinking';
type Mic = { stream: MediaStream; context: AudioContext; timer: number; recorder?: MediaRecorder; chunks: BlobPart[] };

/** Voice in, written answer out: Whisper and the configured local model, with the verified report rows on screen. */
export function LocalVoiceChat() {
  const local = useQuery({ queryKey: ['local-interaction-status'], queryFn: ({ signal }) => api<{ transcription: boolean; gpuTranscription?: boolean }>('/ai/local/status', { signal }, 'json', false), retry: false, staleTime: 15000 });
  const ai = useQuery({ queryKey: ['ai-status'], queryFn: ({ signal }) => api<{ available: boolean; provider?: string; gpuInference?: boolean; cluster?: boolean; thinking?: boolean }>('/ai/status', { signal }), retry: false });
  const cluster = !!ai.data?.cluster;
  const nodes = useQuery({ queryKey: ['ai-cluster-nodes'], enabled: cluster, refetchInterval: 5000, queryFn: ({ signal }) => api<Node[]>('/ai/jobs/nodes', { signal }, 'json', false), retry: false });
  const [queued, setQueued] = useState<AiJob>();
  const [phase, setPhase] = useState<Phase>('idle');
  const [turns, setTurns] = useState<Turn[]>([]);
  const [typed, setTyped] = useState('');
  const [error, setError] = useState('');
  const [elapsed, setElapsed] = useState(0);
  const [compute, setCompute] = useState<Mode>(() => { const saved = sessionStorage.getItem('demoerp.local-chat.compute'); return saved === 'gpu' || saved === 'think' ? saved : 'cpu'; });
  const computeRef = useRef<Mode>(compute);
  const choose = (value: Mode) => { computeRef.current = value; sessionStorage.setItem('demoerp.local-chat.compute', value); setCompute(value); };
  // Ses tanıma için ayrı CPU/GPU seçimi: modelin işlemcisinden bağımsız denenebilir.
  const [speech, setSpeech] = useState<Compute>(() => sessionStorage.getItem('demoerp.local-chat.speech') === 'gpu' ? 'gpu' : 'cpu');
  const speechRef = useRef<Compute>(speech);
  const chooseSpeech = (value: Compute) => { speechRef.current = value; sessionStorage.setItem('demoerp.local-chat.speech', value); setSpeech(value); };
  const gpuSpeech = !!local.data?.gpuTranscription;
  // Load the model for the chosen processor in the background, so the first question does not wait for it.
  const gpu = !!ai.data?.gpuInference;
  // Sayfa açılınca veya mod değişince model önceden belleğe yüklenir.
  useEffect(() => {
    if (!ai.data?.available) return;
    void api('/ai/warm', { method: 'POST', body: JSON.stringify({ compute: gpu && compute !== 'cpu' ? 'gpu' : 'cpu' }) }, 'json', false).catch(() => { });
  }, [ai.data?.available, gpu, compute]);
  const mic = useRef<Mic>(undefined);
  const phaseRef = useRef<Phase>('idle');
  const busy = useRef<AbortController>(undefined);
  const bottom = useRef<HTMLDivElement>(null);
  const move = (value: Phase) => { phaseRef.current = value; setPhase(value); };

  // Arka planda akan yorumlar: yeni soru onları durdurmaz, yalnız sayfadan çıkınca kapanır.
  const background = useRef(new Set<AbortController>());
  useEffect(() => () => { stop(); background.current.forEach(controller => controller.abort()); }, []);
  useEffect(() => { bottom.current?.scrollIntoView({ block: 'nearest', behavior: 'smooth' }); }, [turns]);
  useEffect(() => {
    if (phase !== 'transcribing' && phase !== 'thinking') return;
    const started = Date.now();
    setElapsed(0);
    const timer = window.setInterval(() => setElapsed(Math.round((Date.now() - started) / 1000)), 1000);
    return () => window.clearInterval(timer);
  }, [phase]);

  // Mikrofonu ve süren istekleri kapatır.
  function stop() {
    busy.current?.abort();
    busy.current = undefined;
    const current = mic.current;
    mic.current = undefined;
    if (current) {
      window.clearInterval(current.timer);
      if (current.recorder?.state === 'recording') { current.recorder.onstop = null; current.recorder.stop(); }
      current.stream.getTracks().forEach(track => track.stop());
      void current.context.close().catch(() => { });
    }
    move('idle');
  }

  // Each utterance is one recording: speech followed by a short silence (endOfSpeechMs) ends it.
  // Konuşmanın başlayıp bittiğini algılayarak dinler.
  function listen() {
    const current = mic.current;
    if (!current) return;
    current.chunks = [];
    const recorder = new MediaRecorder(current.stream);
    current.recorder = recorder;
    recorder.ondataavailable = event => { if (event.data.size) current.chunks.push(event.data); };
    recorder.onstop = () => void utterance(current, new Blob(current.chunks, { type: recorder.mimeType }));
    recorder.start();
    move('listening');
    const analyser = current.context.createAnalyser();
    current.context.createMediaStreamSource(current.stream).connect(analyser);
    const samples = new Float32Array(analyser.fftSize);
    const vad = new EnergyVad(endOfSpeechMs, 300, 15000);
    window.clearInterval(current.timer);
    current.timer = window.setInterval(() => {
      if (mic.current !== current || recorder.state !== 'recording') return;
      analyser.getFloatTimeDomainData(samples);
      const state = vad.push(rootMeanSquare(samples), 100);
      if (state === 'end') { window.clearInterval(current.timer); recorder.stop(); }
      else if (state === 'timeout') { recorder.onstop = null; recorder.stop(); listen(); }
    }, 100);
  }

  // Kaydedilen cümleyi yazıya çevirtir ve soru olarak gönderir.
  async function utterance(current: Mic, recording: Blob) {
    if (mic.current !== current) return;
    move('transcribing');
    try {
      const form = new FormData();
      form.append('file', await waveFromRecording(recording), 'question.wav');
      form.append('compute', gpuSpeech ? speechRef.current : 'cpu');
      const controller = new AbortController();
      busy.current = controller;
      const heard = await api<Heard>('/ai/local/transcribe', { method: 'POST', body: form, signal: controller.signal });
      const text = heard.text.replace(/\[[^\]]*\]|\([^)]*\)/g, '').trim();
      if (mic.current !== current) return;
      if (text.length >= 3) await ask(text, heard);
    } catch (err) {
      if (mic.current === current) setError(errorText(err));
    }
    if (mic.current === current) listen();
  }

  // Soruyu seçili modla sunucuya gönderir; cevabı ve süreyi listeye ekler.
  // Rapor verisi gelince soru biter ve yeni soru sorulabilir; yapay zekâ yorumu arka planda akmaya devam eder.
  async function ask(question: string, heard?: Heard) {
    const controller = new AbortController();
    busy.current = controller;
    move('thinking');
    setError('');
    const started = Date.now();
    const key = crypto.randomUUID();
    const processor = ai.data?.gpuInference ? computeRef.current : 'cpu';
    setTurns(previous => [...previous.slice(-19), { key, question, compute: processor, heard }]);
    // Düşünme modu kendi cevabını yazar; diğer modlarda rapor verisinin altına kısa yapay zekâ yorumu istenir.
    const request = { message: question, language: 'tr', compute: processor === 'cpu' ? 'cpu' : 'gpu', think: processor === 'think', commentary: processor !== 'think' };
    try {
      if (!cluster) await streamed(request, controller, key, started);
      else {
        const job = await submitJob(request, controller.signal);
        sessionStorage.setItem(pendingKey, JSON.stringify({ job, question, compute: processor, started, key } satisfies Pending));
        await follow(job, controller, started, key);
      }
    } catch (err) {
      fail(err, controller, key);
    } finally {
      if (busy.current === controller) busy.current = undefined;
      setQueued(undefined);
    }
  }

  const update = (key: string, change: (turn: Turn) => Turn) => setTurns(previous => previous.map(turn => turn.key === key ? change(turn) : turn));
  const since = (started: number) => Math.round((Date.now() - started) / 1000);
  // Cevap (veya akan yorumun yeni hâli) geldi. Yorum bekleniyorsa ilk an veri süresidir; yorum bitince toplam süre yazılır.
  const finish = (key: string, answer: Answer, started: number, node?: string | null) => update(key, turn => ({ ...turn, answer, node: node ?? turn.node,
    dataSeconds: turn.dataSeconds ?? (answer.commentaryPending ? since(started) : undefined), seconds: answer.commentaryPending ? turn.seconds : since(started) }));
  // Yorum gelmeyecekse "yazılıyor" durumu kapatılır; veri olduğu gibi kalır.
  const settle = (key: string, started: number) => update(key, turn => turn.answer?.commentaryPending
    ? { ...turn, answer: { ...turn.answer, commentaryPending: false }, seconds: since(started) } : turn);
  const fail = (err: unknown, controller: AbortController, key: string) => {
    if (controller.signal.aborted) sessionStorage.removeItem(pendingKey);
    else update(key, turn => ({ ...turn, error: errorText(err) }));
  };

  // Küme kapalıyken: tek bağlantı, ilk satır veri, sonrakiler akan yorum.
  function streamed(request: Record<string, unknown>, controller: AbortController, key: string, started: number) {
    return new Promise<void>((resolve, reject) => {
      let first = true;
      apiLines<Answer>('/ai/chat/stream', { method: 'POST', body: JSON.stringify(request), signal: controller.signal }, item => {
        finish(key, item, started);
        if (!first) return;
        first = false;
        if (item.commentaryPending) background.current.add(controller);
        resolve();
      }).then(() => resolve(), err => { if (first) reject(err); else settle(key, started); })
        .finally(() => background.current.delete(controller));
    });
  }

  async function follow(job: AiJob, controller: AbortController, started: number, key: string) {
    const result = await followJob<Answer>(job, controller.signal, current => {
      setQueued(current);
      if (current.state !== 'queued' && current.state !== 'running') sessionStorage.removeItem(pendingKey);
    });
    finish(key, result.response, started, result.node);
    if (!result.response.commentaryPending) return;
    // İş bitti, sıra serbest; yorum bitmiş işin satırından ayrıca okunur.
    const watcher = new AbortController();
    background.current.add(watcher);
    followCommentary<Answer>(job.id, watcher.signal, value => finish(key, value, started))
      .catch(() => { if (!watcher.signal.aborted) settle(key, started); })
      .finally(() => { background.current.delete(watcher); settle(key, started); });
  }

  // Sayfa yenilendiyse bekleyen soru kaybolmaz.
  const resumed = useRef(false);
  useEffect(() => {
    const saved = sessionStorage.getItem(pendingKey);
    if (!cluster || resumed.current || !saved) return;
    resumed.current = true;
    const pending = JSON.parse(saved) as Pending;
    const controller = new AbortController();
    busy.current = controller;
    move('thinking');
    const key = pending.key ?? crypto.randomUUID();
    setTurns([{ key, question: pending.question, compute: pending.compute }]);
    follow(pending.job, controller, pending.started, key).catch(err => { sessionStorage.removeItem(pendingKey); fail(err, controller, key); })
      .finally(() => { if (busy.current === controller) { busy.current = undefined; move('idle'); } setQueued(undefined); });
  }, [cluster]);

  async function start() {
    setError('');
    try {
      if (!navigator.mediaDevices?.getUserMedia || !window.MediaRecorder) throw new Error('localMicrophoneUnavailable');
      const stream = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true, channelCount: 1 } });
      const context = new AudioContext();
      await context.resume();
      mic.current = { stream, context, timer: 0, chunks: [] };
      listen();
    } catch (err) {
      stop();
      setError(err instanceof DOMException && err.name === 'NotAllowedError' ? t('localMicrophoneDenied') : errorText(err));
    }
  }

  // Klavyeden yazılan soruyu gönderir.
  async function submitTyped() {
    const question = typed.trim();
    if (!question || phaseRef.current === 'thinking' || phaseRef.current === 'transcribing') return;
    setTyped('');
    const listening = !!mic.current;
    if (mic.current?.recorder?.state === 'recording') { mic.current.recorder.onstop = null; mic.current.recorder.stop(); window.clearInterval(mic.current.timer); }
    await ask(question);
    if (listening && mic.current) listen(); else move('idle');
  }

  if (local.isPending || ai.isPending) return <p role="status">{t('Loading…')}</p>;
  const ready = !!local.data?.transcription && !!ai.data?.available;
  const active = phase !== 'idle';
  const label = { idle: ready ? 'Tap the microphone and ask your question' : '', listening: 'Listening — ask your question',
    transcribing: 'Converting your speech to text on this server', thinking: 'The local model is preparing the answer' }[phase];
  const orb = { idle: 'bg-slate-800 text-white', listening: 'bg-sky-600 text-white ring-8 ring-sky-100 animate-pulse',
    transcribing: 'bg-slate-500 text-white', thinking: 'bg-amber-500 text-white ring-8 ring-amber-100' }[phase];
  return <div className="grid gap-6 xl:grid-cols-[minmax(0,1fr)_320px]">
    <section className="panel flex min-h-[60vh] flex-col gap-5" aria-label={t('Local voice commands')}>
      {!ready && <p className="notice">{t(!local.data?.transcription ? 'Local speech recognition is not configured on the server.' : 'The local AI model is not available.')}</p>}
      <div className="flex flex-col items-center gap-4 py-6 text-center">
        <button type="button" onClick={() => active ? stop() : void start()} disabled={!ready} aria-pressed={active}
          className={`flex h-36 w-36 flex-col items-center justify-center gap-2 rounded-full shadow-lg transition-all disabled:opacity-50 ${orb}`}>
          <svg viewBox="0 0 24 24" width="44" height="44" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
            {active ? <path d="M7 7h10v10H7z" /> : <path d="M12 3a3 3 0 0 1 3 3v6a3 3 0 0 1-6 0V6a3 3 0 0 1 3-3z M5 11a7 7 0 0 0 14 0 M12 18v3 M8 21h8" />}
          </svg>
          <span className="text-sm font-semibold">{t(active ? 'Stop listening' : 'Start listening')}</span>
        </button>
        {ai.data?.gpuInference && <div role="radiogroup" aria-label={t('Processor for the local model')} className="flex flex-wrap justify-center gap-2">
          {(['cpu', 'gpu', 'think'] as const).map(value => <button key={value} type="button" role="radio" aria-checked={compute === value} disabled={phase === 'thinking' || phase === 'transcribing' || value === 'think' && cluster && !ai.data?.thinking}
            onClick={() => choose(value)} className={`rounded-lg border px-3 py-1.5 text-sm ${compute === value ? 'border-slate-800 bg-slate-800 text-white' : 'border-slate-200 hover:bg-slate-50'}`}>
            {t(modeLabel[value])}</button>)}
        </div>}
        {gpuSpeech && <div role="radiogroup" aria-label={t('Processor for speech recognition')} className="flex flex-wrap justify-center gap-2">
          {(['cpu', 'gpu'] as const).map(value => <button key={value} type="button" role="radio" aria-checked={speech === value} disabled={phase === 'transcribing'}
            onClick={() => chooseSpeech(value)} className={`rounded-lg border px-3 py-1.5 text-sm ${speech === value ? 'border-slate-800 bg-slate-800 text-white' : 'border-slate-200 hover:bg-slate-50'}`}>
            {t(speechLabel[value])}</button>)}
        </div>}
        <p role="status" data-local-phase={phase} className="min-h-6 text-base font-medium text-slate-700">
          {phase === 'thinking' && queued ? jobText(queued) : label && t(label)}{(phase === 'transcribing' || phase === 'thinking') && ` · ${elapsed} ${t('s')}`}</p>
      </div>
      <div className="flex-1 space-y-3 overflow-y-auto rounded-lg border border-slate-100 p-3" style={{ maxHeight: '60vh' }}>
        {!turns.length && <p className="py-8 text-center text-sm text-slate-500">{t('Your questions and the written answers appear here.')}</p>}
        {turns.map(turn => <div key={turn.key} className="space-y-2">
          <p className="ml-8 rounded-lg bg-slate-100 p-3" data-local-line="user"><span className="mb-1 block text-xs font-semibold text-slate-500">{t('You')}{turn.heard && <span data-local-speech={turn.heard.compute}> · {t(speechLabel[turn.heard.compute])}{turn.heard.gpuFallback && ` (${t('graphics card unavailable')})`} · {(turn.heard.milliseconds / 1000).toFixed(1)} {t('s')}{turn.heard.node && ` · ${t('Computer')}: ${turn.heard.node}`}</span>}</span>{turn.question}</p>
          {turn.answer && <div className="mr-8 space-y-3 rounded-lg bg-sky-50 p-3" data-local-line="assistant">
            <span className="block text-xs font-semibold text-slate-500">{t('Assistant')} · {t(modeLabel[turn.answer.compute === 'cpu' ? 'cpu' : turn.compute])}{turn.compute !== 'cpu' && turn.answer.compute === 'cpu' && ` (${t('graphics card unavailable')})`}{turn.node && ` · ${t('Computer')}: ${turn.node}`}{turn.dataSeconds !== undefined && ` · ${t('Data')}: ${turn.dataSeconds} ${t('s')}`}{turn.seconds !== undefined && ` · ${turn.dataSeconds !== undefined ? `${t('Total')}: ` : ''}${turn.seconds} ${t('s')}`}</span>
            {turn.compute === 'think' && <span className="mb-2 block rounded-lg bg-slate-50 p-2 text-xs text-slate-500">{turn.answer.sources.length === 0 ? t('No data was read for this answer.')
              : <><span className="block font-semibold">{t('Functions called')}</span>{turn.answer.sources.map((source, i) => <code key={i} className="block break-all">{callText(source)}</code>)}</>}</span>}
            <AiResponseText text={turn.answer.answer} />
            {(turn.answer.commentary || turn.answer.commentaryPending) && <div className="rounded-lg border border-violet-200 bg-white p-3" data-local-commentary={turn.answer.commentaryPending ? 'pending' : 'done'}>
              <span className="mb-1 block text-xs font-semibold text-violet-700">{t('AI commentary')}</span>
              <p className="whitespace-pre-line text-slate-800">{turn.answer.commentary || <span className="text-slate-500">{t('Writing…')}</span>}
                {turn.answer.commentaryPending && <span className="ml-0.5 inline-block animate-pulse text-violet-600" aria-hidden="true">▍</span>}</p>
            </div>}
            {!!turn.answer.facts?.length && <FactsView facts={turn.answer.facts} />}
          </div>}
          {turn.error && <p role="alert" className="error-box">{turn.error}</p>}
        </div>)}
        <div ref={bottom} />
      </div>
      <form className="flex gap-2" onSubmit={event => { event.preventDefault(); void submitTyped(); }}>
        <label className="sr-only" htmlFor="local-typed">{t('Or type your question')}</label>
        <input id="local-typed" className="input flex-1" maxLength={2000} value={typed} onChange={event => setTyped(event.target.value)} placeholder={t('Or type your question')} disabled={!ready} />
        <button className="button-secondary" disabled={!ready || !typed.trim() || phase === 'thinking' || phase === 'transcribing'}>{t('Send question')}</button>
      </form>
      {error && <p role="alert" className="error-box">{error}</p>}
    </section>
    <aside className="space-y-6">
      {cluster && <section className="panel space-y-2 text-sm"><h2 className="font-semibold">{t('Computers')}</h2>
        <ul className="space-y-2">{nodes.data?.map(node => <li key={node.name} className="rounded-lg bg-slate-50 p-3">
          <span className="font-semibold">{node.name}</span> · {t(!node.online ? 'Offline' : node.running ? 'Busy' : 'Idle')}
          <span className="block text-xs text-slate-500">{[node.fast && t('Fast questions'), node.think && t('Thinking mode')].filter(Boolean).join(' · ')}</span></li>)}</ul></section>}
      <section className="panel space-y-3"><h2 className="font-semibold">{t('Try asking')}</h2>
        <ul className="space-y-2 text-sm">{['How much did we sell this month?', 'How much is our America order?', 'Which products are running low on stock?', 'How many orders are waiting for confirmation?']
          .map(example => <li key={example} className="rounded-lg bg-slate-50 p-3">“{t(example)}”</li>)}</ul></section>
      <section className="panel space-y-2 text-sm text-slate-600"><h2 className="font-semibold text-slate-900">{t('Good to know')}</h2>
        <p>{t('Speech recognition and the AI model run on the company server; nothing is sent to the cloud.')}</p>
        <p>{t('Answers are written, with the report figures below them. Figures come only from ERP reports you are allowed to read.')}</p>
        <p>{t('Local models run on the processor, so an answer can take up to a minute.')}</p>
        {ai.data?.gpuInference && <p>{t('In thinking mode a larger model chooses which reports to read; this can take over a minute.')}</p>}
        {ai.data?.gpuInference && <p>{t('CPU only keeps the model off the graphics card; CPU + GPU uses the graphics card of the host computer. Each answer shows which one was used and how long it took.')}</p>}
        {gpuSpeech && <p>{t('Speech recognition can use the graphics card separately from the model, so each combination can be compared. Every question shows where it was transcribed and how long it took.')}</p>}</section>
    </aside>
  </div>;
}
