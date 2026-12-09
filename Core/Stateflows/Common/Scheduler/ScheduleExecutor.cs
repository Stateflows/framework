using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common.Interfaces;

namespace Stateflows.Common.Scheduler
{
    internal class ScheduleExecutor(
        IServiceProvider services,
        IStateflowsLock @lock,
        IBehaviorClassesProvider behaviorClassesProvider,
        IBehaviorLocator behaviorLocator,
        ILogger<Scheduler> logger
    )
    {
        private readonly TimeSpan LockTimeout = new(0, 0, 10);

        private BehaviorId HandlingLockId = new(nameof(Scheduler), nameof(HandlingLockId), string.Empty);

        private readonly MethodInfo SendAsyncMethod = typeof(IBehavior).GetMethod(nameof(IBehavior.SendAsync));

        public async Task ExecuteAsync()
        {
            try
            {
                var storage = services.GetRequiredService<IStateflowsStorage>();

                await using (await @lock.AquireLockAsync(HandlingLockId, LockTimeout))
                {
                    var contexts = await storage.GetTimeTriggeredContextsAsync(behaviorClassesProvider.LocalBehaviorClasses);

                    foreach (var context in contexts)
                    {
                        var timeEvents = context.PendingTimeEvents.Values.Where(timeEvent => timeEvent.TriggerTime < DateTime.UtcNow).ToArray();

                        if (timeEvents.Length != 0 && behaviorLocator.TryLocateBehavior(context.Id, out var behavior))
                        {
                            using (behavior)
                            {
                                foreach (var timeEvent in timeEvents)
                                {
                                    if (timeEvent is RecurringEvent && DateTime.UtcNow - timeEvent.TriggerTime > TimeSpan.FromMinutes(1))
                                    {
                                        await using var behaviorLock = await @lock.AquireLockAsync(context.Id);
                                        var current = await storage.HydrateAsync(context.Id);
                                        if (current.PendingTimeEvents.TryGetValue(timeEvent.Id, out var pending) &&
                                            pending is RecurringEvent recurring &&
                                            DateTime.UtcNow - recurring.TriggerTime > TimeSpan.FromMinutes(1))
                                        {
                                            recurring.SetTriggerTime(DateTime.UtcNow);
                                            if (recurring.TriggerTime <= DateTime.UtcNow)
                                                throw new InvalidOperationException($"Recurring event {recurring.Id} did not advance to a future trigger time.");
                                            current.TriggerTime = current.PendingTimeEvents.Values.Min(item => item.TriggerTime);
                                            await storage.DehydrateAsync(current);
                                        }
                                        continue;
                                    }

                                    var result = await (Task<SendResult>)SendAsyncMethod
                                        .MakeGenericMethod(timeEvent.GetType())
                                        .Invoke(behavior, [timeEvent, null]);
                                    if (result.Status is EventStatus.Failed or EventStatus.Overloaded or EventStatus.Undelivered)
                                        logger.LogWarning("Scheduled event {EventId} for {BehaviorId} returned {Status}.",
                                            timeEvent.Id, context.Id, result.Status);
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                logger.LogError(LogTemplates.ExceptionLogTemplate, typeof(ScheduleExecutor).FullName, nameof(ExecuteAsync), e);
            }
        }
    }
}