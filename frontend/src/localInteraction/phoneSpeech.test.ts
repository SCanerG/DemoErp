// Telefonun ses tanıma ve sesli okuma yardımcılarının testleri.
import { afterEach, describe, expect, it } from 'vitest';
import { recognitionAvailable, recognizeOnce, spokenText } from './phoneSpeech';

class FakeRecognition {
  static last: FakeRecognition;
  lang = ''; continuous = true; interimResults = true; maxAlternatives = 5;
  onresult: ((event: unknown) => void) | null = null;
  onerror: ((event: { error: string }) => void) | null = null;
  onend: (() => void) | null = null;
  onspeechend: (() => void) | null = null;
  started = false; aborted = false;
  constructor() { FakeRecognition.last = this; }
  start() { this.started = true; }
  abort() { this.aborted = true; this.onerror?.({ error: 'aborted' }); this.onend?.(); }
  say(text: string) { this.onspeechend?.(); this.onresult?.({ results: { length: 1, 0: { length: 1, 0: { transcript: text } } } }); this.onend?.(); }
}

afterEach(() => { delete (window as unknown as Record<string, unknown>).webkitSpeechRecognition; });

describe('phone speech', () => {
  it('uses the prefixed recognizer and returns one Turkish sentence', async () => {
    expect(recognitionAvailable()).toBe(false);
    (window as unknown as Record<string, unknown>).webkitSpeechRecognition = FakeRecognition;
    expect(recognitionAvailable()).toBe(true);
    const heard = recognizeOnce('tr-TR', new AbortController().signal);
    expect(FakeRecognition.last.lang).toBe('tr-TR');
    expect(FakeRecognition.last.continuous).toBe(false);
    FakeRecognition.last.say('Bu ay ne kadar satış yaptık');
    await expect(heard).resolves.toMatchObject({ text: 'Bu ay ne kadar satış yaptık' });
  });

  it('returns an empty text when stopped and rejects when the microphone is denied', async () => {
    (window as unknown as Record<string, unknown>).webkitSpeechRecognition = FakeRecognition;
    const stop = new AbortController();
    const heard = recognizeOnce('tr-TR', stop.signal);
    stop.abort();
    await expect(heard).resolves.toEqual({ text: '', milliseconds: 0 });
    const denied = recognizeOnce('tr-TR', new AbortController().signal);
    FakeRecognition.last.onerror?.({ error: 'not-allowed' });
    FakeRecognition.last.onend?.();
    await expect(denied).rejects.toThrow('localMicrophoneDenied');
  });

  it('reads the short sentence, or the first two sentences without splitting numbers', () => {
    expect(spokenText({ answer: 'Uzun cevap.', spoken: 'Bu ay 2,4 milyon dolar satış yaptık.' })).toBe('Bu ay 2,4 milyon dolar satış yaptık.');
    expect(spokenText({ answer: '**Bu ay** 2.400.000 USD satış yaptık. Geçen aya göre %8 fazla. Üçüncü cümle.' }))
      .toBe('Bu ay 2.400.000 USD satış yaptık. Geçen aya göre %8 fazla.');
  });

});
