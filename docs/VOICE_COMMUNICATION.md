# Local Turkish voice

AI Assistant, Agent Control Center and the PDF workspace share microphone capture and playback controls. Voice prompt turns capture a short recording and place the transcription in the editable prompt. Spoken answers read the existing Harness response in Turkish. Turn-based voice combines the two. Explicitly submit the reviewed prompt. Audio playback can be stopped. The UI stops any recording before beginning playback and uses one audio operation at a time.

```mermaid
flowchart LR
    M[Browser microphone] --> W[Local Whisper]
    W --> E[Editable transcript]
    E --> H[Existing authenticated Harness]
    H --> T[Local Turkish synthesis]
    T --> A[Browser audio player]
```

## CPU setup on Windows

Download the CPU x64 archive from [whisper.cpp v1.7.6](https://github.com/ggml-org/whisper.cpp/releases/tag/v1.7.6). Download the multilingual [Whisper Base model](https://huggingface.co/ggerganov/whisper.cpp/blob/main/ggml-base.bin). Use the multilingual model without an `.en` suffix. Extract [eSpeak NG 1.52.0](https://github.com/espeak-ng/espeak-ng/releases/tag/1.52.0) and retain its `espeak-ng-data` directory. Set absolute executable and model paths before starting the native API.

```powershell
$env:LocalInteraction__VoiceEnabled = 'true'
$env:LocalInteraction__WhisperExecutable = 'C:\Tools\whisper\Release\whisper-cli.exe'
$env:LocalInteraction__WhisperModel = 'C:\Tools\whisper\ggml-base.bin'
$env:LocalInteraction__EspeakExecutable = 'C:\Tools\eSpeak NG\espeak-ng.exe'
```

The browser captures up to 30 seconds in a secure context and converts the recording to 16 kHz mono PCM WAV. Whisper runs explicitly with GPU disabled. The API uses short-lived working files and deletes them after processing. Logging records durations without audio or transcripts. The existing opt-in AI conversation history governs storage after an edited prompt is submitted. Full-duplex streaming, automatic voice-activity turn boundaries, and interruption during synthesis are future work. The browser can cancel a pending speech request or stop playback.

Whisper code and pretrained weights are released under MIT. eSpeak NG supports Turkish and is GPL-licensed. Commercial use is possible subject to the distribution obligations of that license. eSpeak was chosen for the reproducible local sample. Its Turkish voice is synthetic and a reviewed transcription is important. Piper is optional through `LocalInteraction__PiperExecutable` and `LocalInteraction__PiperModel`. Only configure a voice approved for the intended use. The widely distributed DFKI Turkish voice card lists a noncommercial dataset license, so it is excluded from the default setup. [Whisper license](https://github.com/openai/whisper#license) · [eSpeak NG supported languages](https://github.com/espeak-ng/espeak-ng/blob/master/docs/languages.md) · [eSpeak NG license](https://github.com/espeak-ng/espeak-ng/blob/master/COPYING) · [Piper Turkish voice card](https://huggingface.co/rhasspy/piper-voices/blob/main/tr/tr_TR/dfki/medium/MODEL_CARD)
