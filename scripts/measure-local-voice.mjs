// Yerel ses tanımanın süre ve doğruluğunu ölçer.
// Synthetic round trip: eSpeak NG speaks Turkish sentences, whisper.cpp transcribes them, word error rate is computed.
// This is not a human speech accuracy test. Usage: node scripts/measure-local-voice.mjs <espeak-ng.exe> <whisper-cli.exe> <model.bin>
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';

const [espeak, whisper, model] = process.argv.slice(2);
if (!espeak || !whisper || !model) throw new Error('Pass the eSpeak NG, whisper-cli and model paths.');

const sentences = [
  'Bu belgedeki siparişi incele ve sisteme gir.',
  'Kaydetmeden önce bana bilgi ver.',
  'Stok durumunu göster.',
  'En çok satılan beş ürünü listele.',
  'Bekleyen sipariş sayısı kaç?',
];

function resample(file) {
  const input = readFileSync(file);
  const rate = input.readUInt32LE(24);
  const source = new Int16Array(input.buffer.slice(input.byteOffset + 44, input.byteOffset + input.length - ((input.length - 44) % 2)));
  const length = Math.floor(source.length * 16000 / rate);
  const output = Buffer.alloc(44 + length * 2);
  input.copy(output, 0, 0, 44);
  output.writeUInt32LE(output.length - 8, 4);
  output.writeUInt32LE(16000, 24);
  output.writeUInt32LE(32000, 28);
  output.writeUInt32LE(length * 2, 40);
  for (let i = 0; i < length; i++) {
    const position = i * rate / 16000, left = Math.floor(position), mix = position - left;
    output.writeInt16LE(Math.round(source[left] * (1 - mix) + (source[left + 1] ?? source[left]) * mix), 44 + i * 2);
  }
  writeFileSync(file, output);
  return length / 16000;
}

const words = text => text.toLocaleLowerCase('tr-TR').replace(/[^\p{L}\p{N}\s]/gu, ' ').split(/\s+/).filter(Boolean);
function distance(a, b) {
  let row = Array.from({ length: b.length + 1 }, (_, i) => i);
  a.forEach((word, i) => {
    const next = [i + 1];
    b.forEach((other, j) => next.push(Math.min(next[j] + 1, row[j + 1] + 1, row[j] + (word === other ? 0 : 1))));
    row = next;
  });
  return row[b.length];
}

const folder = mkdtempSync(path.join(tmpdir(), 'demoerp-voice-'));
let errors = 0, total = 0;
try {
  for (const [index, sentence] of sentences.entries()) {
    const wave = path.join(folder, index + '.wav'), result = path.join(folder, String(index));
    let started = performance.now();
    execFileSync(espeak, ['--path=' + path.dirname(espeak), '-b', '1', '-v', 'tr', '-w', wave, '--stdin'], { input: sentence });
    const synthesis = Math.round(performance.now() - started);
    const seconds = resample(wave);
    started = performance.now();
    execFileSync(whisper, ['-m', model, '-f', wave, '-l', 'tr', '-ng', '-nt', '-otxt', '-of', result], { stdio: 'ignore' });
    const transcription = Math.round(performance.now() - started);
    const heard = readFileSync(result + '.txt', 'utf8').trim();
    const wrong = distance(words(sentence), words(heard));
    errors += wrong;
    total += words(sentence).length;
    console.log(JSON.stringify({ sentence, heard, audioSeconds: +seconds.toFixed(2), synthesisMs: synthesis, transcriptionMs: transcription, wordErrors: wrong }));
  }
  console.log(JSON.stringify({ wordErrorRate: +(errors / total).toFixed(2), words: total, modelBytes: statSync(model).size }));
} finally {
  rmSync(folder, { recursive: true, force: true });
}
