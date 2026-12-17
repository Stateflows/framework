using Stateflows.StateMachines;

namespace Stateflows.Examples.Dashboard;

internal sealed record StartChecks;
internal sealed record PassQualityCheck;
internal sealed record PassSecurityCheck;
internal sealed record PauseRelease;
internal sealed record ResumeRelease;
internal sealed record PublishRelease;

internal sealed class ReleaseCoordination : IStateMachine
{
    public static void Build(IStateMachineBuilder machine) => machine
        .AddInitialCompositeState("Preparing release", preparation => preparation
            .AddTransition<PauseRelease>("On hold")
            .AddHistory("Resume preparation")
            .AddInitialState("Draft", draft => draft.AddTransition<StartChecks>("Dispatch checks"))
            .AddFork("Dispatch checks", fork => fork
                .AddTransition("Quality pending")
                .AddTransition("Security pending"))
            .AddOrthogonalState("Parallel checks", checks => checks
                .AddRegion(quality => quality
                    .AddInitialState("Quality pending", pending => pending.AddTransition<PassQualityCheck>("Quality passed"))
                    .AddState("Quality passed", passed => passed.AddDefaultTransition("Checks complete")))
                .AddRegion(security => security
                    .AddInitialState("Security pending", pending => pending.AddTransition<PassSecurityCheck>("Security passed"))
                    .AddState("Security passed", passed => passed.AddDefaultTransition("Checks complete"))))
            .AddJoin("Checks complete", join => join.AddTransition("Ready to publish"))
            .AddState("Ready to publish", ready => ready.AddTransition<PublishRelease>("Published")))
        .AddState("On hold", hold => hold.AddTransition<ResumeRelease>("Resume preparation"))
        .AddFinalState("Published");
}

internal sealed record ClassifyIncident(bool Critical, bool SecurityRelated);
internal sealed record ResolveIncident;

internal sealed class IncidentTriage : IStateMachine
{
    public static void Build(IStateMachineBuilder machine) => machine
        .AddInitialState("Incident reported", reported => reported.AddTransition<ClassifyIncident>("Assess severity"))
        .AddJunction("Assess severity", junction => junction
            .AddTransition("Emergency response", urgent => urgent
                .AddGuard(context => context.ExecutionTrigger is ClassifyIncident { Critical: true }))
            .AddElseTransition("Choose response team"))
        .AddChoice("Choose response team", choice => choice
            .AddTransition("Security response", security => security
                .AddGuard(context => context.ExecutionTrigger is ClassifyIncident { SecurityRelated: true }))
            .AddElseTransition("Operations response"))
        .AddState("Emergency response", response => response.AddTransition<ResolveIncident>("Resolved"))
        .AddState("Security response", response => response.AddTransition<ResolveIncident>("Resolved"))
        .AddState("Operations response", response => response.AddTransition<ResolveIncident>("Resolved"))
        .AddFinalState("Resolved");
}
