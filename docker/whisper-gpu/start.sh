#!/bin/sh
# Ekran kartı Whisper sunucusu: Windows'taki whisper-gpu.ps1 ile aynı ayarlar. Yalnız 127.0.0.1:11436 (ollama ağ alanı).
set -eu
exec /usr/local/bin/whisper-server -m "/models/ggml-${WHISPER_MODEL:-large-v3-turbo-q5_0}.bin" -l tr -bs 1 -bo 1 -nt --host 127.0.0.1 --port 11436
