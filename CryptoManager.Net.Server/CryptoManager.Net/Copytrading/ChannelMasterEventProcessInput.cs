using CryptoManager.Net.Publish;
using Microsoft.Extensions.Logging;
using System.Threading.Channels;

namespace CryptoManager.Net.Copytrading
{
    public class ChannelMasterEventProcessInput : IProcessInput<MasterEvent>
    {
        private readonly ChannelReader<PublishItem<MasterEvent>> _channelReader;
        private readonly ILogger<ChannelMasterEventProcessInput> _logger;

        public ChannelMasterEventProcessInput(ChannelReader<PublishItem<MasterEvent>> channelReader, ILogger<ChannelMasterEventProcessInput> logger)
        {
            _channelReader = channelReader;
            _logger = logger;
        }

        public async Task<PublishItem<MasterEvent>?> ReadAsync(CancellationToken ct)
        {
            try
            {
                return await _channelReader.ReadAsync(ct);
            }
            catch (OperationCanceledException ex)
            {
                // Previously silent - converting straight to null here made CopyEngineService.ExecuteAsync's
                // own catch(OperationCanceledException) around this call permanently dead code (this method
                // never lets it propagate) and left the resulting main-loop exit completely unlogged.
                // Confirmed live (2026-08-07): CopyEngineService went fully silent for 90+ minutes on a
                // real-money account with zero trace anywhere - this is one of the only two paths that could
                // explain that with no exception ever reaching an outer handler. ct.IsCancellationRequested in
                // the message distinguishes "our own token was actually cancelled" from "something else threw
                // OperationCanceledException" (e.g. the channel itself completing with that as its reason).
                _logger.LogWarning(ex, "ChannelMasterEventProcessInput: ReadAsync caught OperationCanceledException (ct.IsCancellationRequested={IsCancellationRequested}) - returning null to caller", ct.IsCancellationRequested);
                return null;
            }
        }
    }
}
