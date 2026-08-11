using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Models.Requests;
using CryptoManager.Net.Models.Response;
using CryptoManager.Net.Signals;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace CryptoManager.Net.Controllers
{
    [ApiController]
    [Route("signals")]
    public class SignalsController : ApiController
    {
        private readonly ILogger _logger;
        private readonly SignalIngestGate _ingestGate;

        public SignalsController(ILogger<SignalsController> logger, TrackerContext dbContext, SignalIngestGate ingestGate) : base(dbContext)
        {
            _logger = logger;
            _ingestGate = ingestGate;
        }

        /// <summary>The Manual source's own ingest endpoint - JWT-authenticated and UserId-scoped like every
        /// other controller here (not the [AllowAnonymous]+token pattern TradingView's webhook will need,
        /// since this is a logged-in user posting their own test/manual signal, not a third-party webhook).</summary>
        [HttpPost("manual/{sourceId}")]
        public async Task<ApiResult> PostManualSignalAsync(int sourceId, PostManualSignalRequest request, CancellationToken ct)
        {
            var source = await _dbContext.SignalSources.Where(x => x.UserId == UserId && x.Id == sourceId).SingleOrDefaultAsync(ct);
            if (source == null)
                return ApiResult.Error(ApiErrors.SignalSourceNotFound);

            if (source.SourceType != SignalSourceType.Manual)
                return ApiResult.Error(ApiErrors.SignalSourceNotManual);

            if (!source.Enabled)
                return ApiResult.Error(ApiErrors.SignalSourceNotEnabled);

            if (!Enum.TryParse<SignalAction>(request.Action, ignoreCase: true, out var action))
                return ApiResult.Error(ApiErrors.SignalInvalidAction(request.Action));

            SharedPositionSide? side = null;
            if (!string.IsNullOrWhiteSpace(request.Side))
            {
                if (!Enum.TryParse<SharedPositionSide>(request.Side, ignoreCase: true, out var parsedSide))
                    return ApiResult.Error(ApiErrors.SignalInvalidSide(request.Side));
                side = parsedSide;
            }

            if (!Enum.TryParse<QtySpecMode>(request.QtySpecMode, ignoreCase: true, out var qtyMode))
                qtyMode = QtySpecMode.Unspecified;

            var signal = new Signal
            {
                SignalSourceId = sourceId,
                SourceRef = $"manual:{Guid.NewGuid()}",
                RefSourceRef = string.IsNullOrWhiteSpace(request.RefSourceRef) ? null : request.RefSourceRef,
                Action = action,
                Symbol = string.IsNullOrWhiteSpace(request.Symbol) ? null : request.Symbol.ToUpperInvariant(),
                Side = side,
                EntryPrice = request.EntryPrice,
                TpPrice = request.TpPrice,
                SlPrice = request.SlPrice,
                QtySpec = new QtySpec(qtyMode, request.QtySpecValue),
                RawPayload = JsonSerializer.Serialize(request),
                ParseConfidence = 1.0m
            };

            var ingested = await _ingestGate.TryIngestAsync(UserId, signal, ct);
            _logger.LogDebug("SignalsController: manual signal {SourceRef} for source {SourceId} ingested={Ingested}", signal.SourceRef, sourceId, ingested);

            return ApiResult.Ok();
        }
    }
}
