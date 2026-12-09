using Scalar.AspNetCore;
using Stateflows;
using Stateflows.Common;
using Stateflows.Examples.VersionedStateMachines;
using Stateflows.Extensions.MinimalAPIs;
using Stateflows.StateMachines;

var builder = WebApplication.CreateBuilder(args);

if (!builder.Environment.IsDevelopment())
    throw new InvalidOperationException("This example is development-only: behavior instances are stored in memory.");

builder.Services.AddOpenApi();
builder.Services.AddStateflowsMinimalAPIs();
builder.Services.AddProblemDetails();
builder.Services.AddStateflows(stateflows => stateflows
    .UseFullNamesFor(TypedElements.None)
    .AddLegacyRuntime()
    .AddStateMachines(DocumentPublishing.Register));

var app = builder.Build();
app.UseExceptionHandler();
app.MapOpenApi();
app.MapScalarApiReference();
app.MapGet("/", () => Results.Redirect("/scalar/v1")).ExcludeFromDescription();
app.MapStateflowsMinimalAPIsEndpoints(api => api.ConfigureStateMachines(machines =>
    machines.ConfigureStateMachine(DocumentPublishing.Name, behavior => behavior
        .ConfigureVersions([2], version => version.ConfigureEventEndpoint<Approve>(endpoint =>
            endpoint.ConfigureHandler(handler => handler.WithDescription("Approves a document using definition version 2.")))))));
app.Run();

public partial class Program;
