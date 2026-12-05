using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Stateflows.Common.Context;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Utilities;

namespace Stateflows.Common.Subscription;

internal static class PublisherNotificationState
{
    internal const string DefinitionName = "$stateflows.publisher-notifications";
    private const string InitializedKey = "$stateflows.publisher-notifications.initialized";
    private const string MembershipInitializedKey = "$stateflows.publisher-notifications.membership-initialized";

    private static BehaviorId GetId(BehaviorId publisher)
    {
        var bytes = Encoding.UTF8.GetBytes(StateflowsJsonConverter.SerializeObject(publisher));
        return new BehaviorId(StateMachineClass.Type, DefinitionName, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    internal static async Task<T> ExecuteAsync<T>(IStateflowsStorage storage, IStateflowsLock behaviorLock,
        BehaviorId publisher, StateflowsContext? current, bool includeMembership, Func<StateflowsContext, Task<T>> update)
    {
        var id = GetId(publisher);
        await using var handle = await behaviorLock.AquireLockAsync(id);
        var routing = await storage.HydrateAsync(id);
        var initializeRetention = !routing.Values.ContainsKey(InitializedKey);
        var initializeMembership = includeMembership && !routing.Values.ContainsKey(MembershipInitializedKey);
        if (initializeRetention || initializeMembership)
        {
            var source = current != null && current.Id == publisher ? current : await storage.HydrateAsync(publisher);
            if (initializeMembership)
            {
                foreach (var entry in source.Subscribers)
                    foreach (var subscriber in entry.Value)
                        routing.AddSubscribers(subscriber, [entry.Key]);
                foreach (var entry in source.TopicSubscribers)
                    foreach (var pattern in entry.Value)
                        foreach (var subscriber in pattern.Value)
                            routing.AddSubscribers(subscriber, [entry.Key], pattern.Key);
                routing.Values[MembershipInitializedKey] = true;
            }
            if (initializeRetention)
            {
                NotificationRetention.CopyFrom(source, routing);
                routing.Values[InitializedKey] = true;
            }
        }

        var result = await update(routing);
        handle.LockLost.ThrowIfCancellationRequested();
        await storage.DehydrateAsync(routing);
        handle.LockLost.ThrowIfCancellationRequested();
        return result;
    }

    internal static async Task<long> ReadSequenceAsync(IStateflowsStorage storage, IStateflowsLock behaviorLock, BehaviorId publisher)
    {
        var id = GetId(publisher);
        await using var handle = await behaviorLock.AquireLockAsync(id);
        var routing = await storage.HydrateAsync(id);
        handle.LockLost.ThrowIfCancellationRequested();
        return NotificationRetention.CurrentSequence(routing);
    }

    internal static async Task ResetAsync(IStateflowsStorage storage, IStateflowsLock behaviorLock, BehaviorId publisher, long sequence)
    {
        var id = GetId(publisher);
        await using var handle = await behaviorLock.AquireLockAsync(id);
        var routing = await storage.HydrateAsync(id);
        routing.Subscribers.Clear();
        routing.TopicSubscribers.Clear();
        NotificationRetention.ClearThrough(routing, sequence);
        routing.Values[InitializedKey] = true;
        routing.Values[MembershipInitializedKey] = true;
        handle.LockLost.ThrowIfCancellationRequested();
        await storage.DehydrateAsync(routing);
        handle.LockLost.ThrowIfCancellationRequested();
    }
}
