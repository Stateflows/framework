using Microsoft.AspNetCore.Http;
using Stateflows.Common;
using Stateflows.Extensions.MinimalAPIs;
using Stateflows.Extensions.MinimalAPIs.Interfaces;
using Stateflows.StateMachines;

namespace Stateflows.Examples.VersionedStateMachines;

public sealed class Submit;
public sealed class Approve;
public sealed class Reject;
public sealed class Publish;
public sealed record ReviewPolicyDetails(string[] Checks);

public static class DocumentPublishing
{
    public const string Name = "DocumentPublishing";

    // Reuse the same registration callback for routes that are compatible across versions.
    private static readonly System.Action<IEndpointsBuilder> SharedEndpoints = endpoints =>
        endpoints.AddGet("/summary", (IStateMachineEndpointContext context) => context.Response(new
        {
            document = context.Behavior.Id.Instance,
            states = context.CurrentStates.GetAllNodes().Select(node => node.Value.Name).ToArray()
        }));

    public static void Register(IStateMachinesBuilder machines)
    {
        machines
            .AddStateMachine(Name, 1, machine => machine
                .AddEndpoints(SharedEndpoints)
                .AddEndpoints(endpoints => endpoints.AddGet("/policy",
                    () => TypedResults.Ok("Publish directly after submission.")))
                .AddEndpoints(endpoints => endpoints.AddGet("/direct-publishing",
                    (IBehaviorEndpointContext context) => context.Response(new
                    {
                        policy = "Version 1: a submitted document can be published without review."
                    })))
                .AddInitialState("Draft", state => state.AddTransition<Submit>("ReadyToPublish"))
                .AddState("ReadyToPublish", state => state.AddTransition<Publish>("Published"))
                .AddState("Published"))
            .AddStateMachine(Name, 2, machine => machine
                .AddEndpoints(SharedEndpoints)
                .AddEndpoints(endpoints => endpoints.AddGet("/policy",
                    () => TypedResults.Ok(new ReviewPolicyDetails(["Check accuracy", "Check spelling", "Approve or reject"]))))
                .AddEndpoints(endpoints => endpoints.AddGet("/review-policy",
                    (IBehaviorEndpointContext context) => context.Response(new
                    {
                        policy = "Version 2: approval is required before publishing; rejection returns to Draft."
                    })))
                .AddInitialState("Draft", state => state.AddTransition<Submit>("InReview"))
                .AddState("InReview", state => state
                    .AddEndpoints(endpoints => endpoints.AddGet("/review-checklist",
                        (IBehaviorEndpointContext context) => context.Response(new
                        {
                            checks = new[] { "Check accuracy", "Check spelling", "Approve or reject" }
                        })))
                    .AddTransition<Approve>("ReadyToPublish")
                    .AddTransition<Reject>("Draft"))
                .AddState("ReadyToPublish", state => state.AddTransition<Publish>("Published"))
                .AddState("Published"));
    }
}
