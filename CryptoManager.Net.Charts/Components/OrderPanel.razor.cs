using CryptoManager.Net.Charts.Abstractions;
using CryptoManager.Net.Charts.OrderPanel;
using CryptoManager.Net.Trading.Abstractions;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace CryptoManager.Net.Charts.Components;

/// <summary>
/// Order entry panel shown between the chart and the watchlist (toggled from ChartToolbar's "Trade" button) -
/// see doc/Feature Orderpanel/README.md's "1. Order-Panel" section for the field-by-field spec. All math goes
/// through OrderCalculator; this component only formats values and wires up the unit-toggle/instrument/
/// balance UI state that isn't part of the pure calculation core.
///
/// <see cref="TradingClient"/>/<see cref="Symbol"/> are both optional - a host with neither (or an older
/// caller not yet updated) sees exactly the design prototype's own mocked instrument/account and a
/// toast-only Submit, same as before this was wired up. Once <see cref="Symbol"/> is supplied, the
/// instrument's Symbol/Bid/Ask/PriceDecimals are derived from it - Bid/Ask are only an APPROXIMATED spread
/// around the last trade price (no real order-book/ticker feed exists yet, see
/// doc/Architeture/CoinMonsterMaui-Trading-Modes.md's point 4, "Marktdaten-Abstraktion", explicitly
/// deferred), and LotSize defaults to 1 (crypto exchanges have no MT4/5-style lot-size concept the way the
/// design prototype's own mock implied - "1 Lot" here is 1 unit of the base asset until that same point 4
/// supplies real per-symbol tick/lot rules). Once <see cref="TradingClient"/> is supplied, Submit places a
/// REAL futures order - <see cref="ITradingClient.SupportsFuturesOrders"/> gates this (false in ServerAccount
/// mode today, see ITradingClient's own doc comment for why) rather than silently mis-routing a leveraged
/// order through the server's Spot-only endpoint.
///
/// <b>Feld-Logik (alle Felder sind editierbar, keines ist dauerhaft gesperrt):</b> jede Bearbeitung eines
/// Felds legt fest, welche zwei Grössen aus RuleSet.SizeMode gerade abgeleitet werden - das ist exakt der
/// bereits vorhandene OrderCalculator-Mechanismus (SizeMode.StopLoss: Positionsgrösse ist Eingabe, SL/TP
/// werden daraus abgeleitet; SizeMode.Size: SL ist Eingabe, Positionsgrösse wird daraus abgeleitet), nur
/// dass hier automatisch dorthin gewechselt wird statt über einen RuleBoard-Schalter:
/// <list type="bullet">
/// <item>Positionsgrösse bearbeiten -&gt; SizeMode.StopLoss, danach TP per Regel neu gesetzt (RequiredTp)
/// - "Positionsgrösse anpassen setzt SL und TP".</item>
/// <item>SL Preis/Pips bearbeiten -&gt; SizeMode.Size - die Positionsgrösse wird ab jetzt bei jeder
/// weiteren SL-Preis-Änderung automatisch aus RiskPct/SL-Distanz neu berechnet (schrumpft, wenn der SL
/// weiter weg rutscht) - "automatisch verkleinert". Verstösst das Ergebnis gegen eine andere Regel (Margin
/// &gt; Guthaben, Hebel &gt; Maximum, SL auf falscher Seite), blockiert OrderCalculator die Order ganz normal
/// über die bestehenden Checks - der SL selbst wird dabei nie automatisch verändert (er ist in diesem Modus
/// schon immer rein nutzergesteuert), das erfüllt "SL wird danach nicht mehr verändert" ohne eigene
/// Zusatzlogik.</item>
/// <item>SL Betrag/Konto % bearbeiten -&gt; ändert RuleSet.RiskPct direkt (das SIND diese beiden Werte, nur
/// in anderen Einheiten) - wirkt in JEDEM SizeMode korrekt: bei StopLoss verschiebt sich der abgeleitete SL,
/// bei Size verändert sich die abgeleitete Positionsgrösse, ohne dass diese Felder selbst zwischen den
/// Modi umschalten müssten.</item>
/// <item>TP Preis/Pips/Betrag/Konto % bearbeiten -&gt; lösen alle nur nach TpPrice auf (TP steuert nie SL
/// oder Positionsgrösse, unverändert zum bisherigen Verhalten).</item>
/// </list>
///
/// <b>SL/TP an-/ausschalten:</b> <see cref="_slEnabled"/>/<see cref="_tpEnabled"/> sind rein UI-seitige
/// Schalter (pro Symbol, siehe unten) - sie deaktivieren nur die jeweiligen Eingabefelder. OrderCalculator
/// selbst kennt kein "kein SL"/"kein TP" (SlPrice/TpPrice bleiben ganz normale doubles) - die zuletzt
/// gesetzten Werte fliessen unverändert weiter in die Berechnung/Checks ein, auch wenn die Felder gerade
/// ausgegraut sind. Wer wirklich ohne Stop Loss handeln will, schaltet zusätzlich RuleSet.RequireSl aus
/// (Regel-Dialog) - das ist die Regel, die das tatsächlich zulässt/blockiert.
///
/// <b>Zustand pro Coin vs. dauerhaft:</b> Zwei unterschiedliche Lebensdauern, bewusst getrennt:
/// <list type="bullet">
/// <item>OrderDraft (SL/TP-Preise, Grösse, Hebel, Seite, SL/TP an/aus) - pro Symbol in einer statischen
/// (App-Prozess-weiten) Map, NICHT persistiert. Coin wechseln und zurück -&gt; gleiche Werte; App neu
/// starten -&gt; zurück auf die Defaults. "Static" ist hier sicher (kein Mehrbenutzer-Kontext wie bei
/// CryptoManager.Net.UI's WASM-Sessions - ein MAUI-Prozess ist immer genau ein Nutzer), erfüllt aber genau
/// die gewünschte Lebensdauer - das Panel selbst wird beim Schliessen/Öffnen (ChartToolbar's "Trade"-Button
/// togglet <c>_settings.ShowOrderPanel</c>) disposed/neu erstellt und würde die Eingaben sonst jedes Mal
/// verlieren.</item>
/// <item>RuleSet (Risiko-Regeln) und OrderPanelFieldVisibility (welche der vier SL/TP-Felder sichtbar sind, gemeinsam für SL+TP) -
/// EIN gemeinsamer Zustand für die ganze App, über <see cref="SettingsStore"/> in AppConfiguration
/// persistiert (siehe IOrderPanelSettingsStore) und überlebt einen Neustart. Das sind bewusst persönliche
/// Voreinstellungen, keine Eigenschaft einer einzelnen Order.</item>
/// </list>
/// </summary>
public partial class OrderPanel : IDisposable
{
    [Parameter]
    public EventCallback OnClose { get; set; }

    /// <summary>Optional - null shows the design prototype's own mocked instrument/account and a
    /// toast-only Submit stub (matches this component's pre-wiring behavior for any host that hasn't passed
    /// one yet, e.g. an older TradingChartPage caller).</summary>
    [Parameter]
    public ITradingClient? TradingClient { get; set; }

    /// <summary>Optional - the currently selected watchlist row, used to derive a real Instrument (symbol,
    /// approximate bid/ask, price decimals) instead of the mocked "ICPUSDT.P" prototype instrument. Null
    /// falls back to that mock, same as <see cref="TradingClient"/> being null.</summary>
    [Parameter]
    public WatchlistItem? Symbol { get; set; }

    /// <summary>Optional - persists RuleSet/OrderPanelFieldVisibility across app restarts (see class doc
    /// comment's "Zustand pro Coin vs. dauerhaft" section). Null keeps this session's edits in memory only,
    /// same graceful-fallback shape as TradingChartPage's own SettingsStore.</summary>
    [Parameter]
    public IOrderPanelSettingsStore? SettingsStore { get; set; }

    /// <summary>Optional - lets the host draw the current SL/TP as lines on the chart (see
    /// OrderPanelLevels' own doc comment). Raised after every render (OnAfterRenderAsync), so it always
    /// reflects the latest SL/TP price, on/off state and risk amount without needing every single mutating
    /// method here to remember to call it individually. Null shows "no host wired up" the same way
    /// TradingClient/Symbol being null does - the host just doesn't draw anything.</summary>
    [Parameter]
    public EventCallback<OrderPanelLevels?> LevelsChanged { get; set; }

    private static readonly Instrument MockInstrument = new("ICPUSDT.P", Bid: 2.734, Ask: 2.735, Pip: 0.001, LotSize: 100, PriceDecimals: 3);

    /// <summary>One order-in-progress per symbol - see class doc comment. SlEnabled/TpEnabled default true
    /// (both fields active for a never-before-seen coin).</summary>
    private class SymbolDraftState
    {
        public OrderDraft Draft { get; init; } = new();
        public bool SlEnabled { get; set; } = true;
        public bool TpEnabled { get; set; } = true;
    }

    /// <summary>Per-symbol draft cache - see class doc comment for why this is static rather than an
    /// instance field. Keyed by Instrument.Symbol (the mock's own "ICPUSDT.P" id doubles as the key when no
    /// real Symbol parameter is supplied, so that case still round-trips consistently too).</summary>
    private static readonly Dictionary<string, SymbolDraftState> _stateBySymbol = new();

    private string? _currentSymbolKey;
    private Instrument _instrument = MockInstrument;
    private Account _account = new(Balance: 100_000);

    /// <summary>Shared across every symbol, loaded once from SettingsStore (see OnInitializedAsync) -
    /// NOT part of SymbolDraftState. See class doc comment.</summary>
    private RuleSet _rules = new();

    private OrderPanelFieldVisibility _fieldVisibility = new();
    private SymbolDraftState _state = new();
    private OrderDraft _draft => _state.Draft;
    private bool _slEnabled => _state.SlEnabled;
    private bool _tpEnabled => _state.TpEnabled;

    private bool _isProLevel;
    private bool? _sizeUnitOverride;
    private bool _showRules;
    private bool _submitting;
    private string? _toast;
    private bool _disposed;
    private CancellationTokenSource? _balanceCts;

    private OrderEvaluation Evaluation => OrderCalculator.Evaluate(_draft, _rules, _instrument, _account);

    /// <summary>True when a TradingClient is connected but it's the ServerAccount-mode one, which can't open
    /// a new leveraged position today (see ITradingClient.SupportsFuturesOrders's own doc comment) - Submit
    /// is disabled with an explanatory alert instead of silently failing per-click.</summary>
    private bool FuturesUnsupported => TradingClient != null && !TradingClient.SupportsFuturesOrders;

    /// <summary>Null override = follow the Hobby/Profi default (see RuleBoard.razor.cs's own doc comment on
    /// why this lives here, not in RuleSet); the field's own unit button sets an explicit override for the
    /// current order.</summary>
    private bool SizeShowAsUsdt => _sizeUnitOverride ?? !_isProLevel;

    private string PriceFormat => "0." + new string('0', _instrument.PriceDecimals);

    /// <summary>Pips are always a whole count (OrderEvaluation.SlPips/TpPips are int) - never show decimals
    /// there regardless of the instrument's own price precision.</summary>
    private const string PipsFormat = "0";

    /// <summary>Dollar/quote-currency amounts (Betrag, Kosten/Ergebnis-Block) - fixed at 2 decimals like any
    /// currency amount, independent of the instrument's own price magnitude (unlike PriceFormat/
    /// SizeFormat, which scale with it - see their own doc comments for why those two need to).</summary>
    private const string MoneyFormat = "0.00";

    /// <summary>Positionsgrösse in Lots/base-asset units needs the OPPOSITE decimal-count scaling from
    /// PriceFormat: an expensive instrument (BTC ~70000) needs several decimals to express a meaningful
    /// position (0.0013 BTC), while a cheap one (a sub-cent coin) naturally trades in large whole-ish
    /// quantities where decimals add only noise. Derived directly from the already-computed
    /// Instrument.PriceDecimals bucket (see UpdateInstrumentFromSymbol/DecimalsFor) rather than
    /// recalculating a separate magnitude split, so the two scales can never disagree for the same
    /// instrument.</summary>
    private string QuantityFormat => "0." + new string('0', QuantityDecimalsFor(_instrument.PriceDecimals));

    private string SizeFormat => SizeShowAsUsdt ? MoneyFormat : QuantityFormat;

    private static int QuantityDecimalsFor(int priceDecimals) => priceDecimals switch
    {
        <= 2 => 5, // price >= 100 (e.g. BTC)
        4 => 2,    // price 0.1 - 100
        5 => 1,    // price 0.01 - 0.1
        _ => 0,    // price < 0.01 - already trades in large whole-ish quantities
    };

    protected override async Task OnInitializedAsync()
    {
        if (SettingsStore == null)
        {
            return;
        }

        var snapshot = await SettingsStore.LoadAsync();
        if (snapshot == null)
        {
            return;
        }

        // Defensive against an older on-disk AppSettings.json saved before OrderPanelFieldVisibility
        // existed (or any future field rename) - System.Text.Json leaves a missing/renamed reference-type
        // property as null rather than throwing, which crashed the whole panel here (NullReferenceException
        // in OnParametersSet's _fieldVisibility.ShowPrice checks) instead of just falling back to the
        // already-initialized default.
        _rules = snapshot.Rules ?? _rules;
        _fieldVisibility = snapshot.FieldVisibility ?? _fieldVisibility;
    }

    protected override void OnParametersSet()
    {
        UpdateInstrumentFromSymbol();
        SwitchToSymbolState();

        // OnParametersSet fires on EVERY parent render (Blazor doesn't diff parameter values on its own),
        // and TradingChartPage re-renders often just from its own ticker/watchlist polling - unconditionally
        // calling RefreshBalance() here cancelled and restarted the in-flight balance HTTP call on every one
        // of those, confirmed live as a burst of TaskCanceledException in the debug output even though
        // LoadBalanceAsync already catches and ignores that cancellation. Only actually refresh when the
        // symbol or the trading client instance genuinely changed - both real reasons the balance could
        // legitimately be different (a new quote asset, or a reconnect/mode switch).
        if (_instrument.Symbol == _lastBalanceRefreshSymbolKey && ReferenceEquals(TradingClient, _lastBalanceRefreshClient))
        {
            return;
        }

        _lastBalanceRefreshSymbolKey = _instrument.Symbol;
        _lastBalanceRefreshClient = TradingClient;
        RefreshBalance();
    }

    private string? _lastBalanceRefreshSymbolKey;
    private ITradingClient? _lastBalanceRefreshClient;

    /// <summary>The last OrderPanelLevels actually sent to the host - see OnAfterRenderAsync's own doc
    /// comment for why comparing against this (a plain record equality check) is essential, not just an
    /// optimization.</summary>
    private OrderPanelLevels? _lastNotifiedLevels;

    /// <summary>Notifies the host of the current SL/TP levels after every render - simpler and more
    /// reliable than calling this individually from every method that can affect SlPrice/TpPrice/SlEnabled/
    /// TpEnabled/the risk amounts (there are many: SetSlPrice, SetSlPips, SetSlRiskMoney/Percent, SetTpPrice,
    /// SetTpPips, SetTpMoney/Percent, SetSizeInput, ToggleSl/Tp, ApplyTargetRule, ApplyFix, ResetToDefault,
    /// switching symbol...).
    ///
    /// The equality check against <see cref="_lastNotifiedLevels"/> is NOT just an optimization - without
    /// it this was a genuine infinite render loop, reproduced live (thousands of TaskCanceledException per
    /// second, chart stuck loading): TradingChartPage's LevelsChanged handler is an EventCallback, and
    /// Blazor re-renders the component that OWNS an EventCallback delegate after invoking it, same as after
    /// any of its own event handlers - so notifying TradingChartPage here caused ITS re-render, which
    /// cascades back down to THIS component's own OnParametersSet (RefreshBalance included - the
    /// CancellationTokenSource cancel-and-restart there is exactly what was flooding the log), which
    /// renders again, which calls this method again, notifying again... forever. Only invoking the callback
    /// when the computed levels actually differ from last time breaks that cycle: once nothing has changed,
    /// this becomes a no-op, TradingChartPage never re-renders as a result, and the cascade has nothing left
    /// to feed on.</summary>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_disposed)
        {
            return;
        }

        var eval = Evaluation;
        var levels = new OrderPanelLevels(
            _instrument.Symbol,
            _slEnabled, eval.SlPrice, eval.LossAmount,
            _tpEnabled, _draft.TpPrice, eval.Gain);

        if (levels == _lastNotifiedLevels)
        {
            return;
        }

        _lastNotifiedLevels = levels;
        await LevelsChanged.InvokeAsync(levels);
    }

    /// <summary>Persists the CURRENT RuleSet/OrderPanelFieldVisibility - called after every rule/layout edit.
    /// Fire-and-forget (same "don't block the UI on a settings write" reasoning as AppConfiguration.SaveAsync's
    /// own callers elsewhere in this app) - a failed save just means the next edit tries again with the
    /// latest values, nothing is lost beyond that single write.</summary>
    private void SaveSettings()
    {
        if (SettingsStore == null)
        {
            return;
        }

        _ = SettingsStore.SaveAsync(new OrderPanelSettingsSnapshot(_rules, _fieldVisibility));
    }

    /// <summary>Swaps in the cached OrderDraft/enabled-flags for the now-current Instrument.Symbol, creating
    /// sensible defaults on first visit - see class doc comment. A no-op when the symbol hasn't actually
    /// changed since the last render.</summary>
    private void SwitchToSymbolState()
    {
        var key = _instrument.Symbol;
        if (key == _currentSymbolKey)
        {
            return;
        }

        _currentSymbolKey = key;
        if (!_stateBySymbol.TryGetValue(key, out var state))
        {
            state = CreateDefaultState(_instrument, _rules, _account);
            _stateBySymbol[key] = state;
        }

        _state = state;
    }

    /// <summary>The small "X" next to Submit - discards every edit made to the CURRENT symbol's draft
    /// (SL/TP/size/leverage/side, SL/TP an-/aus) and reseeds it exactly like a never-before-seen coin, without
    /// affecting any other symbol's remembered state or the shared RuleSet/field layout.</summary>
    private void ResetToDefault()
    {
        var state = CreateDefaultState(_instrument, _rules, _account);
        _stateBySymbol[_instrument.Symbol] = state;
        _state = state;
    }

    /// <summary>A generic "1% away" starting Stop Loss (SizeMode.Size, RuleSet's own already-existing
    /// default) - deliberately NOT the design prototype's hardcoded absolute prices (2.700/2.81), which only
    /// made sense for the mock's own ~2.73 instrument and would be nonsensical for a real symbol at any
    /// other price magnitude (e.g. BTC at 70000+). Position size/leverage then fall out of
    /// OrderCalculator's own SizeMode.Size formula (Lots = riskAmount/slDist), so the default risked amount
    /// always matches RuleSet.RiskPct regardless of the instrument's price level. Takes the shared RuleSet
    /// (not a fresh one) so a new coin's default TP already reflects the user's own persisted MinTarget rule.
    ///
    /// Also seeds <see cref="OrderDraft.Lots"/> from that same 1%-risk distance (riskAmount/slDist), not just
    /// SlPrice/TpPrice - a real bug otherwise: whenever RuleSet.SizeMode is StopLoss (Lots authoritative,
    /// SL/TP derived FROM it), a freshly-seen symbol's Lots stayed at OrderDraft's raw default of 0, which
    /// OrderCalculator.Evaluate then turns into a zero SL distance (slDist = riskAmount/units with units=0 ->
    /// 0), i.e. SL Pips/Betrag/Konto % all showing 0 and SL Preis collapsing onto the entry price - until the
    /// user directly edited a SL field, which force-switches SizeMode back to Size (see SetSlPrice/SetSlPips).
    /// Computing Lots here the same way OrderCalculator itself would (not duplicating a different formula)
    /// keeps the default self-consistent under EITHER SizeMode.</summary>
    private static SymbolDraftState CreateDefaultState(Instrument instrument, RuleSet rules, Account account)
    {
        var draft = new OrderDraft();

        var entry = draft.Side == OrderSide.Buy ? instrument.Ask : instrument.Bid;
        const double defaultSlDistancePct = 0.01;
        var slDist = entry * defaultSlDistancePct;
        draft.SlPrice = draft.Side == OrderSide.Buy ? entry - slDist : entry + slDist;
        draft.TpPrice = rules.MinTarget.Mode == TargetMode.RiskReward
            ? (draft.Side == OrderSide.Buy ? entry + slDist * rules.MinTarget.Rr : entry - slDist * rules.MinTarget.Rr)
            : entry * (1 + (draft.Side == OrderSide.Buy ? 1 : -1) * rules.MinTarget.Pct / 100.0);

        var riskAmount = account.Balance * rules.RiskPct / 100.0;
        var units = slDist > 0 ? riskAmount / slDist : 0;
        draft.Lots = instrument.LotSize > 0 ? units / instrument.LotSize : 0;

        return new SymbolDraftState { Draft = draft };
    }

    private void UpdateInstrumentFromSymbol()
    {
        if (Symbol == null || Symbol.LastPrice <= 0)
        {
            _instrument = MockInstrument;
            return;
        }

        var last = Symbol.LastPrice;
        var decimals = DecimalsFor(last);
        var pip = (double)(1m / Pow10(decimals));
        var spread = (double)last * 0.0005; // approximate 0.05% spread - see class doc comment
        _instrument = new Instrument(Symbol.Symbol, Bid: (double)last - spread / 2, Ask: (double)last + spread / 2, Pip: pip, LotSize: 1, PriceDecimals: decimals);
    }

    // Same magnitude buckets as Components/PriceFormat.Price, for consistency with what the watchlist itself
    // already shows for this symbol.
    private static int DecimalsFor(decimal value) => Math.Abs(value) switch
    {
        >= 100m => 2,
        >= 0.1m => 4,
        >= 0.01m => 5,
        >= 0.0001m => 6,
        _ => 8,
    };

    private static decimal Pow10(int exponent)
    {
        decimal result = 1;
        for (var i = 0; i < exponent; i++)
        {
            result *= 10;
        }

        return result;
    }

    private void RefreshBalance()
    {
        _balanceCts?.Cancel();
        if (TradingClient == null)
        {
            _account = new Account(Balance: 100_000);
            return;
        }

        var cts = new CancellationTokenSource();
        _balanceCts = cts;
        _ = LoadBalanceAsync(TradingClient, Symbol, cts.Token);
    }

    private async Task LoadBalanceAsync(ITradingClient client, WatchlistItem? symbol, CancellationToken ct)
    {
        TradingResult<IReadOnlyList<TradingBalance>> result;
        try
        {
            result = await client.GetBalancesAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (ct.IsCancellationRequested || !result.Success || result.Data == null)
        {
            // Keeps whatever _account currently holds (previous real value, or the mock default) rather than
            // zeroing it out on a transient network failure - a stale-but-plausible balance is less
            // misleading than a sudden 0.00 Guthaben.
            return;
        }

        var quoteAsset = ExtractQuoteAsset(symbol?.Symbol) ?? "USDT";
        var total = result.Data
            .Where(b => string.Equals(b.Asset, quoteAsset, StringComparison.OrdinalIgnoreCase))
            .Sum(b => b.Total);

        SafeInvoke(() =>
        {
            _account = new Account((double)total);
            StateHasChanged();
        });
    }

    private static string? ExtractQuoteAsset(string? symbolId)
    {
        if (string.IsNullOrEmpty(symbolId))
        {
            return null;
        }

        var parts = symbolId.Split('-');
        return parts.Length == 3 ? parts[2] : null;
    }

    private void SetSide(OrderSide side) => _draft.Side = side;

    /// <summary>Same pattern as CryptoManager.Net.UI's CopyChildDashboard.razor period-selector
    /// (7D/30D/90D on the Copytrading positions page) - an Outlined MudButtonGroup where the selected
    /// segment gets an inline background/text-color override instead of switching to Variant.Filled, since
    /// a per-button Filled segment renders its own rounded corners/shadow and breaks the group's shared
    /// border into disconnected pieces.</summary>
    private static string SelectedButtonStyle(bool selected) => selected
        ? "background-color:var(--mud-palette-primary); color:var(--mud-palette-primary-text);"
        : "";

    private void SetOrderType(OrderPanelOrderType type)
    {
        _draft.OrderType = type;
        if (type != OrderPanelOrderType.Market && _draft.Price is null)
        {
            _draft.Price = Evaluation.Entry;
        }
    }

    /// <summary>The header toggle next to "Stop Loss"/"Take Profit" - purely disables the four input fields
    /// (see class doc comment's "SL/TP an-/ausschalten" section), per-symbol like the rest of the draft.</summary>
    private void ToggleSl() => _state.SlEnabled = !_state.SlEnabled;

    private void ToggleTp() => _state.TpEnabled = !_state.TpEnabled;

    /// <summary>Taking direct control of WHERE the stop is - switches to SizeMode.Size so the position size
    /// is derived from (and shrinks/grows with) this SL from now on. See class doc comment.</summary>
    private void SetSlPrice(double price)
    {
        _rules.SizeMode = SizeMode.Size;
        _draft.SlPrice = price;
        SaveSettings();
    }

    private void SetSlPips(double pips)
    {
        _rules.SizeMode = SizeMode.Size;
        var above = _draft.Side == OrderSide.Sell;
        _draft.SlPrice = OrderCalculator.PriceFromPips(Evaluation.Entry, pips, _instrument.Pip, above);
        SaveSettings();
    }

    /// <summary>Editing HOW MUCH is risked, in dollar terms - this is just RuleSet.RiskPct in another unit,
    /// so it works correctly regardless of the current SizeMode (moves the derived SL in StopLoss mode,
    /// moves the derived position size in Size mode) without needing a mode switch itself.</summary>
    private void SetSlRiskMoney(double money)
    {
        if (_account.Balance > 0)
        {
            _rules.RiskPct = money / _account.Balance * 100.0;
            SaveSettings();
        }
    }

    private void SetSlRiskPercent(double pct)
    {
        _rules.RiskPct = pct;
        SaveSettings();
    }

    private void SetTpPrice(double price) => _draft.TpPrice = price;

    private void SetTpPips(double pips)
    {
        var above = _draft.Side == OrderSide.Buy;
        _draft.TpPrice = OrderCalculator.PriceFromPips(Evaluation.Entry, pips, _instrument.Pip, above);
    }

    /// <summary>TP's Money/Acc% are just two more units for "where is my take profit" (never touch SL or
    /// position size, unlike SL's own Money/Acc% - see class doc comment) - solved against the CURRENT
    /// position size/entry, same as Price/Pips already were.</summary>
    private void SetTpMoney(double money)
    {
        var eval = Evaluation;
        if (eval.Units <= 0)
        {
            return;
        }

        var tpDist = money / eval.Units;
        _draft.TpPrice = _draft.Side == OrderSide.Buy ? eval.Entry + tpDist : eval.Entry - tpDist;
    }

    private void SetTpPercent(double pct)
    {
        var entry = Evaluation.Entry;
        _draft.TpPrice = entry * (1 + (_draft.Side == OrderSide.Buy ? 1 : -1) * pct / 100.0);
    }

    private void ApplyTargetRule() => _draft.TpPrice = Evaluation.RequiredTp;

    private void ToggleSizeUnit() => _sizeUnitOverride = !SizeShowAsUsdt;

    /// <summary>Shows the currently-DERIVED position size when SizeMode is Size (SL is driving it) - always
    /// reflects OrderCalculator's live output either way, so the field never looks stale.</summary>
    private double SizeDisplayValue
    {
        get
        {
            var lots = _rules.SizeMode == SizeMode.StopLoss ? _draft.Lots : Evaluation.Lots;
            return SizeShowAsUsdt ? OrderCalculator.CostFromLots(lots, Evaluation.Leverage, Evaluation.Entry, _instrument.LotSize) : lots;
        }
    }

    /// <summary>Taking direct control of the position SIZE - switches to SizeMode.StopLoss (size now drives
    /// SL) and immediately re-applies the TP rule too, since RequiredTp depends on the SL distance that just
    /// changed - "Positionsgrösse anpassen setzt SL und TP" (see class doc comment).</summary>
    private void SetSizeInput(double value)
    {
        _rules.SizeMode = SizeMode.StopLoss;
        _draft.Lots = SizeShowAsUsdt
            ? OrderCalculator.LotsFromCost(value, Evaluation.Leverage, Evaluation.Entry, _instrument.LotSize)
            : value;

        _draft.TpPrice = Evaluation.RequiredTp;
        SaveSettings();
    }

    private void SetLeverage(double value) => _draft.Leverage = value;

    private void ApplyFix(OrderCheck check) => check.Fix?.Invoke(_draft);

    private void OpenRules() => _showRules = true;

    private void CloseRules() => _showRules = false;

    /// <summary>RuleBoard's RulesChanged callback (Tab 1) and the field-layout checkboxes (Tab 2) both funnel
    /// here - both mutate shared, persisted state, so both need the same StateHasChanged+SaveSettings pair.</summary>
    private void OnRulesOrLayoutChanged()
    {
        SaveSettings();
        StateHasChanged();
    }

    private async Task SubmitAsync()
    {
        var eval = Evaluation;
        if (eval.Blocked || FuturesUnsupported || _submitting)
        {
            return;
        }

        var sideLabel = SideLabel(_draft.Side);

        if (TradingClient == null)
        {
            // No trading backend at all (host passed none) - the toast-only stub this component always had,
            // matching README.md's own prototype behavior for that case.
            await ShowToastAsync($"Order gesendet (kein Trading-Backend verbunden): {sideLabel} {eval.Lots:0.##} Lots @ {eval.Entry.ToString(PriceFormat)}");
            return;
        }

        _submitting = true;
        StateHasChanged();

        var side = _draft.Side == OrderSide.Buy ? TradingOrderSide.Buy : TradingOrderSide.Sell;
        var request = new TradingFuturesOrderRequest(
            _instrument.Symbol,
            side,
            (decimal)eval.Units,
            (int)Math.Round(eval.Leverage),
            _draft.OrderType == OrderPanelOrderType.Market ? null : (decimal?)_draft.Price);

        var result = await TradingClient.PlaceFuturesOrderAsync(request);
        _submitting = false;

        var message = result.Success
            ? $"Order gesendet: {sideLabel} {eval.Lots:0.##} Lots @ {eval.Entry.ToString(PriceFormat)}"
            : $"Order fehlgeschlagen: {result.Error?.Message}";
        await ShowToastAsync(message);
    }

    private async Task ShowToastAsync(string message)
    {
        _toast = message;
        StateHasChanged();

        await Task.Delay(3000);
        _toast = null;
        StateHasChanged();
    }

    private static string SideLabel(OrderSide side) => side == OrderSide.Buy ? "Kaufen" : "Verkaufen";

    private Color SideColor(OrderSide side) => side == OrderSide.Buy ? Color.Success : Color.Error;

    /// <summary>Same shutdown-race guard as TradingChartPage.SafeInvoke - needed here because the balance
    /// refresh is a fire-and-forget background Task (not a Blazor-dispatched UI event), so its completion can
    /// race the panel being closed/removed from the render tree (ChartToolbar's "Trade" toggle) or the app
    /// shutting down entirely.</summary>
    private void SafeInvoke(Action action)
    {
        if (_disposed || ChartHostLifecycle.IsShuttingDown)
        {
            return;
        }

        _ = SafeInvokeCoreAsync(action);
    }

    private async Task SafeInvokeCoreAsync(Action action)
    {
        try
        {
            await InvokeAsync(action);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[OrderPanel] Dispatcher invoke failed (likely an app-shutdown race): {ex}");
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _balanceCts?.Cancel();

        // Panel closed (ChartToolbar's "Trade" toggle disposes this component) - tell the host to remove
        // any SL/TP lines it drew, same as SafeInvokeCoreAsync's own reasoning: best-effort, a failure here
        // is an app-shutdown/teardown race, not something to let escape as an unhandled exception.
        try
        {
            _ = LevelsChanged.InvokeAsync(null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[OrderPanel] LevelsChanged(null) on dispose failed (likely an app-shutdown race): {ex}");
        }
    }
}
