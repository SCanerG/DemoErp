# Yerel ses ve PDF testlerini hazırlayıp çalıştırır.

param([Parameter(Mandatory)][string]$ToolRoot, [string]$Model = 'qwen3:1.7b', [string]$Filter, [string]$Waveform, [switch]$RawTranscript, [string]$WindowsVoice, [switch]$GeminiLive, [switch]$LocalLiveChat)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = (Resolve-Path -LiteralPath $ToolRoot).Path
# ToolRoot contains the extracted providers, models and synthetic microphone file.
Set-Location $repo

$runtime = Get-Command dotnet.exe
$node = Get-Command node.exe
$compose = @('compose','-p','demoerp-interaction-test','-f','docker-compose.yml','-f','docker-compose.interaction-test.yml')
docker @compose up -d --wait postgres
if ($LASTEXITCODE -ne 0) { throw 'Isolated PostgreSQL failed to start.' }
$pg = docker @compose ps --quiet postgres
if ($LASTEXITCODE -ne 0 -or !$pg) { throw 'Isolated PostgreSQL container missing.' }
$database = 'test_' + [Guid]::NewGuid().ToString('N')
docker exec $pg psql -X -v ON_ERROR_STOP=1 -U catalog -d postgres -c "CREATE DATABASE $database;"
if ($LASTEXITCODE -ne 0) { throw 'Isolated PostgreSQL setup failed.' }

$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ASPNETCORE_URLS = 'http://127.0.0.1:5082'
$env:ConnectionStrings__Default = "Host=127.0.0.1;Port=55601;Database=$database;Username=catalog;Password=development-only-db-password"
$env:Jwt__Secret = [Guid]::NewGuid().ToString('N') + [Guid]::NewGuid().ToString('N')
$env:Jwt__Issuer = 'catalog-api'
$env:Jwt__Audience = 'catalog-web'
$env:Cors__Origins__0 = 'http://127.0.0.1:3028'
$env:Bootstrap__Enabled = 'true'
$env:Bootstrap__Email = 'local-reviewer@example.com'
$env:Bootstrap__Name = 'Synthetic Local Reviewer'
$env:Bootstrap__Password = [Guid]::NewGuid().ToString('N')
$env:AiAssistant__Enabled = 'true'
$env:AiAssistant__Provider = 'Ollama'
$env:AiAssistant__TimeoutSeconds = '120'
$env:AiAssistant__MaxOutputTokens = '1200'
$env:AiAssistant__MaxRetries = '0'
$env:OLLAMA_MODEL = $Model
$env:OLLAMA_ENDPOINT = 'http://127.0.0.1:11434'
$env:OLLAMA_CONTEXT_WINDOW = '4096'
$env:LocalInteraction__ComputerUseEnabled = 'true'
$env:LocalInteraction__TeachingEnabled = 'true'
$env:LocalInteraction__VoiceEnabled = 'true'
$env:LocalInteraction__WhisperExecutable = (Get-ChildItem (Join-Path $tools 'whisper') -Recurse -Filter 'whisper-cli.exe' | Select-Object -First 1).FullName
$env:LocalInteraction__WhisperModel = Join-Path $tools 'ggml-base.bin'
$env:LocalInteraction__EspeakExecutable = (Get-ChildItem (Join-Path $tools 'espeak') -Recurse -Filter 'espeak-ng.exe' | Select-Object -First 1).FullName
$env:LocalInteraction__WindowsVoice = $WindowsVoice
# -GeminiLive sends the synthetic spoken question and report answers to Google with GEMINI_API_KEY.
$env:ERP_LOCAL_LIVE_CHAT = if ($LocalLiveChat) { '1' } else { '0' }
$env:ERP_GEMINI_LIVE = if ($GeminiLive -and $env:GEMINI_API_KEY) { '1' } else { '0' }
$env:LocalInteraction__PdfToPpmExecutable = (Get-Command pdftoppm.exe -ErrorAction SilentlyContinue).Source
$env:LocalInteraction__TesseractExecutable = (Get-ChildItem (Join-Path $tools 'tesseract') -Recurse -Filter 'tesseract.exe' -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
if ($env:LocalInteraction__TesseractExecutable) {
  $env:TESSDATA_PREFIX = Join-Path (Split-Path $env:LocalInteraction__TesseractExecutable) 'tessdata'
  $env:ERP_LOCAL_INTERACTION_OCR = '1'
}
$env:VITE_API_BASE_URL = 'http://127.0.0.1:5082/api'
$env:API_URL = $env:VITE_API_BASE_URL
$env:FRONTEND_URL = 'http://127.0.0.1:3028'
$env:ERP_TEST_ENVIRONMENT = 'isolated'
$env:ERP_LOCAL_INTERACTION_LIVE = '1'
$env:ERP_LOCAL_INTERACTION_ADMIN_PASSWORD = $env:Bootstrap__Password
$env:ERP_LOCAL_INTERACTION_WAV = if ($Waveform) { (Resolve-Path -LiteralPath $Waveform).Path } else { Join-Path $tools 'synthetic-turkish.wav' }
$env:ERP_LOCAL_INTERACTION_RAW_TRANSCRIPT = if ($RawTranscript) { '1' } else { '0' }
$env:OLLAMA_HOST = '127.0.0.1:11434'
try { $null = Invoke-RestMethod "$($env:OLLAMA_ENDPOINT)/api/tags" -TimeoutSec 3 } catch {
    Start-Process -FilePath (Get-Command ollama.exe).Source -ArgumentList 'serve' -WindowStyle Hidden -RedirectStandardOutput (Join-Path $tools 'ollama.out.log') -RedirectStandardError (Join-Path $tools 'ollama.err.log')
}

function Wait-Local($url, $child) {
    for ($i=0; $i -lt 45; $i++) {
        if ($child.HasExited) { throw "Local test process for $url exited with code $($child.ExitCode)." }
        try { Invoke-WebRequest $url -UseBasicParsing -TimeoutSec 2 | Out-Null; return }
        catch { Start-Sleep -Milliseconds 650 }
    }
    throw "Local test process for $url did not become ready."
}
dotnet build backend/Demo.Api/Demo.Api.csproj --no-restore
if ($LASTEXITCODE -ne 0) { throw 'API build failed.' }
$api = $null
$web = $null
try {
    $api = Start-Process -FilePath $runtime.Source -ArgumentList 'Demo.Api.dll' -WorkingDirectory (Join-Path $repo 'backend/Demo.Api/bin/Debug/net10.0') -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $tools 'api.out.log') -RedirectStandardError (Join-Path $tools 'api.err.log')
    Wait-Local 'http://127.0.0.1:5082/health/ready' $api
    $web = Start-Process -FilePath $node.Source -ArgumentList @('node_modules/vite/bin/vite.js','--host','127.0.0.1','--port','3028','--strictPort') -WorkingDirectory (Join-Path $repo 'frontend') -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $tools 'vite.out.log') -RedirectStandardError (Join-Path $tools 'vite.err.log')
    Wait-Local 'http://127.0.0.1:3028/auth/login' $web
    Set-Location (Join-Path $repo 'frontend')
    $testArgs = @('node_modules/@playwright/test/cli.js','test','local-interaction-live.spec.ts','--reporter=list','--trace=off')
    if ($Filter) { $testArgs += @('--grep',$Filter) }
    node @testArgs
    $code = $LASTEXITCODE
    "Acceptance API working set (bytes): $((Get-Process -Id $api.Id).PeakWorkingSet64)"
    "Acceptance API CPU (seconds): $((Get-Process -Id $api.Id).CPU)"
    exit $code
} finally {
    if ($web -and !$web.HasExited) { Stop-Process -Id $web.Id }
    if ($api -and !$api.HasExited) { Stop-Process -Id $api.Id }
}
