// Sunucuya istek atan ortak fonksiyon ve hata metinleri.
import { sessionStore } from './session';
import { z } from 'zod';
import { t, getLanguage } from './i18n';

const problemSchema = z.object({
  title: z.string().optional(), detail: z.string().optional(), code: z.string().optional(),
  errors: z.record(z.string(), z.array(z.string())).optional(),
});

interface ApiProblem { title?: string; detail?: string; code?: string; errors?: Record<string, string[]> }

export class ApiError extends Error {
  constructor(public status: number, public problem: ApiProblem) {
    super(problem.detail ?? problem.title ?? `Request failed (${status}).`);
  }
}

const baseUrl = import.meta.env.VITE_API_BASE_URL;
if (!baseUrl) throw new Error('VITE_API_BASE_URL is required. See .env.example.');

// endSessionOn401 is false for optional, background lookups: only a request the user depends on may end the session.
async function send(path: string, options: RequestInit, endSessionOn401: boolean): Promise<Response> {
  const session = sessionStore.get();
  const headers = new Headers(options.headers);
  if (options.body && !(options.body instanceof FormData)) headers.set('Content-Type', 'application/json');
  const protectedRequest = !path.startsWith('/auth/');
  if (protectedRequest && session) headers.set('Authorization', `Bearer ${session.accessToken}`);
  let response: Response;
  try { response = await fetch(`${baseUrl.replace(/\/$/, '')}${path}`, { ...options, headers }); }
  catch (error) {
    if (options.signal?.aborted) throw error;
    throw new Error('Unable to reach the server. Check your connection and try again.', { cause: error });
  }
  if (!response.ok) {
    const parsed = problemSchema.safeParse(await response.json().catch(() => null));
    const problem: ApiProblem = parsed.success ? parsed.data : { title: 'Unable to complete the request.' };
    if (response.status === 401 && protectedRequest && endSessionOn401
      && session?.accessToken === sessionStore.get()?.accessToken) sessionStore.set(null);
    throw new ApiError(response.status, problem);
  }
  return response;
}

export async function api<T>(path: string, options: RequestInit = {}, format: 'json' | 'blob' = 'json', endSessionOn401 = true): Promise<T> {
  const response = await send(path, options, endSessionOn401);
  if (response.status === 204) return undefined as T;
  if (format === 'blob') return response.blob() as Promise<T>;
  return response.json() as Promise<T>;
}

// Satır satır JSON (NDJSON) cevabı: her satır bir ara sonuçtur, son satır tam cevaptır.
// Sunucu akış başladıktan sonra bir hata olursa son satıra {"error": "<kod>"} yazar.
export async function apiLines<T>(path: string, options: RequestInit, onItem: (item: T) => void): Promise<T> {
  const response = await send(path, options, true);
  if (!response.body) throw new Error('Something went wrong. Please try again.');
  const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
  let buffer = '';
  let last: T | undefined;
  const take = (line: string) => {
    if (!line.trim()) return;
    const item = JSON.parse(line) as T & { error?: string };
    if (typeof item.error === 'string') throw new ApiError(503, { code: item.error });
    last = item;
    onItem(item);
  };
  for (; ;) {
    const { value, done } = await reader.read();
    if (done) break;
    buffer += value;
    const lines = buffer.split('\n');
    buffer = lines.pop() ?? '';
    lines.forEach(take);
  }
  take(buffer);
  if (last === undefined) throw new Error('Something went wrong. Please try again.');
  return last;
}

export function errorText(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.problem.code) return t(error.problem.code);
    if (error.status === 400) return t('Check the submitted fields.');
    if (error.status === 401) return t(error.problem.detail === 'Email or password is incorrect.' ? 'Email or password is incorrect.' : 'Please sign in again.');
    if (error.status === 403) return t('You do not have permission to perform this action.');
    if (error.status === 409) return t('This email is already registered.');
    if (error.status === 404) return t('Record not found');
    if (error.status === 429) return t('Wait a minute and try again.');
    return getLanguage() === 'tr' ? t('Please try again later.') : t(error.message);
  }
  return t(error instanceof Error ? error.message : 'Something went wrong. Please try again.');
}
