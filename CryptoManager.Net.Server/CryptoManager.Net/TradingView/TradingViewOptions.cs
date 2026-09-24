namespace CryptoManager.Net.TradingView;

/// <summary>
/// Configuration for the TradingView indicator bridge (appsettings section "TradingView").
/// </summary>
/// <remarks>
/// TradingView's chart API is undocumented and its terms of service do not cover automated access, so this
/// bridge is for own use only and the data must not be redistributed. See
/// doc/TradingView-Indikatoren-POC-Plan.md.
/// </remarks>
public class TradingViewOptions
{
    public const string SectionName = "TradingView";

    /// <summary>
    /// Whether the bridge is usable at all. Without an auth token only the legacy "tv-basicstudies" family
    /// works - every Pine based indicator (which is all of the interesting ones) is refused with
    /// "study_limit_exceeded".
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The account's auth token, captured by the Playwright recorder from the first "set_auth_token" frame
    /// of a logged-in chart session. Belongs in user secrets or an environment variable, never in a
    /// checked-in appsettings file - it is a full account credential.
    /// </summary>
    public string? AuthToken { get; set; }

    /// <summary>
    /// The session cookies (sessionid, sessionid_sign, device_t) as a ready-made Cookie header. The Pine
    /// Facade needs these to hand out the compiled code of invite-only scripts.
    /// </summary>
    public string? CookieHeader { get; set; }

    /// <summary>
    /// How many studies may live in a single chart session. Deliberately half of the account's limit
    /// (Premium allows 25) so that using TradingView in the browser at the same time stays possible, and so
    /// that a runaway loop cannot exhaust the account.
    /// </summary>
    public int MaxStudiesPerChartSession { get; set; } = 12;

    /// <summary>
    /// How many chart sessions may run in parallel. Again half of the account's limit (Premium allows 8
    /// charts per tab).
    /// </summary>
    public int MaxParallelChartSessions { get; set; } = 4;

    /// <summary>How long to wait for a study to finish before giving up.</summary>
    public int RequestTimeoutSeconds { get; set; } = 45;

    /// <summary>
    /// How long compiled Pine metadata stays cached. The compiled code is versioned and changes only when
    /// the script author publishes an update, so this can be generous.
    /// </summary>
    public int MetadataCacheMinutes { get; set; } = 120;

    /// <summary>
    /// How long a study result (bars + drawn levels for one symbol/interval/script/bar-count combination)
    /// stays cached. Deliberately short - unlike the compiled script, this is live market data that goes
    /// stale as soon as a new candle closes. Mirrors what the "study" endpoint's own
    /// <c>[ResponseCache(Duration = 30)]</c> already does at the HTTP layer; this is the same TTL one layer
    /// down, so a server restart does not lose it.
    /// </summary>
    public int StudyCacheSeconds { get; set; } = 30;

    /// <summary>
    /// Where the SQLite cache file (<see cref="TradingViewCache"/>) lives. Relative paths resolve against
    /// the content root. Empty = "App_Data/tradingview-cache.db" under the content root.
    /// </summary>
    public string? CacheDbPath { get; set; }
}
