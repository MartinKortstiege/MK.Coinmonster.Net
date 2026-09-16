using CryptoManager.Net.Charts.OrderPanel;

namespace CryptoManager.Net.Charts.Abstractions;

/// <summary>What OrderPanel persists ACROSS APP RESTARTS - the user's risk rules (RuleSet) and which of the
/// four SL/TP field views they want to see (OrderPanelFieldVisibility - one shared setting for both SL and
/// TP, see its own doc comment). Explicitly NOT the per-symbol OrderDraft itself (SL/TP prices, size,
/// leverage, side) - that stays session-only, resetting to a fresh default the next time the app starts, by
/// explicit user request ("Regeln und Layout" persist, the pending order for a given coin does not).</summary>
public record OrderPanelSettingsSnapshot(RuleSet Rules, OrderPanelFieldVisibility FieldVisibility);

/// <summary>
/// Optional capability - same pattern as IChartSettingsStore. Inject as <c>IOrderPanelSettingsStore?</c> in
/// the host app's DI container; when not registered, OrderPanel just falls back to RuleSet's/
/// OrderPanelFieldVisibility's own defaults every time, exactly like before this existed.
/// </summary>
public interface IOrderPanelSettingsStore
{
    /// <summary>Returns null if nothing has been saved yet.</summary>
    Task<OrderPanelSettingsSnapshot?> LoadAsync();

    Task SaveAsync(OrderPanelSettingsSnapshot snapshot);
}
