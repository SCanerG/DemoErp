# Kurulum betiklerinin ortak yardımcıları. Gizli değerler hiçbir zaman ekrana yazılmaz.
$ErrorActionPreference = 'Stop'
$Kok = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$EnvDosyasi = Join-Path $Kok '.env'
$Dosyalar = @('-f', 'docker-compose.yml', '-f', 'docker-compose.local-ai.yml', '-f', 'docker-compose.cluster.yml')
Set-Location $Kok

# .env dosyasından bir değeri okur (yoksa boş döner).
function Oku([string]$Ad) {
    if (-not (Test-Path $EnvDosyasi)) { return '' }
    $satir = [IO.File]::ReadAllLines($EnvDosyasi) | Where-Object { $_ -match "^\s*$Ad=" } | Select-Object -Last 1
    if (-not $satir) { return '' }
    return $satir.Substring($satir.IndexOf('=') + 1).Trim().Trim("'").Trim('"')
}

# .env dosyasındaki bir değeri ekler veya değiştirir; diğer satırlara dokunmaz.
function Yaz([string]$Ad, [string]$Deger) {
    if ($Deger.Contains("'")) { throw "$Ad değeri tek tırnak içeremez." }
    $satirlar = @()
    if (Test-Path $EnvDosyasi) { $satirlar = @([IO.File]::ReadAllLines($EnvDosyasi) | Where-Object { $_ -notmatch "^\s*$Ad=" }) }
    # Tek tırnak: parolalardaki $ işaretinin Docker tarafından yorumlanmasını önler.
    $satirlar += "$Ad='$Deger'"
    [IO.File]::WriteAllLines($EnvDosyasi, [string[]]$satirlar, (New-Object Text.UTF8Encoding($false)))
}

function GizliSor([string]$Soru) {
    $gizli = Read-Host $Soru -AsSecureString
    return (New-Object Net.NetworkCredential('', $gizli)).Password.Trim()
}

function Evet([string]$Soru) { return (Read-Host "$Soru (e/h)") -match '^[eE]' }

# Komutu çıktısız çalıştırır; başarılıysa $true.
function Basarili([scriptblock]$Komut) {
    $onceki = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $Komut *> $null; return $LASTEXITCODE -eq 0 }
    catch { return $false }
    finally { $ErrorActionPreference = $onceki }
}

function YoluYenile {
    $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
}

# Docker Desktop kapalıysa açar ve hazır olmasını bekler.
function DockerBekle {
    if (Basarili { docker info }) { return }
    $uygulama = Join-Path $env:ProgramFiles 'Docker\Docker\Docker Desktop.exe'
    if (Test-Path $uygulama) { Start-Process $uygulama }
    Write-Host 'Docker Desktop bekleniyor. İlk açılışta sözleşme ekranı çıkarsa okuyup onaylayın...'
    for ($i = 0; $i -lt 120; $i++) {
        Start-Sleep -Seconds 5
        if (Basarili { docker info }) { return }
    }
    throw 'Docker Desktop açılmadı. Açıldığını görünce bu dosyayı yeniden çalıştırın.'
}

function Derle([string[]]$Ekler) {
    & docker compose @Dosyalar @Ekler
    if ($LASTEXITCODE -ne 0) { throw 'Docker komutu başarısız oldu. Yukarıdaki hata mesajını kontrol edin.' }
}
