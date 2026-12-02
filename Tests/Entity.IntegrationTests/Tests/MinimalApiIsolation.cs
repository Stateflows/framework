using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Stateflows.Actions;
using Stateflows.Activities;
using Stateflows.Common;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Enums;
using Stateflows.Extensions.MinimalAPIs;
using Stateflows.Extensions.MinimalAPIs.Interfaces;
using Stateflows.Payloads;
using Stateflows.StateMachines;

namespace Entity.IntegrationTests.Tests;

[TestClass]
public sealed class MinimalApiIsolation
{
    [Event("verify")]
    public sealed class Verify;

    public interface ILayerEntity
    {
        [Field(FieldAccess.Get | FieldAccess.Set)]
        int Count { get; set; }

        [Mutation]
        void Increment(Verify mutation) => Count++;
    }

    public record ReadLayerCount(int Offset) : IQuery<int>;

    public interface IQueriedLayerEntity
    {
        [Field] int Count { get; set; }
        [Query] int Read(ReadLayerCount query) => Count + query.Offset;
    }

    public sealed class Waiting : IStateEndpoints
    {
        public static void RegisterEndpoints(IEndpointsBuilder endpoints)
            => endpoints.AddGet("/typed", (IStateEndpointContext context) => context.Response("typed"));
    }

    public sealed class StructuredWaiting : IStructuredActivityNodeEndpoints
    {
        public static void RegisterEndpoints(IEndpointsBuilder endpoints)
            => endpoints.AddGet("/typed-node", (IActivityNodeEndpointContext context) => context.Response("typed-node"));
    }

    public sealed class UserInterceptor : EndpointDefinitionInterceptor
    {
        public override IEnumerable<BehaviorClass> FilterBehaviorClasses(IEnumerable<BehaviorClass> classes)
            => classes.Where(c => c.Type == BehaviorType.StateMachine);
    }

    private static WebApplication BuildHost(string suffix)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddStateflows(sf => sf
            .AddLegacyRuntime()
            .AddDefaultInstance(new StateMachineClass("workflow"))
            .AddPayloads(payloads => payloads.AddPayload("signal", _ => { }))
            .AddStateMachines(machines => machines
                .AddStateMachine("workflow", machine => machine
                    .AddInitialState<Waiting>("waiting", state => state
                        .AddInternalTransition<Verify>(_ => { })
                        .AddInternalPayloadTransition(["signal"])
                        .AddEndpoints(endpoints => endpoints.AddGet($"/state-{suffix}",
                            (IStateEndpointContext context) => context.Response(suffix))))
                    .AddEndpoints(endpoints => endpoints.AddGet($"/summary-{suffix}",
                        (IStateMachineEndpointContext context) => context.Response(suffix))))
                .AddStateMachine("without-default", machine => machine.AddInitialState("waiting")))
            .AddActivities(activities => activities.AddActivity("activity", activity => activity
                .AddInitial(initial => initial.AddControlFlow("waiting"))
                .AddStructuredActivity<StructuredWaiting>("waiting", node => node
                    .AddInitial(initial => initial.AddControlFlow("receive"))
                    .AddAcceptEventAction<Verify>("receive", _ => Task.CompletedTask))
                .AddInputPin<int>(pin => pin.AddFlow<OutputPin<int>>())
                .AddOutputPin<int>()
                .AddEndpoints(endpoints => endpoints.AddGet($"/summary-{suffix}",
                    (IActivityEndpointContext context) => context.Response(suffix)))))
            .AddActions(actions => actions.AddAction("action", _ => Task.CompletedTask,
                action => action.AddConsumedEvent<Verify>()))
            .AddEntities(entities => entities.AddEntity<ILayerEntity>("entity")));
        return builder.Build();
    }

    private static HttpClient Client(WebApplication app)
        => new() { BaseAddress = new Uri(app.Urls.Single()) };

    private static async Task<JsonElement> GetJson(HttpClient client, string route)
    {
        using var response = await client.GetAsync(route);
        var text = await response.Content.ReadAsStringAsync();
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, text);
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static string[] Links(JsonElement body)
        => body.GetProperty("links").EnumerateArray().Select(link => link.GetProperty("href").GetString()!).ToArray();

    private static void AssertLayerLinks(JsonElement body, string prefix)
    {
        var links = Links(body);
        Assert.IsNotEmpty(links);
        Assert.IsTrue(links.All(link => link.StartsWith($"{prefix}/", StringComparison.Ordinal)),
            string.Join(", ", links));
        var operations = body.GetProperty("links").EnumerateArray()
            .Select(link => $"{link.GetProperty("method").GetString()} {link.GetProperty("href").GetString()}").ToArray();
        Assert.AreEqual(operations.Length, operations.Distinct().Count(), "Links must not accumulate across mappings or hosts.");
    }

    [TestMethod]
    public async Task CustomEndpointCanQueryRelatedEntity()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddStateMachines(machines =>
            machines.AddStateMachine("query-endpoint", machine => machine
                .AddEntity<IQueriedLayerEntity>(entity => entity.AddDefaultInitializer(context => context.Entity.Count = 5))
                .AddInitialState("waiting")
                .AddEndpoints(endpoints => endpoints.AddGet("/read", async (IStateMachineEndpointContext context) =>
                {
                    var result = await context.Behavior.TryQueryAsync<IQueriedLayerEntity, ReadLayerCount, int>(new(3));
                    Assert.AreEqual((true, 8), result);
                    return context.Response(result.Result);
                })))));
        await using var app = builder.Build();
        app.MapStateflowsMinimalAPIsEndpoints();
        await app.StartAsync();
        using var client = Client(app);
        await GetJson(client, "/stateflows/stateMachines/query-endpoint/one/status?implicitInitialization=true");
        await GetJson(client, "/stateflows/stateMachines/query-endpoint/one/read");
    }

    [TestMethod]
    public async Task ParallelHostsKeepRoutesAndLinksLocal()
    {
        const int count = 8;
        var remaining = count;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Task.WhenAll(Enumerable.Range(0, count).Select(index => Task.Run(async () =>
        {
            var suffix = $"host-{index}";
            var prefix = $"/api-{index}";
            await using var app = BuildHost(suffix);
            if (Interlocked.Decrement(ref remaining) == 0)
                ready.SetResult();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
            app.MapStateflowsMinimalAPIsEndpoints(api => api.SetApiRoutePrefix(prefix));
            await app.StartAsync();
            using var client = Client(app);

            var status = await GetJson(client, $"{prefix}/stateMachines/workflow/one/status?implicitInitialization=true");
            var links = Links(status);
            AssertLayerLinks(status, prefix);
            CollectionAssert.Contains(links, $"{prefix}/stateMachines/workflow/one/summary-{suffix}");
            CollectionAssert.Contains(links, $"{prefix}/stateMachines/workflow/one/state-{suffix}");
            CollectionAssert.Contains(links, $"{prefix}/stateMachines/workflow/one/typed");
            Assert.IsFalse(links.Any(link => link.Contains("summary-host-") && !link.EndsWith(suffix)));

            var custom = await GetJson(client, $"{prefix}/stateMachines/workflow/one/summary-{suffix}");
            AssertLayerLinks(custom, prefix);
            var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
                .OfType<RouteEndpoint>().Select(endpoint => endpoint.RoutePattern.RawText!).ToArray();
            Assert.IsFalse(routes.Any(route => route.Contains("summary-host-") && !route.EndsWith(suffix)));
        })));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MultipleLayersKeepSettingsAndLinksIndependent(bool dashboardFirst)
    {
        await using var app = BuildHost("layer");
        void MapUser() => app.MapStateflowsMinimalAPIsEndpoints(api => api
            .SetApiRoutePrefix("/user/")
            .AddEndpointDefinitionInterceptor<UserInterceptor>()
            .ConfigureStateMachines(machines => machines.ConfigureStateMachine("workflow", machine => machine
                .ConfigureEventEndpoint<Verify>(endpoint => endpoint.Disable())))
            .ConfigureAllCustomEndpoints(endpoint => endpoint.UpdateRoute(route => $"{route}-user")));
        void MapDashboard() => app.MapStateflowsMinimalAPIsEndpoints(api => api.SetApiRoutePrefix("dashboard"));
        if (dashboardFirst)
        {
            MapDashboard();
            MapUser();
        }
        else
        {
            MapUser();
            MapDashboard();
        }

        await app.StartAsync();
        using var client = Client(app);
        var userClasses = await GetJson(client, "/user/classes");
        var dashboardClasses = await GetJson(client, "/dashboard/classes");
        Assert.IsTrue(userClasses.EnumerateArray().All(c => c.GetProperty("type").GetString() == BehaviorType.StateMachine));
        Assert.IsTrue(dashboardClasses.GetArrayLength() > userClasses.GetArrayLength());

        foreach (var prefix in new[] { "/user", "/dashboard" })
        {
            var suffix = prefix == "/user" ? "-user" : "";
            var status = await GetJson(client, $"{prefix}/stateMachines/workflow/one/status?implicitInitialization=true");
            var links = Links(status);
            AssertLayerLinks(status, prefix);
            Assert.AreEqual(prefix == "/dashboard", links.Contains($"{prefix}/stateMachines/workflow/one/verify"));
            CollectionAssert.Contains(links, $"{prefix}/stateMachines/workflow/one/summary-layer{suffix}");
            CollectionAssert.Contains(links, $"{prefix}/stateMachines/workflow/one/typed{suffix}");
            var custom = await GetJson(client, $"{prefix}/stateMachines/workflow/one/summary-layer{suffix}");
            AssertLayerLinks(custom, prefix);
            var typed = await GetJson(client, $"{prefix}/stateMachines/workflow/one/typed{suffix}");
            AssertLayerLinks(typed, prefix);

            foreach (var family in new[] { "activities/activity", "actions/action", "entities/entity" })
            {
                var behavior = await GetJson(client, $"{prefix}/{family}/one/status?implicitInitialization=true");
                AssertLayerLinks(behavior, prefix);
                if (family == "activities/activity")
                {
                    CollectionAssert.Contains(Links(behavior), $"{prefix}/{family}/one/typed-node{suffix}");
                    var node = await GetJson(client, $"{prefix}/{family}/one/typed-node{suffix}");
                    AssertLayerLinks(node, prefix);
                    var activity = await GetJson(client, $"{prefix}/{family}/one/summary-layer{suffix}");
                    AssertLayerLinks(activity, prefix);
                }
            }
        }

        using var body = new StringContent("{\"event\":{}}", Encoding.UTF8, "application/json");
        using var disabled = await client.PostAsync("/user/stateMachines/workflow/one/verify", body);
        Assert.AreEqual(HttpStatusCode.NotFound, disabled.StatusCode);
        using var dashboardBody = new StringContent("{\"event\":{}}", Encoding.UTF8, "application/json");
        using var enabled = await client.PostAsync("/dashboard/stateMachines/workflow/one/verify", dashboardBody);
        Assert.AreEqual(HttpStatusCode.OK, enabled.StatusCode);
    }

    [TestMethod]
    public async Task DefaultInstanceCustomEndpointsUseTheirOwnBehaviorSettings()
    {
        await using var app = BuildHost("default");
        app.MapStateflowsMinimalAPIsEndpoints();
        await app.StartAsync();
        using var client = Client(app);
        await GetJson(client, "/stateflows/stateMachines/workflow/status?implicitInitialization=true");
        var custom = await GetJson(client, "/stateflows/stateMachines/workflow/summary-default");
        CollectionAssert.Contains(Links(custom), "/stateflows/stateMachines/workflow/summary-default");
        await GetJson(client, "/stateflows/stateMachines/workflow/typed");
        var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Select(endpoint => endpoint.RoutePattern.RawText!).ToArray();
        CollectionAssert.DoesNotContain(routes, "/stateflows/stateMachines/without-default/status");
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("stateflows")]
    public async Task RecreatedHostsDoNotAccumulateLinks(string prefix)
    {
        string[]? previous = null;
        for (var index = 0; index < 3; index++)
        {
            await using var app = BuildHost("sequential");
            app.MapStateflowsMinimalAPIsEndpoints(api => api.SetApiRoutePrefix(prefix));
            await app.StartAsync();
            using var client = Client(app);
            var pathPrefix = prefix.Length == 0 ? "" : $"/{prefix}";
            var status = await GetJson(client, $"{pathPrefix}/stateMachines/workflow/one/status?implicitInitialization=true");
            var links = Links(status);
            AssertLayerLinks(status, pathPrefix);
            if (previous != null)
                CollectionAssert.AreEquivalent(previous, links);
            previous = links;
        }
    }

    [TestMethod]
    public async Task ActivityNodeMetadataIsNotSharedBetweenHosts()
    {
        WebApplication BuildActivityHost(bool structured)
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.SetMinimumLevel(LogLevel.Error);
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddActivities(activities =>
                activities.AddActivity("node-scope", activity =>
                {
                    activity.AddInitial(initial => initial.AddControlFlow("waiting"));
                    if (structured)
                    {
                        activity.AddStructuredActivity("waiting", node => node
                            .AddInitial(initial => initial.AddControlFlow("receive"))
                            .AddAcceptEventAction<Verify>("receive", _ => Task.CompletedTask)
                            .AddEndpoints(endpoints => endpoints.AddGet("/node",
                                (IActivityNodeEndpointContext context) => Results.Ok(context.Node))));
                    }
                    else
                    {
                        activity.AddAcceptEventAction<Verify>("waiting", _ => Task.CompletedTask);
                    }
                    activity.AddEndpoints(endpoints => endpoints.AddGet("/nodes",
                        (IActivityEndpointContext context) => Results.Ok(context.ActiveNodes.GetAllNodes()
                            .Select(node => node.Value))));
                })));
            return builder.Build();
        }

        await using var first = BuildActivityHost(false);
        first.MapStateflowsMinimalAPIsEndpoints();
        await first.StartAsync();
        await using var second = BuildActivityHost(true);
        second.MapStateflowsMinimalAPIsEndpoints();
        await second.StartAsync();
        using var firstClient = Client(first);
        using var secondClient = Client(second);
        foreach (var client in new[] { firstClient, secondClient })
            await GetJson(client, "/stateflows/activities/node-scope/one/status?implicitInitialization=true");

        var firstNodes = await GetJson(firstClient, "/stateflows/activities/node-scope/one/nodes");
        var secondNodes = await GetJson(secondClient, "/stateflows/activities/node-scope/one/nodes");
        Assert.AreEqual((int)NodeType.AcceptEventAction, firstNodes.EnumerateArray()
            .Single(node => node.GetProperty("name").GetString() == "waiting").GetProperty("nodeType").GetInt32());
        Assert.AreEqual((int)NodeType.StructuredActivity, secondNodes.EnumerateArray()
            .Single(node => node.GetProperty("name").GetString() == "waiting").GetProperty("nodeType").GetInt32());
        var scopedNode = await GetJson(secondClient, "/stateflows/activities/node-scope/one/node");
        Assert.AreEqual((int)NodeType.StructuredActivity, scopedNode.GetProperty("nodeType").GetInt32());
    }
}
