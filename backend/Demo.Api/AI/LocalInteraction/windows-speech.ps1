# Windows'ta kurulu çevrimdışı sesle metni WAV dosyasına okutur.
# Speaks UTF-8 text from standard input with an installed offline Windows Turkish voice and writes a WAV file.
# Requires Windows PowerShell 5.1 (WinRT projection). No network access.
param([Parameter(Mandatory)][string]$Voice, [Parameter(Mandatory)][string]$OutFile)
$ErrorActionPreference = 'Stop'
$text = (New-Object IO.StreamReader([Console]::OpenStandardInput(), (New-Object Text.UTF8Encoding($false)))).ReadToEnd().Trim()
if (!$text) { exit 2 }
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$null = [Windows.Media.SpeechSynthesis.SpeechSynthesizer, Windows.Media.SpeechSynthesis, ContentType = WindowsRuntime]
$null = [Windows.Storage.Streams.DataReader, Windows.Storage.Streams, ContentType = WindowsRuntime]
$asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
function Wait-Operation($Operation, $Type) { $task = $asTask.MakeGenericMethod($Type).Invoke($null, @($Operation)); $task.Wait(); $task.Result }
$selected = [Windows.Media.SpeechSynthesis.SpeechSynthesizer]::AllVoices |
    Where-Object { $_.Language -eq 'tr-TR' -and $_.DisplayName -eq $Voice } | Select-Object -First 1
if (!$selected) { exit 3 }
$synthesizer = New-Object Windows.Media.SpeechSynthesis.SpeechSynthesizer
$synthesizer.Voice = $selected
$stream = Wait-Operation ($synthesizer.SynthesizeTextToStreamAsync($text)) ([Windows.Media.SpeechSynthesis.SpeechSynthesisStream])
$reader = New-Object Windows.Storage.Streams.DataReader($stream.GetInputStreamAt(0))
$null = Wait-Operation ($reader.LoadAsync([uint32]$stream.Size)) ([uint32])
$bytes = New-Object byte[] $stream.Size
$reader.ReadBytes($bytes)
[IO.File]::WriteAllBytes($OutFile, $bytes)
