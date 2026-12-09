namespace Stateflows.Interfaces;

[Alias("Stateflows.Interfaces.IBehaviorGrainObserver")]
internal interface IBehaviorGrainObserver : IGrainObserver
{
    [Alias("NotifyAsync")]
    Task NotifyAsync(OrleansEventHolder[] notifications);

    [Alias("NotifyLegacyWatchReplayAsync")]
    Task NotifyLegacyWatchReplayAsync(OrleansEventHolder[] notifications);

    [Alias("NotifyTopicWatchReplayAsync")]
    Task NotifyTopicWatchReplayAsync(Guid watchId, OrleansEventHolder[] notifications);
}