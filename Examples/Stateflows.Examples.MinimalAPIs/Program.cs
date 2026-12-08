using Scalar.AspNetCore;
using Stateflows;
using Stateflows.Actions;
using Stateflows.Activities;
using Stateflows.Common;
using Stateflows.Entities;
using Stateflows.Examples.MinimalAPIs;
using Stateflows.Extensions.MinimalAPIs;
using Stateflows.Payloads;
using Stateflows.StateMachines;

var builder = WebApplication.CreateBuilder(args);
if (!builder.Environment.IsDevelopment())
    throw new InvalidOperationException("This example is development-only and has no authentication or durable storage.");

builder.Services.AddOpenApi();
builder.Services.AddStateflowsMinimalAPIs();
builder.Services.AddStateflows(stateflows => stateflows
    .UseFullNamesFor(TypedElements.None)
    .AddDefaultInstance(new StateMachineClass("defaultWorkflow"))
    .AddDefaultInstance(new ActivityClass("defaultPipeline"))
    .AddDefaultInstance(new ActionClass("defaultLogger"))
    .AddPayloads(payloads => payloads
        .AddPayload("notice", payload => payload.AddField("message", FieldType.String))
        .AddPayload("lookupReply", payload => payload.AddField("message", FieldType.String))
        .AddRequest("lookup", "lookupReply", payload => payload.AddField("message", FieldType.String)))
    // Builder-registered custom endpoints use the last visited definition's default-instance flag.
    .AddStateMachines(machines => machines
        .AddStateMachine("defaultWorkflow", machine => machine.AddInitialState("open", state => state
            .AddInternalTransition<DescribeWorkflow>(transition => transition
                .AddEffect(context => context.Event.Respond(new WorkflowDescription("open", context.Event.Prefix))))))
        .AddStateMachine("workflow", machine => machine
            .AddEntity<IProfile>()
            .AddEndpoints(endpoints =>
            {
                endpoints.AddGet("/about", () => Results.Ok(new { description = "Workflow custom endpoint" }));
                endpoints.ExposeFieldGet<IProfile, string>(nameof(IProfile.Name));
                endpoints.ExposeFieldSet<IProfile, string>(nameof(IProfile.Name));
                endpoints.ExposeFieldSet<IProfile, string>(nameof(IProfile.Nickname));
                endpoints.ExposeFieldDelete<IProfile>(nameof(IProfile.Nickname));
                endpoints.ExposeMutation<IProfile, RenameProfile>();
                endpoints.ExposePayloadMutation<IProfile>("notice");
                endpoints.ExposeProjection<IProfile, ProfileSummary>();
                endpoints.ExposeQuery<IProfile, GetGreeting, string>();
            })
            .AddInitialState("open", state => state
                .AddEndpoints(endpoints =>
                {
                    endpoints.AddGet("/open-only", () => Results.Ok(new { state = "open" }));
                    endpoints.ExposeFieldGet<IProfile, string>(nameof(IProfile.Nickname));
                })
                .AddInternalTransition<DescribeWorkflow>(transition => transition
                    .AddEffect(context => context.Event.Respond(new WorkflowDescription("open", context.Event.Prefix))))
                .AddInternalPayloadTransition(["notice"])
                .AddInternalPayloadTransition(["lookup"], transition => transition.AddEffect(context =>
                    context.Event.Respond(context.Behavior.ServiceProvider.GetRequiredService<IPayloadFactory>()
                        .Create("lookupReply", reply => reply.Set("message", context.Event.Get<string>("message"))))))
                .AddTransition<CloseWorkflow>("closed"))
            .AddState("closed", state => state.AddTransition<ReopenWorkflow>("open"))))
    .AddActivities(activities => activities
        .AddActivity("defaultPipeline", activity => activity
            .AddInputPin<Sample>(pin => pin.AddFlow<OutputPin<Sample>>())
            .AddOutputPin<Sample>())
        .AddActivity("pipeline", activity => activity
            .AddEntity<IProfile>("pipelineProfile")
            .AddEndpoints(endpoints =>
            {
                endpoints.AddGet("/about", () => Results.Ok(new { description = "Pipeline custom endpoint" }));
                endpoints.ExposeFieldGet<string>("pipelineProfile", nameof(IProfile.Name));
                endpoints.ExposeMutation<RenameProfile>("pipelineProfile");
            })
            .AddInputPin<Sample>(pin => pin.AddFlow("transform"))
            .AddAction("transform", context =>
            {
                foreach (var sample in context.GetTokensOfType<Sample>())
                {
                    var reading = new Reading(sample.Value * 2);
                    context.Output(reading);
                    context.Behavior.Publish(reading, new Dictionary<string, object>
                    {
                        [EventHeaderNames.Topic] = "pipeline:readings"
                    });
                }
                return Task.CompletedTask;
            }, node => node.Reentrant().AddFlow<Reading, OutputPin<Reading>>())
            .AddOutputPin<Reading>()
            .AddPayloadInputPin(["notice"], pin => pin.AddFlow("noticeOutput"))
            .AddPayloadOutputPin(["notice"], "noticeOutput", _ => { })
            .AddAcceptPayloadEventAction(["notice"], "noticeReceived", context =>
            {
                Console.WriteLine($"Pipeline notice: {context.Event.Get<string>("message")}");
                return Task.CompletedTask;
            })
            .AddAcceptEventAction<SetLabel>("label", context =>
            {
                Console.WriteLine($"Pipeline label: {context.Event.Label}");
                return Task.CompletedTask;
            })))
    .AddActions(actions => actions
        .AddAction("defaultLogger", context =>
        {
            foreach (var message in context.GetTokensOfType<LogMessage>())
                Console.WriteLine($"Default action: {message.Text}");
            return Task.CompletedTask;
        }, action => action.AddConsumedEvent<LogMessage>())
        .AddAction<CustomAction>("customAction")
        .AddAction("logger", context =>
        {
            foreach (var message in context.GetTokensOfType<LogMessage>())
                Console.WriteLine($"Action: {message.Text}");
            foreach (var notice in context.GetTokensOfType<Payload>())
                Console.WriteLine($"Action notice: {notice.Get<string>("message")}");
            return Task.CompletedTask;
        }, action => action.AddConsumedEvent<LogMessage>().AddConsumedPayloadEvent(["notice"])))
    .AddEntities(entities => entities.AddEntity<IProfile>("profile")));

builder.Host.UseOrleans(silo => silo
    .UseLocalhostClustering(
        siloPort: builder.Configuration.GetValue("Orleans:SiloPort", 11117),
        gatewayPort: builder.Configuration.GetValue("Orleans:GatewayPort", 30007),
        serviceId: "minimal-apis-example",
        clusterId: "minimal-apis-example")
    .AddMemoryGrainStorageAsDefault()
    .UseInMemoryReminderService()
    .AddStateflowsRuntime());

var app = builder.Build();
app.MapOpenApi();
app.MapScalarApiReference();
app.MapGet("/", () => Results.Redirect("/scalar/v1")).ExcludeFromDescription();
app.MapStateflowsMinimalAPIsEndpoints();
app.Run();

public partial class Program;
