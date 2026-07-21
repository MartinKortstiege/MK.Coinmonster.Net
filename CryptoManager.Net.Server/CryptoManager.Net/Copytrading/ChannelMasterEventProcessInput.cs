using CryptoManager.Net.Publish;
using System.Threading.Channels;

namespace CryptoManager.Net.Copytrading
{
    public class ChannelMasterEventProcessInput : IProcessInput<MasterEvent>
    {
        private readonly ChannelReader<PublishItem<MasterEvent>> _channelReader;

        public ChannelMasterEventProcessInput(ChannelReader<PublishItem<MasterEvent>> channelReader)
        {
            _channelReader = channelReader;
        }

        public async Task<PublishItem<MasterEvent>?> ReadAsync(CancellationToken ct)
        {
            try
            {
                return await _channelReader.ReadAsync(ct);
            }
            catch (OperationCanceledException) { return null; }
        }
    }
}
