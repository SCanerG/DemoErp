// Kalıcı whisper-server ile yazıya çevirme ve isteğe bağlı GPU seçiminin testleri.
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Demo.Api.AI.LocalInteraction;

namespace Demo.Api.Tests;

public sealed class WhisperServerTests
{
    [Fact]
    public void Gpu_transcription_is_off_unless_an_endpoint_is_configured()
    {
        ISpeechToTextProvider none = new LocalSpeech(new());
        Assert.False(none.Ready);
        Assert.False(none.GpuReady);
        ISpeechToTextProvider cpu = new LocalSpeech(new() { WhisperEndpoint = "http://whisper:8080" });
        Assert.True(cpu.Ready);
        Assert.False(cpu.GpuReady);
        Assert.True(((ISpeechToTextProvider)new LocalSpeech(new() { WhisperEndpoint = "http://whisper:8080", WhisperGpuEndpoint = "http://host.docker.internal:11436" })).GpuReady);
        Assert.False(LocalSpeech.Valid("file:///etc/passwd"));
        Assert.False(LocalSpeech.Valid("http://user:secret@whisper:8080"));
        Assert.False(LocalSpeech.Valid("whisper:8080"));
    }

    [Theory]
    [InlineData(3, 768)]
    [InlineData(14, 768)]
    [InlineData(20, 1064)]
    [InlineData(30, 1500)]
    public void Short_recordings_use_a_short_audio_window(int seconds, int expected) =>
        Assert.Equal(expected, LocalSpeech.AudioContext(44 + seconds * 32000));

    [Fact]
    public async Task Cpu_server_receives_turkish_greedy_request_with_short_window()
    {
        using var cpu = new FakeWhisper("""{"text":" Bu ay ne kadar sattık?\n"}""");
        var speech = new LocalSpeech(new() { WhisperEndpoint = cpu.Url });
        var result = await speech.Transcribe(Wave(2), false, TestContext.Current.CancellationToken);
        Assert.Equal(new Transcript("Bu ay ne kadar sattık?", "cpu", false), result);
        Assert.Contains("name=language", cpu.LastBody);
        Assert.Contains("name=audio_ctx", cpu.LastBody);
        Assert.Equal("/inference", cpu.LastPath);
    }

    [Fact]
    public async Task Gpu_choice_uses_the_gpu_server_without_shortening_the_window()
    {
        using var cpu = new FakeWhisper("""{"text":"cpu"}""");
        using var gpu = new FakeWhisper("""{"text":"gpu cevabı"}""");
        var speech = new LocalSpeech(new() { WhisperEndpoint = cpu.Url, WhisperGpuEndpoint = gpu.Url });
        var result = await speech.Transcribe(Wave(2), true, TestContext.Current.CancellationToken);
        Assert.Equal(new Transcript("gpu cevabı", "gpu", false), result);
        Assert.DoesNotContain("name=audio_ctx", gpu.LastBody);
        Assert.Null(cpu.LastPath);
        // CPU seçildiğinde GPU sunucusu tanımlı olsa da kullanılmaz.
        Assert.Equal("cpu", (await speech.Transcribe(Wave(2), false, TestContext.Current.CancellationToken)).Compute);
    }

    [Fact]
    public async Task Unreachable_or_failing_gpu_server_falls_back_to_cpu()
    {
        using var cpu = new FakeWhisper("""{"text":"işlemcide çevrildi"}""");
        using var broken = new FakeWhisper("""{"error":"failed to process audio"}""");
        var closed = $"http://127.0.0.1:{FreePort()}";
        foreach (var gpu in new[] { closed, broken.Url })
        {
            var result = await new LocalSpeech(new() { WhisperEndpoint = cpu.Url, WhisperGpuEndpoint = gpu })
                .Transcribe(Wave(2), true, TestContext.Current.CancellationToken);
            Assert.Equal(new Transcript("işlemcide çevrildi", "cpu", true), result);
        }
    }

    // 16 kHz, tek kanal, 16 bit sessiz WAV.
    private static byte[] Wave(int seconds)
    {
        var data = seconds * 32000;
        var wave = new byte[44 + data];
        "RIFF"u8.CopyTo(wave);
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(4), (uint)(wave.Length - 8));
        "WAVEfmt "u8.CopyTo(wave.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(24), 16000);
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(28), 32000);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(32), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(34), 16);
        "data"u8.CopyTo(wave.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(40), (uint)data);
        return wave;
    }

    private static int FreePort()
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }

    // whisper-server yerine geçen küçük HTTP sunucusu: her isteğe aynı JSON'u döner.
    private sealed class FakeWhisper : IDisposable
    {
        private readonly HttpListener listener = new();
        public string Url { get; }
        public string? LastPath { get; private set; }
        public string LastBody { get; private set; } = "";

        public FakeWhisper(string response)
        {
            Url = $"http://127.0.0.1:{FreePort()}";
            listener.Prefixes.Add(Url + "/");
            listener.Start();
            _ = Task.Run(async () =>
            {
                while (listener.IsListening)
                {
                    HttpListenerContext context;
                    try { context = await listener.GetContextAsync(); } catch { return; }
                    using (var reader = new StreamReader(context.Request.InputStream, Encoding.Latin1)) LastBody = await reader.ReadToEndAsync();
                    LastPath = context.Request.Url?.AbsolutePath;
                    var bytes = Encoding.UTF8.GetBytes(response);
                    context.Response.ContentType = "application/json";
                    await context.Response.OutputStream.WriteAsync(bytes);
                    context.Response.Close();
                }
            });
        }

        public void Dispose() => listener.Close();
    }
}
