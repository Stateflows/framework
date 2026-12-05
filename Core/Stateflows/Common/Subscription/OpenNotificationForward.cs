using System;
using System.Threading.Tasks;
using Stateflows.StateMachines;
using Stateflows.StateMachines.Context.Interfaces;
using Stateflows.StateMachines.Extensions;

namespace Stateflows.Common.Subscription;

internal sealed class OpenNotificationForward
{
    public EventHolder Notification { get; set; } = null!;
}

internal sealed class OpenNotificationForwardHandler : IStateMachineEventHandler
{
    public Type EventType => typeof(OpenNotificationForward);

    public async Task<EventStatus> TryHandleEventAsync<TEvent>(IEventContext<TEvent> context)
    {
        if (context.Event is not OpenNotificationForward request)
            return EventStatus.NotConsumed;
        var executor = context.Behavior.GetExecutor();
        if (executor.Context.Context.Id != OpenNotificationRelay.GetId(request.Notification.Name))
            return EventStatus.Rejected;
        await StateflowsSubscriber.HandleRelayForwardAsync(executor.Context.Context, request.Notification, executor.ServiceProvider);
        return EventStatus.Consumed;
    }
}
