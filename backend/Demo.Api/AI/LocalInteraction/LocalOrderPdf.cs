using System.Diagnostics;
using Demo.Api.AI.Knowledge;
using Demo.Api.Errors;

namespace Demo.Api.AI.LocalInteraction;

public sealed class LocalOrderPdf(IDocumentExtractor extractor, LocalInteractionOptions options)
{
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
        await File.WriteAllBytesAsync(pdf, bytes, ct);
        await LocalProcess.Run(options.PdfToPpmExecutable, ["-f", "1", "-l", "6", "-scale-to", "2200", "-png", pdf, prefix], null, ct);
        var images = Directory.GetFiles(Path.GetDirectoryName(prefix)!, "page-*.png").Order().ToArray();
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
}
