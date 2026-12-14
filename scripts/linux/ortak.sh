#!/usr/bin/env bash
# Linux kurulum betiklerinin ortak yardımcıları (scripts/windows/ortak.ps1'in karşılığı).
# Gizli değerler hiçbir zaman ekrana yazılmaz. Diğer betikler bu dosyayı "source" ile yükler.
set -euo pipefail
KOK="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
ENV_DOSYASI="$KOK/.env"
cd "$KOK"

hata() { echo "HATA: $*" >&2; exit 1; }
uyari() { echo "UYARI: $*" >&2; }

# .env dosyasından bir değeri okur (yoksa boş döner).
oku() {
    [ -f "$ENV_DOSYASI" ] || { echo ""; return; }
    local satir
    satir="$(grep -E "^[[:space:]]*$1=" "$ENV_DOSYASI" | tail -n 1 || true)"
    [ -n "$satir" ] || { echo ""; return; }
    satir="${satir#*=}"
    satir="${satir%$'\r'}"
    satir="${satir#\'}"; satir="${satir%\'}"
    satir="${satir#\"}"; satir="${satir%\"}"
    echo "$satir"
}

# .env dosyasındaki bir değeri ekler veya değiştirir; diğer satırlara dokunmaz.
# Tek tırnak: parolalardaki $ işaretinin Docker tarafından yorumlanmasını önler (Windows betikleriyle aynı biçim).
yaz() {
    local ad="$1" deger="$2" gecici
    case "$deger" in *"'"*) hata "$ad değeri tek tırnak içeremez." ;; esac
    gecici="$(mktemp)"
    if [ -f "$ENV_DOSYASI" ]; then grep -vE "^[[:space:]]*$ad=" "$ENV_DOSYASI" > "$gecici" || true; fi
    printf "%s='%s'\n" "$ad" "$deger" >> "$gecici"
    cat "$gecici" > "$ENV_DOSYASI"
    rm -f "$gecici"
    chmod 600 "$ENV_DOSYASI"
}

# Gizli soru: yazılan görünmez. Cevap SONUC değişkenine yazılır (alt kabukta değer kaybolmasın diye).
gizli_sor() {
    local cevap=""
    read -r -s -p "$1: " cevap < /dev/tty || true
    echo >&2
    # Yalnız baştaki ve sondaki boşluklar silinir ("SSL Mode" gibi içteki boşluklar kalır).
    cevap="${cevap#"${cevap%%[![:space:]]*}"}"
    SONUC="${cevap%"${cevap##*[![:space:]]}"}"
}

evet() {
    local cevap=""
    read -r -p "$1 (e/h): " cevap < /dev/tty || true
    [[ "$cevap" =~ ^[eE] ]]
}

# Kullanıcı docker grubunda değilse (kurulumdan sonra oturum yeniden açılmadıysa) sudo ile çalıştırır.
docker_komutu() {
    if docker info >/dev/null 2>&1; then echo docker; else echo "sudo docker"; fi
}

# Docker servisi kapalıysa açar ve hazır olmasını bekler.
docker_bekle() {
    command -v docker >/dev/null 2>&1 || hata 'Docker kurulu değil. Önce scripts/linux/kur.sh çalıştırın.'
    if ! sudo docker info >/dev/null 2>&1; then
        sudo systemctl start docker
        for _ in $(seq 1 30); do sudo docker info >/dev/null 2>&1 && break; sleep 2; done
        sudo docker info >/dev/null 2>&1 || hata 'Docker başlamadı. "sudo systemctl status docker" çıktısına bakın.'
    fi
    DOCKER="$(docker_komutu)"
}

# Bu bilgisayarın kullandığı compose dosyaları. Ekran kartı ayarlıysa Linux GPU eki de eklenir.
# Aynı liste .env'ye de yazılır (COMPOSE_FILE); böylece elle "docker compose logs backend" gibi komutlar da çalışır.
dosyalar() {
    local liste='docker-compose.yml:docker-compose.local-ai.yml:docker-compose.cluster.yml' profil=''
    if [ -n "$(oku OLLAMA_GPU_ENDPOINT)" ]; then liste="$liste:docker-compose.linux-gpu.yml"; fi
    if [ -n "$(oku WHISPER_GPU_ENDPOINT)" ]; then profil='ses-gpu'; fi
    [ "$(oku COMPOSE_FILE)" = "$liste" ] || yaz COMPOSE_FILE "$liste"
    [ "$(oku COMPOSE_PROFILES)" = "$profil" ] || yaz COMPOSE_PROFILES "$profil"
    read -r -a DOSYALAR <<< "-f ${liste//:/ -f }"
    if [ -n "$profil" ]; then DOSYALAR+=(--profile "$profil"); fi
}

derle() {
    dosyalar
    $DOCKER compose "${DOSYALAR[@]}" "$@" || hata 'Docker komutu başarısız oldu. Yukarıdaki hata mesajını kontrol edin.'
}

# NVIDIA kartı ve sürücüsü var mı?
# NVIDIA ekran kartının adını yazar (yoksa boş). Önce çekirdeğin PCI listesine bakar (üretici 0x10de, sınıf 0x03 = ekran);
# lspci olmasa veya kartı farklı adlandırsa da kart bulunur. Ad için varsa lspci, yoksa nvidia-smi kullanılır.
nvidia_karti() {
    local aygit ad=""
    for aygit in /sys/bus/pci/devices/*; do
        [ "$(cat "$aygit/vendor" 2>/dev/null)" = 0x10de ] || continue
        case "$(cat "$aygit/class" 2>/dev/null)" in 0x03*) ;; *) continue ;; esac
        ad="$(lspci -s "${aygit##*/}" 2>/dev/null | sed 's/.*: //' || true)"
        [ -n "$ad" ] || ad="$(nvidia-smi --query-gpu=name --format=csv,noheader 2>/dev/null | head -n 1 || true)"
        echo "${ad:-NVIDIA ekran kartı}"
        return 0
    done
    lspci 2>/dev/null | grep -i -E 'vga|3d|display' | grep -i nvidia | head -n 1 | sed 's/.*: //' || true
}
nvidia_surucu_hazir() { command -v nvidia-smi >/dev/null 2>&1 && nvidia-smi >/dev/null 2>&1; }
