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
