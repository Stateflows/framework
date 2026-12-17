using Stateflows.Actions;
using Stateflows.Activities;
using Stateflows.Common;
using Stateflows.Entities.Attributes;
using Stateflows.StateMachines;

namespace Stateflows.Examples.Dashboard;

internal sealed record Approve(decimal Total);

internal sealed class Review : IStateMachine
{
    internal const string Retail = "RetailReview";
    internal const string Wholesale = "WholesaleReview";
    internal const string ApprovalLimitKey = "approvalLimit";

    public static void Build(IStateMachineBuilder machine) => machine
        .AddInitialState("Awaiting approval", state => state
            .AddOnEntry(async context => { await context.Behavior.Values.SetAsync(ApprovalLimitKey, 1000); })
            .AddOnEntry(async context => { await context.Behavior.Values.SetAsync("reviewIsOpen", true); })
            .AddOnExit(async context => { await context.Behavior.Values.SetAsync("reviewIsOpen", false); })
            .AddOnExit(async context => { await context.Behavior.Values.SetAsync("reviewClosedAt", DateTimeOffset.UtcNow); })
            .AddDoActivity<PrepareReview>()
            .AddTransition<Approve>("Approved", transition => transition
                .AddGuard(async context => context.Event.Total <= await context.Behavior.Values.GetOrDefaultAsync(ApprovalLimitKey, 1000))
                .AddEffect(async context =>
                {
                    var source = context.Behavior.Id;
                    var id = new ActivityId(ReviewAudit.Name, $"{source.Name}:{source.Instance}");
                    if (!context.TryLocateActivity(id, out var audit))
                        throw new InvalidOperationException("The review audit activity is not available.");
                    using (audit)
                    {
                        var initialized = await audit.SendAsync(new Initialize());
                        var status = await audit.GetStatusAsync();
                        if (status.Response is null)
                            throw new InvalidOperationException($"Audit status unavailable: {initialized.Status}, {status.Status}.");
                    }
                }))
            .AddElseTransition<Approve>("Manual review"))
        .AddState("Approved", state => state.AddDoAction<ApprovalReceipt>())
        .AddState("Manual review");
}

internal sealed class PrepareReview : IActivity
{
    public static void Build(IActivityBuilder activity) => activity
        .AddEntity<ReviewCounter>("Checklist count")
        .AddInitial(initial => initial.AddControlFlow("Collect checklist"))
        .AddAction("Collect checklist", context =>
        {
            context.Output(2);
            return Task.CompletedTask;
        }, action => action.AddFlow<int>("Count checks"))
        .AddAction("Count checks", context =>
        {
            context.Output(context.GetTokensOfType<int>().Sum());
            return Task.CompletedTask;
        }, action => action.AddFlow<int>("Checklist result"))
        .AddOutputPin<int>("Checklist result", _ => { });
}

internal sealed class ReviewAudit : IActivity
{
    internal const string Name = "ReviewAudit";

    public static void Build(IActivityBuilder activity) => activity
        .AddInputPin<int>(pin => pin.AddFlow("Register audit"))
        .AddAction("Register audit", _ => Task.CompletedTask);
}

public interface ReviewCounter
{
    internal const string Name = "ReviewCounter";
    [Field(FieldAccess.Get | FieldAccess.Set)]
    int Count { get; set; }
}

internal sealed record CountReview;

internal sealed class ApprovalReceipt(ILogger<ApprovalReceipt> logger) : IAction
{
    public Task ExecuteAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Approval receipt issued.");
        return Task.CompletedTask;
    }
}
