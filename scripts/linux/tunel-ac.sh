#!/usr/bin/env bash
# Bu bilgisayarı Cloudflare tüneliyle genel adreste yayınlar (scripts/windows/tunel-ac.ps1'in karşılığı).
# Tünel anahtarı (token) sorulur, ekrana ve dosyaya yazılmaz; yalnız tünel kapsayıcısına verilir.
source "$(dirname "${BASH_SOURCE[0]}")/ortak.sh"
if [ -z "$(oku CLUSTER_DB)" ]; then
    uyari 'Bu bilgisayar ortak veritabanı kullanmıyor. Aynı tünel başka bilgisayarda da açıksa ziyaretçiler farklı verilere gider.'
    evet 'Tüneli şu anda yayınlayan TEK bilgisayar bu mu?' || exit 0
fi
docker_bekle

ADRES="$(oku FRONTEND_ORIGIN)"
if [[ "$ADRES" != https://* ]]; then
    read -r -p 'Genel adres (Enter = https://demoproject.scgenco.com): ' ADRES < /dev/tty
    ADRES="${ADRES:-https://demoproject.scgenco.com}"; ADRES="${ADRES%/}"
    yaz FRONTEND_ORIGIN "$ADRES"
    yaz VITE_API_BASE_URL "$ADRES/api"
    derle up -d --build
fi

dosyalar
TUNEL=(-f docker-compose.tunnel.yml)
if [ -n "$($DOCKER compose "${DOSYALAR[@]}" "${TUNEL[@]}" ps -a -q tunnel 2>/dev/null)" ]; then
    derle "${TUNEL[@]}" start public-origin tunnel
else
    echo 'Cloudflare tünel anahtarını (token) yapıştırın. Yazdığınız görünmez ve dosyaya kaydedilmez.'
    gizli_sor 'Tünel anahtarı'
    [ -n "$SONUC" ] || hata 'Anahtar girilmedi.'
    # sudo ortam değişkenlerini aktarmadığı için anahtar komutun kendi ortamında verilir.
    if [ "$DOCKER" = docker ]; then
        TUNNEL_TOKEN="$SONUC" docker compose "${DOSYALAR[@]}" "${TUNEL[@]}" up -d public-origin tunnel || hata 'Tünel başlamadı.'
    else
        sudo TUNNEL_TOKEN="$SONUC" docker compose "${DOSYALAR[@]}" "${TUNEL[@]}" up -d public-origin tunnel || hata 'Tünel başlamadı.'
    fi
    unset SONUC
fi
echo "Yayında: $ADRES"
