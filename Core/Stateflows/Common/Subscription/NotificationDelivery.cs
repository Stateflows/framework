using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Stateflows.Common.Locator;
using Stateflows.Common.Utilities;

namespace Stateflows.Common.Subscription;

internal static class NotificationDelivery
{
    internal static void Queue(IServiceProvider services, BehaviorId id, EventHolder notification)
        => _ = SendAsync(services.GetRequiredService<IServiceScopeFactory>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(NotificationDelivery).FullName!),
            id, notification);

    internal static async Task SendAsync(IServiceScopeFactory scopeFactory, ILogger logger, BehaviorId id, EventHolder notification)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
            if (!locator.TryLocateBehavior(id, out var behavior))
            {
                logger.LogWarning("Cannot deliver notification {NotificationName} to behavior {BehaviorId}.", notification.Name, id);
                return;
            }
            using (behavior)
            {
                var result = behavior is BehaviorProxy proxy
                    ? await proxy.SendFromFrameworkAsync(notification)
                    : await StateflowsJsonConverter.Clone(notification).SendAsync(behavior);
                if (result.Status is not EventStatus.Consumed and not EventStatus.Initialized and not EventStatus.Duplicated)
                    logger.LogWarning("Delivery of notification {NotificationName} to behavior {BehaviorId} returned {Status}.",
                        notification.Name, id, result.Status);
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to deliver notification {NotificationName} to behavior {BehaviorId}.", notification.Name, id);
        }
    }
}
