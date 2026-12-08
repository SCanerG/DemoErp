// Yerel ses ve PDF okumanın testleri.
using System.Buffers.Binary;
using Demo.Api.AI.Agents;
using Demo.Api.AI.LocalInteraction;
using Demo.Api.Errors;
using Microsoft.AspNetCore.DataProtection;

namespace Demo.Api.Tests;

public sealed class LocalInteractionTests
{
    private const string Source = "REF: TEST-001. Customer: Sample Buyer. Product: Sample Carton. Quantity: 3. Unit price 38.50 USD.";
    private const string Valid = """{"reference":"TEST-001","customer":"Sample Buyer","currency":"USD","lines":[{"product":"Sample Carton","quantity":3,"unitPrice":38.50}]}""";

    [Fact]
    public void Extraction_accepts_literal_order_fields()
    {
        var order = DesktopOrderAssistant.Parse(Valid, Source);
        Assert.Equal("TEST-001", order.Reference);
        Assert.Equal(3, Assert.Single(order.Lines).Quantity);
    }

    [Fact]
    public void Omitted_currency_uses_only_one_explicit_document_code()
    {
        var response = Valid.Replace("\"currency\":\"USD\",", "");
        Assert.Equal("USD", DesktopOrderAssistant.Parse(response, Source).Currency);
        Assert.Equal("localOrderFields", Assert.Throws<BusinessException>(() => DesktopOrderAssistant.Parse(response, Source + " EUR")).Code);
    }

    [Theory]
    [InlineData("\"quantity\":3", "\"quantity\":0")]
    [InlineData("\"quantity\":3", "\"quantity\":9")]
    [InlineData("\"quantity\":3", "\"quantity\":3,\"quantity\":9")]
    [InlineData("\"unitPrice\":38.50", "\"unitPrice\":38.50,\"action\":\"save now\"")]
    [InlineData("Sample Carton", "Invented product")]
    [InlineData("\"currency\":\"USD\"", "\"currency\":\"\"")]
    public void Extraction_rejects_unsupported_or_unverified_fields(string oldValue, string replacement)
    {
        var error = Assert.Throws<BusinessException>(() => DesktopOrderAssistant.Parse(Valid.Replace(oldValue, replacement), Source));
        Assert.Equal("localOrderFields", error.Code);
    }

    [Fact]
    public void Protected_approval_is_bound_to_one_user()
    {
        var tickets = new OrderIntakeTickets(new EphemeralDataProtectionProvider());
        var owner = Guid.NewGuid();
        var proof = new OrderIntakeProof(owner, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), [new(Guid.NewGuid(), 3, 1m)]);
        var ticket = tickets.Create(proof);
        Assert.Equal(proof.ReferenceKey, tickets.Read(ticket, owner).ReferenceKey);
        Assert.Equal(proof.Lines, tickets.Read(ticket, owner).Lines);
        Assert.Equal("localOrderApproval", Assert.Throws<BusinessException>(() => tickets.Read(ticket, Guid.NewGuid())).Code);
        Assert.Equal("localOrderApproval", Assert.Throws<BusinessException>(() => tickets.Read("not-a-ticket", owner)).Code);
    }

    [Fact]
    public void Audio_upload_accepts_only_bounded_mono_pcm()
    {
        var wave = new byte[3244];
        "RIFF"u8.CopyTo(wave);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(4), wave.Length - 8);
        "WAVEfmt "u8.CopyTo(wave.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(24), 16000);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(28), 32000);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(32), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(34), 16);
        "data"u8.CopyTo(wave.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(40), wave.Length - 44);
        LocalSpeech.ValidateWave(wave);
        wave[22] = 2;
        Assert.Equal("localAudioFormat", Assert.Throws<BusinessException>(() => LocalSpeech.ValidateWave(wave)).Code);
    }

    [Theory]
    [InlineData("Bu PDF'teki siparişi incele ve ERP'ye gir.", true)]
    [InlineData("Yüklediğim belge siparişini hazırla", true)]
    [InlineData("Siparişleri analiz et", false)]
    [InlineData("evet", false)]
    [InlineData("evet, kaydet", false)]
    public void Desktop_intent_needs_a_document_and_an_order(string message, bool expected) =>
        Assert.Equal(expected, AgentRouting.DesktopOrder(message));

    [Fact]
    public async Task Scanned_page_image_is_extracted_without_Poppler()
    {
        var folder = Directory.CreateTempSubdirectory("demoerp-test-");
        try {
            await LocalOrderPdf.ExtractScans(await File.ReadAllBytesAsync(Fixture("scan"), TestContext.Current.CancellationToken), Path.Combine(folder.FullName, "page"), TestContext.Current.CancellationToken);
            Assert.True(Assert.Single(folder.GetFiles()).Length > 1000);
            var refused = await Assert.ThrowsAsync<BusinessException>(async () => await LocalOrderPdf.ExtractScans(
                await File.ReadAllBytesAsync(Fixture("single"), TestContext.Current.CancellationToken), Path.Combine(folder.FullName, "text"), TestContext.Current.CancellationToken));
            Assert.Equal("localToolUnavailable", refused.Code);
        } finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void Windows_voice_is_off_unless_configured()
    {
        Assert.False(((ITextToSpeechProvider)new LocalSpeech(new())).Ready);
        Assert.False(((ITextToSpeechProvider)new LocalSpeech(new() { WindowsVoice = " " })).Ready);
        Assert.Equal(OperatingSystem.IsWindows(), ((ITextToSpeechProvider)new LocalSpeech(new() { WindowsVoice = "Microsoft Tolga" })).Ready);
    }

    [Fact]
    public async Task Live_Windows_Turkish_voice_produces_speech()
    {
        var voice = Environment.GetEnvironmentVariable("LOCAL_WINDOWS_VOICE");
        Assert.SkipUnless(OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(voice), "Opt in with LOCAL_WINDOWS_VOICE.");
        var speech = new LocalSpeech(new() { WindowsVoice = voice });
        var wave = await speech.Synthesize("Sipariş toplamı 115,50 dolar. Şu ürün: Çift Oluklu Koli. Kaydetmeden önce inceleyin.",
            TestContext.Current.CancellationToken);
        Assert.True(wave.AsSpan().StartsWith("RIFF"u8));
        Assert.True(wave.Length > 40_000);
        var missing = await Assert.ThrowsAsync<BusinessException>(async () =>
            await new LocalSpeech(new() { WindowsVoice = "No Such Voice" }).Synthesize("Merhaba", TestContext.Current.CancellationToken));
        Assert.Equal("localToolFailed", missing.Code);
    }

    private static string Fixture(string name)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent) {
            var path = Path.Combine(directory.FullName, "frontend", "tests", "fixtures", "orders", name + ".pdf");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException(name);
    }
}
