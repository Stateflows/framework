using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Stateflows.Activities.Context.Classes;
using Stateflows.Activities.Streams;
using Stateflows.Common;
using Stateflows.Common.Engine;
using Stateflows.Common.Utilities;

namespace Stateflows.Activities.Engine;

internal partial class Executor
{
    internal async Task InvokeBehaviorAsync(ActionContext context, string behaviorType, string behaviorName,
        BehaviorInstanceIdSelectorAsync<Stateflows.Activities.Context.Interfaces.IActionContext> instanceIdSelector)
    {
        var calls = Context.PendingBehaviorCalls;
        var output = Context.EventHolder?.BoxedPayload as BehaviorOutput;
        PendingBehaviorCall responseCall;
        lock (calls)
            responseCall = output == null ? null : calls.FirstOrDefault(call =>
                call.Id == output.CallId && call.NodeIdentifier == context.Node.Identifier);
        if (responseCall != null)
        {
            lock (calls)
            {
                context.OutputTokens.AddRange(output.Tokens);
                context.SuppressControlOutput = !output.Completed;
                if (output.Completed)
                {
                    calls.Remove(responseCall);
                    if (!calls.Any(candidate => candidate.NodeIdentifier == context.Node.Identifier))
                        lock (Context.ActiveNodes)
                            Context.ActiveNodes.Remove(context.Node.Identifier);
                }
            }
            if (output.Error != null)
                throw new InvalidOperationException($"Embedded behavior '{responseCall.BehaviorId}' failed: {output.Error}");
            return;
        }

        var id = Guid.NewGuid();
        var instance = await EmbeddedBehaviorInstanceId.SelectAsync(Context.Id.Instance, id.ToString("N"),
            context, instanceIdSelector);
        var behaviorId = new BehaviorId(behaviorType, behaviorName, instance);
        var scope = context.NodeScope.ServiceProvider.CreateAsyncScope();
        var dispatched = false;
        IBehavior behavior = null;
        try
        {
            var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
            if (!locator.TryLocateBehavior(behaviorId, out behavior))
                throw new InvalidOperationException($"Embedded behavior '{behaviorId}' was not found.");
            lock (calls)
            {
                if (calls.Any(call => call.NodeIdentifier == context.Node.Identifier && call.ThreadId == context.NodeScope.ThreadId))
                    throw new InvalidOperationException($"Node '{context.Node.Name}' already awaits behavior output in this scope.");
                if (calls.Any(call => call.BehaviorId == behaviorId))
                    throw new InvalidOperationException($"Embedded behavior '{behaviorId}' already has a pending call.");
                calls.Add(new PendingBehaviorCall
                {
                    Id = id,
                    NodeIdentifier = context.Node.Identifier,
                    ThreadId = context.NodeScope.ThreadId,
                    BehaviorId = behaviorId
                });
                lock (Context.ActiveNodes)
                    Context.ActiveNodes[context.Node.Identifier] = context.NodeScope.ThreadId;
            }
            context.AwaitingBehaviorOutput = true;
            var caller = new BehaviorCall { CallerId = Context.Id, CallId = id };
            var headers = new Dictionary<string, object>
            {
                [BehaviorCall.HeaderName] = caller,
                [EventHeaderNames.BehaviorEmbedding] = new BehaviorEmbedding
                {
                    ParentId = Context.Id,
                    OwnerId = Context.Context.ContextOwnerId ?? Context.Id
                }
            };
            var input = new TokensInputEvent
            {
                Tokens = context.InputTokens.Where(token => token.PayloadType != typeof(ControlToken)).ToList()
            };
            dispatched = true;
            _ = ObserveBehaviorCallAsync(scope, behavior, input, headers, caller);
        }
        finally
        {
            if (!dispatched)
            {
                behavior?.Dispose();
                await scope.DisposeAsync();
            }
        }
    }

    private async Task ObserveBehaviorCallAsync(AsyncServiceScope scope, IBehavior behavior, TokensInputEvent input,
        Dictionary<string, object> headers, BehaviorCall caller)
    {
        try
        {
            await using var lifetime = scope;
            using (behavior)
            {
                string error;
                try
                {
                    var result = await behavior.SendAsync(input, headers);
                    if (result.Status is EventStatus.Consumed or EventStatus.Initialized)
                        return;
                    error = $"Invocation returned {result.Status}.";
                    logger.LogError("Embedded behavior {BehaviorId} failed: {Error}", behavior.Id, error);
                }
                catch (Exception exception)
                {
                    error = exception.Message;
                    logger.LogError(exception, "Embedded behavior {BehaviorId} invocation failed.", behavior.Id);
                }
                try
                {
                    await BehaviorOutputDelivery.DispatchAsync(scope.ServiceProvider.GetRequiredService<IBehaviorLocator>(),
                        behavior.Id, caller, [], true, error);
                }
                catch (Exception exception)
                {
                    logger.LogError(exception, "Failed to return invocation failure from {BehaviorId} to {CallerId}.",
                        behavior.Id, caller.CallerId);
                }
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Embedded behavior {BehaviorId} invocation cleanup failed.", behavior.Id);
        }
    }

    private Task DeliverOutputAsync(List<TokenHolder> tokens, bool completed)
        => BehaviorOutputDelivery.DispatchAsync(NodeScope.ServiceProvider.GetRequiredService<IBehaviorLocator>(),
            Context.Id, Context.Caller, tokens, completed);

    private async Task<EventStatus> ProcessBehaviorOutputAsync(BehaviorOutput output, BehaviorId? sender)
    {
        var calls = Context.PendingBehaviorCalls;
        PendingBehaviorCall call;
        lock (calls)
        {
            call = calls.FirstOrDefault(candidate => candidate.Id == output.CallId && candidate.BehaviorId == sender);
            if (call == null || output.Sequence < call.NextSequence || !call.Outputs.TryAdd(output.Sequence, output))
                return EventStatus.Rejected;
            if (call.Processing)
                return EventStatus.Consumed;
            call.Processing = true;
        }
        var draining = true;
        try
        {
            while (true)
            {
                lock (calls)
                {
                    if (!call.Outputs.Remove(call.NextSequence, out output))
                    {
                        call.Processing = false;
                        draining = false;
                        return EventStatus.Consumed;
                    }
                    call.NextSequence++;
                }
                using var execution = Context.BeginEventExecution();
                Context.SetEvent(output.ToEventHolder(call.BehaviorId));
                try
                {
                    for (var node = Graph.AllNodes[call.NodeIdentifier]; node != null; node = node.Parent)
                        Context.NodesToExecute.Add(node);
                    await ExecuteGraphAsync();
                }
                finally
                {
                    Context.ClearEvent();
                }
                if (output.Completed)
                    return EventStatus.Consumed;
            }
        }
        finally
        {
            if (draining)
                lock (calls)
                    call.Processing = false;
        }
    }
}
