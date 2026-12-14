# Local Turkish voice

AI Assistant, Agent Control Center and the PDF workspace share the same controls: communication mode (text only, voice prompt, spoken answer, turn-based voice), microphone start and finish, cancel, optional automatic stop after silence, a speech-detected indicator, stop playback and switch to typing.

```mermaid
flowchart LR
    M[Browser microphone] --> D[Energy VAD in the page]
    M --> W[whisper.cpp on CPU]
    W --> E[Editable transcript]
    E --> H[Same authenticated Harness as typed text]
    H --> T[Local Turkish synthesis] --> A[Browser audio player]
```

The transcript is never submitted automatically. A spoken "yes" cannot approve a save: approval is a trusted click on the review box and button, and the server refuses approval phrases as a desktop request. One audio operation runs at a time and recording stops before playback, so speaker output is not captured as a command. The Web Speech API is not used.

## Provider modules

| Role | Contract | Implementation |
| --- | --- | --- |
| Speech to text | `ISpeechToTextProvider` | whisper.cpp, multilingual Base, GPU disabled |
| Text to speech | `ITextToSpeechProvider` | Piper, then an installed Windows voice, then eSpeak NG, whichever is configured first |
| Turn detection | `VoiceActivityDetector` | `EnergyVad` in the browser; Silero VAD is not integrated |
| Session and playback | `useVoice` | Turn-based, cancellable |

## CPU setup on Windows

Download the CPU x64 archive of [whisper.cpp v1.7.6](https://github.com/ggml-org/whisper.cpp/releases/tag/v1.7.6), the multilingual [Base model](https://huggingface.co/ggerganov/whisper.cpp/blob/main/ggml-base.bin) (148 MB, not an `.en` model) and [eSpeak NG 1.52.0](https://github.com/espeak-ng/espeak-ng/releases/tag/1.52.0) with its `espeak-ng-data` folder.

```powershell
$env:LocalInteraction__VoiceEnabled = 'true'
$env:LocalInteraction__WhisperExecutable = 'C:\Tools\whisper\Release\whisper-cli.exe'
$env:LocalInteraction__WhisperModel = 'C:\Tools\whisper\ggml-base.bin'
$env:LocalInteraction__EspeakExecutable = 'C:\Tools\eSpeak NG\espeak-ng.exe'
```

### Windows Turkish voice (optional)

On a Windows host with the Turkish voice installed (Settings, Time and language, Speech), the API can use it instead of eSpeak NG. It runs offline through Windows PowerShell 5.1 and takes precedence over eSpeak NG when set.

```powershell
$env:LocalInteraction__WindowsVoice = 'Microsoft Tolga'
```

It is not available to the Linux Docker backend, and an unknown voice name fails with a controlled error. **Licensing is unverified:** no official Microsoft statement granting commercial use of audio from the built-in voices was found; a [community answer](https://learn.microsoft.com/en-us/answers/questions/326449/using-microsoft-tts-for-commercial-use) says commercial use needs a separate licence. Use it for local evaluation only until that is clarified.

Recordings are limited to 30 seconds, converted to 16 kHz mono PCM, processed in temporary files that are deleted afterwards, and logged only as durations. Once downloaded, all components run offline.

## Quality

The Windows voice is much easier to understand. The eSpeak NG Turkish voice is robotic. In a synthetic round trip Whisper Base failed to understand it, while it transcribed the Windows Turkish voice far better ([measurements](LOCAL_AI_TEST_RESULTS.md)). Treat the spoken answer as a demonstration and always read the written answer. No test with human speakers has been run.

## Licences

Checked on 1 December 2026. whisper.cpp and Whisper weights are MIT. eSpeak NG is GPL-3.0-or-later: it is run as a separate process here, and redistributing it carries GPL obligations. The only Turkish Piper voice listed, `dfki`, has a [CC BY-NC-SA 4.0 dataset licence](https://huggingface.co/rhasspy/piper-voices/raw/main/tr/tr_TR/dfki/medium/MODEL_CARD) (non-commercial), so it is not a default. Confirm licences before any commercial distribution.

## Not implemented

Streaming recognition, low-latency duplex conversation and interrupting the agent by speaking over it. The provider contracts leave room for them.

## Real-time conversation with Gemini Live (optional cloud)

AI Assistant shows **Live voice conversation** to Managers and Administrators when `GEMINI_API_KEY` is set on the backend. It works like a phone call: speak at any time, interrupt the answer, and see both sides as text.

```mermaid
flowchart LR
    B[Browser microphone, 16 kHz PCM] <--> G[Gemini Live, model gemini-4-live]
    A[DemoErp API] -- one-use token, model, instructions and tools locked --> B
    G -- tool call --> B -- /api/ai/live/tool --> A -- read-only report, user's own rights --> B --> G
```

- The API key never reaches the browser. `POST /api/ai/live/session` returns a single-use token that must be used within one minute and expires after 30 minutes. Every setup field is locked.
- Figures come only from the existing read-only report tools, executed by the API with the signed-in user's permissions. Voice cannot create or change records.
- Gemini sends dates as days; the API turns them into whole Istanbul days before calling the reports.
- Audio and report answers are sent to Google. Google's pricing page states that free-tier content is used to improve its products and paid-tier content is not. Paid prices for `gemini-4-live` (December 2026): about $0.005 per minute of audio in and $0.018 per minute of audio out. Use synthetic data unless your Google project is on the paid tier and the data may leave the company.
- `GEMINI_LIVE_MODEL` overrides the model. Audio-only sessions last up to 15 minutes; start again to continue.

Measured on 6 December 2026 with Chrome and a synthetic Turkish question: the model called `get_inventory_overview`, the report answered in about 0.1 s and the spoken answer matched the ERP data. The on-screen transcript of the question is not always exact; it does not affect what the model understood. Not yet tried on a phone or with a human speaker.

```powershell
.\scripts\test-local-interaction.ps1 -ToolRoot ..\work\local-interaction-tools -Waveform <question.wav> -GeminiLive -Filter 'Gemini Live'
```

## Local live chat (no cloud)

The **Live chat** page has a second tab, **Local · written answers**: speak a question, whisper.cpp writes it down and the answer comes back as text with the figures in tables. Nothing leaves the computer.

- Common Turkish questions (sales for a period, top products or customers, pending orders, orders to a country or city, stock) are recognised by `LocalIntentRouter` and answered straight from one read-only report, without a model call. Everything else goes to the local Ollama model with the same read-only tools.
- The page loads the model when it opens (`POST /api/ai/warm`), so the first question does not wait for it.

### Optional CPU + GPU mode

Set `OLLAMA_GPU_ENDPOINT=http://host.docker.internal:11434` in `.env` and run Ollama for Windows on the same computer (`ollama pull qwen3:1.7b`), then `docker compose up -d backend`. The page then offers **CPU only** and **CPU + GPU**. CPU only runs on the Docker Ollama with `num_gpu=0`. If the graphics-card Ollama is stopped or fails, the answer is given on the CPU and the page says so. Only `http://host.docker.internal:11434` and `http://127.0.0.1:11435` are accepted. On Linux the GPU Ollama runs in Docker on `127.0.0.1:11435` (`docker-compose.linux-gpu.yml`, see `docs/LINUX.tr.md`).

A laptop with a GeForce GTX 1050 powered off under medium GPU load (about 600 prompt tokens) on 7 December 2026, with an older and with a current driver. Small requests passed. Test GPU mode on hardware that passes a GPU stress test.

### Faster speech recognition and optional GPU speech

whisper.cpp runs as a persistent `whisper-server` (service `whisper` in `docker-compose.local-ai.yml`), so the model is loaded once instead of for every sentence. Requests use greedy decoding (`-bs 1 -bo 1`), Turkish, no timestamps, and on the CPU a shortened audio window for short recordings (`WHISPER_SHORT_CONTEXT=true`, at least 768 frames ≈ 15 s; longer recordings get a larger window). The default model is `small-q5_1` (`WHISPER_MODEL`). The page ends a sentence after 0.7 s of silence. Without `LocalInteraction:WhisperEndpoint` (native Windows development) the API still runs `whisper-cli`, with the same fast settings.

Optional GPU speech (NVIDIA, Windows): `scripts/windows/whisper-gpu.ps1 -Islem kur` downloads the official whisper.cpp `v1.8.2` CUDA build and `ggml-large-v3-turbo-q5_0.bin` (`WHISPER_GPU_MODEL`) to `%LOCALAPPDATA%\DemoErp\whisper-gpu` and writes `WHISPER_GPU_ENDPOINT=http://host.docker.internal:11436` to `.env`. `BASLAT.bat` starts it on `127.0.0.1:11436`; `DURDUR.bat` stops it. `KUR.bat` asks for it on computers with an NVIDIA card.

When a GPU server is configured the Local tab shows a separate **Speech on CPU / Speech on GPU** choice, independent of the model's processor, so every combination can be compared on the same computer. Each question shows where it was transcribed, how long it took and, in a cluster, which computer did it. If the GPU server is stopped, slow (over 20 s) or fails, the sentence is transcribed on the CPU and the page says so. `POST /api/ai/local/transcribe` accepts `compute=cpu|gpu` and returns `compute`, `gpuFallback`, `milliseconds` and `node`.
