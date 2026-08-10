using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Signals
{
    /// <summary>Resolves the right ISignalSourceDescriptor by SourceType - same "concrete implementations
    /// registered individually, one small class does the lookup" shape as
    /// Copytrading/Simulator/DispatchingFactories.cs's DispatchingChildTradingClientFactory, adapted to a
    /// dictionary lookup (cleaner than an if-chain for 3+ variants, and every concrete descriptor is
    /// registered against ISignalSourceDescriptor itself so DI resolves them here as IEnumerable&lt;&gt; -
    /// no keyed DI, which this codebase avoids throughout).</summary>
    public class SignalSourceDescriptorRegistry : ISignalSourceDescriptorRegistry
    {
        private readonly Dictionary<SignalSourceType, ISignalSourceDescriptor> _descriptors;

        public SignalSourceDescriptorRegistry(IEnumerable<ISignalSourceDescriptor> descriptors)
        {
            _descriptors = descriptors.ToDictionary(x => x.SourceType);
        }

        public IReadOnlyList<ISignalSourceDescriptor> All => _descriptors.Values.ToList();

        public ISignalSourceDescriptor Get(SignalSourceType sourceType)
        {
            if (!_descriptors.TryGetValue(sourceType, out var descriptor))
                throw new InvalidOperationException($"No ISignalSourceDescriptor registered for SourceType {sourceType}");

            return descriptor;
        }
    }
}
