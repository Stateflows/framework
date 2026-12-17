using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Stateflows.Common.Locator;
using Stateflows.Common.Utilities;

namespace Stateflows.Common.Engine;

internal static class BehaviorOutputDelivery
{
    internal static async Task DispatchAsync(IBehaviorLocator locator, BehaviorId sender, BehaviorCall caller,
        List<TokenHolder> tokens, bool completed, string error = null)
    {
        if (!locator.TryLocateBehavior(caller.CallerId, out var behavior))
            throw new InvalidOperationException($"Output caller '{caller.CallerId}' was not found.");

        using (behavior)
        {
            await caller.DeliveryGate.WaitAsync();
            try
            {
                var output = new BehaviorOutput
                {
                    CallId = caller.CallId, Sequence = caller.Sequence, Tokens = tokens,
                    Completed = completed, Error = error
                };
                foreach (var token in tokens)
                    token.IsStreamed = true;
                var headers = new Dictionary<string, object>
                {
                    [EventHeaderNames.Stream] = true,
                    [EventHeaderNames.NoImplicitInitialization] = true,
                    [EventHeaderNames.NoBubbling] = true,
                    [EventHeaderNames.NoForwarding] = true
                };
                var envelope = output.ToEventHolder(sender);
                var result = behavior is BehaviorProxy proxy
                    ? await proxy.SendFromFrameworkAsync(envelope, headers)
                    : await behavior.SendAsync(envelope, headers);
                if (result.Status != EventStatus.Consumed && result.Status != EventStatus.Accepted)
                    throw new InvalidOperationException($"Output delivery to '{caller.CallerId}' failed: {result.Status}.");
                caller.Sequence++;
            }
            finally
            {
                caller.DeliveryGate.Release();
            }
        }
    }
}
