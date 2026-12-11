// Yapay zekâ katmanının ortak veri tipleri: istek, cevap, araç çağrısı ve rapor sonuçları.
using System.Text.Json;

namespace Demo.Api.AI;

public sealed record AiWarmRequest(string? Compute);
// Sohbet isteği. Compute: "cpu" veya "gpu" (yerel canlı sohbet). Think: düşünme modu.
// Commentary: kelime kuralıyla gelen rapor verisinin altına modelin kısa yorumu da yazılsın.
public sealed record AiChatRequest(string Message, string Language, Guid? ConversationId = null, bool Remember = false, string Agent = "reporting", string? Compute = null, bool Think = false, bool Commentary = false);
public sealed record AiSource(string Type, string Name, string Label, JsonElement Parameters, string ReportPath);
// Sohbet cevabı: metin, kullanılan kaynaklar, doğrulanmış veriler ve hangi işlemcinin kullanıldığı.
// Commentary: doğrulanmış yapay zekâ yorumu (yoksa null). CommentaryPending: yorum hâlâ yazılıyor (ara sonuç).
// Spoken: telefonda sesli okunacak kısa cümle (yalnız kelime kuralıyla cevaplanan sorularda).
public sealed record AiChatResponse(string Answer, string Language, DateTimeOffset GeneratedAtUtc, List<AiSource> Sources, string RequestId, Guid? ConversationId = null, Guid? ExecutionId = null, bool IsMock = false, string ResponseKind = "model", List<AiToolResult>? Facts = null, string? Compute = null, string? Commentary = null, bool CommentaryPending = false, string? Spoken = null);
// Hazır rakamdan anında cevap (/api/ai/quick). AsOf: rakamların hesaplandığı an; AgeSeconds: kaç saniye önce.
public sealed record AiQuickRequest(string Message, string Language = "tr");
public sealed record AiQuickResponse(string Answer, string Spoken, string Language, List<AiSource> Sources, List<AiToolResult> Facts,
    DateTimeOffset AsOf, int AgeSeconds, string ResponseKind = "snapshot");
public sealed record AiStatus(bool Enabled, bool Configured, bool Available, string Provider = "OpenAI", bool IsMock = false, int RetentionDays = 7, bool GpuInference = false, bool Cluster = false, bool Thinking = false);
public sealed record AiToolDefinition(string Name, string Description, string Schema, string Policy, string Label, string ReportPath, AiToolAccess Access = AiToolAccess.ReadOnly);
public sealed record AiToolCall(string Id, string Name, string Arguments);
public sealed record AiModelMessage(string Role, string Text, IReadOnlyList<AiToolCall>? Calls = null, string? CallId = null);
public sealed record AiModelTurn(string? Answer, string? Language, IReadOnlyList<AiToolCall> Calls, int? TotalTokens = null, string ResponseKind = "model");
// Tüm model sağlayıcılarının (Ollama, OpenAI, sahte) ortak arayüzü.
public interface IAiModelClient
{
    Task<AiModelTurn> Complete(IReadOnlyList<AiModelMessage> messages, IReadOnlyList<AiToolDefinition> tools, CancellationToken ct);
}
// Aşağıdakiler her rapor aracının döndürdüğü veri yapılarıdır.
public sealed record AiToolResult(string Source, DateTimeOffset GeneratedAtUtc, DateTimeOffset? StartDate,
    DateTimeOffset? EndDate, string Basis, string Currency, bool HasData, object Data);
public sealed record AiSales(decimal Sales, int CompletedOrders, decimal AverageOrderValue);
public sealed record AiSalesComparison(AiSales Current, AiSales? Previous, decimal? SalesChange, decimal? ChangePercent,
    DateTimeOffset? PreviousStart, DateTimeOffset? PreviousEnd, int ExcludedLegacyOrders);
public sealed record AiProduct(string Product, long QuantitySold, decimal SalesValue, int CompletedOrders, int CurrentStock);
public sealed record AiCustomer(string Customer, int CompletedOrders, decimal SalesValue, decimal AverageOrderValue);
public sealed record AiStock(string Product, int QuantityOnHand, int MinimumStockLevel, string StockStatus);
public sealed record AiInventoryOverview(int TotalProducts, int InStockProducts, int LowStockProducts, int OutOfStockProducts);
public sealed record AiPendingOrder(string OrderNumber, DateTimeOffset OrderDate, decimal TotalAmount);
public sealed record AiPendingOrders(int TotalPendingOrders, List<AiPendingOrder> Orders);
public sealed record AiDestinationOrder(string OrderNumber, string Status, DateTimeOffset OrderDate, decimal TotalAmount);
public sealed record AiDestinationOrders(string Destination, int TotalOrders, decimal TotalAmount, List<AiDestinationOrder> Orders);
public sealed record AiStockRisk(string Product, int QuantityOnHand, long RecentCompletedQuantity, decimal DailyAverage,
    decimal EstimatedDaysRemaining, int MinimumStockLevel = 0, int? TargetStock = null, int? SuggestedQuantity = null);

public sealed record AiExecutionStatus(Guid Id, string CorrelationId, string Provider, string Model, string Outcome, int ProviderCalls, int TotalTokens, long DurationMs, DateTimeOffset CreatedAt, List<AiToolStatus> Tools);
public sealed record AiToolStatus(string Name, string Outcome, long DurationMs, DateTimeOffset? StartedAt = null, DateTimeOffset? EndedAt = null);
