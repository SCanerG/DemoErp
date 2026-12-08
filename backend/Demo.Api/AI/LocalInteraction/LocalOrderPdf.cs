// Sipariş PDF'inden metin okur; taranmış sayfalarda OCR kullanır.
using System.Diagnostics;
using Demo.Api.AI.Knowledge;
using Demo.Api.Errors;
using UglyToad.PdfPig;

namespace Demo.Api.AI.LocalInteraction;

public sealed class LocalOrderPdf(IDocumentExtractor extractor, LocalInteractionOptions options)
{
    // Önce PDF'in kendi metni denenir, yoksa görüntüden okunur.
    public async Task<(string Text, long OcrMilliseconds)> Read(byte[] bytes, CancellationToken ct)
    {
        IReadOnlyList<ExtractedSection> pages;
        try { pages = extractor.Extract(bytes, "order.pdf", ct, retainPdfLines: true); }
        catch (BusinessException ex) when (ex.Code == "knowledgeOcrRequired") { pages = []; }
        if (pages.Count > 5) throw new BusinessException("localPdfLimit");
        if (pages.Count > 0 && pages.All(page => !string.IsNullOrWhiteSpace(page.Text)))
            return (string.Join('\n', pages.Select(page => page.Text)), 0);

        var watch = Stopwatch.StartNew();
        using var scratch = new LocalScratch();
        var pdf = scratch.File("source.pdf");
        var prefix = scratch.File("page");
        if (LocalProcess.Exists(options.PdfToPpmExecutable)) {
            await File.WriteAllBytesAsync(pdf, bytes, ct);
            await LocalProcess.Run(options.PdfToPpmExecutable, ["-f", "1", "-l", "6", "-scale-to", "2200", "-png", pdf, prefix], null, ct);
        } else await ExtractScans(bytes, prefix, ct);
        var images = Directory.GetFiles(Path.GetDirectoryName(prefix)!, "page-*").Order().ToArray();
        if (images.Length is < 1 or > 5) throw new BusinessException("localPdfLimit");

        var text = new List<string>();
        foreach (var image in images) {
            var destination = Path.ChangeExtension(image, null);
            await LocalProcess.Run(options.TesseractExecutable, [image, destination, "-l", "tur+eng", "--psm", "6"], null, ct);
            var file = new FileInfo(destination + ".txt");
            if (!file.Exists || file.Length > 24000) throw new BusinessException("localPdfLimit");
            text.Add(await File.ReadAllTextAsync(file.FullName, ct));
        }
        return (string.Join('\n', text), watch.ElapsedMilliseconds);
    }

    // Without Poppler only plain scans are supported: every page must carry one decodable page image.
    // A page that mixes text or several images is refused instead of being read partially.
    internal static async Task ExtractScans(byte[] bytes, string prefix, CancellationToken ct)
    {
        using var document = PdfDocument.Open(bytes);
        if (document.NumberOfPages > 5) throw new BusinessException("localPdfLimit");
        foreach (var page in document.GetPages()) {
            var found = page.GetImages().Take(2).ToArray();
            if (found.Length != 1 || !string.IsNullOrWhiteSpace(page.Text)) throw new BusinessException("localToolUnavailable", 503);
            var raw = found[0].RawBytes.ToArray();
            if (raw.Length > 2 && raw[0] == 0xFF && raw[1] == 0xD8) await File.WriteAllBytesAsync($"{prefix}-{page.Number}.jpg", raw, ct);
            else if (found[0].TryGetPng(out var png)) await File.WriteAllBytesAsync($"{prefix}-{page.Number}.png", png, ct);
            else throw new BusinessException("localToolUnavailable", 503);
        }
    }
}
