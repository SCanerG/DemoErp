// Ses kayıt ve seslendirme kancası ile düğmeleri.
import { useEffect, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { api, errorText } from '../api';
import { t } from '../i18n';
import { EnergyVad, rootMeanSquare } from './vad';

type LocalStatus = { computerUse: boolean; teaching: boolean; transcription: boolean; cloudTranscription?: boolean; synthesis: boolean };
type VoiceMode = 'text' | 'input' | 'output' | 'dialogue' | 'live';
type VoicePhase = 'idle' | 'permission' | 'recording' | 'transcribing' | 'answering' | 'synthesizing' | 'playing';

// Yerel ses özelliklerinin sunucuda kullanılabilir olup olmadığını sorar.
export function useLocalInteraction() {
  return useQuery({
    queryKey: ['local-interaction-status'],
    queryFn: ({ signal }) => api<LocalStatus>('/ai/local/status', { signal }, 'json', false),
    retry: false,
    staleTime: 15000,
  }).data;
}

function writeTag(view: DataView, offset: number, tag: string) {
  for (let i = 0; i < tag.length; i++) view.setUint8(offset + i, tag.charCodeAt(i));
}

// Tarayıcı kaydını Whisper'ın istediği 16 kHz tek kanal WAV biçimine çevirir.
export async function waveFromRecording(recording: Blob) {
  const decoder = new AudioContext();
  try {
    const decoded = await decoder.decodeAudioData(await recording.arrayBuffer());
    const length = Math.floor(Math.min(decoded.duration, 30) * 16000);
    if (length < 1600) throw new Error('localAudioFormat');
    const context = new OfflineAudioContext(1, length, 16000);
    const source = context.createBufferSource();
    source.buffer = decoded;
    source.connect(context.destination);
    source.start();
    const data = (await context.startRendering()).getChannelData(0);
    const buffer = new ArrayBuffer(44 + length * 2);
    const view = new DataView(buffer);
    writeTag(view, 0, 'RIFF');
    view.setUint32(4, buffer.byteLength - 8, true);
    writeTag(view, 8, 'WAVEfmt ');
    view.setUint32(16, 16, true);
    view.setUint16(20, 1, true);
    view.setUint16(22, 1, true);
    view.setUint32(24, 16000, true);
    view.setUint32(28, 32000, true);
    view.setUint16(32, 2, true);
    view.setUint16(34, 16, true);
    writeTag(view, 36, 'data');
    view.setUint32(40, length * 2, true);
    for (let i = 0; i < length; i++) view.setInt16(44 + i * 2, Math.round(Math.max(-1, Math.min(1, data[i])) * 32767), true);
    return new Blob([buffer], { type: 'audio/wav' });
  } finally {
    await decoder.close();
  }
}

type ActiveVoice = { abort: AbortController; recorder?: MediaRecorder; stream?: MediaStream; timer?: number; url?: string; player?: HTMLAudioElement; monitor?: number; audio?: AudioContext };
let voiceOwner: { task: ActiveVoice; stop: () => void } | undefined;

function stopMonitor(active: ActiveVoice) {
  window.clearInterval(active.monitor);
  if (active.audio && active.audio.state !== 'closed') void active.audio.close();
  active.audio = undefined;
}

function dispose(active: ActiveVoice | undefined) {
  if (!active) return;
  active.abort.abort();
  window.clearTimeout(active.timer);
  stopMonitor(active);
  if (active.recorder?.state === 'recording') active.recorder.stop();
  active.stream?.getTracks().forEach(track => track.stop());
  if (active.player) {
    active.player.pause();
    active.player.removeAttribute('src');
  }
  if (active.url) URL.revokeObjectURL(active.url);
}

// Kayıt, yazıya çevirme ve seslendirme durumunu yöneten kanca.
export function useVoice(onTranscript: (text: string) => void, onLiveQuestion?: (text: string, signal: AbortSignal) => Promise<string | undefined>) {
  const liveQuestion = useRef(onLiveQuestion);
  useEffect(() => { liveQuestion.current = onLiveQuestion; }, [onLiveQuestion]);
  const status = useLocalInteraction();
  const [mode, setMode] = useState<VoiceMode>('text');
  const [phase, setPhase] = useState<VoicePhase>('idle');
  const [error, setError] = useState('');
  const [playback, setPlayback] = useState<string>();
  const active = useRef<ActiveVoice>(undefined);
  const selected = useRef<VoiceMode>('text');
  const cloud = useRef(false);
  const [autoStop, setAutoStop] = useState(false);
  const [speechDetected, setSpeechDetected] = useState(false);
  const [timing, setTiming] = useState<{ transcription?: number; synthesis?: number }>({});

  useEffect(() => () => {
    if (voiceOwner?.task === active.current) voiceOwner = undefined;
    dispose(active.current);
    active.current = undefined;
  }, []);

  const autoStopRef = useRef(false);
  autoStopRef.current = autoStop;

  function stop() {
    if (voiceOwner?.task === active.current) voiceOwner = undefined;
    dispose(active.current);
    active.current = undefined;
    setPlayback(undefined);
    setPhase('idle');
  }

  function start(phase: VoicePhase) {
    voiceOwner?.stop();
    const task: ActiveVoice = { abort: new AbortController() };
    active.current = task;
    voiceOwner = { task, stop };
    setPhase(phase);
    return task;
  }

  function changeMode(value: VoiceMode) {
    stop();
    selected.current = value;
    setMode(value);
    setError('');
  }

  function finishRecording() {
    const task = active.current;
    if (task?.recorder?.state !== 'recording') return;
    window.clearTimeout(task.timer);
    stopMonitor(task);
    task.recorder.stop();
    task.stream?.getTracks().forEach(track => track.stop());
  }

  // Mikrofondan kayıt alır ve sessizlikte durdurur.
  async function record() {
    const live = selected.current === 'live';
    const useCloud = live && cloud.current;
    if (active.current || !(useCloud ? status?.cloudTranscription : status?.transcription) || !['input', 'dialogue', 'live'].includes(selected.current)) return;
    setError('');
    const task = start('permission');
    try {
      if (!navigator.mediaDevices?.getUserMedia || !window.MediaRecorder) throw new Error('localMicrophoneUnavailable');
      task.stream = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true, channelCount: 1 } });
      if (task.abort.signal.aborted) {
        task.stream.getTracks().forEach(track => track.stop());
        return;
      }
      const recorder = new MediaRecorder(task.stream);
      task.recorder = recorder;
      const chunks: BlobPart[] = [];
      recorder.ondataavailable = event => { if (event.data.size) chunks.push(event.data); };
      recorder.onerror = () => {
        if (task.abort.signal.aborted) return;
        stop();
        setError(t('localMicrophoneUnavailable'));
      };
      recorder.onstop = () => void (async () => {
        if (task.abort.signal.aborted) return;
        setPhase('transcribing');
        try {
          const form = new FormData();
          form.append('file', await waveFromRecording(new Blob(chunks, { type: recorder.mimeType })), 'sample.wav');
          const result = await api<{ text: string; milliseconds: number }>(useCloud ? '/ai/local/cloud-transcribe' : '/ai/local/transcribe', { method: 'POST', body: form, signal: task.abort.signal });
          if (task.abort.signal.aborted) return;
          setTiming(previous => ({ ...previous, transcription: result.milliseconds }));
          if (live) {
            setPhase('answering');
            const answer = await liveQuestion.current?.(result.text, task.abort.signal);
            if (task.abort.signal.aborted) return;
            if (!answer) throw new Error('Live answer unavailable');
            const summary = answer.match(/^.{1,600}(?:[.!?](?=\s|$)|$)/s)?.[0] ?? answer.slice(0, 600).replace(/\s+\S*$/, '');
            await speak(useCloud ? answer : summary);
          } else onTranscript(result.text);
        } catch (err) {
          if (!task.abort.signal.aborted) setError(errorText(err));
        } finally {
          if (!task.abort.signal.aborted) stop();
        }
      })();
      recorder.start();
      let heard = false;
      function nextListeningWindow() {
        stop();
        void record();
      }
      task.timer = window.setTimeout(() => live && !heard ? nextListeningWindow() : finishRecording(), 30000);
      setSpeechDetected(false);
      // Voice activity detection runs in the browser; the samples never leave the page.
      try {
        task.audio = new AudioContext();
        const analyser = task.audio.createAnalyser();
        task.audio.createMediaStreamSource(task.stream).connect(analyser);
        const samples = new Float32Array(analyser.fftSize);
        const detector = new EnergyVad();
        task.monitor = window.setInterval(() => {
          analyser.getFloatTimeDomainData(samples);
          const state = detector.push(rootMeanSquare(samples), 100);
          if (state === 'speech') { heard = true; setSpeechDetected(true); }
          if (live && state === 'timeout') nextListeningWindow();
          else if ((live || autoStopRef.current) && (state === 'end' || state === 'timeout')) finishRecording();
        }, 100);
      } catch { if (live) throw new Error('localMicrophoneUnavailable'); }
      setPhase('recording');
    } catch (err) {
      if (task.abort.signal.aborted) return;
      stop();
      setError(err instanceof DOMException && err.name === 'NotAllowedError' ? t('localMicrophoneDenied') : errorText(err));
    }
  }

  // Metni sese çevirip çalar.
  async function speak(text: string) {
    if (!text.trim() || !status?.synthesis || !['output', 'dialogue', 'live'].includes(selected.current)) return;
    stop();
    setError('');
    const task = start('synthesizing');
    const started = performance.now();
    try {
      const audio = await api<Blob>(selected.current === 'live' && cloud.current ? '/ai/local/cloud-synthesize' : '/ai/local/synthesize', {
        method: 'POST', body: JSON.stringify({ text: text.slice(0, 2000) }), signal: task.abort.signal,
      }, 'blob');
      if (task.abort.signal.aborted) return;
      setTiming(previous => ({ ...previous, synthesis: Math.round(performance.now() - started) }));
      task.url = URL.createObjectURL(audio);
      setPlayback(task.url);
      setPhase('playing');
    } catch (err) {
      if (task.abort.signal.aborted) return;
      stop();
      setError(errorText(err));
    }
  }

  return {
    status, mode, phase, error, playback, autoStop, setAutoStop, speechDetected, timing, changeMode, record, finishRecording, stop, speak,
    liveAvailable: !!onLiveQuestion,
    connect: (useCloud: boolean) => { changeMode('live'); cloud.current = useCloud; void record(); },
    playbackEnded: () => { stop(); if (selected.current === 'live') void record(); },
    attachPlayer: (element: HTMLAudioElement | null) => { if (element && active.current) active.current.player = element; },
  };
}

export function VoiceControls({ voice, disabled }: { voice: ReturnType<typeof useVoice>; disabled: boolean }) {
  const { mode, phase, status } = voice;
  const [provider, setProvider] = useState('local');
  if (!status?.transcription && !status?.synthesis) return null;
  const modes: [VoiceMode, string, boolean][] = [
    ['text', 'Text only', true],
    ['input', 'Voice prompt', status.transcription],
    ['output', 'Spoken answer', status.synthesis],
    ['dialogue', 'Turn-based voice', status.transcription && status.synthesis],
  ];
  return <div className="space-y-2">
    <div className="flex flex-wrap items-center gap-3">
      {voice.liveAvailable && status.synthesis && <>
        <label>{t('Live chat provider')} <select className="input" value={provider} disabled={mode === 'live' && phase !== 'idle'} onChange={e => setProvider(e.target.value)}>
          <option value="local">{t('Local · Whisper and Ollama')}</option>
          <option value="cloud">{t('Cloud · Gemini Flash-Lite')}</option>
        </select></label>
        <button type="button" className="button" disabled={(disabled && mode !== 'live') || !(provider === 'cloud' ? status.cloudTranscription : status.transcription)}
          onClick={() => mode === 'live' && phase !== 'idle' ? voice.changeMode('text') : voice.connect(provider === 'cloud')}>{t(mode === 'live' && phase !== 'idle' ? 'End live chat' : 'Connect to live chat')}</button>
        {provider === 'cloud' && <p className="text-sm">{t(status.cloudTranscription ? 'Gemini receives your spoken question and report answer.' : 'Configure GEMINI_API_KEY on the backend to enable cloud voice.')}</p>}
      </>}
      {mode !== 'live' && <>
      <label className="flex items-center gap-2 text-sm">{t('Communication mode')}
        <select className="input" value={mode} onChange={e => voice.changeMode(e.target.value as VoiceMode)}>
          {modes.filter(([, , available]) => available).map(([value, label]) => <option value={value} key={value}>{t(label)}</option>)}
        </select>
      </label>
      {['input', 'dialogue'].includes(mode) && <button type="button" className="button-secondary" disabled={disabled || !['idle', 'recording'].includes(phase)}
        onClick={() => phase === 'recording' ? voice.finishRecording() : void voice.record()}>{t(phase === 'recording' ? 'Finish recording' : 'Start microphone')}</button>}
      {['input', 'dialogue'].includes(mode) && <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={voice.autoStop} onChange={e => voice.setAutoStop(e.target.checked)} />{t('Stop automatically after silence')}</label>}
      {phase === 'recording' && voice.speechDetected && <span className="text-sm">{t('Speech detected')}</span>}
      {mode !== 'text' && <button type="button" className="text-link" onClick={() => voice.changeMode('text')}>{t('Switch to typing')}</button>}
      {phase !== 'idle' && <button type="button" className="button-secondary" onClick={voice.stop}>{t(phase === 'playing' ? 'Stop playback' : 'Cancel voice')}</button>}
      </>}
      {phase !== 'idle' && <span role="status" className="text-sm">{t({ permission: 'Waiting for microphone permission', recording: 'Microphone recording',
        transcribing: 'Transcribing locally', answering: 'Preparing answer', synthesizing: 'Preparing spoken answer', playing: 'Spoken answer ready' }[phase])}</span>}
    </div>
    {(voice.timing.transcription !== undefined || voice.timing.synthesis !== undefined) && <p className="text-xs text-slate-500">
      {voice.timing.transcription !== undefined && <>{t('Transcription time')} {voice.timing.transcription} ms </>}
      {voice.timing.synthesis !== undefined && <>· {t('Spoken answer latency')} {voice.timing.synthesis} ms</>}</p>}
    {voice.playback && <audio ref={voice.attachPlayer} controls autoPlay src={voice.playback} onEnded={voice.playbackEnded} />}
    {voice.error && <p role="alert" className="error-box">{voice.error}</p>}
  </div>;
}
