# Windows'taki (ekran kartı) Ollama'nın aynı anda kaç soruya cevap yazacağını ayarlar ve Ollama'yı yeniden başlatır.
# Varsayılan 4: dört kişinin yorumu sırayla değil birlikte yazılır.
#   .\scripts\windows\ollama-paralel.ps1            (4 yapar)
#   .\scripts\windows\ollama-paralel.ps1 -Sayi 2    (ekran kartı belleği yetmezse)
param([ValidateRange(1, 8)][int]$Sayi = 4)

$mevcut = [Environment]::GetEnvironmentVariable('OLLAMA_NUM_PARALLEL', 'User')
if ($mevcut -eq "$Sayi" -and $env:OLLAMA_NUM_PARALLEL -eq "$Sayi") {
    Write-Host "Ollama zaten aynı anda $Sayi soru işliyor."
    return
}
[Environment]::SetEnvironmentVariable('OLLAMA_NUM_PARALLEL', "$Sayi", 'User')
$env:OLLAMA_NUM_PARALLEL = "$Sayi"

# Yeni ayarın geçmesi için Ollama kapatılıp açılır (yüklü modeller ilk soruda yeniden yüklenir).
Get-Process -Name 'ollama app', 'ollama' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2
$uygulama = Join-Path $env:LOCALAPPDATA 'Programs\Ollama\ollama app.exe'
if (Test-Path $uygulama) { Start-Process $uygulama }
else { Start-Process ollama -ArgumentList 'serve' -WindowStyle Hidden }
Start-Sleep -Seconds 5
Write-Host "Ollama aynı anda $Sayi soru işleyecek şekilde yeniden başlatıldı."
