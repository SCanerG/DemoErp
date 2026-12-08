// Konuşma algılama: ses seviyesine bakarak konuşmanın başladığını ve bittiğini anlar.
export type VadState = 'waiting' | 'speech' | 'end' | 'timeout';

/** Turn boundary detector. A model based detector (for example Silero) can implement the same contract. */
export interface VoiceActivityDetector { push(rms: number, milliseconds: number): VadState }

export class EnergyVad implements VoiceActivityDetector {
  private floor = 0.004;
  private speech = 0;
  private silence = 0;
  private total = 0;
  private state: VadState = 'waiting';

  constructor(private readonly endAfter = 1200, private readonly minimumSpeech = 250, private readonly noSpeechAfter = 8000) { }

  push(rms: number, milliseconds: number): VadState {
    if (this.state === 'end' || this.state === 'timeout') return this.state;
    this.total += milliseconds;
    const loud = rms > Math.max(0.015, this.floor * 3);
    if (loud) {
      this.speech += milliseconds;
      this.silence = 0;
      if (this.speech >= this.minimumSpeech) this.state = 'speech';
    } else {
      this.floor = this.floor * 0.9 + rms * 0.1;
      if (this.state === 'speech') this.silence += milliseconds;
      else this.speech = 0;
    }
    if (this.state === 'speech' && this.silence >= this.endAfter) this.state = 'end';
    else if (this.state === 'waiting' && this.total >= this.noSpeechAfter) this.state = 'timeout';
    return this.state;
  }
}

// Ses parçasının ortalama gücü.
export function rootMeanSquare(samples: Float32Array) {
  let sum = 0;
  for (const sample of samples) sum += sample * sample;
  return samples.length ? Math.sqrt(sum / samples.length) : 0;
}
