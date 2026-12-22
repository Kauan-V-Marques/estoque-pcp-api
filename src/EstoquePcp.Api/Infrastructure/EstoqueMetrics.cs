using System.Diagnostics.Metrics;
using EstoquePcp.Api.Domain;

namespace EstoquePcp.Api.Infrastructure;

/// <summary>
/// Métricas de negócio (System.Diagnostics.Metrics), exportadas via OpenTelemetry quando há um coletor
/// configurado e visíveis localmente com <c>dotnet-counters monitor --counters EstoquePcp.Api</c>.
/// </summary>
public sealed class EstoqueMetrics
{
    public const string MeterName = "EstoquePcp.Api";

    private readonly Counter<long> _movements;
    private readonly Counter<long> _ordersCompleted;
    private readonly Counter<long> _ordersBlocked;
    private readonly Histogram<double> _orderMaterialCost;

    public EstoqueMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _movements = meter.CreateCounter<long>(
            "estoque.stock.movements", unit: "{movement}", description: "Stock movements registered, by type and origin.");
        _ordersCompleted = meter.CreateCounter<long>(
            "estoque.production_orders.completed", unit: "{order}", description: "Production orders completed.");
        _ordersBlocked = meter.CreateCounter<long>(
            "estoque.production_orders.blocked", unit: "{order}", description: "Completions refused for lack of raw material.");
        _orderMaterialCost = meter.CreateHistogram<double>(
            "estoque.production_orders.material_cost", unit: "BRL", description: "Material cost of completed production orders.");
    }

    public void MovementRegistered(MovementType type, string origin, int count = 1) =>
        _movements.Add(count,
            new KeyValuePair<string, object?>("type", EnumText.ToText(type)),
            new KeyValuePair<string, object?>("origin", origin));

    public void OrderCompleted(decimal materialCost)
    {
        _ordersCompleted.Add(1);
        _orderMaterialCost.Record((double)materialCost);
    }

    public void OrderBlockedByShortage() => _ordersBlocked.Add(1);
}
