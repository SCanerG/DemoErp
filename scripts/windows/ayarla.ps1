# Bu bilgisayarın küme ayarlarını .env dosyasına yazar. Var olan gizli değerleri korur.
#   -Rol ev | is | diger
#   -OrtakVeritabani : ortak (Neon) veritabanı bağlantısını sorar
param([ValidateSet('ev', 'is', 'diger')][string]$Rol, [switch]$OrtakVeritabani)
. (Join-Path $PSScriptRoot 'ortak.ps1')

$yeniKurulum = -not (Test-Path $EnvDosyasi)
$ilkAyar = -not (Oku 'CLUSTER_NODE')
if (-not $Rol) {
    $ad = Oku 'CLUSTER_NODE'
    if ($ad -eq 'ev') { $Rol = 'ev' } elseif ($ad -eq 'is') { $Rol = 'is' } elseif ($ad) { $Rol = 'diger' }
    else {
        $secim = Read-Host 'Bu bilgisayar hangisi? 1 = Ev, 2 = İş, 3 = Başka (üçüncü bilgisayar)'
        $secilen = @{ '1' = 'ev'; '2' = 'is'; '3' = 'diger' }[$secim]
        if (-not $secilen) { throw 'Geçersiz seçim.' }
        $Rol = $secilen
    }
}

$dugum = Oku 'CLUSTER_NODE'
if (-not $dugum -or $Rol -ne 'diger') { $dugum = $Rol }
if ($dugum -eq 'diger') {
    $dugum = Read-Host 'Bu bilgisayar için kısa bir ad (harf, rakam, tire)'
    if ($dugum -notmatch '^[a-zA-Z0-9_-]{1,40}$') { throw 'Geçersiz ad.' }
}
Yaz 'CLUSTER_NODE' $dugum
Yaz 'CLUSTER_PRIORITY' (@{ 'ev' = '2'; 'is' = '1'; 'diger' = '3' }[$Rol])

# Ekran kartı: yalnız NVIDIA varsa ve kullanıcı isterse kullanılır.
$gpu = [bool](Oku 'OLLAMA_GPU_ENDPOINT')
$kart = Get-CimInstance Win32_VideoController | Where-Object { $_.Name -match 'NVIDIA' } | Select-Object -First 1
if (-not $gpu -and $kart) {
    Write-Host "Ekran kartı: $($kart.Name). Not: eski veya zayıf kartlarda bilgisayar yük altında kapanabilir."
    $gpu = Evet 'Yapay zekâ bu ekran kartını kullansın mı?'
}
if ($gpu) {
    if (-not (Get-Command ollama -ErrorAction SilentlyContinue)) {
        winget install -e --id Ollama.Ollama
        YoluYenile
    }
    if (-not (Basarili { ollama list })) {
        Start-Process ollama -ArgumentList 'serve' -WindowStyle Hidden
        Start-Sleep -Seconds 5
    }
    $modeller = @('qwen3:1.7b')
    if ($Rol -eq 'ev') { $modeller += 'qwen3:8b' }
    foreach ($model in $modeller) {
        if (-not (Basarili { ollama show $model })) {
            ollama pull $model
            if ($LASTEXITCODE -ne 0) { throw "$model indirilemedi." }
        }
    }
    Yaz 'OLLAMA_GPU_ENDPOINT' 'http://host.docker.internal:11434'
    # Ekran kartı aynı anda 4 yorum yazar (sırayla beklemez).
    & (Join-Path $PSScriptRoot 'ollama-paralel.ps1')
}
# Ses tanıma için ayrı ve isteğe bağlı ekran kartı sunucusu. Kurulursa Canlı sohbette CPU/GPU seçilebilir.
if ($kart -and -not (Oku 'WHISPER_GPU_ENDPOINT')) {
    if (Evet 'Ses tanıma (konuşmayı yazıya çevirme) için de ekran kartı kurulsun mu? Canlı sohbette CPU ile GPU arasında seçim yapabilirsiniz') {
        & (Join-Path $PSScriptRoot 'whisper-gpu.ps1') -Islem kur
    }
}

# Düşünme modu yalnız ev bilgisayarındadır ve ekran kartı ister.
$dusunme = ($Rol -eq 'ev') -and $gpu
Yaz 'CLUSTER_THINK' $dusunme.ToString().ToLower()
if ($Rol -eq 'ev' -and -not $gpu) { Write-Warning 'Ekran kartı kullanılmadığı için düşünme modu kapalı.' }

# Ortak veritabanı. Ev dışındaki bilgisayarlarda ilk kurulumda sorulur; boş bırakılırsa kendi veritabanını kullanır.
$ortakSor = $OrtakVeritabani -or ($Rol -ne 'ev' -and $ilkAyar)
if ($ortakSor) {
    Write-Host 'Neon bağlantı satırını yapıştırın (.NET biçimi). Yazdığınız görünmez. Henüz yoksa Enter.'
    $baglanti = GizliSor 'Bağlantı satırı'
    if ($baglanti) {
        if ($baglanti -notmatch 'Host=') { throw 'Bu .NET biçiminde bir bağlantı satırı değil (Host=... ile başlamalı).' }
        Yaz 'CLUSTER_DB' $baglanti
        if ($Rol -ne 'ev') {
            Write-Host 'Ev bilgisayarının .env dosyasındaki JWT_SECRET değerini yapıştırın (tırnaksız).'
            $anahtar = GizliSor 'JWT_SECRET'
            if ($anahtar.Length -lt 32) { throw 'JWT_SECRET en az 32 karakter olmalı.' }
            Yaz 'JWT_SECRET' $anahtar
        }
    }
}
if (-not (Oku 'JWT_SECRET')) {
    $baytlar = New-Object byte[] 48
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($baytlar)
    Yaz 'JWT_SECRET' ([Convert]::ToBase64String($baytlar))
}

# Yeni veritabanında giriş yapabilmek için yönetici hesabı. Parola ilk açılıştan sonra .env dosyasından silinir.
$yeniVeritabani = ($yeniKurulum -and -not (Oku 'CLUSTER_DB')) -or ($OrtakVeritabani -and $Rol -eq 'ev')
if ($yeniVeritabani -and (Evet 'Yeni bir yönetici hesabı oluşturulsun mu?')) {
    $isim = Read-Host 'Ad Soyad'
    $eposta = Read-Host 'E-posta'
    $parola = GizliSor 'Parola (en az 12 karakter)'
    if ($parola.Length -lt 12) { throw 'Parola en az 12 karakter olmalı.' }
    Yaz 'BOOTSTRAP_ADMIN_ENABLED' 'true'
    Yaz 'BOOTSTRAP_ADMIN_NAME' $isim
    Yaz 'BOOTSTRAP_ADMIN_EMAIL' $eposta
    Yaz 'BOOTSTRAP_ADMIN_PASSWORD' $parola
}
Write-Host "Ayarlar yazıldı. Bilgisayar adı: $dugum"
