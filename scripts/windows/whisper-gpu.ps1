# Ses tanımayı ekran kartında (NVIDIA, CUDA) çalıştıran Windows Whisper sunucusu. İsteğe bağlıdır:
# kurulu olsa da Canlı sohbette "Ses tanıma: CPU / GPU" seçimiyle her iki yol da denenebilir.
#   -Islem kur     : whisper-server (CUDA) ve modeli indirir, .env dosyasına adresi yazar
#   -Islem baslat  : sunucu kapalıysa arka planda başlatır
#   -Islem durdur  : sunucuyu durdurur
param([ValidateSet('kur', 'baslat', 'durdur')][string]$Islem = 'baslat')
. (Join-Path $PSScriptRoot 'ortak.ps1')
$ProgressPreference = 'SilentlyContinue'
# Docker içindeki CPU sunucusuyla (docker/whisper/Dockerfile) aynı sürüm.
$Surum = 'v1.8.2'
$Klasor = Join-Path $env:LOCALAPPDATA 'DemoErp\whisper-gpu'
$Port = 11436
$Model = Oku 'WHISPER_GPU_MODEL'
if (-not $Model) { $Model = 'large-v3-turbo-q5_0' }
$ModelDosyasi = Join-Path $Klasor "ggml-$Model.bin"

function Sunucu { Get-ChildItem $Klasor -Recurse -Filter 'whisper-server.exe' -ErrorAction SilentlyContinue | Select-Object -First 1 }
function Calisiyor {
    try { $null = Invoke-RestMethod "http://127.0.0.1:$Port/health" -TimeoutSec 2; return $true }
    catch { return $false }
}

switch ($Islem) {
    'kur' {
        New-Item -ItemType Directory -Force $Klasor | Out-Null
        if (-not (Sunucu)) {
            $zip = Join-Path $env:TEMP 'demoerp-whisper-cublas.zip'
            Write-Host "Whisper $Surum (CUDA) indiriliyor. Birkaç yüz MB, biraz sürebilir..."
            Invoke-WebRequest "https://github.com/ggml-org/whisper.cpp/releases/download/$Surum/whisper-cublas-12.4.0-bin-x64.zip" -OutFile $zip -UseBasicParsing
            Expand-Archive $zip -DestinationPath $Klasor -Force
            Remove-Item $zip
            if (-not (Sunucu)) { throw 'whisper-server.exe indirilen pakette bulunamadı.' }
        }
        if (-not (Test-Path $ModelDosyasi)) {
            Write-Host "Ses modeli ($Model) indiriliyor..."
            Invoke-WebRequest "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-$Model.bin" -OutFile "$ModelDosyasi.part" -UseBasicParsing
            Move-Item "$ModelDosyasi.part" $ModelDosyasi -Force
        }
        Yaz 'WHISPER_GPU_ENDPOINT' "http://host.docker.internal:$Port"
        Write-Host 'Ekran kartı ses tanıma kuruldu.'
    }
    'baslat' {
        if (Calisiyor) { return }
        $exe = Sunucu
        if (-not $exe -or -not (Test-Path $ModelDosyasi)) {
            Write-Warning 'Ekran kartı ses tanıma kurulu değil; ses CPU''da çevrilir. Kurmak için KUR.bat dosyasını çalıştırın.'
            return
        }
        # Yalnız bu bilgisayardan erişilir (127.0.0.1); Docker Desktop host.docker.internal ile ulaşır.
        Start-Process $exe.FullName -WorkingDirectory $exe.DirectoryName -WindowStyle Hidden -ArgumentList @(
            '-m', "`"$ModelDosyasi`"", '-l', 'tr', '-bs', '1', '-bo', '1', '-nt', '--host', '127.0.0.1', '--port', "$Port")
        for ($i = 0; $i -lt 60 -and -not (Calisiyor); $i++) { Start-Sleep -Seconds 1 }
        if (Calisiyor) { Write-Host 'Ekran kartı ses tanıma hazır.' }
        else { Write-Warning 'Ekran kartı ses tanıma başlamadı; ses CPU''da çevrilir. NVIDIA sürücüsünü güncelleyip tekrar deneyin.' }
    }
    'durdur' {
        Get-Process 'whisper-server' -ErrorAction SilentlyContinue | Stop-Process -Force
    }
}
