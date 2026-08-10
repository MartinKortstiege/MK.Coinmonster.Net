using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Signals
{
    public interface ISignalSourceDescriptorRegistry
    {
        ISignalSourceDescriptor Get(SignalSourceType sourceType);
        IReadOnlyList<ISignalSourceDescriptor> All { get; }
    }
}
