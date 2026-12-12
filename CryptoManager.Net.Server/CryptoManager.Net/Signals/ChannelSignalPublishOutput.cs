using CryptoManager.Net.Publish;
using System.Threading.Channels;

namespace CryptoManager.Net.Signals
{
    public class ChannelSignalPublishOutput : IPublishOutput<Signal>
    {
        private readonly ChannelWriter<PublishItem<Signal>> _channelWriter;

        public ChannelSignalPublishOutput(ChannelWriter<PublishItem<Signal>> channelWriter)
        {
            _channelWriter = channelWriter;
        }

        public async Task PublishAsync(PublishItem<Signal> item)
        {
            await _channelWriter.WriteAsync(item);
        }
    }
}
