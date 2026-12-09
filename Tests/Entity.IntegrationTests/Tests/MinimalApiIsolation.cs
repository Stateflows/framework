using System.Net;
using System.Text;
using System.Text.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Stateflows.Actions;
using Stateflows.Activities;
using Stateflows.Common;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Enums;
using Stateflows.Extensions.MinimalAPIs;
using Stateflows.Extensions.MinimalAPIs.Attributes;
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

    [Event("nextState")] public sealed class NextState;
    [Event("finishState")] public sealed class FinishState;
    [Event("adjustCount")] public record AdjustCount(int Amount);
    [Event("settingsQuery")] public record SettingsQuery(int Offset) : IQuery<int>;
    [Event("settingsView")] public record SettingsView(int Count);

    public interface ISettingsProfile
    {
        [Field(FieldAccess.Get | FieldAccess.Set | FieldAccess.Delete)] string? Nickname { get; set; }
    }

    public interface ISettingsEntity
    {
        [Field(FieldAccess.Get | FieldAccess.Set)] int Count { get; set; }
        [Field(FieldAccess.Get | FieldAccess.Set | FieldAccess.Delete)] string? Label { get; set; }
        [Field] int Hidden { get; set; }
        [Field(FieldAccess.Get), NoApiMapping] int Private { get; set; }
        [Field(FieldAccess.Get)] int Restricted { [Authorize(Policy = "read-settings")] get; set; }
        [StructuredField(FieldAccess.Get | FieldAccess.Set)] ISettingsProfile Profile { get; set; }
        [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Update | CollectionFieldAccess.Delete)]
        IDictionary<string, int> Values { get; }
        [Mutation] void Adjust(AdjustCount mutation) => Count += mutation.Amount;
        [Projection(PublishScope.Self)] SettingsView View => new(Count);
        [Query] int Read(SettingsQuery query) => Count + query.Offset;
    }

    private static StringContent JsonBody(object value)
        => new(JsonSerializer.Serialize(new { @event = value }), Encoding.UTF8, "application/json");

    [TestMethod]
    public async Task ExposedEntityOperationsUseOwnerMetadataAndSharedScopes()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddStateflowsMinimalAPIs();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime()
            .AddPayloads(payloads => payloads
                .AddPayload("settings.bump", payload => payload.AddField("amount", FieldType.Int32))
                .AddPayload("settings.skip", payload => payload.AddField("amount", FieldType.Int32)))
            .AddDefaultInstance(new StateMachineClass("expose"))
            .AddStateMachines(machines => machines.AddStateMachine("expose", machine => machine
                .AddEntity<ISettingsEntity>(entity => entity
                    .AddDefaultInitializer(context =>
                    {
                        context.Entity.Profile.Nickname = "initial";
                        context.Entity.Values.Add("one", 3);
                        context.Entity.Values.Add("a/b", 4);
                        context.Entity.Values.Add("a b", 5);
                    })
                    .AddPayloadMutation(["settings.bump", "settings.skip"],
                        context => context.Entity.Count += context.MutationEvent.Get<int>("amount")))
                .AddEntity<ISettingsEntity>("ProfileEntity")
                .AddEndpoints(endpoints =>
                {
                    endpoints.ExposeFieldSet<ISettingsEntity, int>(nameof(ISettingsEntity.Count));
                    endpoints.ExposeFieldDelete<ISettingsEntity>(nameof(ISettingsEntity.Label));
                    endpoints.ExposeFieldGet<ISettingsEntity, string>("Profile.Nickname");
                    endpoints.ExposeFieldSet<ISettingsEntity, string>("Profile.Nickname");
                    endpoints.ExposeFieldDelete<ISettingsEntity>("Profile.Nickname");
                    endpoints.ExposeFieldGet<ISettingsEntity, int>("Values['one']");
                    endpoints.ExposeFieldGet<ISettingsEntity, int>("Values['a/b']");
                    endpoints.ExposeFieldGet<ISettingsEntity, int>("Values['a b']");
                    endpoints.ExposeFieldSet<ISettingsEntity, int>("Values['one']");
                    endpoints.ExposeFieldDelete<ISettingsEntity>("Values['one']");
                    endpoints.ExposeFieldGet<ISettingsEntity, int>(nameof(ISettingsEntity.Restricted));
                    endpoints.ExposeFieldSet<int>("ProfileEntity", nameof(ISettingsEntity.Count));
                    endpoints.ExposeFieldGet<int>("ProfileEntity", nameof(ISettingsEntity.Count));
                    endpoints.ExposeMutation<ISettingsEntity, AdjustCount>();
                    endpoints.ExposePayloadMutation<ISettingsEntity>("settings.bump");
                    endpoints.ExposeProjection<ISettingsEntity, SettingsView>();
                    endpoints.ExposeQuery<ISettingsEntity, SettingsQuery, int>();
                })
                .AddInitialState("first", state => state
                    .AddEndpoints(endpoints => endpoints.ExposeFieldGet<ISettingsEntity, int>(nameof(ISettingsEntity.Count)))
                    .AddTransition<NextState>("second"))
                .AddState("second", state => state
                    .AddEndpoints(endpoints => endpoints.ExposeFieldGet<ISettingsEntity, int>(nameof(ISettingsEntity.Count)))
                    .AddTransition<FinishState>("third"))
                .AddState("third"))));
        await using var app = builder.Build();
        app.MapStateflowsMinimalAPIsEndpoints();
        var restricted = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Single(endpoint =>
                endpoint.RoutePattern.RawText == "/stateflows/stateMachines/expose/{instance}/settings/restricted");
        Assert.IsTrue(restricted.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(item => item.Policy == "read-settings"));
        await app.StartAsync();
        using var client = Client(app);
        const string root = "/stateflows/stateMachines/expose/one";
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync(
            "/stateflows/stateMachines/expose/uninitialized/settings/profile/nickname")).StatusCode);
        await GetJson(client, root + "/status?implicitInitialization=true");
        var set = await client.PutAsync(root + "/settings/count", JsonBody(5));
        Assert.AreEqual(HttpStatusCode.OK, set.StatusCode, await set.Content.ReadAsStringAsync() + "\n" +
            string.Join("\n", ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
                .OfType<RouteEndpoint>().Select(endpoint => endpoint.RoutePattern.RawText)));
        var read = await GetJson(client, root + "/settings/count");
        Assert.AreEqual(5, read.GetProperty("response").GetProperty("value").GetInt32());
        Assert.AreEqual("initial", (await GetJson(client, root + "/settings/profile/nickname"))
            .GetProperty("response").GetProperty("value").GetString());
        Assert.AreEqual(HttpStatusCode.OK, (await client.PutAsync(root + "/settings/profile/nickname", JsonBody("updated"))).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await client.DeleteAsync(root + "/settings/profile/nickname")).StatusCode);
        Assert.AreEqual(3, (await GetJson(client, root + "/settings/values/one")).GetProperty("response").GetProperty("value").GetInt32());
        Assert.AreEqual(4, (await GetJson(client, root + "/settings/values/a%2Fb")).GetProperty("response").GetProperty("value").GetInt32());
        Assert.AreEqual(5, (await GetJson(client, root + "/settings/values/a%20b")).GetProperty("response").GetProperty("value").GetInt32());
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync(root + "/settings/values/two")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await client.PutAsync(root + "/settings/values/one", JsonBody(9))).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await client.DeleteAsync(root + "/settings/values/one")).StatusCode);
        var id = read.GetProperty("metadata").GetProperty("id");
        Assert.IsTrue(id.ToString().Contains("expose", StringComparison.OrdinalIgnoreCase), read.ToString());
        Assert.IsFalse(id.ToString().Contains(".entity.", StringComparison.Ordinal), read.ToString());
        Assert.AreEqual(HttpStatusCode.OK, (await client.PutAsync(root + "/profile/count", JsonBody(17))).StatusCode);
        Assert.AreEqual(17, (await GetJson(client, root + "/profile/count")).GetProperty("response").GetProperty("value").GetInt32());
        Assert.AreEqual(HttpStatusCode.NotFound,
            (await client.GetAsync("/stateflows/entities/expose.entity.ProfileEntity/one/count")).StatusCode);
        Assert.IsTrue(Links(read).Any(link => link.EndsWith("/settings/count", StringComparison.Ordinal)));
        const string defaultRoot = "/stateflows/stateMachines/expose";
        Assert.AreEqual(HttpStatusCode.OK, (await client.PutAsync(defaultRoot + "/settings/count", JsonBody(8))).StatusCode);
        Assert.AreEqual(8, (await GetJson(client, defaultRoot + "/settings/count"))
            .GetProperty("response").GetProperty("value").GetInt32());
        Assert.AreEqual(HttpStatusCode.OK, (await client.PostAsync(root + "/settings/adjustCount", JsonBody(new { amount = 2 }))).StatusCode);
        var query = await client.PostAsync(root + "/settings/queries/settingsQuery", JsonBody(new { offset = 3 }));
        Assert.AreEqual(HttpStatusCode.OK, query.StatusCode);
        using var queryJson = JsonDocument.Parse(await query.Content.ReadAsStringAsync());
        Assert.AreEqual(10, queryJson.RootElement.GetProperty("response").GetInt32());
        Assert.AreEqual(HttpStatusCode.OK, (await client.PostAsync(root + "/settings/bump", JsonBody(new { amount = 4 }))).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.PostAsync(root + "/settings/skip", JsonBody(new { amount = 4 }))).StatusCode);
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
        using (var request = new HttpRequestMessage(HttpMethod.Get, root + "/settings/settingsView?stream=true"))
        using (var stream = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token))
        using (var reader = new StreamReader(await stream.Content.ReadAsStreamAsync(timeout.Token)))
        {
            Assert.AreEqual("text/event-stream", stream.Content.Headers.ContentType?.MediaType);
            var first = await ReadStreamEvent(reader, timeout.Token);
            Assert.AreEqual(11, first.GetProperty("payload").GetProperty("count").GetInt32());
            Assert.AreEqual(new StateMachineId("expose", "one").BehaviorId, StreamSender(first));
            Assert.AreEqual(HttpStatusCode.OK, (await client.PostAsync(root + "/settings/adjustCount", JsonBody(new { amount = 1 }))).StatusCode);
            var next = await ReadStreamEvent(reader, timeout.Token);
            Assert.AreEqual(12, next.GetProperty("payload").GetProperty("count").GetInt32());
            Assert.AreEqual(new StateMachineId("expose", "one").BehaviorId, StreamSender(next));
        }
        Assert.AreEqual(HttpStatusCode.OK, (await client.PostAsync(root + "/nextState", JsonBody(new { }))).StatusCode);
        Assert.AreEqual(12, (await GetJson(client, root + "/settings/count")).GetProperty("response").GetProperty("value").GetInt32());
        Assert.AreEqual(HttpStatusCode.OK, (await client.PostAsync(root + "/finishState", JsonBody(new { }))).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync(root + "/settings/count")).StatusCode);
        var view = await GetJson(client, root + "/settings/settingsView");
        Assert.IsFalse(view.GetProperty("links").EnumerateArray().Any(link =>
            link.GetProperty("method").GetString() == "GET" &&
            link.GetProperty("href").GetString()!.EndsWith("/settings/count", StringComparison.Ordinal)));
    }

    private static BehaviorId StreamSender(JsonElement notification)
        => notification.GetProperty("headers").GetProperty(EventHeaderNames.SenderId)
            .Deserialize<BehaviorId>(new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static async Task<JsonElement> ReadStreamEvent(StreamReader reader, CancellationToken cancellationToken)
    {
        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken)
                ?? throw new EndOfStreamException("Event stream ended unexpectedly.");
            if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                using var document = JsonDocument.Parse(line["data: ".Length..]);
                return document.RootElement.Clone();
            }
        }
    }

    [TestMethod]
    public void ExposingEntityEndpointRequiresMinimalApiServices()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddStateMachines(machines =>
            machines.AddStateMachine("missing-minimal-api-services", machine => machine
                .AddEntity<ISettingsEntity>()
                .AddInitialState("waiting")
                .AddEndpoints(endpoints => endpoints.ExposeFieldGet<ISettingsEntity, int>(nameof(ISettingsEntity.Count))))));
        using var app = builder.Build();
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => app.MapStateflowsMinimalAPIsEndpoints());
        StringAssert.Contains(error.Message, "AddStateflowsMinimalAPIs()");
    }

    [TestMethod]
    public void ExposingDifferentEntitiesAtSameRouteFailsMapping()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddStateflowsMinimalAPIs();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddStateMachines(machines =>
            machines.AddStateMachine("colliding-exposures", machine => machine
                .AddEntity<ISettingsEntity>("ProfileEntity")
                .AddEntity<ISettingsEntity>("IProfileEntity")
                .AddInitialState("waiting")
                .AddEndpoints(endpoints =>
                {
                    endpoints.ExposeFieldGet<int>("ProfileEntity", nameof(ISettingsEntity.Count));
                    endpoints.ExposeFieldGet<int>("IProfileEntity", nameof(ISettingsEntity.Count));
                }))));
        using var app = builder.Build();
        Assert.ThrowsExactly<InvalidOperationException>(() => app.MapStateflowsMinimalAPIsEndpoints());
    }

    [TestMethod]
    public void ExposingInaccessibleEntityFieldFailsMapping()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddStateflowsMinimalAPIs();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddStateMachines(machines =>
            machines.AddStateMachine("invalid-expose", machine => machine
                .AddEntity<ISettingsEntity>()
                .AddInitialState("waiting")
                .AddEndpoints(endpoints => endpoints.ExposeFieldGet<ISettingsEntity, int>(nameof(ISettingsEntity.Hidden))))));
        using var app = builder.Build();
        Assert.ThrowsExactly<InvalidOperationException>(() => app.MapStateflowsMinimalAPIsEndpoints());
    }

    [TestMethod]
    public void ExposingExcludedFieldOrGenericPayloadFailsMapping()
    {
        static WebApplication Build(System.Action<IEndpointsBuilder> configure)
        {
            var builder = WebApplication.CreateBuilder();
            builder.Services.AddStateflowsMinimalAPIs();
            builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddStateMachines(machines =>
                machines.AddStateMachine("invalid-expose", machine => machine
                    .AddEntity<ISettingsEntity>()
                    .AddInitialState("waiting")
                    .AddEndpoints(configure))));
            return builder.Build();
        }

        using var excluded = Build(endpoints => endpoints.ExposeFieldGet<ISettingsEntity, int>(nameof(ISettingsEntity.Private)));
        Assert.ThrowsExactly<InvalidOperationException>(() => excluded.MapStateflowsMinimalAPIsEndpoints());
        using var payload = Build(endpoints => endpoints.ExposeMutation<ISettingsEntity, Payload>());
        Assert.ThrowsExactly<InvalidOperationException>(() => payload.MapStateflowsMinimalAPIsEndpoints());
    }

    [TestMethod]
    public async Task ExposedEntityFieldFollowsActivityNodeScope()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        ConfigureScopeAuthentication(builder.Services);
        builder.Services.AddStateflowsMinimalAPIs();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddActivities(activities =>
            activities.AddActivity("expose-activity", activity => activity
                .AddEntity<ISettingsEntity>()
                .AddInitial(initial => initial.AddControlFlow("waiting"))
                .AddStructuredActivity("waiting", node => node
                    .AddInitial(initial => initial.AddControlFlow("receive"))
                    .AddAcceptEventAction<Verify>("receive", _ => Task.CompletedTask)
                    .AddEndpoints(endpoints => endpoints.ExposeFieldGet<ISettingsEntity, int>(nameof(ISettingsEntity.Count))
                        .RequireAuthorization("child")))
                .AddEndpoints(endpoints =>
                {
                    endpoints.ExposeFieldSet<ISettingsEntity, int>(nameof(ISettingsEntity.Count));
                    endpoints.ExposeFieldGet<ISettingsEntity, int>(nameof(ISettingsEntity.Count)).RequireAuthorization("parent");
                }))));
        await using var app = builder.Build();
        app.MapStateflowsMinimalAPIsEndpoints();
        await app.StartAsync();
        using var client = Client(app);
        const string root = "/stateflows/activities/expose-activity/one";
        await GetJson(client, root + "/status?implicitInitialization=true");
        Assert.AreEqual(HttpStatusCode.OK, (await client.PutAsync(root + "/settings/count", JsonBody(13))).StatusCode);
        client.DefaultRequestHeaders.Add("X-Scope", "parent");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await client.GetAsync(root + "/settings/count")).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Scope");
        client.DefaultRequestHeaders.Add("X-Scope", "child");
        var result = await GetJson(client, root + "/settings/count");
        Assert.AreEqual(13, result.GetProperty("response").GetProperty("value").GetInt32());
        Assert.IsFalse(result.GetProperty("metadata").GetProperty("id").ToString().Contains(".entity.", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ExposedEntityRoutesRespectOwnerDefinitionVersion()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddStateflowsMinimalAPIs();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddStateMachines(machines => machines
            .AddStateMachine("versioned-expose", 1, machine => machine
                .AddEntity<ISettingsEntity>()
                .AddInitialState("first")
                .AddEndpoints(endpoints =>
                {
                    endpoints.ExposeFieldGet<ISettingsEntity, int>(nameof(ISettingsEntity.Count));
                    endpoints.ExposeFieldSet<ISettingsEntity, int>(nameof(ISettingsEntity.Count));
                }))
            .AddStateMachine("versioned-expose", 2, machine => machine
                .AddInitialState("second")
                .AddEndpoints(endpoints =>
                {
                    endpoints.ExposeFieldGet<ISettingsEntity, int>(nameof(ISettingsEntity.Count));
                    endpoints.ExposeFieldSet<ISettingsEntity, int>(nameof(ISettingsEntity.Count));
                }))));
        await using var app = builder.Build();
        app.MapStateflowsMinimalAPIsEndpoints();
        await app.StartAsync();
        using var client = Client(app);
        client.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, "2");
        const string root = "/stateflows/stateMachines/versioned-expose/one";
        await GetJson(client, root + "/status?implicitInitialization=true");
        Assert.AreEqual(HttpStatusCode.OK, (await client.PutAsync(root + "/settings/count", JsonBody(9))).StatusCode);
        var read = await GetJson(client, root + "/settings/count");
        Assert.AreEqual(9, read.GetProperty("response").GetProperty("value").GetInt32());
        Assert.AreEqual(2, read.GetProperty("metadata").GetProperty("definitionVersion").GetInt32());
    }

    private sealed class ScopeAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var value = Request.Headers["X-Scope"].ToString();
            if (string.IsNullOrEmpty(value))
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim("scope", value)], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    private static void ConfigureScopeAuthentication(IServiceCollection services)
    {
        services.AddAuthentication("scope").AddScheme<AuthenticationSchemeOptions, ScopeAuthenticationHandler>("scope", _ => { });
        services.AddAuthorization(options =>
        {
            foreach (var name in new[] { "parent", "child", "left", "right" })
                options.AddPolicy(name, policy => policy.RequireClaim("scope", name));
        });
    }

    [TestMethod]
    public async Task ExposedEndpointUsesMostSpecificActiveScopeConventions()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        ConfigureScopeAuthentication(builder.Services);
        builder.Services.AddOpenApi();
        builder.Services.AddStateflowsMinimalAPIs();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddStateMachines(machines =>
            machines.AddStateMachine("scoped-conventions", machine => machine
                .AddEntity<ISettingsEntity>()
                .AddEndpoints(endpoints => endpoints.ExposeFieldSet<ISettingsEntity, int>(nameof(ISettingsEntity.Count)))
                .AddInitialCompositeState("parent", parent => parent
                    .AddEndpoints(endpoints => endpoints.ExposeFieldGet<ISettingsEntity, int>(nameof(ISettingsEntity.Count))
                        .RequireAuthorization("parent"))
                    .AddInitialState("child", child => child
                        .AddEndpoints(endpoints => endpoints.ExposeFieldGet<ISettingsEntity, int>(nameof(ISettingsEntity.Count))
                            .RequireAuthorization("child"))
                        .AddTransition<NextState>("other"))
                    .AddState("other")))));
        await using var app = builder.Build();
        app.MapStateflowsMinimalAPIsEndpoints();
        app.MapOpenApi();
        await app.StartAsync();
        using var client = Client(app);
        var document = await GetJson(client, "/openapi/v1.json");
        var description = document.GetProperty("paths")
            .GetProperty("/stateflows/stateMachines/scoped-conventions/{instance}/settings/count")
            .GetProperty("get").GetProperty("description").GetString();
        StringAssert.Contains(description!, "active behavior scope");
        const string root = "/stateflows/stateMachines/scoped-conventions/one";
        await GetJson(client, root + "/status?implicitInitialization=true");
        Assert.AreEqual(HttpStatusCode.OK, (await client.PutAsync(root + "/settings/count", JsonBody(5))).StatusCode);
        client.DefaultRequestHeaders.Add("X-Scope", "child");
        Assert.AreEqual(HttpStatusCode.OK, (await client.GetAsync(root + "/settings/count")).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Scope");
        client.DefaultRequestHeaders.Add("X-Scope", "parent");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await client.GetAsync(root + "/settings/count")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await client.PostAsync(root + "/nextState", JsonBody(new { }))).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await client.GetAsync(root + "/settings/count")).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Scope");
        client.DefaultRequestHeaders.Add("X-Scope", "child");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await client.GetAsync(root + "/settings/count")).StatusCode);
    }

    [TestMethod]
    public async Task ExposedEndpointUsesFirstRegisteredEqualDepthScope()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        ConfigureScopeAuthentication(builder.Services);
        builder.Services.AddStateflowsMinimalAPIs();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddStateMachines(machines =>
            machines.AddStateMachine("parallel-conventions", machine => machine
                .AddEntity<ISettingsEntity>()
                .AddEndpoints(endpoints => endpoints.ExposeFieldSet<ISettingsEntity, int>(nameof(ISettingsEntity.Count)))
                .AddInitialOrthogonalState("parallel", parallel => parallel
                    .AddRegion(region => region.AddInitialState("left", state =>
                        state.AddEndpoints(endpoints => endpoints.ExposeFieldGet<ISettingsEntity, int>(nameof(ISettingsEntity.Count))
                            .RequireAuthorization("left"))))
                    .AddRegion(region => region.AddInitialState("right", state =>
                        state.AddEndpoints(endpoints => endpoints.ExposeFieldGet<ISettingsEntity, int>(nameof(ISettingsEntity.Count))
                            .RequireAuthorization("right"))))))));
        await using var app = builder.Build();
        app.MapStateflowsMinimalAPIsEndpoints();
        await app.StartAsync();
        using var client = Client(app);
        const string root = "/stateflows/stateMachines/parallel-conventions/one";
        await GetJson(client, root + "/status?implicitInitialization=true");
        Assert.AreEqual(HttpStatusCode.OK, (await client.PutAsync(root + "/settings/count", JsonBody(5))).StatusCode);
        client.DefaultRequestHeaders.Add("X-Scope", "left");
        Assert.AreEqual(HttpStatusCode.OK, (await client.GetAsync(root + "/settings/count")).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Scope");
        client.DefaultRequestHeaders.Add("X-Scope", "right");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await client.GetAsync(root + "/settings/count")).StatusCode);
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
