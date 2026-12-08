// Yerel canlı sohbette isteğin işlemcide mi ekran kartında mı çalışacağını istek boyunca taşır.
namespace Demo.Api.AI;

// Which processor a local model request may use, chosen per request on the Live chat page.
// "cpu" keeps the request off the graphics card; "gpu" sends it to the GPU-capable Ollama when one is configured.
// Kullanıcının seçimi ve ekran kartı kullanılamayıp işlemciye düşülüp düşülmediği.
public sealed class ComputeChoice(string requested)
{
    public string Requested { get; } = requested;
    // Set when the graphics-card Ollama failed and the request was answered on the processor instead.
    public bool FellBack { get; set; }
    public string Used => FellBack ? "cpu" : Requested;
}

public static class OllamaCompute
{
    // A shared object, so a fallback recorded deep in the model client is visible to the request that started it.
    private static readonly AsyncLocal<ComputeChoice?> current = new();
    public static ComputeChoice? Choice => current.Value;
    public static string? Current { get => current.Value?.Requested; set => current.Value = value is "cpu" or "gpu" ? new ComputeChoice(value) : null; }

    // Only these exact addresses: the Windows Ollama reached through Docker Desktop, or a loopback forward to it.
    // No user-supplied host, credentials or path is accepted, like the main endpoint rule.
    // Güvenlik: ekran kartı Ollama adresi olarak yalnızca izin verilen yerel adresler kabul edilir.
    public static bool IsGpuEndpoint(string? value) => value is "http://host.docker.internal:11434" or "http://127.0.0.1:11435";
}
