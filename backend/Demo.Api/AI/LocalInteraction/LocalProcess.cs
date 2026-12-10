// Yerel araçları (Whisper, Piper, OCR) güvenli biçimde ayrı süreç olarak çalıştırma yardımcıları.
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Demo.Api.Errors;

namespace Demo.Api.AI.LocalInteraction;

public sealed class LocalInteractionOptions
{
    public bool ComputerUseEnabled { get; set; }
    public bool TeachingEnabled { get; set; }
    public bool VoiceEnabled { get; set; }
    public string? WhisperExecutable { get; set; }
    public string? WhisperModel { get; set; }
    // Kalıcı whisper-server adresleri. Model bir kez yüklenir; her cümlede yeniden okunmaz.
    // WhisperEndpoint işlemcide (CPU), WhisperGpuEndpoint ekran kartında çalışan sunucudur. İkincisi isteğe bağlıdır.
    public string? WhisperEndpoint { get; set; }
    public string? WhisperGpuEndpoint { get; set; }
    // Kısa cümlelerde Whisper'ın 30 saniyelik penceresini kısaltır (yalnız CPU). İşlemcide en büyük hız kazancı budur.
    public bool WhisperShortContext { get; set; } = true;
    public string? PiperExecutable { get; set; }
    public string? PiperModel { get; set; }
    public string? EspeakExecutable { get; set; }
    public string? WindowsVoice { get; set; }
    public string? PdfToPpmExecutable { get; set; }
    public string? TesseractExecutable { get; set; }
}

internal static class LocalProcess
{
    public static bool Exists(string? path) => path is not null && Path.IsPathFullyQualified(path) && File.Exists(path);

    // Komut kabuk üzerinden değil doğrudan çalıştırılır; süre dolarsa süreç sonlandırılır.
    public static async Task Run(string? executable, IReadOnlyList<string> arguments, string? input, CancellationToken ct)
    {
        if (!Exists(executable)) throw new BusinessException("localToolUnavailable", 503);
        var start = new ProcessStartInfo(executable!) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false)
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        try { if (!process.Start()) throw new BusinessException("localToolUnavailable", 503); }
        catch (Win32Exception) { throw new BusinessException("localToolUnavailable", 503); }
        var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, ct);
        var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
        try {
            if (input is not null) await process.StandardInput.WriteLineAsync(input.AsMemory(), ct);
            process.StandardInput.Close();
            await process.WaitForExitAsync(ct);
            await Task.WhenAll(stdout, stderr);
            if (process.ExitCode != 0) throw new BusinessException("localToolFailed", 502);
        } catch (IOException) {
            throw new BusinessException("localToolFailed", 502);
        } finally {
            if (!process.HasExited) {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }
}

// Geçici dosya klasörü; iş bitince silinir.
internal sealed class LocalScratch : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("demoerp-local-");
    public string File(string name) => Path.Combine(directory.FullName, name);
    public void Dispose() => directory.Delete(recursive: true);
}
