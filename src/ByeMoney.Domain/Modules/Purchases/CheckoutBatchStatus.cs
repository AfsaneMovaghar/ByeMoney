namespace ByeMoney.Domain.Modules.Purchases;

public enum CheckoutBatchStatus
{
    Preparing,
    Ready,
    AwaitingTopUp,
    Finalizing,
    Paid,
    Cancelled,
    Failed,
    Expired,
    Review
}

public enum CheckoutBatchSyncStatus
{
    None,
    CommitPending,
    ReleasePending,
    Synced,
    ManualReview
}
