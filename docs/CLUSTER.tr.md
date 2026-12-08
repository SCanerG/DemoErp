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

## 1. Ortak veritabanı (Neon, ücretsiz plan)

1. <https://neon.com> adresinde hesap açın, PostgreSQL 17 ile bir proje oluşturun. İki bilgisayara yakın bir bölge seçin.
2. "Connect" ekranında **Connection pooling** seçeneğini kapatın ve **.NET** biçimini seçin.
3. Bağlantı satırını `.env` dosyasına kendiniz yazın. Kimseyle paylaşmayın.

Ücretsiz planda işlem süresi sınırlıdır ve uygulama açıkken veritabanı uyumaz. Test etmediğiniz zaman uygulamayı durdurun.

Veritabanı boş başlar: yönetici hesabı ve örnek veriler yeniden oluşturulmalıdır.

## 2. `.env` ayarları

Her iki bilgisayarda **aynı** olması gerekenler:

```
CLUSTER_DB=Host=...;Database=...;Username=...;Password=...;SSL Mode=Require
JWT_SECRET=en-az-32-karakterlik-ayni-gizli-metin
VITE_API_BASE_URL=...   # iki bilgisayarda aynı adres
FRONTEND_ORIGIN=...     # iki bilgisayarda aynı adres
```

`JWT_SECRET` farklı olursa bir bilgisayarda açılan oturum diğerinde geçersiz sayılır.

Ev bilgisayarı:

```
CLUSTER_NODE=ev
CLUSTER_PRIORITY=2
CLUSTER_THINK=true
OLLAMA_GPU_ENDPOINT=http://host.docker.internal:11434
```

İş bilgisayarı:

```
CLUSTER_NODE=is
CLUSTER_PRIORITY=1
CLUSTER_THINK=false
```

İş bilgisayarında NVIDIA kartı ve Windows Ollama varsa `OLLAMA_GPU_ENDPOINT` satırını ona da ekleyin;
yoksa eklemeyin, sorular işlemcide cevaplanır.

Yönetici hesabını yalnız ilk açılan bilgisayarda oluşturun (`BOOTSTRAP_ADMIN_*`), sonra kapatın.

## 3. Başlatma ve durdurma

İki bilgisayarda aynı Git sürümü bulunmalıdır.

```powershell
docker compose -f docker-compose.yml -f docker-compose.local-ai.yml -f docker-compose.cluster.yml up -d --build
docker compose -f docker-compose.yml -f docker-compose.local-ai.yml -f docker-compose.cluster.yml stop
```

Docker Desktop Windows açılışında başlayacak şekilde ayarlıysa, durdurmadığınız servisler yeniden başlatmadan sonra kendiliğinden açılır.

## 4. Test

1. **Tek bilgisayar:** üç sekmeden aynı anda soru sorun. Biri işlenir, ikisi "Sıradasın" gösterir.
2. **İki bilgisayar:** canlı sohbetteki "Bilgisayarlar" kutusunda ikisi de görünmelidir. Hızlı soru `is`, ikinci eşzamanlı soru `ev` etiketiyle cevaplanır.
3. **Devralma:** soru işlenirken o bilgisayarda Docker'ı kapatın; diğeri soruyu almalıdır.

Aynı web adresinden iki bilgisayara ulaşmak için aynı Cloudflare tünelini ikisinde de çalıştırın.
Bunu **yalnız ikisi de ortak veritabanına bağlandıktan sonra** yapın; aksi halde ziyaretçiler farklı verilere gider.

## Üçüncü bilgisayar eklemek

Kod değişmez. Aynı `.env` ortak değerlerini yazın, ona yeni bir `CLUSTER_NODE` adı ve `CLUSTER_PRIORITY` verin.

## Bu ilk sürümde olmayanlar

- Yönetim paneli (bakım modu, kaynak kullanımı, geçmiş).
- PDF'ten sipariş hazırlama iki bilgisayar aynı adresteyken hata verebilir; testte tek bilgisayarda kullanın.
- Yazılı asistan sayfası yenilenirse bekleyen soruya yeniden bağlanmaz; canlı sohbet bağlanır.
