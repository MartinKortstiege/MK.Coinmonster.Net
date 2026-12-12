namespace CryptoManager.Net.Charts;

/// <summary>
/// Optional signal a host can set to indicate the whole app/window is already closing, checked by
/// TradingChartPage's background polling loops and SafeInvoke alongside a component's own per-instance
/// _disposed flag. Exists specifically for MAUI: a native window's teardown can begin before Blazor gets
/// around to disposing the component that's hosted in it, and calling ComponentBase.InvokeAsync (used to
/// marshal a background timer's StateHasChanged onto the UI thread) during that narrow gap has been observed
/// live, on Windows, throwing a NullReferenceException deep inside
/// Microsoft.Maui.Dispatching.DispatcherExtensions.DispatchAsync itself - not something application code can
/// catch, since it happens inside the platform dispatcher's own queued callback, not within any Task our
/// code awaits (the same class of un-catchable, framework-internal race already hit with
/// ITimeScaleApi.SizeChanged's argument deserialization). Setting this flag as early as possible (a MAUI
/// host's Window.Destroying, which fires before that teardown) closes the race instead of trying to catch
/// its symptom. The Web/WASM host has no equivalent teardown race and never sets this, so it defaults to
/// false there and changes nothing.
/// </summary>
public static class ChartHostLifecycle
{
    public static bool IsShuttingDown { get; set; }
}
