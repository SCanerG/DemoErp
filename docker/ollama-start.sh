#!/bin/sh
# Ollama kapsayıcısını başlatır ve gerekli modeli hazırlar.
set -eu
ollama serve &
server=$!
trap 'kill "$server" 2>/dev/null || true' TERM INT EXIT
until ollama list >/dev/null 2>&1; do kill -0 "$server"; sleep 1; done
for model in qwen3:1.7b nomic-embed-text; do
  ollama show "$model" >/dev/null 2>&1 || ollama pull "$model"
done
# Yorum modeli ayarlıysa o da indirilir; indirilemezse uygulama ana modelle devam eder.
if [ -n "${OLLAMA_COMMENTARY_MODEL:-}" ]; then
  ollama show "$OLLAMA_COMMENTARY_MODEL" >/dev/null 2>&1 || ollama pull "$OLLAMA_COMMENTARY_MODEL" || true
fi
wait "$server"
