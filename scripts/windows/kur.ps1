# DemoERP otomatik kurulum. Boş bir Windows bilgisayarda tek başına çalışır:
# gerekli programları kurar, projeyi GitHub'dan indirir, ayarlar ve başlatır. Tekrar çalıştırmak güvenlidir.
#   -Rol ev | is | diger    -Dal <git dalı>    -Gelistirme (.NET SDK ve Node.js de kurulur)
param([ValidateSet('ev', 'is', 'diger')][string]$Rol, [string]$Dal = 'feature/ai-cluster-queue', [string]$Klasor, [switch]$Gelistirme)
$ErrorActionPreference = 'Stop'

function YoluYenile {
    $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
}
function Basarili([scriptblock]$Komut) {
    $onceki = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $Komut *> $null; return $LASTEXITCODE -eq 0 }
    catch { return $false }
    finally { $ErrorActionPreference = $onceki }
}
function Kur([string]$Kimlik) {
    Write-Host "Kuruluyor: $Kimlik"
    winget install -e --id $Kimlik
    YoluYenile
}
function Git-Calistir {
    & git @args
    if ($LASTEXITCODE -ne 0) { throw "git $($args -join ' ') başarısız oldu." }
}

if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
    throw 'winget bulunamadı. Microsoft Store''dan "App Installer" uygulamasını kurup tekrar deneyin.'
}

# 1) Windows Linux altyapısı (Docker için gerekli).
if (-not (Basarili { wsl.exe --status })) {
    Write-Host 'WSL kuruluyor (yönetici izni istenecek)...'
    Start-Process wsl.exe -ArgumentList '--install', '--no-distribution' -Verb RunAs -Wait
    Write-Host 'Bilgisayarı yeniden başlatın, sonra aynı komutu tekrar çalıştırın.'
    return
}

# 2) Programlar. Kütüphaneler (.NET, Node.js, PostgreSQL, ses araçları) Docker içinde kurulur.
if (-not (Get-Command git -ErrorAction SilentlyContinue)) { Kur 'Git.Git' }
$dockerUygulamasi = Join-Path $env:ProgramFiles 'Docker\Docker\Docker Desktop.exe'
if (-not (Get-Command docker -ErrorAction SilentlyContinue) -and -not (Test-Path $dockerUygulamasi)) { Kur 'Docker.DockerDesktop' }
if ($Gelistirme) {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { Kur 'Microsoft.DotNet.SDK.10' }
    if (-not (Get-Command node -ErrorAction SilentlyContinue)) { Kur 'OpenJS.NodeJS.LTS' }
}

# 3) Proje. Betik projenin içinden çalışıyorsa o klasör, değilse kullanıcı klasörü kullanılır.
if (-not $Klasor) {
    if ($PSScriptRoot -and (Test-Path (Join-Path $PSScriptRoot '..\..\docker-compose.yml'))) { $Klasor = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path }
    else { $Klasor = Join-Path $env:USERPROFILE 'source\DemoErp' }
}
if (-not (Test-Path (Join-Path $Klasor '.git'))) {
    Git-Calistir clone 'https://github.com/SCanerG/DemoErp.git' $Klasor
}
Set-Location $Klasor
if (& git status --porcelain --untracked-files=no) { throw 'Projede kaydedilmemiş değişiklik var; üzerine yazmamak için durdum.' }
Git-Calistir fetch origin
Git-Calistir checkout $Dal
Git-Calistir pull --ff-only origin $Dal

# 4) Ayarlar ve başlatma.
$betikler = Join-Path $Klasor 'scripts\windows'
if ($Rol) { & (Join-Path $betikler 'ayarla.ps1') -Rol $Rol } else { & (Join-Path $betikler 'ayarla.ps1') }
& (Join-Path $betikler 'baslat.ps1')
