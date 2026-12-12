using CryptoManager.Net.Publish;
using Microsoft.Extensions.Logging;
using System.Threading.Channels;

namespace CryptoManager.Net.Signals
{
    public class ChannelSignalProcessInput : IProcessInput<Signal>
    {
        private readonly ChannelReader<PublishItem<Signal>> _channelReader;
        private readonly ILogger<ChannelSignalProcessInput> _logger;

        public ChannelSignalProcessInput(ChannelReader<PublishItem<Signal>> channelReader, ILogger<ChannelSignalProcessInput> logger)
        {
            _channelReader = channelReader;
            _logger = logger;
        }

        public async Task<PublishItem<Signal>?> ReadAsync(CancellationToken ct)
        {
            try
            {
                return await _channelReader.ReadAsync(ct);
            }
            catch (OperationCanceledException ex)
            {
                // Same rationale as ChannelMasterEventProcessInput's own catch - see its doc comment for the
                // real incident (90+ minutes of total silence) that made converting this to a logged, non-dead
                // code path necessary.
                _logger.LogWarning(ex, "ChannelSignalProcessInput: ReadAsync caught OperationCanceledException (ct.IsCancellationRequested={IsCancellationRequested}) - returning null to caller", ct.IsCancellationRequested);
                return null;
            }
        }
    }
}
