using CryptoManager.Net.Charts.OrderPanel;
using Microsoft.AspNetCore.Components;

namespace CryptoManager.Net.Charts.Components;

/// <summary>
/// Risk-rule configuration + live check list for the currently open OrderPanel - see
/// doc/Feature Orderpanel/README.md's "2. Regel-Board" section. Opened from OrderPanel's own "..." menu as a
/// dialog rather than shown as a permanent second column (the README's own two-column layout needs ~700px+
/// combined, too wide to insert as a third column between the chart and the watchlist without starving the
/// chart itself - a deliberate deviation from the original design, agreed with the user).
/// </summary>
public partial class RuleBoard
{
    [Parameter, EditorRequired]
    public RuleSet Rules { get; set; } = null!;

    [Parameter, EditorRequired]
    public OrderEvaluation Evaluation { get; set; } = null!;

    /// <summary>Raised after any rule change, so the parent OrderPanel recomputes its OrderEvaluation.</summary>
    [Parameter]
    public EventCallback RulesChanged { get; set; }

    /// <summary>Applies a check's Fix directly to the order draft - forwarded from OrderPanel so the "Beheben"
    /// button here can correct the SAME draft the panel is editing.</summary>
    [Parameter, EditorRequired]
    public EventCallback<OrderCheck> OnFixRequested { get; set; }

    /// <summary>Hobby ⇒ size field defaults to showing cost in USDT, Profi ⇒ Lots - purely a UI default (see
    /// README.md's "State": sizeUnit is null-derived from this unless the field's own unit button overrides
    /// it for the current order). Not part of RuleSet since it's a display preference, not a risk rule.</summary>
    [Parameter]
    public bool IsProLevel { get; set; }

    [Parameter]
    public EventCallback<bool> IsProLevelChanged { get; set; }

    private Task SetProLevel(bool isPro) => IsProLevelChanged.InvokeAsync(isPro);

    private async Task SetRequireSl(bool value)
    {
        Rules.RequireSl = value;
        await RulesChanged.InvokeAsync();
    }

    private async Task SetRiskPct(double value)
    {
        Rules.RiskPct = value;
        await RulesChanged.InvokeAsync();
    }

    private async Task SetSizeMode(SizeMode mode)
    {
        Rules.SizeMode = mode;
        await RulesChanged.InvokeAsync();
    }

    private async Task SetTargetMode(TargetMode mode)
    {
        Rules.MinTarget = Rules.MinTarget with { Mode = mode };
        await RulesChanged.InvokeAsync();
    }

    private async Task SetMinRr(double rr)
    {
        Rules.MinTarget = Rules.MinTarget with { Rr = rr };
        await RulesChanged.InvokeAsync();
    }

    private async Task SetMinProfitPct(double pct)
    {
        Rules.MinTarget = Rules.MinTarget with { Pct = pct };
        await RulesChanged.InvokeAsync();
    }

    private async Task SetMaxLeverage(double value)
    {
        Rules.MaxLeverage = value;
        await RulesChanged.InvokeAsync();
    }

    private Task FixCheck(OrderCheck check) => OnFixRequested.InvokeAsync(check);
}
