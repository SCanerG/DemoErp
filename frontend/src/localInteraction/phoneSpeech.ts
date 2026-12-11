// Telefonun (tarayıcının) kendi ses tanıması ve sesli okuması.
// Android'de Chrome, iPhone'da Safari Türkçe sesi yazıya çevirebilir ve cevabı sesli okuyabilir.
// Böylece ses sunucuya hiç gitmez; yalnız yazıya çevrilmiş soru gönderilir. Desteklenmeyen tarayıcıda
// sunucudaki Whisper kullanılır.

type RecognitionResult = { readonly length: number; readonly [index: number]: { readonly transcript: string } };
type RecognitionEvent = { readonly results: { readonly length: number; readonly [index: number]: RecognitionResult } };
type Recognition = {
  lang: string; continuous: boolean; interimResults: boolean; maxAlternatives: number;
  start(): void; abort(): void;
  onresult: ((event: RecognitionEvent) => void) | null;
  onerror: ((event: { error: string }) => void) | null;
  onend: (() => void) | null;
  onspeechend: (() => void) | null;
};
type RecognitionConstructor = new () => Recognition;

function recognitionConstructor(): RecognitionConstructor | undefined {
  const scope = window as unknown as { SpeechRecognition?: RecognitionConstructor; webkitSpeechRecognition?: RecognitionConstructor };
  return scope.SpeechRecognition ?? scope.webkitSpeechRecognition;
}

/** True when this browser can turn speech into text by itself. */
export const recognitionAvailable = () => !!recognitionConstructor();
/** True when this browser can read text aloud. */
export const speechOutputAvailable = () => typeof window !== 'undefined' && 'speechSynthesis' in window && typeof SpeechSynthesisUtterance !== 'undefined';

export type Recognized = { text: string; milliseconds: number };

// Tek bir cümleyi dinler. Konuşma olmazsa boş metin döner; mikrofon izni yoksa hata verir.
// milliseconds: konuşmanın bitmesinden metnin gelmesine kadar geçen süre.
export function recognizeOnce(lang: string, signal: AbortSignal): Promise<Recognized> {
  const Constructor = recognitionConstructor();
  if (!Constructor) return Promise.reject(new Error('localMicrophoneUnavailable'));
  return new Promise((resolve, reject) => {
    const recognition = new Constructor();
    recognition.lang = lang;
    recognition.continuous = false;
    recognition.interimResults = false;
    recognition.maxAlternatives = 1;
    let text = '';
    let ended = 0;
    let failure: Error | undefined;
    const abort = () => recognition.abort();
    recognition.onspeechend = () => { ended = Date.now(); };
    recognition.onresult = event => {
      text = Array.from({ length: event.results.length }, (_, i) => event.results[i][0]?.transcript ?? '').join(' ').trim();
    };
    recognition.onerror = event => {
      if (event.error === 'not-allowed' || event.error === 'service-not-allowed') failure = new Error('localMicrophoneDenied');
      else if (event.error !== 'no-speech' && event.error !== 'aborted') failure = new Error(event.error);
    };
    recognition.onend = () => {
      signal.removeEventListener('abort', abort);
      if (failure) reject(failure);
      else resolve({ text, milliseconds: ended ? Date.now() - ended : 0 });
    };
    if (signal.aborted) { resolve({ text: '', milliseconds: 0 }); return; }
    signal.addEventListener('abort', abort, { once: true });
    try { recognition.start(); } catch (error) { signal.removeEventListener('abort', abort); reject(error); }
  });
}

// iPhone sesi yalnızca bir dokunuşun içinde başlatılmış konuşma motoruyla çalar: mikrofon tuşunda boş bir cümle okutulur.
export function unlockSpeech() {
  if (!speechOutputAvailable()) return;
  try { const silent = new SpeechSynthesisUtterance(' '); silent.volume = 0; window.speechSynthesis.speak(silent); } catch { /* Sesli okuma isteğe bağlıdır. */ }
}

export function stopSpeaking() {
  if (speechOutputAvailable()) window.speechSynthesis.cancel();
}

// Metni sesli okur; okuma bitince (ya da hata olursa) tamamlanır. Mikrofon bu sırada dinlemez ki cevap soru sanılmasın.
export function speak(text: string, lang = 'tr-TR'): Promise<void> {
  if (!speechOutputAvailable() || !text.trim()) return Promise.resolve();
  return new Promise(resolve => {
    const synthesis = window.speechSynthesis;
    synthesis.cancel();
    const utterance = new SpeechSynthesisUtterance(text);
    utterance.lang = lang;
    const voice = synthesis.getVoices().find(v => v.lang.toLowerCase().startsWith(lang.slice(0, 2).toLowerCase()));
    if (voice) utterance.voice = voice;
    utterance.rate = 1.05;
    // Bazı tarayıcılar "bitti" olayını göndermez; metnin uzunluğuna göre bir üst süre konur.
    const timer = window.setTimeout(done, Math.max(4000, text.length * 120));
    function done() { window.clearTimeout(timer); resolve(); }
    utterance.onend = done;
    utterance.onerror = done;
    synthesis.speak(utterance);
  });
}

// Sesli okunacak kısım: sunucunun hazırladığı kısa cümle, yoksa cevabın ilk iki cümlesi.
export function spokenText(answer: { answer: string; spoken?: string | null }): string {
  if (answer.spoken?.trim()) return answer.spoken.trim();
  const plain = answer.answer.replace(/[*#_`>|]/g, ' ').replace(/\s+/g, ' ').trim();
  // Yalnız noktadan sonra boşluk varsa cümle biter: "2.400.000" bölünmez.
  const sentences = plain.split(/(?<=[.!?])\s+/);
  return sentences.slice(0, 2).join(' ').trim().slice(0, 300);
}
