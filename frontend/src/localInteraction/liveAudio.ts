// Canlı sohbetin ham ses işlemleri: kodlama, örnekleme hızı dönüştürme ve kesintisiz çalma.
// Audio helpers for the Gemini Live conversation: 16 kHz PCM up, 24 kHz PCM down, both 16-bit little-endian.

// Ses örneklerini ağ üzerinden göndermek için metne (base64) çevirir.
export function pcmToBase64(samples: Int16Array) {
  const bytes = new Uint8Array(samples.buffer, samples.byteOffset, samples.byteLength);
  let binary = '';
  for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
  return btoa(binary);
}

export function base64ToFloat(data: string) {
  const binary = atob(data);
  const view = new DataView(new ArrayBuffer(binary.length - (binary.length % 2)));
  for (let i = 0; i < view.byteLength; i++) view.setUint8(i, binary.charCodeAt(i));
  const out = new Float32Array(view.byteLength / 2);
  for (let i = 0; i < out.length; i++) out[i] = view.getInt16(i * 2, true) / 32768;
  return out;
}

/** Linear resampler that keeps state across blocks. Speech only, so no anti-alias filter beyond averaging. */
// Mikrofonun örnekleme hızını modelin beklediği hıza indirir.
export class Resampler {
  private rest = new Float32Array(0);
  private position = 0;
  constructor(private readonly ratio: number) { }

  push(block: Float32Array): Int16Array {
    const data = new Float32Array(this.rest.length + block.length);
    data.set(this.rest);
    data.set(block, this.rest.length);
    const out: number[] = [];
    let t = this.position;
    while (t + 1 < data.length) {
      const i = Math.floor(t), f = t - i;
      out.push(data[i] * (1 - f) + data[i + 1] * f);
      t += this.ratio;
    }
    const keep = Math.floor(t);
    this.rest = data.slice(keep);
    this.position = t - keep;
    return Int16Array.from(out, v => Math.round(Math.max(-1, Math.min(1, v)) * 32767));
  }
}

// Runs on the audio thread. Sends roughly 100 ms of 16 kHz PCM per message.
// Mikrofon sesini ayrı ses iş parçacığında toplayan küçük işlemci (metin olarak yüklenir).
export const captureWorklet = `
class DemoErpCapture extends AudioWorkletProcessor {
  constructor() { super(); this.rest = new Float32Array(0); this.position = 0; this.ratio = sampleRate / 16000; this.pending = []; }
  process(inputs) {
    const block = inputs[0] && inputs[0][0];
    if (!block) return true;
    const data = new Float32Array(this.rest.length + block.length);
    data.set(this.rest); data.set(block, this.rest.length);
    let t = this.position;
    while (t + 1 < data.length) { const i = Math.floor(t), f = t - i; this.pending.push(data[i] * (1 - f) + data[i + 1] * f); t += this.ratio; }
    const keep = Math.floor(t); this.rest = data.slice(keep); this.position = t - keep;
    if (this.pending.length >= 1600) {
      const pcm = new Int16Array(this.pending.length);
      for (let i = 0; i < pcm.length; i++) pcm[i] = Math.round(Math.max(-1, Math.min(1, this.pending[i])) * 32767);
      this.pending = [];
      this.port.postMessage(pcm.buffer, [pcm.buffer]);
    }
    return true;
  }
}
registerProcessor('demoerp-capture', DemoErpCapture);
`;

/** Queues model audio back to back and drops it all at once when the user interrupts. */
// Gelen ses parçalarını sırayla, boşluksuz çalar.
export class Player {
  private next = 0;
  private readonly sources = new Set<AudioBufferSourceNode>();
  constructor(private readonly context: AudioContext) { }

  get speaking() { return this.next > this.context.currentTime + 0.05; }

  play(samples: Float32Array) {
    const buffer = this.context.createBuffer(1, samples.length, 24000);
    buffer.copyToChannel(samples as Float32Array<ArrayBuffer>, 0);
    const source = this.context.createBufferSource();
    source.buffer = buffer;
    source.connect(this.context.destination);
    const start = Math.max(this.next, this.context.currentTime + 0.02);
    source.start(start);
    this.next = start + buffer.duration;
    this.sources.add(source);
    source.onended = () => this.sources.delete(source);
  }

  clear() {
    for (const source of this.sources) { try { source.stop(); } catch { /* already finished */ } }
    this.sources.clear();
    this.next = 0;
  }
}
