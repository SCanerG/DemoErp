# Linux'a kurulum (Ubuntu 24.04, NVIDIA ekran kartı)

Windows'taki `KUR.bat` / `BASLAT.bat` düzeninin Linux karşılığıdır. Betikler `scripts/linux/` klasöründedir.
Uygulama yine Docker içinde çalışır ve diğer bilgisayarlarla aynı kümeye (ortak Neon veritabanı, aynı Cloudflare
tüneli) katılır. Ubuntu 22.04/24.04 ve türevlerinde (Mint, Pop!_OS) denenmek üzere yazıldı.

## Windows'tan farkları

| Konu | Windows | Linux |
| --- | --- | --- |
| Docker | Docker Desktop (WSL) | Docker Engine (ücretsiz, Desktop gerekmez) |
| Ekran kartı Ollama'sı | Windows için Ollama, `host.docker.internal:11434` | Docker içinde `ollama-gpu` kapsayıcısı, `127.0.0.1:11435` |
| Aynı anda 4 yorum | `ollama-paralel.ps1` (kullanıcı ortam değişkeni) | `.env` içinde `OLLAMA_GPU_PARALLEL=4` |
| Ses tanıma GPU | `whisper-gpu.ps1` (Windows CUDA paketi) | Docker içinde `whisper-gpu` kapsayıcısı, `127.0.0.1:11436` |
| Docker'ın kartı görmesi | Docker Desktop kendisi yapar | `nvidia-container-toolkit` |

Ekran kartı sunucuları `docker-compose.linux-gpu.yml` dosyasındadır. CPU Ollama'sıyla aynı ağ alanını paylaşırlar,
yalnız `127.0.0.1` üzerinde dinlerler; bilgisayarın dışına port açılmaz. Uygulama kodu değişmedi:
`127.0.0.1:11435` zaten izin verilen ekran kartı adresidir.

## Kurulum

Terminali açın (Ctrl+Alt+T) ve şu iki satırı çalıştırın:

```bash
curl -fsSL https://raw.githubusercontent.com/SCanerG/DemoErp/feature/ai-cluster-queue/scripts/linux/kur.sh -o /tmp/demoerp-kur.sh
bash /tmp/demoerp-kur.sh --rol is
```

- `curl -fsSL <adres> -o <dosya>`: betiği GitHub'dan indirir. `-f` hata olursa durur, `-s` sessiz, `-S` hatayı yine gösterir, `-L` yönlendirmeyi izler, `-o` dosyaya kaydeder.
- `bash <dosya> --rol is`: betiği çalıştırır. `--rol is` bu bilgisayarın küme adını `is` ve önceliğini 1 yapar (`ev` = 2, `diger` = 3).

Betiğin yaptıkları, sırayla:

1. `apt-get install git curl ...`: temel araçlar. `sudo` parolanız sorulur.
2. **NVIDIA sürücüsü** yoksa `sudo ubuntu-drivers install` ile önerilen sürücüyü kurar ve durur.
   Bilgisayarı `sudo reboot` ile yeniden başlatıp aynı `bash /tmp/demoerp-kur.sh --rol is` satırını tekrar çalıştırın.
   Secure Boot açıksa açılışta mavi **Enroll MOK** ekranı çıkar: *Enroll MOK → Continue → Yes* ve kurulumda verdiğiniz parola.
3. **Docker Engine**'i Docker'ın resmî deposundan kurar ve kullanıcınızı `docker` grubuna ekler
   (sudo'suz `docker` için bir kez oturumu kapatıp açın; o zamana kadar betikler sudo kullanır).
4. **nvidia-container-toolkit** kurar, `nvidia-ctk runtime configure` ile Docker'a tanıtır ve
   `docker run --gpus all ubuntu nvidia-smi -L` ile Docker'ın kartı gördüğünü dener (kartın adı yazmalıdır).
5. Projeyi `~/source/DemoErp` klasörüne indirir ve `feature/ai-cluster-queue` dalına geçer.
6. `scripts/linux/ayarla.sh` ayarları sorar, `scripts/linux/baslat.sh` uygulamayı başlatır.

### Sorulan sorular ve gizli değerler

- *Yapay zekâ bu ekran kartını kullansın mı?* → **e**. Ekran kartı Ollama'sı aynı anda 4 soru işler.
- *Ses tanıma için de ekran kartı kurulsun mu?* → isteğe bağlı. İlk derleme 10-20 dakika sürer.
- *Neon bağlantı satırı* ve *JWT_SECRET*: diğer iş bilgisayarının `.env` dosyasındaki `CLUSTER_DB` ve `JWT_SECRET`
  değerleri. Yazdıklarınız ekranda görünmez. Bu değerleri kimseyle (sohbet dahil) paylaşmayın.

**Alternatif: `.env` dosyasını kopyalamak.** Gizli değerleri tek tek yazmak yerine başka bir bilgisayarın `.env`
dosyasını (USB bellekle) kullanabilirsiniz:

```bash
git clone https://github.com/SCanerG/DemoErp.git ~/source/DemoErp   # projeyi indirir
cp /media/$USER/<USB>/.env ~/source/DemoErp/.env                       # .env dosyasını proje klasörüne kopyalar
bash ~/source/DemoErp/scripts/linux/kur.sh --rol is                    # kurar; ad "is", öncelik 1 olur
```

Betik kopyalanan dosyadaki gizli değerlere dokunmaz. Windows'tan gelen `host.docker.internal` ekran kartı
adreslerini kendisi Linux adreslerine çevirir.

### Genel adres (Cloudflare tüneli)

```bash
bash ~/source/DemoErp/scripts/linux/tunel-ac.sh
```

Diğer bilgisayarlardaki tünel anahtarını (token) sorar; yazılan görünmez ve dosyaya kaydedilmez.
Tünel bir kez kurulduktan sonra Docker her açılışta kendisi başlatır.

## Günlük kullanım

Proje klasöründe (`cd ~/source/DemoErp`):

| Komut | İşi |
| --- | --- |
| `bash scripts/linux/kur.sh` | Güncel sürümü çeker, ayarlar ve başlatır. Güncelleme için de kullanılır. |
| `bash scripts/linux/baslat.sh` | Uygulamayı başlatır. |
| `bash scripts/linux/durdur.sh` | Uygulamayı ve tüneli durdurur. Veri silinmez. |
| `bash scripts/linux/durum.sh` | Ekran kartı belleği, kapsayıcılar ve ekran kartına yüklü modeller. |
| `bash scripts/linux/ayarla.sh --ortak-veritabani` | Ortak (Neon) veritabanı bağlantısını yeniden sorar. |
| `bash scripts/linux/tunel-ac.sh` | Bilgisayarı genel adreste yayınlar. |

Docker'ın `restart: unless-stopped` ayarı sayesinde bilgisayar yeniden açıldığında uygulama kendiliğinden başlar
(`durdur.sh` ile durdurduysanız başlamaz).

## Ayarlar (`.env`)

| Ad | Varsayılan | Anlamı |
| --- | --- | --- |
| `OLLAMA_GPU_ENDPOINT` | `http://127.0.0.1:11435` | Doluysa ekran kartı Ollama'sı kullanılır. |
| `OLLAMA_GPU_PARALLEL` | `4` | Ekran kartının aynı anda yazdığı cevap sayısı. Bellek yetmezse `2`. |
| `OLLAMA_GPU_MODELS` | `qwen3:1.7b` | Ekran kartına indirilecek modeller (ev: `qwen3:1.7b qwen3:8b`). |
| `WHISPER_GPU_ENDPOINT` | boş | `http://127.0.0.1:11436` ise ses tanıma ekran kartında da yapılabilir. |
| `WHISPER_GPU_MODEL` | `large-v3-turbo-q5_0` | Ekran kartı ses modeli. |

Bir değeri değiştirdikten sonra `bash scripts/linux/baslat.sh` çalıştırın.

## Sorun giderme

- **`nvidia-smi` çalışmıyor:** sürücü yüklenmemiş. Secure Boot açıksa MOK kaydını tamamlayın ya da BIOS'tan Secure Boot'u kapatın.
  `sudo ubuntu-drivers list` önerilen sürücüleri gösterir.
- **`could not select device driver "nvidia"`:** toolkit Docker'a tanıtılmamış:
  `sudo nvidia-ctk runtime configure --runtime=docker && sudo systemctl restart docker`.
- **`permission denied ... docker.sock`:** oturumu kapatıp açın (docker grubu).
- **Ekran kartı belleği yetmiyor / model yarı CPU'da:** `durum.sh` çıktısında `PROCESSOR` `100% GPU` değilse
  `.env` içinde `OLLAMA_GPU_PARALLEL='2'` yapıp `baslat.sh` çalıştırın.
- **Ses GPU kapsayıcısı başlamıyor (CUDA hatası):** NVIDIA sürücüsü en az 550 olmalı (`nvidia-smi` sağ üstte yazar).
- **Kayıtlar:** `cd ~/source/DemoErp && docker compose logs -f backend` (veya `ollama-gpu`, `whisper-gpu`).
  Betikler kullanılan dosya listesini `.env` içine (`COMPOSE_FILE`) yazdığı için düz `docker compose` komutları da
  doğru dosyalarla çalışır (`docker compose ps`, `docker compose restart backend` gibi).
