# Local AI test results

Measured on 1 December 2026 on one workstation with synthetic data only. Single runs, not benchmarks.

## Environment

Windows 11 Pro, Intel i7-9750H (12 logical processors), 23.9 GB RAM, NVIDIA GTX 1050 (4 GB). .NET 10, Node 26, Chrome, PostgreSQL 17 in Docker, Ollama with `qwen3:1.7b` (Q4_K_M).

`qwen3:8b` is not installed, so **nothing here was tested with Qwen3:8B**. Ollama placed `qwen3:1.7b` entirely on the GPU. Whisper ran with the GPU disabled.

## Automated tests

| Suite | Kind | Result |
| --- | --- | --- |
| Backend, full | Unit and integration on real PostgreSQL, stand-in model | 756 total, 749 passed, 6 skipped (opt-in live model tests), 1 failed |
| Backend, local interaction classes | Same, rerun after the last backend change, including live Windows voice synthesis | 20 passed |
| Frontend Vitest | Unit, fake screen | 35 passed |
| Typecheck, lint, production build | Static | passed |
| Browser acceptance | Real Ollama, Whisper, eSpeak NG, Tesseract, ERP UI | 9 passed |
| Browser acceptance with the Windows voice for spoken answers | Same, `-WindowsVoice` | 9 passed |
| Combined scenario, unedited transcript | Same, microphone fed by a Windows Turkish voice file | 1 passed |
| Windows UI Automation self-test | Real UIA on its own synthetic window | passed |

The one backend failure, `Stock_risk_uses_the_shared_server_policy_and_fallback_keeps_verified_replenishment`, predates this work. It passes alone and fails in the full run because tests in the class share seeded data.

## Scenario coverage

| Scenario | Evidence |
| --- | --- |
| Single line PDF, review, UI save, order number | browser, real model |
| Multiple lines, price difference, rejection without write | browser, real model |
| Unknown product code | browser, real model |
| Scanned PDF with OCR | browser, real Tesseract |
| Duplicate document | browser and integration |
| Price change after review, foreign approval ticket | integration |
| Unauthorized role | browser and integration |
| Agent stop during extraction | browser |
| Teaching record, test, versioned replay | browser |
| Approval phrase does not start or save | browser and integration |
| Microphone denied | browser, simulated rejection |
| Model or voice service unavailable | integration, stand-in |
| Unexpected screen, step limit, save without approval | unit, fake screen |

Not tested: unknown or ambiguous customer in a live run, a PDF with missing fields in a live run (field validation is unit tested), running with the network disconnected, a physical microphone or human speakers, audible playback quality by a listener, Piper, Poppler.

## Measurements

| Metric | Value |
| --- | --- |
| Model calls per document | 1 |
| Tokens per document | 681 to 777 |
| Extraction step, GPU, warm | 2.3 to 4.2 s |
| Server preparation total | 2.4 to 4.8 s |
| Browser preparation total, one line (screenshot run) | 4.3 s |
| Document step with OCR | 0.5 to 1.6 s |
| UI write actions | 3 for one line, 6 for two lines |
| Vision model calls | 0 (not implemented) |
| Speech to text, clips of a few seconds | 3.6 to 6.7 s in the API, 2.5 to 3.3 s CLI |
| Speech synthesis, request to audio | eSpeak NG 0.6 to 1.7 s; Windows Tolga 2.0 to 2.2 s (two requests) |
| Combined scenario, test start to end | 37.5 s, including recording and both saves and checks |
| API peak working set, CPU time for 9 tests | 279 MB, 33 s |
| Whisper peak working set, one clip | 384 MB, 11.6 CPU s |
| Loaded `qwen3:1.7b` | 1.7 GB VRAM on GPU, 1.9 GB on CPU |
| Whisper Base model | 148 MB |
| eSpeak NG folder, Tesseract tur+eng data | 24 MB, 8.8 MB |

### CPU only extraction

A direct Ollama request with a shorter prompt than the application uses (328 prompt, 101 output tokens), one run each:

| | Cold | Warm |
| --- | --- | --- |
| CPU (`num_gpu: 0`) | 15.6 s | 7.8 s |
| GPU | 9.7 s | 2.5 s |

The end to end acceptance run was not repeated on CPU only.

Success rate and workflow repeat rate over many runs were not measured.

## Turkish transcription accuracy

Five short sentences (25 words) were synthesized and transcribed with Whisper Base. Synthetic speech only.

| Speaker | Word error rate |
| --- | --- |
| eSpeak NG `tr` | 1.16 (essentially unintelligible) |
| Microsoft Tolga (Windows offline voice) | 0.28, three of five sentences exact |

```powershell
node scripts/measure-local-voice.mjs 'C:\Tools\eSpeak NG\espeak-ng.exe' 'C:\Tools\whisper\Release\whisper-cli.exe' 'C:\Tools\whisper\ggml-base.bin'
```

The script covers the eSpeak row. The Tolga row came from a one-off run of the same sentences. The combined scenario command sentence was transcribed exactly.

## Screenshot

![Review step before saving](screenshots/local-order-review.png)

## Reproduce

```powershell
dotnet test backend/Demo.Api.Tests
```

```powershell
npm --prefix frontend test
```

```powershell
.\scripts\test-local-interaction.ps1 -ToolRoot ..\work\local-interaction-tools
```

Add `-WindowsVoice 'Microsoft Tolga'` to speak answers with the Windows voice. Set `LOCAL_WINDOWS_VOICE` to run the opt-in synthesis test in `dotnet test`.

For the unedited transcript run, add `-Waveform <16 kHz WAV ending in a few seconds of silence> -RawTranscript -Filter 'real PDF, Turkish STT'`.

## Known gaps

- No native Windows ERP entry, Windows worker bridge or general window allowlist.
- No screen OCR, image matching or vision model; no Silero VAD; no streaming or barge-in.
- Exact active catalog names only; no product or customer codes and no delivery date.
- Taught workflows live in one browser; UI clicks are not audited individually.
- The default eSpeak voice is hard to understand; the optional Windows voice has unverified commercial licensing.

## Reusable modules

`DesktopHarness` and `ComputerUseProvider`, the teaching schema, `EnergyVad` and `useVoice`, `ISpeechToTextProvider` and `ITextToSpeechProvider` with the bounded process runner, the protected review ticket with its duplicate guard, and the Tesseract scan extraction.
