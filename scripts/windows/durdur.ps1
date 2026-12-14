# Uygulamayı ve varsa tüneli durdurur. Veriler silinmez.
. (Join-Path $PSScriptRoot 'ortak.ps1')
$null = Basarili { docker compose @Dosyalar -f docker-compose.tunnel.yml stop }
& (Join-Path $PSScriptRoot 'whisper-gpu.ps1') -Islem durdur
Write-Host 'Durduruldu.'
