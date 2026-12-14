#!/usr/bin/env bash
# Uygulamayı küme ayarlarıyla derleyip başlatır (scripts/windows/baslat.ps1'in karşılığı).
source "$(dirname "${BASH_SOURCE[0]}")/ortak.sh"
[ -n "$(oku CLUSTER_NODE)" ] || hata 'Bu bilgisayar henüz ayarlanmamış. Önce scripts/linux/kur.sh çalıştırın.'
docker_bekle
echo 'Uygulama derleniyor ve başlatılıyor. İlk seferde birkaç GB indirilir, uzun sürebilir.'
[ -n "$(oku OLLAMA_GPU_ENDPOINT)" ] && echo "Ekran kartı Ollama'sı: aynı anda $(oku OLLAMA_GPU_PARALLEL) soru."
derle up -d --build

PORT="$(oku BACKEND_PORT)"; PORT="${PORT:-5080}"
HAZIR=0
for _ in $(seq 1 120); do
    if curl -fsS -m 5 "http://127.0.0.1:$PORT/health/ready" >/dev/null 2>&1; then HAZIR=1; break; fi
    sleep 5
done
[ "$HAZIR" = 1 ] || hata "Sunucu hazır olmadı. \"$DOCKER compose logs backend\" çıktısını kontrol edin."

# Yönetici hesabı oluştuktan sonra parola dosyada bırakılmaz.
if [ "$(oku BOOTSTRAP_ADMIN_ENABLED)" = true ]; then
    yaz BOOTSTRAP_ADMIN_ENABLED false
    yaz BOOTSTRAP_ADMIN_PASSWORD ''
    derle up -d
fi

ADRES="$(oku FRONTEND_ORIGIN)"; ADRES="${ADRES:-http://localhost:3000}"
echo "Hazır. Adres: $ADRES"
[[ "$ADRES" == https://* ]] && echo 'Genel adres açılmıyorsa: bash scripts/linux/tunel-ac.sh'
exit 0
