using CryptoManager.Net.Charts.OrderPanel;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace CryptoManager.Net.Charts.Components;

/// <summary>
/// Order entry panel shown between the chart and the watchlist (toggled from ChartToolbar's "Trade" button) -
/// see doc/Feature Orderpanel/README.md's "1. Order-Panel" section for the field-by-field spec. All math goes
/// through OrderCalculator; this component only formats values and wires up the unit-toggle/mock-instrument
/// UI state that isn't part of the pure calculation core.
///
/// The instrument/account are mocked here exactly as in the design prototype - wiring them to the chart's
/// actual selected symbol/live ticker and a real account balance is explicitly deferred (see
/// doc/Feature Orderpanel/PROMPTS.md's Prompt 4), since there's no trading backend to source real orders/
/// balances from yet.
/// </summary>
public partial class OrderPanel
{
    [Parameter]
    public EventCallback OnClose { get; set; }

    private readonly Instrument _instrument = new("ICPUSDT.P", Bid: 2.734, Ask: 2.735, Pip: 0.001, LotSize: 100, PriceDecimals: 3);
    private readonly Account _account = new(Balance: 100_000);
    private readonly RuleSet _rules = new();
    private readonly OrderDraft _draft = new() { SlPrice = 2.700, TpPrice = 2.81 };

    private bool _isProLevel;
    private bool _slShowAsPips;
    private bool _tpShowAsPips;
    private bool? _sizeUnitOverride;
    private bool _showRules;
    private string? _toast;

    private OrderEvaluation Evaluation => OrderCalculator.Evaluate(_draft, _rules, _instrument, _account);

    /// <summary>Null override = follow the Hobby/Profi default (see RuleBoard.razor.cs's own doc comment on
    /// why this lives here, not in RuleSet); the field's own unit button sets an explicit override for the
    /// current order.</summary>
    private bool SizeShowAsUsdt => _sizeUnitOverride ?? !_isProLevel;

    private string PriceFormat => "0." + new string('0', _instrument.PriceDecimals);

    private void SetSide(OrderSide side) => _draft.Side = side;

    private void SetOrderType(OrderPanelOrderType type)
    {
        _draft.OrderType = type;
        if (type != OrderPanelOrderType.Market && _draft.Price is null)
        {
            _draft.Price = Evaluation.Entry;
        }
    }

    private void SetSlPrice(double price) => _draft.SlPrice = price;

    private void SetSlPips(double pips)
    {
        var above = _draft.Side == OrderSide.Sell;
        _draft.SlPrice = OrderCalculator.PriceFromPips(Evaluation.Entry, pips, _instrument.Pip, above);
    }

    private void SetTpPrice(double price) => _draft.TpPrice = price;

    private void SetTpPips(double pips)
    {
        var above = _draft.Side == OrderSide.Buy;
        _draft.TpPrice = OrderCalculator.PriceFromPips(Evaluation.Entry, pips, _instrument.Pip, above);
    }

    private void ApplyTargetRule() => _draft.TpPrice = Evaluation.RequiredTp;

    private void ToggleSizeUnit() => _sizeUnitOverride = !SizeShowAsUsdt;

    /// <summary>Read-only (Evaluation.Lots) when RuleSet.SizeMode is Size - the field only accepts input when
    /// the user is the one driving position size (SizeMode.StopLoss).</summary>
    private double SizeDisplayValue
    {
        get
        {
            var lots = _rules.SizeMode == SizeMode.StopLoss ? _draft.Lots : Evaluation.Lots;
            return SizeShowAsUsdt ? OrderCalculator.CostFromLots(lots, Evaluation.Leverage, Evaluation.Entry, _instrument.LotSize) : lots;
        }
    }

    private void SetSizeInput(double value)
    {
        if (_rules.SizeMode != SizeMode.StopLoss)
        {
            return;
        }

        _draft.Lots = SizeShowAsUsdt
            ? OrderCalculator.LotsFromCost(value, Evaluation.Leverage, Evaluation.Entry, _instrument.LotSize)
            : value;
    }

    private void SetLeverage(double value) => _draft.Leverage = value;

    private void ApplyFix(OrderCheck check) => check.Fix?.Invoke(_draft);

    private void OpenRules() => _showRules = true;

    private void CloseRules() => _showRules = false;

    private async Task SubmitAsync()
    {
        var eval = Evaluation;
        if (eval.Blocked)
        {
            return;
        }

        var sideLabel = _draft.Side == OrderSide.Buy ? "Kaufen" : "Verkaufen";
        // No trading backend exists yet (see the class doc comment) - a toast-only stub is explicitly what
        // README.md itself calls for at this stage: "im Prototyp nur Text, im Produkt: echter Order-Call".
        _toast = $"Order gesendet: {sideLabel} {eval.Lots:0.##} Lots @ {eval.Entry.ToString(PriceFormat)}";
        StateHasChanged();

        await Task.Delay(3000);
        _toast = null;
        StateHasChanged();
    }

    private static string SideLabel(OrderSide side) => side == OrderSide.Buy ? "Kaufen" : "Verkaufen";

    private Color SideColor(OrderSide side) => side == OrderSide.Buy ? Color.Success : Color.Error;
}
