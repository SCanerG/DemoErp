// Ses dönüştürme testleri.
import { describe, expect, it } from 'vitest';
import { base64ToFloat, pcmToBase64, Player, Resampler } from './liveAudio';

describe('live audio', () => {
  it('round-trips 16-bit little-endian PCM through base64', () => {
    const samples = Int16Array.from([0, 16384, -16384, 32767, -32768]);
    const back = base64ToFloat(pcmToBase64(samples));
    expect(Array.from(back)).toEqual([0, 0.5, -0.5, 32767 / 32768, -1]);
  });

  it('resamples 48 kHz blocks to 16 kHz without losing samples between blocks', () => {
    const resampler = new Resampler(3);
    let total = 0;
    for (let block = 0; block < 10; block++) total += resampler.push(new Float32Array(480).fill(0.25)).length;
    expect(Math.abs(total - 1600)).toBeLessThanOrEqual(1);
    expect(resampler.push(new Float32Array(3).fill(0.25))[0]).toBe(Math.round(0.25 * 32767));
  });

  it('queues answers back to back and drops them all on interruption', () => {
    const started: number[] = [];
    let stopped = 0;
    const context = {
      currentTime: 1,
      destination: {},
      createBuffer: (_channels: number, length: number, rate: number) => ({ duration: length / rate, copyToChannel: () => { } }),
      createBufferSource: () => ({ connect: () => { }, start: (at: number) => started.push(at), stop: () => { stopped++; }, onended: null as null | (() => void), buffer: null }),
    } as unknown as AudioContext;
    const player = new Player(context);
    player.play(new Float32Array(24000));
    player.play(new Float32Array(12000));
    expect(started[1]).toBeCloseTo(started[0] + 1);
    expect(player.speaking).toBe(true);
    player.clear();
    expect(stopped).toBe(2);
    expect(player.speaking).toBe(false);
  });
});
