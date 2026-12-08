#!/bin/sh
# Ses modelini indirip hazırlar.
set -eu
name=${WHISPER_MODEL:-small}
model=/models/ggml-$name.bin
if [ ! -s "$model" ]; then
  curl -fL --retry 3 -o "$model.part" "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-$name.bin"
  mv "$model.part" "$model"
fi
