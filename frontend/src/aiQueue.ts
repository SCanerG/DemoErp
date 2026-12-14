// Küme sırası: soruyu sıraya gönderir ve cevap hazır olana kadar durumunu sorar.
// Küme kapalıyken ekranlar eskisi gibi doğrudan /ai/chat kullanır.
import { api, ApiError } from './api';
import { t } from './i18n';

export type AiJob = { id: string; state: 'queued' | 'running' | 'done' | 'failed' | 'cancelled'; kind: string; node?: string | null; ahead: number; estimatedSeconds: number; response?: unknown; error?: string | null };

const wait = (ms: number, signal: AbortSignal) => new Promise<void>((resolve, reject) => {
  const abort = () => { window.clearTimeout(timer); reject(new DOMException('Aborted', 'AbortError')); };
  const timer = window.setTimeout(() => { signal.removeEventListener('abort', abort); resolve(); }, ms);
  if (signal.aborted) abort(); else signal.addEventListener('abort', abort, { once: true });
});
// Bağlantı kopması veya bir bilgisayarın kapanması sırasında görülen geçici hatalar.
const temporary = (error: unknown) => !(error instanceof ApiError) || (error.status >= 500 && !error.problem.code);

async function retrying<T>(action: () => Promise<T>, signal: AbortSignal): Promise<T> {
  for (let failures = 0; ; failures++) {
    try { return await action(); }
    catch (error) {
      if (signal.aborted || failures >= 30 || !temporary(error)) throw error;
      await wait(1000, signal);
    }
  }
}

// Aynı clientRequestId ile tekrar gönderim yeni iş açmaz.
export function submitJob(request: Record<string, unknown>, signal: AbortSignal) {
  const body = JSON.stringify({ clientRequestId: crypto.randomUUID(), request });
  return retrying(() => api<AiJob>('/ai/jobs', { method: 'POST', body, signal }), signal);
}

// İş bitene kadar bekler. Kullanıcı iptal ederse sunucudaki iş de iptal edilir.
export async function followJob<T>(job: AiJob, signal: AbortSignal, onStatus: (job: AiJob) => void): Promise<{ response: T; node?: string | null }> {
  try {
    // İlk saniyelerde sık sorulur: kelime kuralıyla cevaplanan soru genelde bir iki saniyede biter.
    let polls = 0;
    for (let current = job; ; ) {
      onStatus(current);
      if (current.state === 'done') return { response: current.response as T, node: current.node };
      if (current.state === 'failed' || current.state === 'cancelled') throw new ApiError(503, { code: current.error ?? 'clusterJobFailed' });
      await wait(polls++ < 15 ? 300 : 1000, signal);
      current = await retrying(() => api<AiJob>(`/ai/jobs/${job.id}`, { signal }), signal);
    }
  } catch (error) {
    if (signal.aborted) void api(`/ai/jobs/${job.id}`, { method: 'DELETE' }, 'json', false).catch(() => { });
    throw error;
  }
}

// İş bittikten sonra yapay zekâ yorumu sıra dışında yazılır. İşin satırı yarım saniyede bir okunur,
// yorum bitince (commentaryPending false) durur. Süre sınırı yoktur; sayfadan çıkınca signal ile kesilir.
export async function followCommentary<T extends { commentaryPending?: boolean }>(id: string, signal: AbortSignal, onUpdate: (value: T) => void) {
  for (; ;) {
    await wait(500, signal);
    const job = await retrying(() => api<AiJob>(`/ai/jobs/${id}`, { signal }, 'json', false), signal);
    const value = job.response as T | undefined;
    if (!value) return;
    onUpdate(value);
    if (!value.commentaryPending) return;
  }
}

// Bekleme sırasında ekranda gösterilen durum yazısı.
export function jobText(job: AiJob): string {
  if (job.state === 'queued') return job.ahead > 0
    ? `${t('In the queue')} · ${t('Questions ahead of you')}: ${job.ahead} · ${t('Estimated wait')}: ${job.estimatedSeconds} ${t('s')}`
    : t('Waiting for a free computer');
  if (job.state === 'running') return `${t('Preparing answer')} · ${t('Computer')}: ${job.node}`;
  return t('Preparing answer');
}
