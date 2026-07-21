using CryptoManager.Net.Publish;
using System.Threading.Channels;

namespace CryptoManager.Net.Copytrading
{
    public class ChannelMasterEventPublishOutput : IPublishOutput<MasterEvent>
    {
        private readonly ChannelWriter<PublishItem<MasterEvent>> _channelWriter;

        public ChannelMasterEventPublishOutput(ChannelWriter<PublishItem<MasterEvent>> channelWriter)
        {
            _channelWriter = channelWriter;
        }

        public async Task PublishAsync(PublishItem<MasterEvent> item)
        {
            await _channelWriter.WriteAsync(item);
        }
    }
}
