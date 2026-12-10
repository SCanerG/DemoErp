# Bu bilgisayarı Cloudflare tüneliyle genel adreste yayınlar.
. (Join-Path $PSScriptRoot 'ortak.ps1')
if (-not (Oku 'CLUSTER_DB')) {
    Write-Warning 'Bu bilgisayar ortak veritabanı kullanmıyor. Aynı tünel başka bilgisayarda da açıksa ziyaretçiler farklı verilere gider.'
    if (-not (Evet 'Tüneli şu anda yayınlayan TEK bilgisayar bu mu?')) { return }
}
DockerBekle

$adres = Oku 'FRONTEND_ORIGIN'
if ($adres -notlike 'https://*') {
    $adres = Read-Host 'Genel adres (Enter = https://demoproject.scgenco.com)'
    if (-not $adres) { $adres = 'https://demoproject.scgenco.com' }
    $adres = $adres.TrimEnd('/')
    Yaz 'FRONTEND_ORIGIN' $adres
    Yaz 'VITE_API_BASE_URL' "$adres/api"
    Derle @('up', '-d', '--build')
}

$tunel = @('-f', 'docker-compose.tunnel.yml')
$var = & docker compose @Dosyalar @tunel ps -a -q tunnel
if ($var) {
    Derle ($tunel + @('start', 'public-origin', 'tunnel'))
}
else {
    Write-Host 'Cloudflare tünel anahtarını (token) yapıştırın. Yazdığınız görünmez ve dosyaya kaydedilmez.'
    $env:TUNNEL_TOKEN = GizliSor 'Tünel anahtarı'
    if (-not $env:TUNNEL_TOKEN) { throw 'Anahtar girilmedi.' }
    try { Derle ($tunel + @('up', '-d', 'public-origin', 'tunnel')) }
    finally { Remove-Item Env:TUNNEL_TOKEN }
}
Write-Host "Yayında: $adres"
