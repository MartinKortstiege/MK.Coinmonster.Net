namespace CryptoManager.Net.Bots.Core;

/// <summary>
/// Trading rules of one perpetual contract, as far as the DCA planner/validator/backtester need them. Filled by the
/// host from whatever its exchange layer provides (CryptoClients.Net SharedApis in the app, <c>SymbolRules</c> of
/// <c>IChildTradingClient</c> on the server).
/// </summary>
/// <param name="TickSize">Price step. 0 or less means "unknown" - prices are then not rounded.</param>
/// <param name="QtyStep">Quantity step. 0 or less means "unknown" - quantities are then not rounded.</param>
/// <param name="MinQty">Minimum order quantity (base asset).</param>
/// <param name="MinNotional">Minimum order value (quote asset, quantity x price).</param>
/// <param name="MaxLeverage">Maximum leverage of the symbol, or null when the exchange does not report it (rule
/// V03 then becomes a "not checkable" warning instead of an error).</param>
/// <param name="MaintenanceMarginRate">Maintenance margin rate as a FRACTION (0.005 = 0.5 %), or null when the
/// exchange does not report it - see <see cref="EffectiveMaintenanceMarginRate"/>.</param>
/// <param name="MakerFeeRate">Maker fee as a FRACTION (0.0002 = 0.02 %).</param>
/// <param name="TakerFeeRate">Taker fee as a FRACTION (0.00055 = 0.055 %).</param>
public sealed record SymbolTradingRules(
    decimal TickSize,
    decimal QtyStep,
    decimal MinQty,
    decimal MinNotional,
    decimal? MaxLeverage,
    decimal? MaintenanceMarginRate,
    decimal MakerFeeRate,
    decimal TakerFeeRate)
{
    /// <summary>Used when the exchange does not report a maintenance margin rate - deliberately conservative
    /// (Bybit BTCUSDT's first risk tier is 0.5 %, many altcoins start at 1 % or more). Decided 2026-10-23,
    /// ARCHITEKTUR §12.1.</summary>
    public const decimal DefaultMaintenanceMarginRate = 0.01m;

    public decimal EffectiveMaintenanceMarginRate => MaintenanceMarginRate ?? DefaultMaintenanceMarginRate;
}
