#!/usr/bin/env bash
# DemoERP otomatik kurulum (Linux, Ubuntu 24.04 ve türevleri). scripts/windows/kur.ps1'in karşılığı.
# Gerekli programları kurar (Git, Docker, NVIDIA sürücüsü ve nvidia-container-toolkit), projeyi GitHub'dan
# indirir, ayarlar ve başlatır. Tekrar çalıştırmak güvenlidir; güncelleme için de kullanılır.
#   --rol ev|is|diger    --dal <git dalı>    --klasor <yol>
set -euo pipefail
ROL=""; DAL="feature/ai-cluster-queue"; KLASOR=""
while [ $# -gt 0 ]; do
    case "$1" in
        --rol) ROL="$2"; shift 2 ;;
        --dal) DAL="$2"; shift 2 ;;
        --klasor) KLASOR="$2"; shift 2 ;;
        *) echo "Bilinmeyen seçenek: $1" >&2; exit 1 ;;
    esac
done
hata() { echo "HATA: $*" >&2; exit 1; }
bilgi() { echo; echo "==> $*"; }

[ "$(id -u)" -ne 0 ] || hata 'Bu betiği root olarak değil, kendi kullanıcınızla çalıştırın (gerektiğinde sudo parolası sorulur).'
command -v apt-get >/dev/null 2>&1 || hata 'Bu betik apt kullanan dağıtımlar içindir (Ubuntu, Debian, Mint, Pop!_OS).'
. /etc/os-release
bilgi "Sistem: ${PRETTY_NAME:-bilinmiyor}. Yönetici (sudo) parolanız istenebilir."
sudo -v

# 1) Temel araçlar.
bilgi 'Temel araçlar kuruluyor (git, curl, pciutils)...'
sudo apt-get update -qq
sudo apt-get install -y -qq git curl ca-certificates gnupg pciutils ubuntu-drivers-common >/dev/null 2>&1 \
    || sudo apt-get install -y -qq git curl ca-certificates gnupg pciutils >/dev/null

# 2) NVIDIA sürücüsü. Kurulursa bilgisayar yeniden başlatılmalı.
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
KART="$(nvidia_karti)"
if [ -n "$KART" ]; then
    echo "Ekran kartı: $KART"
    if ! (command -v nvidia-smi >/dev/null 2>&1 && nvidia-smi >/dev/null 2>&1); then
        command -v ubuntu-drivers >/dev/null 2>&1 || hata 'NVIDIA sürücüsünü dağıtımınızın "Ek Sürücüler" ekranından kurup yeniden başlatın.'
        bilgi 'NVIDIA sürücüsü kuruluyor (önerilen sürüm). Birkaç dakika sürebilir...'
        sudo ubuntu-drivers install
        echo
        echo 'Sürücü kuruldu. Bilgisayarı yeniden başlatın (sudo reboot), sonra bu komutu tekrar çalıştırın.'
        echo 'Açılışta mavi "Enroll MOK" ekranı çıkarsa: Enroll MOK > Continue > Yes ve kurulumda verdiğiniz parola.'
        exit 0
    fi
    nvidia-smi --query-gpu=name,driver_version,memory.total --format=csv,noheader
fi

# 3) Docker Engine (Docker'ın resmî deposundan). Linux'ta Docker Desktop gerekmez.
if ! command -v docker >/dev/null 2>&1; then
    bilgi 'Docker kuruluyor...'
    DAGITIM=ubuntu; [ "${ID:-}" = debian ] && DAGITIM=debian
    KOD="${UBUNTU_CODENAME:-${VERSION_CODENAME:-}}"
    sudo install -m 0755 -d /etc/apt/keyrings
    sudo curl -fsSL "https://download.docker.com/linux/$DAGITIM/gpg" -o /etc/apt/keyrings/docker.asc
    sudo chmod a+r /etc/apt/keyrings/docker.asc
    echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/$DAGITIM $KOD stable" \
        | sudo tee /etc/apt/sources.list.d/docker.list >/dev/null
    sudo apt-get update -qq
    sudo apt-get install -y -qq docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin >/dev/null
    sudo systemctl enable --now docker
fi
if ! id -nG "$USER" | grep -qw docker; then
    sudo usermod -aG docker "$USER"
    echo 'Not: docker komutunu sudo olmadan kullanmak için bir kez oturumu kapatıp açın. O zamana kadar betikler sudo kullanır.'
fi

# 4) Docker'ın ekran kartını görmesi için nvidia-container-toolkit.
if [ -n "$KART" ]; then
    if ! command -v nvidia-ctk >/dev/null 2>&1; then
        bilgi 'nvidia-container-toolkit kuruluyor...'
        curl -fsSL https://nvidia.github.io/libnvidia-container/gpgkey \
            | sudo gpg --dearmor --yes -o /usr/share/keyrings/nvidia-container-toolkit-keyring.gpg
        curl -fsSL https://nvidia.github.io/libnvidia-container/stable/deb/nvidia-container-toolkit.list \
            | sed 's#deb https://#deb [signed-by=/usr/share/keyrings/nvidia-container-toolkit-keyring.gpg] https://#g' \
            | sudo tee /etc/apt/sources.list.d/nvidia-container-toolkit.list >/dev/null
        sudo apt-get update -qq
        sudo apt-get install -y -qq nvidia-container-toolkit >/dev/null
    fi
    if ! grep -q nvidia /etc/docker/daemon.json 2>/dev/null; then
        sudo nvidia-ctk runtime configure --runtime=docker
        sudo systemctl restart docker
    fi
    bilgi 'Docker ekran kartını görüyor mu? (kartın adı görünmeli)'
    sudo docker run --rm --gpus all ubuntu:24.04 nvidia-smi -L || hata 'Docker ekran kartına ulaşamadı. docs/LINUX.tr.md "Sorun giderme" bölümüne bakın.'
fi

# 5) Proje. Betik projenin içinden çalışıyorsa o klasör, değilse ~/source/DemoErp kullanılır.
if [ -z "$KLASOR" ]; then
    BURASI="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
    if [ -f "$BURASI/../../docker-compose.yml" ]; then KLASOR="$(cd "$BURASI/../.." && pwd)"
    else KLASOR="$HOME/source/DemoErp"; fi
fi
if [ ! -d "$KLASOR/.git" ]; then
    bilgi "Proje indiriliyor: $KLASOR"
    mkdir -p "$(dirname "$KLASOR")"
    git clone https://github.com/SCanerG/DemoErp.git "$KLASOR"
fi
cd "$KLASOR"
[ -z "$(git status --porcelain --untracked-files=no)" ] || hata 'Projede kaydedilmemiş değişiklik var; üzerine yazmamak için durdum.'
git fetch origin "$DAL"
git checkout "$DAL" 2>/dev/null || git checkout -b "$DAL" --track "origin/$DAL"
git pull --ff-only origin "$DAL"

# 6) Ayarlar ve başlatma.
if [ -n "$ROL" ]; then bash scripts/linux/ayarla.sh --rol "$ROL"; else bash scripts/linux/ayarla.sh; fi
bash scripts/linux/baslat.sh
