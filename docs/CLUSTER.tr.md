# Birden fazla bilgisayarda çalıştırma (test kurulumu)

Her bilgisayarda uygulama ve yapay zekâ çalışır. Veri ve yapay zekâ sırası ortak bir PostgreSQL
veritabanındadır. Bilgisayarlar birbirine bağlanmaz; boşalan bilgisayar sıradaki soruyu kendisi alır.

## Kim hangi soruyu alır

| Soru | Alan bilgisayar |
| --- | --- |
| Hızlı (CPU veya CPU + GPU) | Önce önceliği küçük olan (iş). O dolu veya kapalıysa diğeri (ev). |
| Düşünme modu | Yalnız `CLUSTER_THINK=true` olan (ev). Ev kapalıysa düşünme seçeneği kapanır. |

Her bilgisayar aynı anda bir soru işler; fazlası sırada bekler. İşlem sırasında bilgisayar aniden
kapanırsa soru yaklaşık 30 saniye sonra uygun başka bilgisayara geçer.

## Otomatik kurulum (Windows)

Yeni bir bilgisayarda PowerShell açın ve tek satırı çalıştırın:

```powershell
irm https://raw.githubusercontent.com/SCanerG/DemoErp/feature/ai-cluster-queue/scripts/windows/kur.ps1 -OutFile $env:TEMP\demoerp-kur.ps1; powershell -ExecutionPolicy Bypass -File $env:TEMP\demoerp-kur.ps1
```

Betik eksik olan WSL, Git, Docker Desktop ve (NVIDIA kartı kullanılacaksa) Ollama ile modelleri kurar,
projeyi `%USERPROFILE%\source\DemoErp` klasörüne indirir, ayarları sorar ve uygulamayı başlatır.
.NET, Node.js, PostgreSQL, Whisper ve diğer kütüphaneler Docker içinde kurulduğu için ayrıca kurulmaz
(kod geliştirmek isterseniz betiğe `-Gelistirme` ekleyin). Program sözleşmelerini kendiniz onaylarsınız.
WSL ilk kez kurulursa bilgisayarı yeniden başlatıp aynı satırı tekrar çalıştırın.

Linux bilgisayar için (Ubuntu, NVIDIA kartı): [LINUX.tr.md](LINUX.tr.md).

Docker Desktop kişisel kullanımda ve küçük işletmelerde ücretsizdir; büyük şirketlerde ücretli lisans ister.

Proje klasöründeki dosyalar (çift tıklayın):

| Dosya | İşi |
| --- | --- |
| `KUR.bat` | Güncel sürümü çeker, ayarlar ve başlatır. Güncelleme için de kullanılır. |
| `BASLAT.bat` | Uygulamayı başlatır. |
| `DURDUR.bat` | Uygulamayı ve tüneli durdurur. Veri silinmez. |
| `ORTAK-VERITABANI.bat` | Ortak (Neon) veritabanı bağlantısını sorar. Sonra `BASLAT.bat` çalıştırın. |
| `TUNEL-AC.bat` | Bilgisayarı genel adreste yayınlar. |

## Ortak veritabanı (Neon, ücretsiz plan)

1. <https://neon.com> adresinde hesap açın, PostgreSQL 17 ile bir proje oluşturun. İki bilgisayara yakın bir bölge seçin.
2. "Connect" ekranında **Connection pooling** seçeneğini kapatın ve **.NET** biçimini seçin.
3. Ev bilgisayarında `ORTAK-VERITABANI.bat` ile bağlantı satırını yapıştırın. Kimseyle paylaşmayın.
4. İş bilgisayarında aynı satırı ve ev bilgisayarının `.env` dosyasındaki `JWT_SECRET` değerini girin.

`JWT_SECRET` farklı olursa bir bilgisayarda açılan oturum diğerinde geçersiz sayılır.
Ortak veritabanı boş başlar: yönetici hesabı ve örnek veriler yeniden oluşturulmalıdır.
Ücretsiz planda işlem süresi sınırlıdır ve uygulama açıkken veritabanı uyumaz; test etmediğiniz zaman durdurun.

İki bilgisayarda da aynı Git sürümü ve aynı genel adres bulunmalıdır.

## 4. Test

1. **Tek bilgisayar:** üç sekmeden aynı anda soru sorun. Biri işlenir, ikisi "Sıradasın" gösterir.
2. **İki bilgisayar:** canlı sohbetteki "Bilgisayarlar" kutusunda ikisi de görünmelidir. Hızlı soru `is`, ikinci eşzamanlı soru `ev` etiketiyle cevaplanır.
3. **Devralma:** soru işlenirken o bilgisayarda Docker'ı kapatın; diğeri soruyu almalıdır.

Aynı web adresinden iki bilgisayara ulaşmak için ikisinde de `TUNEL-AC.bat` ile aynı Cloudflare tünelini açın.
Bunu **yalnız ikisi de ortak veritabanına bağlandıktan sonra** yapın; aksi halde ziyaretçiler farklı verilere gider.

## Ses tanıma: CPU ve isteğe bağlı GPU

Ses, her bilgisayarda Docker içindeki kalıcı Whisper sunucusunda yazıya çevrilir (model bir kez yüklenir).
NVIDIA kartı olan bilgisayarlarda `KUR.bat` ses tanıma için ekran kartı sunucusunu da kurmayı sorar
(elle: `powershell -ExecutionPolicy Bypass -File scripts\windows\whisper-gpu.ps1 -Islem kur`, sonra `BASLAT.bat`).
Kurulduğunda Canlı sohbetin Yerel sekmesinde **Ses → yazı: CPU / GPU** seçimi çıkar; modelin işlemci seçiminden bağımsızdır.
Her soruda sesin nerede, kaç saniyede ve hangi bilgisayarda çevrildiği görünür. GPU sunucusu kapalıysa ses CPU'da çevrilir.
Tünel isteği GPU'suz bilgisayara düşerse GPU seçimi o soru için CPU'ya döner; karşılaştırma testini tek bilgisayarda yapın.

## Üçüncü bilgisayar eklemek

Kod değişmez. Otomatik kurulumu çalıştırıp "Başka" seçin, bir ad verin ve ortak veritabanı bilgilerini girin.

## Bu ilk sürümde olmayanlar

- Yönetim paneli (bakım modu, kaynak kullanımı, geçmiş).
- PDF'ten sipariş hazırlama iki bilgisayar aynı adresteyken hata verebilir; testte tek bilgisayarda kullanın.
- Yazılı asistan sayfası yenilenirse bekleyen soruya yeniden bağlanmaz; canlı sohbet bağlanır.
