// Yerel canlı sohbet: mikrofonu dinler, konuşmayı yazıya çevirir (telefonun kendisinde ya da sunucuda), soruyu gönderir,
// cevabı yazılı gösterir ve isterse sesli okur.
// "Önce rakam": sık sorulan rapor soruları sunucunun hazır rakamlarından anında cevaplanır; canlı veri ve yapay zekâ
// yorumu arkadan gelip aynı satırı günceller.
// Üç mod vardır: yalnız CPU, CPU + GPU ve CPU + GPU + Düşünme. phone: telefon için tam ekran, büyük mikrofonlu görünüm.
import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { api, apiLines, errorText } from '../api';
import { followCommentary, followJob, jobText, submitJob, type AiJob } from '../aiQueue';
import { t } from '../i18n';
import { AiResponseText } from '../AiResponseText';
import { FactsView, type Fact } from './FactsView';
import { EnergyVad, rootMeanSquare } from './vad';
import { waveFromRecording } from './VoiceControls';
import { recognitionAvailable, recognizeOnce, speak, speechOutputAvailable, spokenText, stopSpeaking, unlockSpeech } from './phoneSpeech';

type Answer = { answer: string; spoken?: string | null; responseKind?: string; compute?: Compute | null; sources: { name: string; label: string; reportPath: string; parameters?: Record<string, unknown> }[]; facts?: Fact[] | null; commentary?: string | null; commentaryPending?: boolean };
type Compute = 'cpu' | 'gpu';
type Mode = Compute | 'think';
// Ses tanıma nerede yapılır: bu cihazda (telefonun/tarayıcının kendisi) veya sunucudaki Whisper ile.
type Listener = 'device' | Compute;
// Hazır rakamdan gelen anında cevap (/ai/quick).
type Quick = Answer & { spoken: string; asOf: string; ageSeconds: number };
// dataSeconds: rapor verisinin ekrana geldiği an; seconds: yorum dahil toplam süre.
// quick: cevabın ilk hâli hazır rakamdan geldi (ms: kaç milisaniyede, ageSeconds: rakam kaç saniye önce hesaplanmıştı).
type Turn = { key: string; question: string; answer?: Answer; error?: string; seconds?: number; dataSeconds?: number; compute: Mode; node?: string | null; heard?: Heard; quick?: { ms: number; ageSeconds: number } };
// Ses tanıma sonucu: nerede ve kaç milisaniyede yazıya çevrildiği.
type Heard = { text: string; milliseconds: number; compute: Listener; gpuFallback?: boolean; node?: string | null };
type Node = { name: string; priority: number; fast: boolean; think: boolean; online: boolean; running: number };
// Sayfa yenilenirse bekleyen soruya yeniden bağlanmak için tarayıcıda saklanan bilgi.
const pendingKey = 'demoerp.local-chat.pending';
type Pending = { job: AiJob; question: string; compute: Mode; started: number; key?: string };
// Düşünme modunda ekranda gösterilen "çağrılan fonksiyon" satırını üretir.
const callText = (source: Answer['sources'][number]) => `${source.name}(${Object.entries(source.parameters ?? {})
  .filter(([, value]) => value !== null && value !== false).map(([key, value]) => `${key}: ${String(value).slice(0, key.endsWith('Date') ? 10 : 60)}`).join(', ')})`;
const modeLabel: Record<Mode, string> = { cpu: 'CPU only', gpu: 'CPU + GPU', think: 'CPU + GPU + Thinking' };
const speechLabel: Record<Listener, string> = { device: 'Speech on this device', cpu: 'Speech on CPU', gpu: 'Speech on GPU' };
// Konuşma bittikten sonra beklenen sessizlik (ms). Kısa tutulması cevabı hızlandırır.
const endOfSpeechMs = 700;
type Phase = 'idle' | 'listening' | 'transcribing' | 'thinking' | 'speaking';
// Bu cihazda dinlerken art arda bu kadar boş dinleme olursa mikrofon kapanır (telefon her dinlemede bip sesi çıkarır).
const silentRounds = 2;
type Mic = { stream: MediaStream; context: AudioContext; timer: number; recorder?: MediaRecorder; chunks: BlobPart[] };

/** Voice in, written answer out: Whisper and the configured local model, with the verified report rows on screen. */
export function LocalVoiceChat({ phone = false }: { phone?: boolean }) {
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
  const [compute, setCompute] = useState<Mode>(() => { const saved = sessionStorage.getItem('demoerp.local-chat.compute'); return saved === 'gpu' || saved === 'think' || saved === 'cpu' ? saved : phone ? 'gpu' : 'cpu'; });
  // Telefonda varsayılan ekran kartıdır: yorum hızlı gelir. Ekran kartı yoksa aşağıda yine işlemci kullanılır.
  const computeRef = useRef<Mode>(compute);
  const choose = (value: Mode) => { computeRef.current = value; sessionStorage.setItem('demoerp.local-chat.compute', value); setCompute(value); };
  // Ses tanıma yeri: bu cihaz (varsa, en hızlısı) ya da sunucuda CPU/GPU. Modelin işlemcisinden bağımsız seçilir.
  const deviceSpeech = recognitionAvailable();
  const [speech, setSpeech] = useState<Listener>(() => {
    const saved = localStorage.getItem('demoerp.local-chat.speech');
    return saved === 'gpu' || saved === 'cpu' ? saved : deviceSpeech ? 'device' : 'cpu';
  });
  const speechRef = useRef<Listener>(speech);
  const chooseSpeech = (value: Listener) => { speechRef.current = value; localStorage.setItem('demoerp.local-chat.speech', value); setSpeech(value); };
  const gpuSpeech = !!local.data?.gpuTranscription;
  // Cevabın kısa hâlini sesli okuma (telefonda araba kullanırken).
  const canSpeak = speechOutputAvailable();
  const [voice, setVoice] = useState(() => localStorage.getItem('demoerp.local-chat.voice') !== 'off');
  const voiceRef = useRef(voice);
  const chooseVoice = (value: boolean) => { voiceRef.current = value; localStorage.setItem('demoerp.local-chat.voice', value ? 'on' : 'off'); setVoice(value); if (!value) stopSpeaking(); };
  // Load the model for the chosen processor in the background, so the first question does not wait for it.
  const gpu = !!ai.data?.gpuInference;
  // Sayfa açılınca veya mod değişince model önceden belleğe yüklenir.
  useEffect(() => {
    if (!ai.data?.available) return;
    void api('/ai/warm', { method: 'POST', body: JSON.stringify({ compute: gpu && compute !== 'cpu' ? 'gpu' : 'cpu' }) }, 'json', false).catch(() => { });
  }, [ai.data?.available, gpu, compute]);
  const mic = useRef<Mic>(undefined);
  // Bu cihazda dinleme sürerken dolu; durdurulunca boşalır.
  const device = useRef<AbortController>(undefined);
  const phaseRef = useRef<Phase>('idle');
  const busy = useRef<AbortController>(undefined);
  const bottom = useRef<HTMLDivElement>(null);
  const move = (value: Phase) => { phaseRef.current = value; setPhase(value); };

  // Arka planda akan yorumlar: yeni soru onları durdurmaz, yalnız sayfadan çıkınca kapanır.
  const background = useRef(new Set<AbortController>());
  useEffect(() => () => { stop(); background.current.forEach(controller => controller.abort()); }, []);
  useEffect(() => { bottom.current?.scrollIntoView({ block: 'nearest', behavior: 'smooth' }); }, [turns]);
  // Telefon görünümünde dinlerken ekran kararmasın.
  useEffect(() => {
    if (!phone || phase === 'idle' || !('wakeLock' in navigator)) return;
    let lock: { release(): Promise<void> } | undefined;
    let cancelled = false;
    (navigator as unknown as { wakeLock: { request(type: 'screen'): Promise<{ release(): Promise<void> }> } }).wakeLock.request('screen')
      .then(value => { if (cancelled) void value.release(); else lock = value; }).catch(() => { });
    return () => { cancelled = true; void lock?.release().catch(() => { }); };
  }, [phone, phase === 'idle']);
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
    device.current?.abort();
    device.current = undefined;
    stopSpeaking();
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
      form.append('compute', gpuSpeech && speechRef.current === 'gpu' ? 'gpu' : 'cpu');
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

  // Hazır rakamdan anında cevap. Yoksa, geç kalırsa veya hata olursa undefined: soru normal yoldan sorulur.
  async function quick(question: string, signal: AbortSignal): Promise<Quick | undefined> {
    const controller = new AbortController();
    const abort = () => controller.abort();
    signal.addEventListener('abort', abort, { once: true });
    const timer = window.setTimeout(abort, 3000);
    try { return await api<Quick | undefined>('/ai/quick', { method: 'POST', body: JSON.stringify({ message: question, language: 'tr' }), signal: controller.signal }, 'json', false); }
    catch { return undefined; }
    finally { window.clearTimeout(timer); signal.removeEventListener('abort', abort); }
  }

  // Cevabın kısa hâlini sesli okur (açıksa). Okuma bitene kadar mikrofon dinlemez.
  async function say(answer: Answer | undefined) {
    if (!answer || !voiceRef.current || !canSpeak) return;
    move('speaking');
    await speak(spokenText(answer));
  }

  // Soruyu seçili modla sunucuya gönderir; cevabı ve süreyi listeye ekler.
  // Önce hazır rakama bakılır: varsa cevap hemen gösterilip okunur, canlı veri ve yorum arka planda gelir.
  // Rapor verisi gelince soru biter ve yeni soru sorulabilir; yapay zekâ yorumu arka planda akmaya devam eder.
  async function ask(question: string, heard?: Heard) {
    const controller = new AbortController();
    busy.current = controller;
    move('thinking');
    setError('');
    stopSpeaking();
    const started = Date.now();
    const key = crypto.randomUUID();
    const processor = ai.data?.gpuInference ? computeRef.current : 'cpu';
    setTurns(previous => [...previous.slice(-19), { key, question, compute: processor, heard }]);
    // Düşünme modu kendi cevabını yazar; diğer modlarda rapor verisinin altına kısa yapay zekâ yorumu istenir.
    const request = { message: question, language: 'tr', compute: processor === 'cpu' ? 'cpu' : 'gpu', think: processor === 'think', commentary: processor !== 'think' };
    try {
      const hit = processor !== 'think' ? await quick(question, controller.signal) : undefined;
      if (controller.signal.aborted) return;
      if (hit) {
        update(key, turn => ({ ...turn, answer: { ...hit, commentaryPending: true }, dataSeconds: since(started), quick: { ms: Date.now() - started, ageSeconds: hit.ageSeconds } }));
        // Canlı rakam ve yorum arkadan gelir, aynı satırı günceller. Gelmezse hazır cevap olduğu gibi kalır.
        const live = new AbortController();
        background.current.add(live);
        const done = cluster
          ? submitJob(request, live.signal).then(job => follow(job, live, started, key)).finally(() => background.current.delete(live))
          : streamed(request, live, key, started);
        done.catch(() => { if (!live.signal.aborted) settle(key, started); });
        if (busy.current === controller) busy.current = undefined;
        await say(hit);
        return;
      }
      let first: Answer;
      if (!cluster) first = await streamed(request, controller, key, started);
      else {
        const job = await submitJob(request, controller.signal);
        sessionStorage.setItem(pendingKey, JSON.stringify({ job, question, compute: processor, started, key } satisfies Pending));
        first = await follow(job, controller, started, key);
      }
      if (busy.current === controller) busy.current = undefined;
      await say(first);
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
    return new Promise<Answer>((resolve, reject) => {
      let first = true;
      apiLines<Answer>('/ai/chat/stream', { method: 'POST', body: JSON.stringify(request), signal: controller.signal }, item => {
        finish(key, item, started);
        if (!first) return;
        first = false;
        if (item.commentaryPending) background.current.add(controller);
        resolve(item);
      }).then(last => resolve(last), err => { if (first) reject(err); else settle(key, started); })
        .finally(() => background.current.delete(controller));
    });
  }

  async function follow(job: AiJob, controller: AbortController, started: number, key: string) {
    const result = await followJob<Answer>(job, controller.signal, current => {
      setQueued(current);
      if (current.state !== 'queued' && current.state !== 'running') sessionStorage.removeItem(pendingKey);
    });
    finish(key, result.response, started, result.node);
    if (!result.response.commentaryPending) return result.response;
    // İş bitti, sıra serbest; yorum bitmiş işin satırından ayrıca okunur.
    const watcher = new AbortController();
    background.current.add(watcher);
    followCommentary<Answer>(job.id, watcher.signal, value => finish(key, value, started))
      .catch(() => { if (!watcher.signal.aborted) settle(key, started); })
      .finally(() => { background.current.delete(watcher); settle(key, started); });
    return result.response;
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

  // Bu cihazın ses tanımasıyla dinler: her cümle telefonda yazıya çevrilir, sunucuya yalnız metin gider.
  async function listenOnDevice() {
    const controller = new AbortController();
    device.current = controller;
    let silent = 0;
    while (device.current === controller) {
      move('listening');
      let heard;
      try { heard = await recognizeOnce('tr-TR', controller.signal); }
      catch (err) {
        if (device.current !== controller) return;
        stop();
        setError(err instanceof Error && err.message === 'localMicrophoneDenied' ? t('localMicrophoneDenied') : errorText(err));
        return;
      }
      if (device.current !== controller) return;
      const text = heard.text.trim();
      if (text.length < 3) {
        if (++silent >= silentRounds) { stop(); return; }
        continue;
      }
      silent = 0;
      await ask(text, { text, milliseconds: heard.milliseconds, compute: 'device' });
    }
  }

  async function start() {
    setError('');
    // Sesli okuma iPhone'da ancak bir dokunuşla açılır.
    if (voiceRef.current) unlockSpeech();
    if (speechRef.current === 'device' && deviceSpeech) { void listenOnDevice(); return; }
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
    if (voiceRef.current) unlockSpeech();
    const listening = !!mic.current;
    if (mic.current?.recorder?.state === 'recording') { mic.current.recorder.onstop = null; mic.current.recorder.stop(); window.clearInterval(mic.current.timer); }
    const onDevice = device.current;
    // Bu cihazda dinlerken yazılan soru: dinleme kapanır, cevap gelince yeniden açılır.
    if (onDevice) { onDevice.abort(); device.current = undefined; }
    await ask(question);
    if (onDevice) void listenOnDevice();
    else if (listening && mic.current) listen(); else move('idle');
  }

  if (local.isPending || ai.isPending) return <p role="status">{t('Loading…')}</p>;
  const listeners: Listener[] = [...(deviceSpeech ? ['device' as const] : []), ...(local.data?.transcription ? ['cpu' as const] : []), ...(local.data?.transcription && gpuSpeech ? ['gpu' as const] : [])];
  // Seçili ses tanıma bu cihazda yoksa (ör. masaüstü Firefox) ilk uygun olana düşülür.
  if (listeners.length && !listeners.includes(speech)) { speechRef.current = listeners[0]; }
  const listener = listeners.includes(speech) ? speech : listeners[0];
  const ready = !!listener && !!ai.data?.available;
  const active = phase !== 'idle';
  const working = phase === 'thinking' || phase === 'transcribing';
  const label = { idle: ready ? 'Tap the microphone and ask your question' : '', listening: 'Listening — ask your question',
    transcribing: 'Converting your speech to text on this server', thinking: 'The local model is preparing the answer', speaking: 'Reading the answer aloud' }[phase];
  const orb = { idle: phone ? 'bg-emerald-600 text-white' : 'bg-slate-800 text-white', listening: 'bg-sky-600 text-white ring-8 ring-sky-100 animate-pulse',
    transcribing: 'bg-slate-500 text-white', thinking: 'bg-amber-500 text-white ring-8 ring-amber-100', speaking: 'bg-emerald-600 text-white ring-8 ring-emerald-100' }[phase];
  const chip = (selected: boolean) => `rounded-lg border px-3 py-1.5 text-sm ${selected ? 'border-slate-800 bg-slate-800 text-white' : 'border-slate-200 hover:bg-slate-50'}`;
  const notice = !ready && <p className="notice">{t(!listener ? 'Local speech recognition is not configured on the server.' : 'The local AI model is not available.')}</p>;
  const micButton = <button type="button" onClick={() => active ? stop() : void start()} disabled={!ready} aria-pressed={active}
    className={`flex ${phone ? 'h-48 w-48' : 'h-36 w-36'} flex-col items-center justify-center gap-2 rounded-full shadow-lg transition-all disabled:opacity-50 ${orb}`}>
    <svg viewBox="0 0 24 24" width={phone ? 64 : 44} height={phone ? 64 : 44} fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
      {active ? <path d="M7 7h10v10H7z" /> : <path d="M12 3a3 3 0 0 1 3 3v6a3 3 0 0 1-6 0V6a3 3 0 0 1 3-3z M5 11a7 7 0 0 0 14 0 M12 18v3 M8 21h8" />}
    </svg>
    <span className={`${phone ? 'text-base' : 'text-sm'} font-semibold`}>{t(active ? 'Stop listening' : phone ? 'Ask' : 'Start listening')}</span>
  </button>;
  const status = <p role="status" data-local-phase={phase} className={`min-h-6 font-medium ${phone ? 'text-lg text-slate-200' : 'text-base text-slate-700'}`}>
    {phase === 'thinking' && queued ? jobText(queued) : label && t(label)}{working && ` · ${elapsed} ${t('s')}`}</p>;
  const settings = <>
    {ai.data?.gpuInference && <div role="radiogroup" aria-label={t('Processor for the local model')} className="flex flex-wrap justify-center gap-2">
      {(['cpu', 'gpu', 'think'] as const).map(value => <button key={value} type="button" role="radio" aria-checked={compute === value} disabled={working || value === 'think' && cluster && !ai.data?.thinking}
        onClick={() => choose(value)} className={chip(compute === value)}>{t(modeLabel[value])}</button>)}
    </div>}
    {listeners.length > 1 && <div role="radiogroup" aria-label={t('Processor for speech recognition')} className="flex flex-wrap justify-center gap-2">
      {listeners.map(value => <button key={value} type="button" role="radio" aria-checked={listener === value} disabled={active}
        onClick={() => chooseSpeech(value)} className={chip(listener === value)}>{t(speechLabel[value])}</button>)}
    </div>}
    {canSpeak && <label className="flex items-center justify-center gap-2 text-sm">
      <input type="checkbox" checked={voice} onChange={event => chooseVoice(event.target.checked)} /> {t('Read answers aloud')}</label>}
  </>;
  const typedForm = <form className="flex gap-2" onSubmit={event => { event.preventDefault(); void submitTyped(); }}>
    <label className="sr-only" htmlFor="local-typed">{t('Or type your question')}</label>
    <input id="local-typed" className="input flex-1" maxLength={2000} value={typed} onChange={event => setTyped(event.target.value)} placeholder={t('Or type your question')} disabled={!ready} />
    <button className="button-secondary" disabled={!ready || !typed.trim() || working}>{t('Send question')}</button>
  </form>;
  const errorBox = error && <p role="alert" className="error-box">{error}</p>;
  // Cevabın üst satırı: nerede, kaç saniyede ve (hazır rakamsa) rakamın yaşı.
  const quickNote = (turn: Turn) => turn.quick && <span data-local-quick="true"> · {t('Ready figures')} ({minutesAgo(turn.quick.ageSeconds)}) · {(turn.quick.ms / 1000).toFixed(1)} {t('s')}</span>;
  const heardNote = (turn: Turn) => turn.heard && <span data-local-speech={turn.heard.compute}> · {t(speechLabel[turn.heard.compute])}{turn.heard.gpuFallback && ` (${t('graphics card unavailable')})`}{turn.heard.compute !== 'device' && ` · ${(turn.heard.milliseconds / 1000).toFixed(1)} ${t('s')}`}{turn.heard.node && ` · ${t('Computer')}: ${turn.heard.node}`}</span>;
  const commentary = (answer: Answer) => (answer.commentary || answer.commentaryPending) && <div className={`rounded-lg border p-3 ${phone ? 'border-violet-400/40 bg-slate-900' : 'border-violet-200 bg-white'}`} data-local-commentary={answer.commentaryPending ? 'pending' : 'done'}>
    <span className={`mb-1 block text-xs font-semibold ${phone ? 'text-violet-300' : 'text-violet-700'}`}>{t('AI commentary')}</span>
    <p className={`whitespace-pre-line ${phone ? 'text-slate-100' : 'text-slate-800'}`}>{answer.commentary || <span className="text-slate-500">{t('Writing…')}</span>}
      {answer.commentaryPending && <span className="ml-0.5 inline-block animate-pulse text-violet-600" aria-hidden="true">▍</span>}</p>
  </div>;

  if (phone) {
    const latest = turns.at(-1);
    return <div className="flex min-h-[100dvh] flex-col gap-4 bg-slate-950 px-4 pb-6 pt-[max(1rem,env(safe-area-inset-top))] text-white" data-phone-chat="true">
      <header className="flex items-center justify-between text-sm text-slate-400">
        <span className="font-semibold text-slate-200">DemoErp · {t('Voice assistant')}</span>
        <Link to="/live-chat" className="underline">{t('Full view')}</Link>
      </header>
      {notice}
      <section aria-live="polite" className="flex flex-1 flex-col justify-center gap-4" aria-label={t('Latest answer')}>
        {!latest && <p className="text-center text-xl text-slate-300">{t('Ask, for example: “How much did we sell this month?”')}</p>}
        {latest && <>
          <p className="text-lg text-slate-400" data-local-line="user">“{latest.question}”</p>
          {latest.answer && <div className="space-y-3" data-local-line="assistant">
            <p className="text-2xl font-semibold leading-snug">{spokenText(latest.answer)}</p>
            <p className="text-xs text-slate-500">{t('Assistant')}{quickNote(latest)}{latest.dataSeconds !== undefined && ` · ${t('Data')}: ${latest.dataSeconds} ${t('s')}`}{heardNote(latest)}</p>
            {commentary(latest.answer)}
            <details className="rounded-lg bg-slate-900 p-3 text-slate-200"><summary className="cursor-pointer text-sm">{t('Figures')}</summary>
              <div className="mt-2 rounded-lg bg-white p-2 text-slate-900"><AiResponseText text={latest.answer.answer} />{!!latest.answer.facts?.length && <FactsView facts={latest.answer.facts} />}</div></details>
          </div>}
          {latest.error && <p role="alert" className="error-box">{latest.error}</p>}
        </>}
      </section>
      <div className="flex flex-col items-center gap-3 text-center">{micButton}{status}</div>
      {errorBox}
      <details className="rounded-lg bg-slate-900 p-3 text-slate-200"><summary className="cursor-pointer text-sm">{t('Settings and typing')}</summary>
        <div className="mt-3 space-y-3 text-slate-900 [&_label]:text-slate-200">{settings}{typedForm}</div></details>
    </div>;
  }

  return <div className="grid gap-6 xl:grid-cols-[minmax(0,1fr)_320px]">
    <section className="panel flex min-h-[60vh] flex-col gap-5" aria-label={t('Local voice commands')}>
      {notice}
      <div className="flex flex-col items-center gap-4 py-6 text-center">
        {micButton}
        {settings}
        {status}
      </div>
      <div className="flex-1 space-y-3 overflow-y-auto rounded-lg border border-slate-100 p-3" style={{ maxHeight: '60vh' }}>
        {!turns.length && <p className="py-8 text-center text-sm text-slate-500">{t('Your questions and the written answers appear here.')}</p>}
        {turns.map(turn => <div key={turn.key} className="space-y-2">
          <p className="ml-8 rounded-lg bg-slate-100 p-3" data-local-line="user"><span className="mb-1 block text-xs font-semibold text-slate-500">{t('You')}{heardNote(turn)}</span>{turn.question}</p>
          {turn.answer && <div className="mr-8 space-y-3 rounded-lg bg-sky-50 p-3" data-local-line="assistant">
            <span className="block text-xs font-semibold text-slate-500">{t('Assistant')} · {t(modeLabel[turn.answer.compute === 'cpu' ? 'cpu' : turn.compute])}{turn.compute !== 'cpu' && turn.answer.compute === 'cpu' && ` (${t('graphics card unavailable')})`}{turn.node && ` · ${t('Computer')}: ${turn.node}`}{quickNote(turn)}{turn.dataSeconds !== undefined && ` · ${t('Data')}: ${turn.dataSeconds} ${t('s')}`}{turn.seconds !== undefined && ` · ${turn.dataSeconds !== undefined ? `${t('Total')}: ` : ''}${turn.seconds} ${t('s')}`}</span>
            {turn.compute === 'think' && <span className="mb-2 block rounded-lg bg-slate-50 p-2 text-xs text-slate-500">{turn.answer.sources.length === 0 ? t('No data was read for this answer.')
              : <><span className="block font-semibold">{t('Functions called')}</span>{turn.answer.sources.map((source, i) => <code key={i} className="block break-all">{callText(source)}</code>)}</>}</span>}
            <AiResponseText text={turn.answer.answer} />
            {commentary(turn.answer)}
            {!!turn.answer.facts?.length && <FactsView facts={turn.answer.facts} />}
          </div>}
          {turn.error && <p role="alert" className="error-box">{turn.error}</p>}
        </div>)}
        <div ref={bottom} />
      </div>
      {typedForm}
      {errorBox}
    </section>
    <aside className="space-y-6">
      <section className="panel space-y-2 text-sm"><h2 className="font-semibold">{t('On your phone')}</h2>
        <p className="text-slate-600">{t('Open the voice assistant on your phone and add it to the home screen: it opens full screen with a large microphone and reads answers aloud.')}</p>
        <Link className="button-secondary inline-block" to="/voice">{t('Open voice assistant')}</Link></section>
      {cluster && <section className="panel space-y-2 text-sm"><h2 className="font-semibold">{t('Computers')}</h2>
        <ul className="space-y-2">{nodes.data?.map(node => <li key={node.name} className="rounded-lg bg-slate-50 p-3">
          <span className="font-semibold">{node.name}</span> · {t(!node.online ? 'Offline' : node.running ? 'Busy' : 'Idle')}
          <span className="block text-xs text-slate-500">{[node.fast && t('Fast questions'), node.think && t('Thinking mode')].filter(Boolean).join(' · ')}</span></li>)}</ul></section>}
      <section className="panel space-y-3"><h2 className="font-semibold">{t('Try asking')}</h2>
        <ul className="space-y-2 text-sm">{['How much did we sell this month?', 'How much is our America order?', 'Which products are running low on stock?', 'How many orders are waiting for confirmation?']
          .map(example => <li key={example} className="rounded-lg bg-slate-50 p-3">“{t(example)}”</li>)}</ul></section>
      <section className="panel space-y-2 text-sm text-slate-600"><h2 className="font-semibold text-slate-900">{t('Good to know')}</h2>
        <p>{t('Common questions such as this month’s sales are answered at once from figures the server prepares every two minutes; the live figures and the AI commentary follow.')}</p>
        {deviceSpeech && <p>{t('Speech on this device turns your voice into text in the browser itself; only the text is sent. Some phones use the phone maker’s online service for this.')}</p>}
        <p>{t('Speech recognition and the AI model run on the company server; nothing is sent to the cloud.')}</p>
        <p>{t('Answers are written, with the report figures below them. Figures come only from ERP reports you are allowed to read.')}</p>
        <p>{t('Local models run on the processor, so an answer can take up to a minute.')}</p>
        {ai.data?.gpuInference && <p>{t('In thinking mode a larger model chooses which reports to read; this can take over a minute.')}</p>}
        {ai.data?.gpuInference && <p>{t('CPU only keeps the model off the graphics card; CPU + GPU uses the graphics card of the host computer. Each answer shows which one was used and how long it took.')}</p>}
        {gpuSpeech && <p>{t('Speech recognition can use the graphics card separately from the model, so each combination can be compared. Every question shows where it was transcribed and how long it took.')}</p>}</section>
    </aside>
  </div>;
}

// "2 dk önce" gibi kısa yaş metni.
function minutesAgo(seconds: number) {
  if (seconds < 60) return t('just now');
  return `${Math.round(seconds / 60)} ${t('min ago')}`;
}
