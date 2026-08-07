using CryptoClients.Net.Interfaces;
using CryptoManager.Net.Caching;
using CryptoManager.Net.Database;
using CryptoManager.Net.Models.Response;
using CryptoManager.Net.Services;
using CryptoManager.Net.Websockets;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Reflection;

namespace CryptoManager.Net.Controllers;

[Route("[controller]")]
[ResponseCache(Duration = 10, VaryByQueryKeys = ["*"])]
public class SystemController : ApiController
{
    private readonly ILogger _logger;
    private readonly IExchangeSocketClient _socketClient;
    private readonly WebsocketManager _websocketManager;
    private readonly IServiceHeartbeatTracker _heartbeatTracker;
    private readonly ReliabilityMonitoringOptions _reliabilityOptions;

    public SystemController(
        ILogger<SystemController> logger,
        TrackerContext context,
        IExchangeSocketClient socketClient,
        WebsocketManager websocketManager,
        IServiceHeartbeatTracker heartbeatTracker,
        ReliabilityMonitoringOptions reliabilityOptions) : base(context)
    {
        _logger = logger;
        _socketClient = socketClient;
        _websocketManager = websocketManager;
        _heartbeatTracker = heartbeatTracker;
        _reliabilityOptions = reliabilityOptions;
    }

    [HttpGet()]
    [AllowAnonymous]
    [ServerCache(Duration = 10)]
    public async Task<ApiResult<ApiSystemStatus>> GetSystemStatsAsync()
    {
        return ApiResult<ApiSystemStatus>.Ok(new ApiSystemStatus
        {
            IncomingKbps = _socketClient.IncomingKbps,

            Exchanges = await _dbContext.Symbols.Select(x => x.Exchange).Distinct().CountAsync(),
            Symbols = await _dbContext.Symbols.CountAsync(),
            Assets = await _dbContext.Symbols.Select(x => x.BaseAsset).Distinct().CountAsync(),

            WebsocketConnections = _websocketManager.ConnectionCount,
            UserSubscriptions = _websocketManager.UserConnectionCount,
            TickerConnections = _websocketManager.TickerConnectionCount,
            TickerSubscriptions = _websocketManager.TickerSubscriptionCount,
            TradeConnections = _websocketManager.TradeConnectionCount,
            TradeSubscriptions = _websocketManager.TradeSubscriptionCount,
            OrderBookConnections = _websocketManager.OrderBookConnectionCount,
            OrderBookSubscriptions = _websocketManager.OrderBookSubscriptionCount,
        });
    }

    /// <summary>
    /// Server and database component versions (Year.Month.Day.HourMinute scheme, e.g. 2026.7.27.2106 - see
    /// each project's .csproj &lt;Version&gt;), shown on the UI's About page alongside the client's own
    /// version (which the client reads from its own assembly directly, no API call needed for that part).
    /// </summary>
    [HttpGet("version")]
    [AllowAnonymous]
    [ServerCache(Duration = 60)]
    public ApiResult<ApiVersionInfo> GetVersion()
    {
        return ApiResult<ApiVersionInfo>.Ok(new ApiVersionInfo
        {
            ServerVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "-",
            DatabaseVersion = typeof(TrackerContext).Assembly.GetName().Version?.ToString() ?? "-"
        });
    }

    /// <summary>
    /// Cheap, unauthenticated liveness/health check for the critical Copytrading background services (see
    /// doc/Feature Reliability Monitoring/IMPROVEMENTS.md). Intended to be hit by an external uptime monitor
    /// as well as for at-a-glance admin verification - returns 503 (not 200) when any tracked service is
    /// stale, so a dumb "is this URL returning 200" check actually reflects real health, alongside the
    /// detailed per-service body either way. No DB calls - reads only the in-memory heartbeat tracker.
    /// Deliberately opts out of both the class-level [ResponseCache] and [ServerCache] - a cached "still
    /// healthy" response during a real outage would defeat the entire point of this endpoint.
    /// </summary>
    [HttpGet("reliability")]
    [AllowAnonymous]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public ActionResult<ApiResult<ApiReliabilityStatus>> GetReliabilityStatus()
    {
        var now = DateTime.UtcNow;
        var heartbeats = _heartbeatTracker.GetHeartbeats();

        var services = _reliabilityOptions.StalenessThresholds.Select(kvp =>
        {
            DateTime? last = heartbeats.TryGetValue(kvp.Key, out var lastRaw) ? lastRaw : null;
            return new ApiServiceHeartbeat
            {
                Name = kvp.Key,
                LastHeartbeatUtc = last,
                AgeSeconds = last == null ? null : (now - last.Value).TotalSeconds,
                ThresholdSeconds = kvp.Value.TotalSeconds,
                Stale = _reliabilityOptions.IsStale(kvp.Key, last, now)
            };
        }).ToList();

        var status = new ApiReliabilityStatus
        {
            Healthy = services.All(x => !x.Stale),
            CheckedAtUtc = now,
            Services = services
        };

        var result = ApiResult<ApiReliabilityStatus>.Ok(status);
        return status.Healthy ? Ok(result) : StatusCode(StatusCodes.Status503ServiceUnavailable, result);
    }
}
