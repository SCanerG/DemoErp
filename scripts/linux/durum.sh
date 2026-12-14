#!/usr/bin/env bash
# Bu bilgisayarın durumunu gösterir: ekran kartı, çalışan kapsayıcılar ve ekran kartına yüklü modeller.
source "$(dirname "${BASH_SOURCE[0]}")/ortak.sh"
docker_bekle
echo "Bilgisayar adı: $(oku CLUSTER_NODE)   Öncelik: $(oku CLUSTER_PRIORITY)   Ortak veritabanı: $([ -n "$(oku CLUSTER_DB)" ] && echo var || echo yok)"
if nvidia_surucu_hazir; then
    echo; echo '== Ekran kartı (bellek ve kullanım) =='
    nvidia-smi --query-gpu=name,memory.used,memory.total,utilization.gpu,temperature.gpu --format=csv
fi
echo; echo '== Kapsayıcılar =='
dosyalar
$DOCKER compose "${DOSYALAR[@]}" -f docker-compose.tunnel.yml ps --format 'table {{.Service}}\t{{.Status}}'
if [ -n "$(oku OLLAMA_GPU_ENDPOINT)" ]; then
    echo; echo "== Ekran kartı Ollama'sında yüklü modeller (PROCESSOR sütunu 100% GPU olmalı) =="
    $DOCKER compose "${DOSYALAR[@]}" exec ollama-gpu ollama ps || true
fi
