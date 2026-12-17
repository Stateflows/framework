using System.Net;
using Stateflows;
using Stateflows.Actions;
using Stateflows.Activities;
using Stateflows.Common;
using Stateflows.Entities;
using Stateflows.Examples.Dashboard;
using Stateflows.MAF;
using Stateflows.MAF.AIAgents;
using Stateflows.StateMachines;
using Stateflows.Tools.Dashboard.Inspection;

var builder = WebApplication.CreateBuilder(args);
if (!builder.Environment.IsDevelopment())
    throw new InvalidOperationException("The dashboard example runs only in Development.");
builder.Services.AddProblemDetails();

builder.Services.AddStateflows(stateflows => stateflows
    .UseFullNamesFor(TypedElements.None)
    .AddOpenTelemetry()
    .AddDashboard()
    .AddDashboardInspection(new InspectionOptions
    {
        EnableLiveDebugging = true,
        EnableTraceHeaders = true,
        EnableTraceCollection = true,
        CanInspect = (principal, tenant, _) => principal.Identity?.IsAuthenticated == true && tenant == "host",
        CanReadValues = (principal, tenant, _) => principal.Identity?.IsAuthenticated == true && tenant == "host",
        Values =
        [
            InspectionValueRule.Context<int>(new(BehaviorType.StateMachine, Review.Retail), Review.ApprovalLimitKey),
            InspectionValueRule.EntityField<int>(new(BehaviorType.Entity, ReviewCounter.Name), nameof(ReviewCounter.Count))
        ]
    })
    .AddStateMachines(machines => machines
        .AddStateMachine<Review>(Review.Retail)
        .AddStateMachine(Review.Wholesale, 1, machine => machine.AddInitialState("Legacy review"))
        .AddStateMachine<Review>(Review.Wholesale, version: 2)
        .AddStateMachine<ReleaseCoordination>(nameof(ReleaseCoordination))
        .AddStateMachine<IncidentTriage>(nameof(IncidentTriage)))
    .AddActivities(activities => activities.AddActivity<ReviewAudit>(ReviewAudit.Name))
    .AddActions(actions => actions
        .AddAction<ApprovalReceipt>("Receipt")
        .AddAction<ApprovalReceipt>("StatelessReceipt", buildAction: action => action.SetIsStateless(true)))
    .AddAIAgents(agents => agents.AddAIAgent("ReviewAssistant",
        (_, _) => Task.FromResult<Microsoft.Agents.AI.AIAgent>(new ReviewAssistant())))
    .AddEntities(entities => entities.AddEntity<ReviewCounter>(ReviewCounter.Name, counter => counter
        .AddDefaultInitializer(context => context.Entity.Count = 0)
        .AddMutation<CountReview>(context => context.Entity.Count++))));

builder.Host.UseOrleans(silo => silo
    .UseLocalhostClustering(builder.Configuration.GetValue("Orleans:SiloPort", 11129),
        builder.Configuration.GetValue("Orleans:GatewayPort", 30029),
        serviceId: "dashboard-example", clusterId: "dashboard-example")
    .AddMemoryGrainStorageAsDefault()
    .UseInMemoryReminderService()
    .AddStateflowsRuntime());

var app = builder.Build();
var frontendPort = app.Configuration.GetValue<int?>("Inspection:FrontendPort");
app.UseExceptionHandler();
app.Use(async (context, next) =>
{
    if (context.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address)
        || context.Request.Host.Host != "127.0.0.1")
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    if (frontendPort is > 0 and <= 65535 && HttpMethods.IsGet(context.Request.Method) &&
        (context.Request.Path == "/stateflows/inspection" || context.Request.Path == "/stateflows/inspection/" ||
         context.Request.Path == "/stateflows/inspection/index.html"))
    {
        context.Response.Redirect($"http://127.0.0.1:{frontendPort}/stateflows/inspection/");
        return;
    }
    await next(context);
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseStateflowsDashboard();
app.Run();
