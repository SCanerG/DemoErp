#!/usr/bin/env bash
# Bu bilgisayarın küme ayarlarını .env dosyasına yazar. Var olan gizli değerleri korur (scripts/windows/ayarla.ps1'in karşılığı).
#   --rol ev|is|diger
#   --ortak-veritabani : ortak (Neon) veritabanı bağlantısını sorar
# Başka bir bilgisayarın .env dosyasını proje klasörüne kopyaladıysanız gizli değerler yeniden sorulmaz.
source "$(dirname "${BASH_SOURCE[0]}")/ortak.sh"
ROL=""; ORTAK=0
while [ $# -gt 0 ]; do
    case "$1" in
        --rol) ROL="$2"; shift 2 ;;
        --ortak-veritabani) ORTAK=1; shift ;;
        *) hata "Bilinmeyen seçenek: $1" ;;
    esac
done
case "$ROL" in ""|ev|is|diger) ;; *) hata 'Rol ev, is veya diger olmalı.' ;; esac

YENI_KURULUM=0; [ -f "$ENV_DOSYASI" ] || YENI_KURULUM=1
ILK_AYAR=0; [ -n "$(oku CLUSTER_NODE)" ] || ILK_AYAR=1
if [ -z "$ROL" ]; then
    AD="$(oku CLUSTER_NODE)"
    case "$AD" in
        ev) ROL=ev ;; is) ROL=is ;; "") ;; *) ROL=diger ;;
    esac
    if [ -z "$ROL" ]; then
        read -r -p 'Bu bilgisayar hangisi? 1 = Ev, 2 = İş, 3 = Başka (üçüncü bilgisayar): ' SECIM < /dev/tty
        case "$SECIM" in 1) ROL=ev ;; 2) ROL=is ;; 3) ROL=diger ;; *) hata 'Geçersiz seçim.' ;; esac
    fi
fi

DUGUM="$(oku CLUSTER_NODE)"
if [ -z "$DUGUM" ] || [ "$ROL" != diger ]; then DUGUM="$ROL"; fi
if [ "$DUGUM" = diger ]; then
    read -r -p 'Bu bilgisayar için kısa bir ad (harf, rakam, tire): ' DUGUM < /dev/tty
    [[ "$DUGUM" =~ ^[a-zA-Z0-9_-]{1,40}$ ]] || hata 'Geçersiz ad.'
fi
yaz CLUSTER_NODE "$DUGUM"
case "$ROL" in ev) yaz CLUSTER_PRIORITY 2 ;; is) yaz CLUSTER_PRIORITY 1 ;; *) yaz CLUSTER_PRIORITY 3 ;; esac

# Windows'tan kopyalanan .env'deki ekran kartı adresleri Linux'ta Docker içindeki sunuculara çevrilir.
[ "$(oku OLLAMA_GPU_ENDPOINT)" = 'http://host.docker.internal:11434' ] && yaz OLLAMA_GPU_ENDPOINT 'http://127.0.0.1:11435'
[ "$(oku WHISPER_GPU_ENDPOINT)" = 'http://host.docker.internal:11436' ] && yaz WHISPER_GPU_ENDPOINT 'http://127.0.0.1:11436'

# Ekran kartı: yalnız NVIDIA varsa ve kullanıcı isterse. Ollama Docker içinde, kartla çalışır (docker-compose.linux-gpu.yml).
GPU=0; [ -n "$(oku OLLAMA_GPU_ENDPOINT)" ] && GPU=1
KART="$(nvidia_karti)"
if [ "$GPU" = 0 ] && [ -n "$KART" ]; then
    echo "Ekran kartı: $KART. Not: eski veya zayıf kartlarda bilgisayar yük altında kapanabilir."
    if evet 'Yapay zekâ bu ekran kartını kullansın mı?'; then GPU=1; fi
fi
if [ "$GPU" = 1 ]; then
    nvidia_surucu_hazir || hata 'NVIDIA sürücüsü çalışmıyor. Önce scripts/linux/kur.sh çalıştırın.'
    yaz OLLAMA_GPU_ENDPOINT 'http://127.0.0.1:11435'
    MODELLER='qwen3:1.7b'; [ "$ROL" = ev ] && MODELLER='qwen3:1.7b qwen3:8b'
    yaz OLLAMA_GPU_MODELS "$MODELLER"
    # Ekran kartı aynı anda 4 yorum yazar (sırayla beklemez). Bellek yetmezse 2 yapın.
    [ -n "$(oku OLLAMA_GPU_PARALLEL)" ] || yaz OLLAMA_GPU_PARALLEL 4
fi
# Ses tanıma için ayrı ve isteğe bağlı ekran kartı sunucusu. Kurulursa Canlı sohbette CPU/GPU seçilebilir.
if [ -n "$KART" ] && [ -z "$(oku WHISPER_GPU_ENDPOINT)" ]; then
    if evet 'Ses tanıma (konuşmayı yazıya çevirme) için de ekran kartı kurulsun mu? İlk derleme 10-20 dakika sürer'; then
        yaz WHISPER_GPU_ENDPOINT 'http://127.0.0.1:11436'
    fi
fi

# Düşünme modu yalnız ev bilgisayarındadır ve ekran kartı ister.
if [ "$ROL" = ev ] && [ "$GPU" = 1 ]; then yaz CLUSTER_THINK true; else yaz CLUSTER_THINK false; fi
[ "$ROL" = ev ] && [ "$GPU" = 0 ] && uyari 'Ekran kartı kullanılmadığı için düşünme modu kapalı.'

# Ortak veritabanı. Ev dışındaki bilgisayarlarda ilk kurulumda sorulur; boş bırakılırsa kendi veritabanını kullanır.
if [ "$ORTAK" = 1 ] || { [ "$ROL" != ev ] && [ "$ILK_AYAR" = 1 ]; }; then
    echo 'Neon bağlantı satırını yapıştırın (.NET biçimi). Yazdığınız görünmez. Henüz yoksa Enter.'
    gizli_sor 'Bağlantı satırı'
    BAGLANTI="$SONUC"
    if [ -n "$BAGLANTI" ]; then
        [[ "$BAGLANTI" == *Host=* ]] || hata 'Bu .NET biçiminde bir bağlantı satırı değil (Host=... ile başlamalı).'
        yaz CLUSTER_DB "$BAGLANTI"
        if [ "$ROL" != ev ]; then
            echo 'Ev bilgisayarının .env dosyasındaki JWT_SECRET değerini yapıştırın (tırnaksız).'
            gizli_sor 'JWT_SECRET'
            [ "${#SONUC}" -ge 32 ] || hata 'JWT_SECRET en az 32 karakter olmalı.'
            yaz JWT_SECRET "$SONUC"
        fi
    fi
fi
[ -n "$(oku JWT_SECRET)" ] || yaz JWT_SECRET "$(head -c 48 /dev/urandom | base64 -w 0)"

# Yeni veritabanında giriş yapabilmek için yönetici hesabı. Parola ilk açılıştan sonra .env dosyasından silinir.
YENI_VT=0
{ [ "$YENI_KURULUM" = 1 ] && [ -z "$(oku CLUSTER_DB)" ]; } && YENI_VT=1
{ [ "$ORTAK" = 1 ] && [ "$ROL" = ev ]; } && YENI_VT=1
if [ "$YENI_VT" = 1 ] && evet 'Yeni bir yönetici hesabı oluşturulsun mu?'; then
    read -r -p 'Ad Soyad: ' ISIM < /dev/tty
    read -r -p 'E-posta: ' EPOSTA < /dev/tty
    gizli_sor 'Parola (en az 12 karakter)'
    [ "${#SONUC}" -ge 12 ] || hata 'Parola en az 12 karakter olmalı.'
    yaz BOOTSTRAP_ADMIN_ENABLED true
    yaz BOOTSTRAP_ADMIN_NAME "$ISIM"
    yaz BOOTSTRAP_ADMIN_EMAIL "$EPOSTA"
    yaz BOOTSTRAP_ADMIN_PASSWORD "$SONUC"
fi
echo "Ayarlar yazıldı. Bilgisayar adı: $DUGUM"
