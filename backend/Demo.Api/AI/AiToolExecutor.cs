// Modelin istediği rapor aracını gerçekten çalıştıran yer. Model veritabanına doğrudan erişemez.
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Demo.Api.Contracts;
using Demo.Api.Data;
using Demo.Api.Errors;
using Demo.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Demo.Api.AI;

// Her çağrıda araç adı, parametreler ve kullanıcının güncel yetkisi denetlenir.
public sealed class AiToolExecutor(ReportingService reports, AppDbContext db, IAuthorizationService authorization, AiExecutionPolicy policy, Quality.QualityTelemetry? telemetry = null)
{
    // Oturum açıldıktan sonra kullanıcı pasifleştirilmiş veya rolü değişmiş olabilir; her seferinde yeniden bakılır.
    public async Task Recheck(ClaimsPrincipal principal, string policy, CancellationToken ct)
    {
        if (!Guid.TryParse(principal.FindFirstValue("sub"), out var id) || !int.TryParse(principal.FindFirstValue("sv"), out var version))
            throw new BusinessException("aiUnauthorized", 401);
        var user = await db.Users.AsNoTracking().Where(u => u.Id == id).Select(u => new { u.IsActive, u.SecurityVersion, u.Role }).SingleOrDefaultAsync(ct);
        if (user is null || !user.IsActive || user.SecurityVersion != version || principal.FindFirstValue("role") != user.Role.ToString())
            throw new BusinessException("aiUnauthorized", 401);
        if (!(await authorization.AuthorizeAsync(principal, null, policy)).Succeeded) throw new BusinessException("aiForbidden", 403);
    }
    private static string Name(string value) => value.Length > 120 ? value[..120] : value;
    // Quantities requested by orders still waiting for confirmation; they have not reduced stock yet.
    public async Task<Dictionary<string, long>> PendingDemand(ClaimsPrincipal principal, CancellationToken ct)
    {
        await Recheck(principal, AccessPolicies.BusinessRead, ct);
        var rows = await db.Set<Demo.Api.Domain.OrderItem>().AsNoTracking().Where(i => i.Order.Status == Demo.Api.Domain.OrderStatus.Pending)
            .GroupBy(i => i.Product.Name).Select(g => new { Product = g.Key, Quantity = g.Sum(i => (long)i.Quantity) }).ToListAsync(ct);
        return rows.GroupBy(r => Name(r.Product)).ToDictionary(g => g.Key, g => g.Sum(r => r.Quantity));
    }
    // Aracı izleme kaydıyla birlikte çalıştırır.
    public async Task<(AiToolResult Result, AiSource Source)> Execute(AiToolCall call, ClaimsPrincipal principal, CancellationToken ct)
    {
        var name = AiToolRegistry.All.Any(t => t.Name == call.Name) ? call.Name : "unregistered";
        using var span = telemetry?.Begin("tool", name);
        try { return await ExecuteCore(call, principal, ct); } catch (Exception error) { span?.Fail(error); throw; }
    }
    // Hazır rakamlar için: kullanıcı olmadan, sunucunun kendisi raporu hesaplar. Sonuç yalnızca yetkisi yeniden
    // denetlenmiş bir kullanıcıya gösterilir (bkz. AiSnapshotStore ve /api/ai/quick).
    public Task<(AiToolResult Result, AiSource Source)> Compute(AiToolCall call, CancellationToken ct) => ExecuteCore(call, null, ct);
    // Her "case" bir rapordur. Yeni bir rapor eklenecekse sorgusu buraya, tanımı AiToolRegistry'ye yazılır.
    private async Task<(AiToolResult Result, AiSource Source)> ExecuteCore(AiToolCall call, ClaimsPrincipal? principal, CancellationToken ct)
    {
        var tool = AiToolRegistry.Find(call.Name);
        policy.Demand(tool);
        var args = AiToolRegistry.Validate(tool, call.Arguments);
        try
        {
            if (principal is not null) await Recheck(principal, tool.Policy, ct);
            var filter = new ReportFilter { Start = args.StartDate, End = args.EndDate };
            object data;
            switch (tool.Name)
            {
                case "get_sales_summary":
                    var current = await reports.SalesMetrics(args.StartDate!.Value, args.EndDate!.Value, ct);
                    SalesMetrics? previous = null;
                    DateTimeOffset? previousStart = null;
                    DateTimeOffset? previousEnd = null;
                    if (args.ComparePrevious)
                    {
                        // Takvim dönemleri takvimle karşılaştırılır ("bu ay" -> geçen ayın aynı günleri); bkz. AiComparison.
                        var period = AiComparison.Previous(args.StartDate!.Value, args.EndDate!.Value);
                        previousStart = period.Start; previousEnd = period.End;
                        previous = await reports.SalesMetrics(period.Start, period.End, ct);
                    }
                    data = new AiSalesComparison(new(current.Sales, current.CompletedOrders, current.AverageOrderValue),
                        previous is null ? null : new(previous.Sales, previous.CompletedOrders, previous.AverageOrderValue),
                        previous is null ? null : current.Sales - previous.Sales,
                        previous is null || previous.Sales == 0 ? null : decimal.Round((current.Sales - previous.Sales) / previous.Sales * 100, 2),
                        previousStart, previousEnd, await reports.LegacyCompletedCount(ct));
                    break;
                case "get_top_products":
                    data = (await reports.Products(filter).Take(args.Limit).ToListAsync(ct)).Select(p => new AiProduct(Name(p.Product), p.QuantitySold, p.SalesValue, p.CompletedOrderCount, p.CurrentStock)).ToList(); break;
                case "get_top_customers":
                    data = (await reports.Customers(filter, true).Take(args.Limit).ToListAsync(ct)).Select(c => new AiCustomer(
                        "Customer-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(c.Id.ToString())))[..12], c.CompletedOrders, c.SalesValue, c.AverageOrderValue)).ToList(); break;
                case "get_order_status_summary": data = await reports.Statuses(filter, ct); break;
                case "get_low_stock_products":
                case "get_out_of_stock_products":
                    data = (await reports.Inventory(new() { StockStatus = tool.Name == "get_low_stock_products" ? "Low" : "Out", Sort = "quantityOnHand", Descending = false })
                        .Take(args.Limit).ToListAsync(ct)).Select(i => new AiStock(Name(i.Product), i.QuantityOnHand, i.MinimumStockLevel, i.StockStatus)).ToList(); break;
                case "get_inventory_overview":
                    var overview = await reports.InventoryOverview(ct);
                    data = new AiInventoryOverview(overview.TotalProducts, overview.InStockProducts, overview.LowStockProducts, overview.OutOfStockProducts); break;
                case "get_open_orders_by_destination":
                    var shipping = await reports.OpenOrdersByDestination(args.Destination!, args.Limit, ct);
                    data = new AiDestinationOrders(Name(args.Destination!), shipping.TotalOrders, shipping.TotalAmount,
                        shipping.Orders.Select(o => new AiDestinationOrder(Name(o.OrderNumber), o.Status.ToString(), o.OrderDate, o.TotalAmount)).ToList()); break;
                case "get_pending_orders":
                    var pending = await reports.PendingOrders(args.Limit, ct);
                    data = new AiPendingOrders(pending.TotalPendingOrders, pending.Orders.Select(o => new AiPendingOrder(Name(o.OrderNumber), o.OrderDate, o.TotalAmount)).ToList()); break;
                case "get_stock_risk":
                    data = (await reports.StockCoverage(filter, args.Limit, ct)).Select(r => {
                        var recommendation = Agents.InventoryAnalysisAgent.Calculate(
                            new InventoryReportRow(Guid.Empty,r.Product,"",r.QuantityOnHand,r.MinimumStockLevel,"",DateTimeOffset.UtcNow),
                            r.RecentCompletedQuantity,new(args.StartDate!.Value,args.EndDate!.Value));
                        return new AiStockRisk(Name(r.Product),r.QuantityOnHand,r.RecentCompletedQuantity,
                            decimal.Round(r.DailyAverage,4),decimal.Round(r.EstimatedDaysRemaining,2),r.MinimumStockLevel,
                            recommendation.TargetStock,recommendation.SuggestedQuantity);
                    }).ToList(); break;
                default: throw new BusinessException("aiUnknownTool");
            }
            var basis = tool.Name switch { "get_order_status_summary" => "OrderDate period; current statuses",
                "get_inventory_overview" or "get_pending_orders" or "get_open_orders_by_destination" or "get_low_stock_products" or "get_out_of_stock_products" => "Current snapshot",
                "get_stock_risk" => "CompletedAt historical demand; current stock; target=max(minimum+1,ceil(14*rounded_daily_demand)); replenishment=max(0,target-stock); policy suggestion, not forecast; zero-demand excluded",
                _ => "CompletedAt historical sales; legacy without CompletedAt excluded; any stock is current" };
            var hasData = data switch { AiSalesComparison s => s.Current.CompletedOrders > 0 || s.Previous?.CompletedOrders > 0,
                AiInventoryOverview i => i.TotalProducts > 0, AiPendingOrders p => p.TotalPendingOrders > 0, AiDestinationOrders d => d.TotalOrders > 0,
                List<StatusCount> statuses => statuses.Any(s => s.Count > 0), System.Collections.ICollection items => items.Count > 0, _ => false };
            return (new(tool.Name, DateTimeOffset.UtcNow, args.StartDate, args.EndDate, basis, "USD", hasData, data),
                new("report", tool.Name, tool.Label, JsonSerializer.SerializeToElement(args, AiAssistantService.Json), tool.ReportPath));
        }
        catch (BusinessException ex) when (ex.Code == "invalidReportFilters") { throw new BusinessException("aiInvalidArguments"); }
        catch (BusinessException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { throw new BusinessException("aiToolFailure", 503); }
    }
}
