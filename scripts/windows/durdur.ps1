# Uygulamayı ve varsa tüneli durdurur. Veriler silinmez.
. (Join-Path $PSScriptRoot 'ortak.ps1')
$null = Basarili { docker compose @Dosyalar -f docker-compose.tunnel.yml stop }
Write-Host 'Durduruldu.'
