namespace CryptoManager.Net.Copytrading
{
    /// <summary>
    /// Requests an out-of-cycle PositionReconciliationService sweep instead of waiting for its own timer —
    /// e.g. when a Master tracking session's websocket (re)connects, which is exactly the window in which an
    /// order/position update could have been missed (see MasterTrackerService.StartSessionAsync). Kept as
    /// its own interface (implemented by PositionReconciliationService) so MasterTrackerService doesn't need
    /// a hard reference to the concrete reconciliation class.
    /// </summary>
    public interface IReconciliationTrigger
    {
        void RequestReconciliation();
    }
}
