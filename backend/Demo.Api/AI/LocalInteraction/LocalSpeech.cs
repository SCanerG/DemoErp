// Yerel ses işleme: Whisper ile konuşmayı yazıya, Piper veya eSpeak ile yazıyı sese çevirir.
// Yazıya çevirme önce kalıcı whisper-server'a (CPU veya isteğe bağlı GPU) gider; sunucu yoksa whisper-cli çalıştırılır.
using System.Buffers.Binary;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Demo.Api.Errors;

namespace Demo.Api.AI.LocalInteraction;

/// <summary>Yazıya çevirme sonucu. Compute: "cpu" veya "gpu". GpuFallback: GPU istendi ama CPU kullanıldı.</summary>
public sealed record Transcript(string Text, string Compute, bool GpuFallback);

public interface ISpeechToTextProvider
{
    bool Ready { get; }
    bool GpuReady { get; }
    Task<Transcript> Transcribe(byte[] wave, bool gpu, CancellationToken ct);
}

public interface ITextToSpeechProvider
{
    bool Ready { get; }
    Task<byte[]> Synthesize(string text, CancellationToken ct);
}

public sealed class LocalSpeech(LocalInteractionOptions options) : ISpeechToTextProvider, ITextToSpeechProvider
{
    // Sunucu adresleri yalnız yapılandırmadan gelir; bağlantılar paylaşılır.
    private static readonly HttpClient Http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2), AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
    // GPU sunucusu bu sürede cevap vermezse cümle CPU'da çevrilir.
    private static readonly TimeSpan GpuTimeout = TimeSpan.FromSeconds(20);
    // Seslendirme ve whisper-cli ayrı kilitler kullanır: önceki cevap okunurken yeni cümle beklemez.
    private readonly SemaphoreSlim speak = new(1);
    private readonly SemaphoreSlim listen = new(1);
    private bool CliReady => LocalProcess.Exists(options.WhisperExecutable) && LocalProcess.Exists(options.WhisperModel);
    bool ISpeechToTextProvider.Ready => Valid(options.WhisperEndpoint) || CliReady;
    public bool GpuReady => Valid(options.WhisperGpuEndpoint);
    private bool PiperReady => LocalProcess.Exists(options.PiperExecutable) &&
        LocalProcess.Exists(options.PiperModel) && LocalProcess.Exists(options.PiperModel + ".json");
    // Opt in: an installed offline Windows voice, run through Windows PowerShell. Unavailable in Linux containers.
    private static string WindowsShell => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
    private static string WindowsScript => Path.Combine(AppContext.BaseDirectory, "windows-speech.ps1");
    private bool WindowsReady => OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(options.WindowsVoice) &&
        LocalProcess.Exists(WindowsShell) && LocalProcess.Exists(WindowsScript);
    bool ITextToSpeechProvider.Ready => PiperReady || WindowsReady || LocalProcess.Exists(options.EspeakExecutable);

    internal static bool Valid(string? endpoint) => Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && string.IsNullOrEmpty(uri.UserInfo);

    // Konuşmayı yazıya çevirir. GPU istenir ve tanımlıysa önce ekran kartı sunucusu denenir;
    // ulaşılamazsa cümle kaybolmaz, CPU'da çevrilir ve sonuç bunu bildirir.
    public async Task<Transcript> Transcribe(byte[] wave, bool gpu, CancellationToken ct)
    {
        ValidateWave(wave);
        if (gpu && GpuReady)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(GpuTimeout);
            string? heard = null;
            try { heard = await Remote(options.WhisperGpuEndpoint!, wave, false, limit.Token); }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or BusinessException or JsonException) { }
            if (heard is not null) return new(Checked(heard), "gpu", false);
        }
        var text = Valid(options.WhisperEndpoint)
            ? await Remote(options.WhisperEndpoint!, wave, options.WhisperShortContext, ct)
            : await Cli(wave, ct);
        return new(Checked(text), "cpu", gpu);
    }

    // Kısa sesler için Whisper'ın ses penceresi (saniyede 50 kare). 768 ≈ 15 sn; daha uzun kayıtlarda pencere büyür.
    internal static int AudioContext(int waveBytes) =>
        Math.Clamp((int)Math.Ceiling((waveBytes - 44) / 32000.0 * 50) + 64, 768, 1500);

    // whisper-server /inference: model sunucuda açık durur; greedy çözme sunucu başlatılırken ayarlanır.
    private static async Task<string> Remote(string endpoint, byte[] wave, bool shortContext, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(wave);
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(file, "file", "input.wav");
        form.Add(new StringContent("tr"), "language");
        form.Add(new StringContent("json"), "response_format");
        form.Add(new StringContent("true"), "no_timestamps");
        form.Add(new StringContent("0"), "temperature");
        if (shortContext) form.Add(new StringContent(AudioContext(wave.Length).ToString(CultureInfo.InvariantCulture)), "audio_ctx");
        using var response = await Http.PostAsync(endpoint.TrimEnd('/') + "/inference", form, ct);
        if (!response.IsSuccessStatusCode) throw new BusinessException("localToolFailed", 502);
        var body = await response.Content.ReadAsByteArrayAsync(ct);
        if (body.Length > 64_000) throw new BusinessException("localToolFailed", 502);
        using var json = JsonDocument.Parse(body);
        if (json.RootElement.ValueKind != JsonValueKind.Object || json.RootElement.TryGetProperty("error", out _) ||
            !json.RootElement.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String)
            throw new BusinessException("localToolFailed", 502);
        return text.GetString()!;
    }

    // Sunucu yoksa (ör. Windows'ta doğrudan geliştirme) whisper-cli her cümlede ayrı süreç olarak çalışır.
    // "-bs 1 -bo 1": 5 adaylı arama yerine greedy çözme; kısa komutlarda doğruluk neredeyse aynı, süre belirgin kısa.
    private async Task<string> Cli(byte[] wave, CancellationToken ct)
    {
        await listen.WaitAsync(ct);
        try {
            using var scratch = new LocalScratch();
            var source = scratch.File("input.wav");
            var result = scratch.File("transcript");
            await File.WriteAllBytesAsync(source, wave, ct);
            List<string> arguments = ["-m", options.WhisperModel ?? "", "-f", source, "-l", "tr", "-ng", "-nt", "-bs", "1", "-bo", "1",
                "-t", Math.Clamp(Environment.ProcessorCount, 1, 8).ToString(CultureInfo.InvariantCulture), "-otxt", "-of", result];
            if (options.WhisperShortContext) arguments.AddRange(["-ac", AudioContext(wave.Length).ToString(CultureInfo.InvariantCulture)]);
            await LocalProcess.Run(options.WhisperExecutable, arguments, null, ct);
            var output = new FileInfo(result + ".txt");
            if (!output.Exists || output.Length > 12_000) throw new BusinessException("localToolFailed", 502);
            return await File.ReadAllTextAsync(output.FullName, ct);
        } finally { listen.Release(); }
    }

    private static string Checked(string raw)
    {
        var text = raw.Trim();
        if (text.Length is < 1 or > 2000) throw new BusinessException("localTranscriptLength");
        return text;
    }

    // Metni sese çevirir; kurulu olan ses motorunu kullanır.
    public async Task<byte[]> Synthesize(string text, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 2000) throw new BusinessException("localTranscriptLength");
        await speak.WaitAsync(ct);
        try {
            using var scratch = new LocalScratch();
            var file = scratch.File("speech.wav");
            var input = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (PiperReady)
                await LocalProcess.Run(options.PiperExecutable, ["--model", options.PiperModel ?? "", "--output_file", file], input, ct);
            else if (WindowsReady)
                await LocalProcess.Run(WindowsShell, ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "RemoteSigned",
                    "-File", WindowsScript, "-Voice", options.WindowsVoice!, "-OutFile", file], input, ct);
            else
                await LocalProcess.Run(options.EspeakExecutable, [.. (OperatingSystem.IsWindows() ? new[] { "--path=" + Path.GetDirectoryName(options.EspeakExecutable) } : Array.Empty<string>()),
                    "-b", "1", "-v", "tr", "-w", file, "--stdin"], input, ct);
            var output = new FileInfo(file);
            if (!output.Exists || output.Length is < 44 or > 8_000_000) throw new BusinessException("localToolFailed", 502);
            return await File.ReadAllBytesAsync(file, ct);
        } finally { speak.Release(); }
    }

    // Gelen ses dosyasının 16 kHz, tek kanal, 16 bit WAV olduğunu denetler.
    internal static void ValidateWave(ReadOnlySpan<byte> wave)
    {
        if (wave.Length is < 3244 or > 960044 || !wave[..4].SequenceEqual("RIFF"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(wave[4..]) != wave.Length - 8 ||
            !wave[8..16].SequenceEqual("WAVEfmt "u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(wave[16..]) != 16 ||
            BinaryPrimitives.ReadUInt16LittleEndian(wave[20..]) != 1 ||
            BinaryPrimitives.ReadUInt16LittleEndian(wave[22..]) != 1 ||
            BinaryPrimitives.ReadUInt32LittleEndian(wave[24..]) != 16000 ||
            BinaryPrimitives.ReadUInt32LittleEndian(wave[28..]) != 32000 ||
            BinaryPrimitives.ReadUInt16LittleEndian(wave[32..]) != 2 ||
            BinaryPrimitives.ReadUInt16LittleEndian(wave[34..]) != 16 ||
            !wave[36..40].SequenceEqual("data"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(wave[40..]) != wave.Length - 44 || wave.Length % 2 != 0)
            throw new BusinessException("localAudioFormat");
    }
}
