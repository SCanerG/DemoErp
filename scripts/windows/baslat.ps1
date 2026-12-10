# Uygulamayı küme ayarlarıyla derleyip başlatır.
. (Join-Path $PSScriptRoot 'ortak.ps1')
if (-not (Oku 'CLUSTER_NODE')) { throw 'Bu bilgisayar henüz ayarlanmamış. Önce KUR.bat dosyasını çalıştırın.' }
DockerBekle
# Ekran kartı ses tanıma kuruluysa önce o başlatılır (Docker dışında, Windows'ta çalışır).
if (Oku 'WHISPER_GPU_ENDPOINT') { & (Join-Path $PSScriptRoot 'whisper-gpu.ps1') -Islem baslat }
Write-Host 'Uygulama derleniyor ve başlatılıyor. İlk seferde birkaç GB indirilir, uzun sürebilir.'
Derle @('up', '-d', '--build')

$port = Oku 'BACKEND_PORT'
if (-not $port) { $port = '5080' }
$hazir = $false
for ($i = 0; $i -lt 60 -and -not $hazir; $i++) {
    try { $null = Invoke-RestMethod "http://127.0.0.1:$port/health/ready" -TimeoutSec 5; $hazir = $true }
    catch { Start-Sleep -Seconds 5 }
}
if (-not $hazir) { throw 'Sunucu hazır olmadı. "docker compose logs backend" çıktısını kontrol edin.' }

# Yönetici hesabı oluştuktan sonra parola dosyada bırakılmaz.
if ((Oku 'BOOTSTRAP_ADMIN_ENABLED') -eq 'true') {
    Yaz 'BOOTSTRAP_ADMIN_ENABLED' 'false'
    Yaz 'BOOTSTRAP_ADMIN_PASSWORD' ''
    Derle @('up', '-d')
}

$adres = Oku 'FRONTEND_ORIGIN'
if (-not $adres) { $adres = 'http://localhost:3000' }
Write-Host "Hazır. Adres: $adres"
if ($adres -like 'https://*') { Write-Host 'Genel adres açılmıyorsa TUNEL-AC.bat dosyasını çalıştırın.' }
