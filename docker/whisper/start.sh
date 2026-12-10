#!/bin/sh
# Whisper sunucusunu hızlı ayarlarla başlatır: Türkçe, greedy çözme (-bs 1 -bo 1), zaman damgası yok.
set -eu
model=/models/ggml-${WHISPER_MODEL:-small-q5_1}.bin
threads=${WHISPER_THREADS:-$(nproc)}
[ "$threads" -gt 8 ] && threads=8
exec /usr/local/bin/whisper-server -m "$model" -l tr -t "$threads" -bs 1 -bo 1 -nt -ng --host 0.0.0.0 --port 8080
