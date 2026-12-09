using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Stateflows.Common.Context;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Utilities;
using Stateflows.Systems.Events;

namespace Stateflows.Common.Subscription;

internal static class PublisherNotificationState
{
    internal const string DefinitionName = "$stateflows.publisher-notifications";
    internal static BehaviorId GetId(BehaviorId publisher)
    {
        var bytes = Encoding.UTF8.GetBytes(StateflowsJsonConverter.SerializeObject(publisher));
        return new BehaviorId(BehaviorType.System, DefinitionName, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    internal static async Task<PublisherNotificationsResult> RequestAsync(IBehaviorLocator locator, PublisherNotifications request)
    {
        var id = GetId(request.Publisher);
        if (!locator.TryLocateBehavior(id, out var behavior))
            throw new InvalidOperationException($"Cannot locate publisher dispatcher {id}.");
        using (behavior)
        {
            var result = await behavior.RequestAsync(request);
            if (result.Status != EventStatus.Consumed || result.Response == null)
                throw new InvalidOperationException($"Publisher dispatcher request to {id} returned {result.Status} without a successful response.");
            return result.Response;
        }
    }

    internal static StateflowsContext Seed(StateflowsContext source)
    {
        var seed = new StateflowsContext(source.Id)
        {
            Subscribers = source.Subscribers,
            TopicSubscribers = source.TopicSubscribers
        };
        NotificationRetention.CopyFrom(source, seed);
        return StateflowsJsonConverter.Clone(seed);
    }

    internal static async Task<long> ReadSequenceAsync(IBehaviorLocator locator, BehaviorId publisher)
        => (await RequestAsync(locator, new PublisherNotifications
        {
            Publisher = publisher,
            Operation = PublisherNotificationOperation.ReadSequence
        })).Sequence;

    internal static Task ResetAsync(IBehaviorLocator locator, BehaviorId publisher, long sequence)
        => RequestAsync(locator, new PublisherNotifications
        {
            Publisher = publisher,
            Operation = PublisherNotificationOperation.Reset,
            Sequence = sequence
        });
}
