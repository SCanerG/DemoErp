// Yerel ses işleme: Whisper ile konuşmayı yazıya, Piper veya eSpeak ile yazıyı sese çevirir.
using System.Buffers.Binary;
using Demo.Api.Errors;

namespace Demo.Api.AI.LocalInteraction;

public interface ISpeechToTextProvider
{
    bool Ready { get; }
    Task<string> Transcribe(byte[] wave, CancellationToken ct);
}

public interface ITextToSpeechProvider
{
    bool Ready { get; }
    Task<byte[]> Synthesize(string text, CancellationToken ct);
}

public sealed class LocalSpeech(LocalInteractionOptions options) : ISpeechToTextProvider, ITextToSpeechProvider
{
    private readonly SemaphoreSlim gate = new(1);
    bool ISpeechToTextProvider.Ready => LocalProcess.Exists(options.WhisperExecutable) && LocalProcess.Exists(options.WhisperModel);
    private bool PiperReady => LocalProcess.Exists(options.PiperExecutable) &&
        LocalProcess.Exists(options.PiperModel) && LocalProcess.Exists(options.PiperModel + ".json");
    // Opt in: an installed offline Windows voice, run through Windows PowerShell. Unavailable in Linux containers.
    private static string WindowsShell => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
    private static string WindowsScript => Path.Combine(AppContext.BaseDirectory, "windows-speech.ps1");
    private bool WindowsReady => OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(options.WindowsVoice) &&
        LocalProcess.Exists(WindowsShell) && LocalProcess.Exists(WindowsScript);
    bool ITextToSpeechProvider.Ready => PiperReady || WindowsReady || LocalProcess.Exists(options.EspeakExecutable);

    // Konuşmayı yazıya çevirir. "-ng" parametresi nedeniyle her modda yalnızca işlemcide çalışır.
    public async Task<string> Transcribe(byte[] wave, CancellationToken ct)
    {
        ValidateWave(wave);
        await gate.WaitAsync(ct);
        try {
            using var scratch = new LocalScratch();
            var source = scratch.File("input.wav");
            var result = scratch.File("transcript");
            await File.WriteAllBytesAsync(source, wave, ct);
            await LocalProcess.Run(options.WhisperExecutable, ["-m", options.WhisperModel ?? "", "-f", source,
                "-l", "tr", "-ng", "-nt", "-t", Math.Clamp(Environment.ProcessorCount, 1, 8).ToString(System.Globalization.CultureInfo.InvariantCulture),
                "-otxt", "-of", result], null, ct);
            var output = new FileInfo(result + ".txt");
            if (!output.Exists || output.Length > 12_000) throw new BusinessException("localToolFailed", 502);
            var text = (await File.ReadAllTextAsync(output.FullName, ct)).Trim();
            if (text.Length is < 1 or > 2000) throw new BusinessException("localTranscriptLength");
            return text;
        } finally { gate.Release(); }
    }

    // Metni sese çevirir; kurulu olan ses motorunu kullanır.
    public async Task<byte[]> Synthesize(string text, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 2000) throw new BusinessException("localTranscriptLength");
        await gate.WaitAsync(ct);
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
        } finally { gate.Release(); }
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
