using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Stateflows.Actions;
using Stateflows.Activities;
using Stateflows.Common;
using Stateflows.Common.Context;
using Stateflows.Common.Utilities;
using Stateflows.Common.Interfaces;
using Stateflows.Entities;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Enums;
using Stateflows.Extensions.MinimalAPIs;
using Stateflows.Extensions.MinimalAPIs.Attributes;
using Stateflows.Extensions.MinimalAPIs.Interfaces;
using Stateflows.Payloads;
using Stateflows.StateMachines;

namespace Entity.IntegrationTests.Tests;

public sealed class VersionedOldEvent;
public sealed class VersionedNewEvent;
public sealed class VersionedSharedEvent;
public sealed class VersionedRoleEvent;

[NotificationWatch<BehaviorInfo>]
public sealed class DispatchOnlyEvent;

public sealed class DispatchOnlyEmptyQuery : IRequest<string>;

[Event("dispatch")]
public sealed class DispatchContractV1
{
    public required int Value { get; set; }
}

[Event("dispatch")]
public sealed class DispatchContractV2
{
    public required string Value { get; set; }
}

[Event("query")]
public sealed class DispatchQueryV1 : IRequest<DispatchContractV1>
{
    public required int Value { get; set; }
}

[Event("query")]
public sealed class DispatchQueryV2 : IRequest<DispatchContractV2>
{
    public required string Value { get; set; }
}

public sealed class VersionedOldAction : IActionEndpoints
{
    public Task ExecuteAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public static void RegisterEndpoints(IEndpointsBuilder endpoints) => endpoints.AddGet("/old-action", () => "old");
}

public sealed class VersionedNewAction : IActionEndpoints
{
    public Task ExecuteAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public static void RegisterEndpoints(IEndpointsBuilder endpoints) => endpoints.AddGet("/new-action", () => "new");
}

public interface IVersionedEntityV1
{
    [Field(FieldAccess.Get)]
    int OldValue { get; set; }

    [Field(FieldAccess.Get)]
    int SharedValue { get; set; }
}

public interface IVersionedEntityV2
{
    [Field(FieldAccess.Get)]
    int NewValue { get; set; }

    [Field(FieldAccess.Get)]
    int SharedValue { get; set; }
}

public interface IVersionedEntityConflict
{
    [Field(FieldAccess.Get)]
    string SharedValue { get; set; }
}

public interface IVersionRulesHiddenInitializer
{
    [Initializer]
    void Initialize(HiddenApiMutation @event) { }
}

[TestClass]
public class VersionedMinimalApis
{
    private sealed class DispatchOnlyProbe
    {
        public List<(object Payload, Dictionary<string, object> Headers)> Dispatches { get; } = [];
        public int Sends { get; set; }
        public bool Dispatched { get; set; }
        public EventStatus ResultStatus { get; set; } = EventStatus.Dispatched;
    }

    private sealed class DispatchOnlyProvider(DispatchOnlyProbe probe) : IBehaviorProvider
    {
        public bool IsLocal => true;
        public IEnumerable<BehaviorClass> BehaviorClasses =>
            [new StateMachineClass("dispatch-only"), new ActivityClass("dispatch-only"), new ActionClass("dispatch-only"), new EntityClass("dispatch-only")];
        public event Stateflows.Common.Utilities.ActionAsync<IBehaviorProvider>? BehaviorClassesChanged { add { } remove { } }
        public bool TryProvideBehavior(BehaviorId id, out IBehavior behavior)
        {
            behavior = new DispatchOnlyBehavior(id, probe);
            return BehaviorClasses.Contains(id.BehaviorClass);
        }
    }

    private sealed class DispatchOnlyBehavior(BehaviorId id, DispatchOnlyProbe probe) : IBehavior
    {
        public BehaviorId Id => id;
        public void Dispose() { }
        public Task<SendResult> SendAsync<TEvent>(TEvent @event, IDictionary<string, object>? headers = null)
        {
            probe.Sends++;
            return Task.FromResult(new SendResult(EventStatus.Initialized, new EventValidation(true)));
        }
        public Task<SendResult> DispatchAsync<TEvent>(TEvent @event, IDictionary<string, object>? headers = null)
        {
            var payload = @event is EventHolder holder ? holder.BoxedPayload : (object)@event!;
            probe.Dispatches.Add((payload, headers == null ? [] : new Dictionary<string, object>(headers)));
            probe.Dispatched = true;
            return Task.FromResult(new SendResult(probe.ResultStatus, new EventValidation(true)));
        }
        public Task<RequestResult<TResponse>> RequestAsync<TResponse>(IRequest<TResponse> request, IDictionary<string, object>? headers = null)
        {
            if (probe.Dispatched || request is not BehaviorInfoRequest)
                throw new InvalidOperationException("Dispatch-only execution must not await a response or query status after dispatch.");
            var info = new BehaviorInfo { Id = Id, DefinitionVersion = 1, BehaviorStatus = BehaviorStatus.Initialized };
            return Task.FromResult(new RequestResult<TResponse>(new RequestResult(info.ToEventHolder(), EventStatus.Consumed)));
        }
        public Task<IWatcher> WatchAsync<TNotification>(Func<TNotification, Task> handler, DateTime? replayNotificationsSince = null)
            => throw new InvalidOperationException("Dispatch-only execution must not subscribe.");
        public Task<IWatcher> WatchAsync(string[] names, Func<EventHolder, Task> handler, DateTime? replayNotificationsSince = null)
            => throw new InvalidOperationException("Dispatch-only execution must not subscribe.");
        public Task<IEnumerable<TNotification>> GetNotificationsAsync<TNotification>(DateTime? since = null)
            => throw new InvalidOperationException("Dispatch-only execution must not retrieve notifications.");
        public Task<IEnumerable<EventHolder>> GetNotificationsAsync(string[] names, DateTime? since = null)
            => throw new InvalidOperationException("Dispatch-only execution must not retrieve notifications.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DispatchOnlyUsesDispatchAcrossGeneratedEndpointsWithoutSubscriptionsOrResponseQueries(bool stream)
    {
        var probe = new DispatchOnlyProbe();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton<IBehaviorProvider>(new DispatchOnlyProvider(probe));
        builder.Services.AddAuthentication("dispatch-only")
            .AddScheme<AuthenticationSchemeOptions, DispatchAuthenticationHandler>("dispatch-only", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddOpenApi();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime()
            .AddDefaultInstance(new StateMachineClass("dispatch-only"))
            .AddDefaultInstance(new ActivityClass("dispatch-only"))
            .AddDefaultInstance(new ActionClass("dispatch-only"))
            .AddPayloads(payloads => payloads
                .AddPayload("dispatchPayload", _ => { })
                .AddPayload("dispatchReply", _ => { })
                .AddRequest("dispatchQuery", "dispatchReply", _ => { }))
            .AddStateMachines(m => m.AddStateMachine("dispatch-only", s => s.AddInitialState("start", state => state
                .AddInternalTransition<DispatchOnlyEvent>(_ => { })
                .AddInternalTransition<DispatchContractV1>(_ => { })
                .AddInternalTransition<DispatchQueryV1>(_ => { })
                .AddInternalTransition<DispatchOnlyEmptyQuery>(_ => { })
                .AddInternalTransition<AuthorizedMutation>(_ => { })
                .AddInternalPayloadTransition(["dispatchPayload", "dispatchQuery"]))))
            .AddActivities(a => a.AddActivity("dispatch-only", activity => activity
                .AddInputPin<int>(_ => { }).AddPayloadInputPin(["dispatchPayload"], _ => { })))
            .AddActions(a => a.AddAction("dispatch-only", _ => Task.CompletedTask))
            .AddEntities(e => e.AddEntity<ICounterApiTemplate>("dispatch-only")));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapStateflowsMinimalAPIsEndpoints();
        app.MapOpenApi();
        await app.StartAsync();
        var sends = probe.Sends;
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(5) };
        http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, "1");
        var empty = new { requestedNotifications = new[] { "missing-notification" } };
        var body = new { @event = new { value = 7 }, requestedNotifications = new[] { "missing-notification" } };
        var cases = new List<(HttpMethod Method, string Path, object? Body, Type Event)>
        {
            (HttpMethod.Post, "stateMachines/dispatch-only/a/dispatchOnlyEvent", empty, typeof(DispatchOnlyEvent)),
            (HttpMethod.Post, "stateMachines/dispatch-only/a/dispatch", body, typeof(DispatchContractV1)),
            (HttpMethod.Post, "stateMachines/dispatch-only/a/query", body, typeof(DispatchQueryV1)),
            (HttpMethod.Post, "stateMachines/dispatch-only/a/dispatchOnlyEmptyQuery", empty, typeof(DispatchOnlyEmptyQuery)),
            (HttpMethod.Post, "stateMachines/dispatch-only/a/dispatchPayload", empty, typeof(Payload)),
            (HttpMethod.Post, "stateMachines/dispatch-only/a/dispatchQuery", empty, typeof(PayloadRequest)),
            (HttpMethod.Post, "stateMachines/dispatch-only/dispatchOnlyEvent", empty, typeof(DispatchOnlyEvent)),
            (HttpMethod.Post, "stateMachines/dispatch-only/dispatch", body, typeof(DispatchContractV1)),
            (HttpMethod.Post, "stateMachines/dispatch-only/query", body, typeof(DispatchQueryV1)),
            (HttpMethod.Post, "stateMachines/dispatch-only/dispatchOnlyEmptyQuery", empty, typeof(DispatchOnlyEmptyQuery)),
            (HttpMethod.Post, "stateMachines/dispatch-only/dispatchPayload", empty, typeof(Payload)),
            (HttpMethod.Post, "stateMachines/dispatch-only/dispatchQuery", empty, typeof(PayloadRequest)),
            (HttpMethod.Post, "stateMachines/dispatch-only/a/initialize", empty, typeof(Initialize)),
            (HttpMethod.Post, "actions/dispatch-only/a/initialize", null, typeof(Initialize)),
            (HttpMethod.Post, "entities/dispatch-only/a/initialize", empty, typeof(Initialize)),
            (HttpMethod.Post, "entities/dispatch-only/a/counterIncrement", new { @event = new { amount = 1 } }, typeof(CounterIncrement)),
            (HttpMethod.Put, "entities/dispatch-only/a/count", new { @event = 5, requestedNotifications = new[] { "missing" } }, typeof(FieldState<int>)),
            (HttpMethod.Get, "entities/dispatch-only/a/count", null, typeof(FieldStateRequest<int>)),
            (HttpMethod.Get, "entities/dispatch-only/a/counterView", null, typeof(ProjectionRequest<CounterView>)),
            (HttpMethod.Get, "entities/dispatch-only/a/counterSummary", null, typeof(ProjectionRequest<CounterSummary>)),
            (HttpMethod.Post, "activities/dispatch-only/a/input/int32?sendAsStream=true", new { tokens = new[] { 3 } }, typeof(TokensInput<int>)),
            (HttpMethod.Post, "activities/dispatch-only/input/int32", new { tokens = new[] { 3 } }, typeof(TokensInput<int>)),
            (HttpMethod.Post, "activities/dispatch-only/a/input/dispatchPayload", empty, typeof(TokensInput)),
            (HttpMethod.Post, "activities/dispatch-only/input/dispatchPayload", empty, typeof(TokensInput)),
        };
        foreach (var (family, status) in new[]
                 {
                     ("stateMachines", typeof(StateMachineInfoRequest)), ("activities", typeof(ActivityInfoRequest)),
                     ("actions", typeof(BehaviorInfoRequest)), ("entities", typeof(EntityInfoRequest))
                 })
        {
            cases.Add((HttpMethod.Get, family + "/dispatch-only/a/status", null, status));
            if (family != "entities")
                cases.Add((HttpMethod.Get, family + "/dispatch-only/status", null, status));
            cases.Add((HttpMethod.Delete, family + "/dispatch-only/a", null, typeof(Reset)));
            if (family is "stateMachines" or "activities" or "actions")
                cases.Add((HttpMethod.Post, family + "/dispatch-only/a/finalize", null, typeof(Finalize)));
        }
        foreach (var test in cases)
        {
            probe.Dispatched = false;
            using var request = new HttpRequestMessage(test.Method, "/stateflows/" + test.Path +
                (test.Path.Contains('?') ? "&" : "?") + $"dispatchOnly=true&stream={stream.ToString().ToLowerInvariant()}")
            {
                Content = test.Body == null ? null : JsonContent.Create(test.Body)
            };
            using var response = await http.SendAsync(request);
            var json = await response.Content.ReadAsStringAsync();
            Assert.AreEqual(HttpStatusCode.Accepted, response.StatusCode, test.Path + ": " + json);
            Assert.IsTrue(test.Event.IsInstanceOfType(probe.Dispatches.Last().Payload), test.Path);
            Assert.IsTrue(probe.Dispatches.Last().Headers.ContainsKey(EventHeaderNames.HttpContext), test.Path);
            Assert.AreEqual("1", probe.Dispatches.Last().Headers[EventHeaderNames.BehaviorVersion], test.Path);
            Assert.AreEqual(test.Path.Contains("sendAsStream=true"),
                probe.Dispatches.Last().Headers.ContainsKey(EventHeaderNames.Stream), test.Path);
            if (stream)
                Assert.AreEqual("", json, test.Path);
            else
            {
                using var envelope = JsonDocument.Parse(json);
                Assert.AreEqual("Dispatched", envelope.RootElement.GetProperty("statusText").GetString(), test.Path);
                Assert.IsFalse(envelope.RootElement.TryGetProperty("response", out _), test.Path);
                Assert.IsFalse(envelope.RootElement.TryGetProperty("notifications", out _), test.Path);
                Assert.IsTrue(envelope.RootElement.GetProperty("metadata").TryGetProperty("id", out _), test.Path);
            }
        }
        Assert.AreEqual(cases.Count, probe.Dispatches.Count);
        Assert.AreEqual(sends, probe.Sends);
        probe.Dispatched = false;
        using var unauthorized = await http.PostAsJsonAsync(
            "/stateflows/stateMachines/dispatch-only/a/authorizedMutation?dispatchOnly=true",
            new { @event = new { amount = 1 } });
        Assert.AreEqual(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.AreEqual(cases.Count, probe.Dispatches.Count);
        probe.Dispatched = false;
        using var missing = await http.PostAsJsonAsync(
            $"/stateflows/stateMachines/dispatch-only/a/dispatch?dispatchOnly=true&stream={stream}", empty);
        Assert.AreEqual(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.AreEqual(cases.Count, probe.Dispatches.Count);
        probe.Dispatched = false;
        using var ignoredNames = await http.PostAsJsonAsync(
            $"/stateflows/stateMachines/dispatch-only/a/dispatchPayload?dispatchOnly=true&stream={stream}",
            new { requestedNotifications = 123 });
        Assert.AreEqual(HttpStatusCode.Accepted, ignoredNames.StatusCode);
        probe.Dispatched = false;
        probe.ResultStatus = EventStatus.Undelivered;
        using var failure = await http.PostAsJsonAsync($"/stateflows/stateMachines/dispatch-only/a/dispatchOnlyEvent?dispatchOnly=true&stream={stream}", empty);
        Assert.AreEqual(HttpStatusCode.NotFound, failure.StatusCode);

        using var document = JsonDocument.Parse(await http.GetStringAsync("/openapi/v1.json"));
        foreach (var test in cases)
        {
            var path = "/stateflows/" + test.Path.Split('?')[0].Replace("/a/", "/{instance}/");
            if (path.EndsWith("/a"))
                path = path[..^2] + "/{instance}";
            var operation = document.RootElement.GetProperty("paths").GetProperty(path).GetProperty(test.Method.Method.ToLowerInvariant());
            var parameter = operation.GetProperty("parameters").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "dispatchOnly");
            Assert.IsFalse(parameter.GetProperty("schema").GetProperty("default").GetBoolean(), path);
            StringAssert.Contains(parameter.GetProperty("description").GetString()!, "202");
            Assert.IsTrue(operation.GetProperty("responses").TryGetProperty("202", out _), path);
        }
    }

    [TestMethod]
    public async Task DispatchOnlyReturnsWhileAnEarlierEventIsStillExecuting()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddStateMachines(m =>
            m.AddStateMachine("dispatch-busy", s => s.AddInitialState("start", state =>
                state.AddInternalTransition<DispatchOnlyEvent>(transition => transition.AddEffect(async _ =>
                {
                    started.TrySetResult();
                    await release.Task;
                    finished.TrySetResult();
                }))))));
        await using var app = builder.Build();
        app.MapStateflowsMinimalAPIsEndpoints();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(5) };
        const string path = "/stateflows/stateMachines/dispatch-busy/a/dispatchOnlyEvent?dispatchOnly=true";
        try
        {
            using var first = await http.PostAsJsonAsync(path, new { requestedNotifications = new[] { "ignored" } });
            Assert.AreEqual(HttpStatusCode.Accepted, first.StatusCode, await first.Content.ReadAsStringAsync());
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var second = await http.PostAsJsonAsync(path + "&stream=true", new { requestedNotifications = new[] { "ignored" } });
            Assert.AreEqual(HttpStatusCode.Accepted, second.StatusCode);
            Assert.AreEqual("", await second.Content.ReadAsStringAsync());
            Assert.IsFalse(finished.Task.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private sealed class DispatchAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            => Task.FromResult(Request.Headers.ContainsKey("x-test-user")
                ? AuthenticateResult.Success(new AuthenticationTicket(
                    new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "tester")], Scheme.Name)), Scheme.Name))
                : AuthenticateResult.NoResult());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SharedVersionDispatchPreservesBindingAuthorizationFiltersAndOpenApi(bool registerBeforeOpenApi)
    {
        var received = new List<string>();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        if (registerBeforeOpenApi)
            builder.Services.AddStateflowsMinimalAPIs();
        builder.Services.AddOpenApi(options => options.AddOperationTransformer((operation, context, cancellationToken) =>
        {
            operation.Summary = "Transformed contract";
            return Task.CompletedTask;
        }));
        builder.Services.AddStateflowsMinimalAPIs().AddStateflowsMinimalAPIs();
        builder.Services.AddOpenApi("legacy", options => options.ShouldInclude = description =>
            !description.ActionDescriptor.EndpointMetadata.OfType<string>().Contains("dispatch-v2"));
        builder.Services.AddAuthentication("dispatch")
            .AddScheme<AuthenticationSchemeOptions, DispatchAuthenticationHandler>("dispatch", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime()
            .AddDefaultInstance(new StateMachineClass("dispatch"))
            .AddStateMachines(m => m
                .AddStateMachine("dispatch", 1, s => s
                    .AddEndpoints(e =>
                    {
                        e.AddPost("/same", (DispatchContractV1 body) => TypedResults.Ok(body))
                            .AddEndpointFilter(async (context, next) =>
                            {
                                context.HttpContext.Response.Headers["x-version-filter"] = "1";
                                return await next(context);
                            });
                        e.AddPost("/media", () => TypedResults.Ok("one"))
                            .WithMetadata(new AcceptsMetadata(["application/vnd.dispatch-v1+json"], typeof(DispatchContractV1), false));
                        e.AddMethods("/methods", ["GET", "POST"], () => TypedResults.Ok("one"));
                        e.AddPost("", (DispatchContractV1 body) => TypedResults.Ok(body));
                    })
                    .AddInitialState("start", state => state
                        .AddInternalTransition<DispatchContractV1>(t =>
                            t.AddEffect(context => received.Add("one:" + context.Event.Value)))
                        .AddInternalTransition<DispatchQueryV1>(t => t.AddEffect(context =>
                            context.Event.Respond(new DispatchContractV1 { Value = context.Event.Value })))))
                .AddStateMachine("dispatch", 2, s => s
                    .AddEndpoints(e =>
                    {
                        e.AddPost("/same", (DispatchContractV2 body) => TypedResults.Ok(body))
                            .WithMetadata("dispatch-v2")
                            .RequireAuthorization()
                            .AddEndpointFilter(async (context, next) =>
                            {
                                context.HttpContext.Response.Headers["x-version-filter"] = "2";
                                return await next(context);
                            });
                        e.AddPost("/media", () => TypedResults.Ok("two"))
                            .WithMetadata(new AcceptsMetadata(["application/json"], typeof(DispatchContractV2), false));
                        e.AddGet("/methods", () => TypedResults.Ok("two"));
                        e.AddPost("", (DispatchContractV2 body) => TypedResults.Ok(body));
                    })
                    .AddInitialState("start", state => state
                        .AddInternalTransition<DispatchContractV2>(t =>
                            t.AddEffect(context => received.Add("two:" + context.Event.Value)))
                        .AddInternalTransition<DispatchQueryV2>(t => t.AddEffect(context =>
                            context.Event.Respond(new DispatchContractV2 { Value = context.Event.Value })))))));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapStateflowsMinimalAPIsEndpoints();
        app.MapOpenApi();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(15) };
        const string root = "/stateflows/stateMachines/dispatch";
        foreach (var (version, instance) in new[] { (1, "/old"), (2, "/new"), (2, "") })
        {
            http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, version.ToString());
            var links = await GetLinkPaths(http, root + instance + "/status?implicitInitialization=true");
            Assert.AreEqual(1, links.Count(link => link == root + instance + "/same"));
            http.DefaultRequestHeaders.Remove(EventHeaderNames.BehaviorVersion);
        }
        var old = await http.PostAsJsonAsync(root + "/old/same", new { value = 7 });
        Assert.AreEqual(HttpStatusCode.OK, old.StatusCode);
        Assert.AreEqual(7, (await old.Content.ReadFromJsonAsync<DispatchContractV1>())!.Value);
        Assert.AreEqual("1", old.Headers.GetValues("x-version-filter").Single());
        Assert.AreEqual(HttpStatusCode.UnsupportedMediaType,
            (await http.PostAsJsonAsync(root + "/old/media", new { })).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsync(root + "/old/media",
            new StringContent("{}", Encoding.UTF8, "application/vnd.dispatch-v1+json"))).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsJsonAsync(root + "/new/media", new { })).StatusCode);
        Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await http.GetAsync(root + "/old/same")).StatusCode);
        Assert.AreEqual("\"one\"", await http.GetStringAsync(root + "/old/methods"));
        Assert.AreEqual("\"two\"", await http.GetStringAsync(root + "/new/methods"));
        Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsync(root + "/old/methods", null)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await http.PostAsync(root + "/new/methods", null)).StatusCode);
        http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, "1");
        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync(root)).StatusCode);
        http.DefaultRequestHeaders.Remove(EventHeaderNames.BehaviorVersion);
        Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsJsonAsync(root, new { value = "default-root" })).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsJsonAsync(root + "/old", new { value = 15 })).StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized,
            (await http.PostAsync(root + "/new/same", new StringContent("{invalid", Encoding.UTF8, "application/json"))).StatusCode);
        http.DefaultRequestHeaders.Add("x-test-user", "yes");
        Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsJsonAsync(root + "/same", new { value = "default" })).StatusCode);
        var current = await http.PostAsJsonAsync(root + "/new/same", new { value = "new" });
        Assert.AreEqual(HttpStatusCode.OK, current.StatusCode);
        Assert.AreEqual("new", (await current.Content.ReadFromJsonAsync<DispatchContractV2>())!.Value);
        Assert.AreEqual("2", current.Headers.GetValues("x-version-filter").Single());
        Assert.AreEqual(HttpStatusCode.NotFound,
            (await http.PostAsJsonAsync(root + "/uninitialized/same", new { value = "new" })).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest,
            (await http.PostAsJsonAsync(root + "/old/same", new { value = "wrong" })).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK,
            (await http.PostAsJsonAsync(root + "/old/dispatch", new { @event = new { value = 11 } })).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK,
            (await http.PostAsJsonAsync(root + "/new/dispatch", new { @event = new { value = "eleven" } })).StatusCode);
        CollectionAssert.AreEqual(new[] { "one:11", "two:eleven" }, received);
        foreach (var (instance, value) in new[] { ("old", (object)12), ("new", "twelve") })
        {
            using var reply = await http.PostAsJsonAsync(root + "/" + instance + "/query", new { @event = new { value } });
            Assert.AreEqual(HttpStatusCode.OK, reply.StatusCode, await reply.Content.ReadAsStringAsync());
            using var content = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());
            Assert.AreEqual(instance == "old" ? JsonValueKind.Number : JsonValueKind.String,
                content.RootElement.GetProperty("response").GetProperty("value").ValueKind);
        }
        foreach (var header in new[] { "2", "invalid" })
        {
            http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, header);
            Assert.AreEqual(HttpStatusCode.Conflict,
                (await http.PostAsync(root + "/old/same", new StringContent("{invalid", Encoding.UTF8, "application/json"))).StatusCode);
            Assert.AreEqual(HttpStatusCode.Conflict,
                (await http.PostAsync(root + "/old/same", new StringContent("{invalid", Encoding.UTF8, "text/plain"))).StatusCode);
            http.DefaultRequestHeaders.Remove(EventHeaderNames.BehaviorVersion);
        }

        for (var repetition = 0; repetition < 2; repetition++)
        {
            using (var legacy = JsonDocument.Parse(await http.GetStringAsync("/openapi/legacy.json")))
            {
                var legacyOperation = legacy.RootElement.GetProperty("paths").GetProperty(root + "/{instance}/same").GetProperty("post");
                Assert.IsFalse(legacyOperation.GetProperty("requestBody").GetProperty("content").GetProperty("application/json")
                    .GetProperty("schema").TryGetProperty("oneOf", out _));
                var legacyHeader = legacyOperation.GetProperty("parameters").EnumerateArray()
                    .Single(parameter => parameter.GetProperty("name").GetString() == EventHeaderNames.BehaviorVersion);
                CollectionAssert.AreEqual(new[] { 1 }, legacyHeader.GetProperty("schema").GetProperty("enum").EnumerateArray()
                    .Select(version => version.GetInt32()).ToArray());
            }
            using var document = JsonDocument.Parse(await http.GetStringAsync("/openapi/v1.json"));
            var paths = document.RootElement.GetProperty("paths");
            foreach (var suffix in new[] { "/same", "/dispatch", "/query" })
            {
                var operation = paths.GetProperty(root + "/{instance}" + suffix).GetProperty("post");
                var variants = operation.GetProperty("requestBody").GetProperty("content").GetProperty("application/json")
                    .GetProperty("schema").GetProperty("oneOf");
                Assert.AreEqual(2, variants.GetArrayLength());
                CollectionAssert.AreEquivalent(new[] { 1, 2 }, variants.EnumerateArray()
                    .SelectMany(variant => variant.GetProperty("x-stateflows-behavior-versions").EnumerateArray())
                    .Select(version => version.GetInt32()).ToArray());
                Assert.IsTrue(operation.GetProperty("x-stateflows-version-operations").EnumerateArray()
                    .All(variant => variant.GetProperty("operation").GetProperty("summary").GetString() == "Transformed contract"));
            }
            Assert.AreEqual(2, paths.GetProperty(root + "/{instance}/same").GetProperty("post")
                .GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json")
                .GetProperty("schema").GetProperty("oneOf").GetArrayLength());
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void SharedVersionDispatchStillRejectsSameVersionCollisions(bool sameRegistration)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddStateflowsMinimalAPIs();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddStateMachines(m =>
            m.AddStateMachine("same-version", 1, s =>
            {
                s.AddEndpoints(e =>
                {
                    e.AddGet("/same", () => "one");
                    if (sameRegistration)
                        e.AddGet("/same", () => "two");
                });
                if (!sameRegistration)
                    s.AddEndpoints(e => e.AddGet("/same", () => "two"));
                s.AddInitialState("start");
            })));
        using var app = builder.Build();
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => app.MapStateflowsMinimalAPIsEndpoints());
        StringAssert.Contains(error.Message, "same endpoint");
    }

    [TestMethod]
    public async Task SharedVersionDispatchSupportsEntityContractsAndVersionSpecificConventions()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddStateflowsMinimalAPIs();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddEntities(e => e
            .AddEntity<IVersionedEntityV1>("dispatch-fields", 1)
            .AddEntity<IVersionedEntityConflict>("dispatch-fields", 2)));
        await using var app = builder.Build();
        app.MapStateflowsMinimalAPIsEndpoints(api => api.ConfigureEntities(entities =>
            entities.ConfigureEntity("dispatch-fields", behavior =>
            {
                foreach (var version in new[] { 1, 2 })
                    behavior.ConfigureVersions([version], selected => selected.ConfigureEventEndpoint<EntityInfoRequest>(endpoint =>
                        endpoint.ConfigureHandler(handler => handler.AddEndpointFilter(async (context, next) =>
                        {
                            context.HttpContext.Response.Headers["x-version-convention"] = version.ToString();
                            return await next(context);
                        }))));
            })));
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(15) };
        foreach (var version in new[] { 1, 2 })
        {
            http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, version.ToString());
            const string root = "/stateflows/entities/dispatch-fields/";
            var status = await http.GetAsync(root + version + "/status?implicitInitialization=true");
            Assert.AreEqual(HttpStatusCode.OK, status.StatusCode, await status.Content.ReadAsStringAsync());
            Assert.AreEqual(version.ToString(), status.Headers.GetValues("x-version-convention").Single());
            var response = await http.GetAsync(root + version + "/sharedValue");
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.AreEqual(version == 1 ? JsonValueKind.Number : JsonValueKind.Null,
                body.RootElement.GetProperty("response").GetProperty("value").ValueKind);
            http.DefaultRequestHeaders.Remove(EventHeaderNames.BehaviorVersion);
        }
    }

    [TestMethod]
    public async Task VersionRulesSplitRoutesAndKeepLinksAndOpenApiVersionSpecific()
    {
        System.Action<IEndpointsBuilder> custom = endpoints =>
        {
            endpoints.AddGet("/policy", () => "policy");
            endpoints.AddMethods("/any", [], () => "any");
        };
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddOpenApi();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime()
            .AddDefaultInstance(new StateMachineClass("version-rules"))
            .AddPayloads(payloads => payloads.AddPayload("rulesPayload", _ => { }))
            .AddStateMachines(m => m
                .AddStateMachine("version-rules", 1, s => s.AddEndpoints(custom)
                    .AddInitialState("start", state => state
                        .AddInternalTransition<VersionedSharedEvent>(_ => { })
                        .AddInternalTransition<VersionedOldEvent>(_ => { })
                        .AddInternalPayloadTransition(["rulesPayload"])))
                .AddStateMachine("version-rules", 2, s => s.AddEndpoints(custom)
                    .AddInitialState("start", state => state
                        .AddInternalTransition<VersionedSharedEvent>(_ => { })
                        .AddInternalTransition<VersionedOldEvent>(_ => { })
                        .AddInternalPayloadTransition(["rulesPayload"])))));
        await using var app = builder.Build();
        app.MapStateflowsMinimalAPIsEndpoints(api => api.ConfigureStateMachines(m =>
            m.ConfigureStateMachine("version-rules", behavior =>
            {
                behavior.ConfigureVersions([1], selected => selected
                    .ConfigureEventEndpoint<VersionedSharedEvent>(endpoint =>
                        endpoint.UpdateRoute(route => route.Replace("/versionedSharedEvent", "/legacy-event")))
                    .ConfigureEventEndpoint("rulesPayload", endpoint => endpoint.Disable())
                    .ConfigureCustomEndpoints(endpoint =>
                        endpoint.UpdateRoute(route => route.Replace("/policy", "/legacy-policy")))
                    .ConfigureEventEndpoint<StateMachineInfoRequest>(endpoint =>
                        endpoint.UpdateRoute(route => route.Replace("/status", "/legacy-status"))));
                behavior.ConfigureEventEndpoint<VersionedOldEvent>(endpoint => endpoint.Disable());
            })));
        app.MapOpenApi();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(15) };
        var root = "/stateflows/stateMachines/version-rules";
        foreach (var (version, instance) in new[] { (1, "old"), (2, "new") })
        {
            http.DefaultRequestHeaders.Remove(EventHeaderNames.BehaviorVersion);
            http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, version.ToString());
            var status = version == 1 ? "/legacy-status" : "/status";
            var links = await GetLinkPaths(http, root + "/" + instance + status + "?implicitInitialization=true");
            CollectionAssert.Contains(links, root + "/" + instance + (version == 1 ? "/legacy-policy" : "/policy"));
            CollectionAssert.DoesNotContain(links, root + "/" + instance + (version == 1 ? "/policy" : "/legacy-policy"));
            Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync(root + "/" + instance + "/any")).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsJsonAsync(root + "/" + instance +
                (version == 1 ? "/legacy-event" : "/versionedSharedEvent"), new { @event = new { } })).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.PostAsJsonAsync(root + "/" + instance +
                (version == 1 ? "/versionedSharedEvent" : "/legacy-event"), new { @event = new { } })).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.PostAsJsonAsync(root + "/" + instance +
                "/versionedOldEvent", new { @event = new { } })).StatusCode);
            Assert.AreEqual(version == 1 ? HttpStatusCode.NotFound : HttpStatusCode.OK,
                (await http.PostAsJsonAsync(root + "/" + instance + "/rulesPayload", new { @event = new { } })).StatusCode);
        }

        using var document = JsonDocument.Parse(await http.GetStringAsync("/openapi/v1.json"));
        var paths = document.RootElement.GetProperty("paths");
        foreach (var prefix in new[] { root, root + "/{instance}" })
        {
            foreach (var (suffix, method, version) in new[]
                     {
                         ("/legacy-event", "post", 1), ("/versionedSharedEvent", "post", 2),
                         ("/legacy-policy", "get", 1), ("/policy", "get", 2),
                         ("/legacy-status", "get", 1), ("/status", "get", 2), ("/rulesPayload", "post", 2)
                     })
            {
                var header = paths.GetProperty(prefix + suffix).GetProperty(method).GetProperty("parameters")
                    .EnumerateArray().Single(parameter => parameter.GetProperty("name").GetString() == EventHeaderNames.BehaviorVersion);
                CollectionAssert.AreEqual(new[] { version },
                    header.GetProperty("schema").GetProperty("enum").EnumerateArray().Select(value => value.GetInt32()).ToArray());
            }
        }
    }

    [TestMethod]
    public async Task VersionRulesHideClassWideDisabledVersionsAcrossFamiliesWithoutLeakingScopes()
    {
        var selectedVersions = new[] { 2, 2 };
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime()
            .AddStateMachines(m => m
                .AddStateMachine("filtered", 1, s => s.AddInitialState("start"))
                .AddStateMachine("filtered", 2, s => s.AddInitialState("start"))
                .AddStateMachine("hidden", 1, s => s.AddInitialState("start")))
            .AddActivities(a => a
                .AddActivity("filtered", 1, activity => activity.AddInputPin<int>(_ => { }))
                .AddActivity("filtered", 2, activity => activity.AddInputPin<string>(_ => { })))
            .AddActions(a => a
                .AddAction("filtered", 1, _ => Task.CompletedTask)
                .AddAction("filtered", 2, _ => Task.CompletedTask))
            .AddEntities(e => e.AddEntity<IVersionedEntityV1>("filtered", 1).AddEntity<IVersionedEntityV2>("filtered", 2)));
        await using var app = builder.Build();
        app.MapStateflowsMinimalAPIsEndpoints(api => api
            .ConfigureStateMachines(m => m
                .ConfigureStateMachine("filtered", behavior =>
                {
                    behavior.ConfigureVersions(selectedVersions, selected => selected.Disable());
                    behavior.ConfigureVersions([1], selected => selected.ConfigureVersions([2], nested => nested.Disable()));
                })
                .ConfigureStateMachine("hidden", behavior => behavior.ConfigureVersions([1], selected => selected.Disable())))
            .ConfigureActivities(a => a.ConfigureActivity("filtered", behavior => behavior.ConfigureVersions([2], selected => selected.Disable())))
            .ConfigureActions(a => a.ConfigureAction("filtered", behavior => behavior.ConfigureVersions([2], selected => selected.Disable())))
            .ConfigureEntities(e => e.ConfigureEntity("filtered", behavior => behavior.ConfigureVersions([2], selected => selected.Disable()))));
        Array.Fill(selectedVersions, 1);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(15) };
        foreach (var family in new[] { "stateMachines", "activities", "actions", "entities" })
        {
            foreach (var discovery in new[] { "/stateflows/classes", "/stateflows/classes/" + family })
            {
                using var classes = JsonDocument.Parse(await http.GetStringAsync(discovery));
                Assert.IsFalse(classes.RootElement.EnumerateArray().Any(item => item.GetProperty("name").GetString() == "hidden"));
                foreach (var item in classes.RootElement.EnumerateArray())
                    CollectionAssert.AreEqual(new[] { 1 }, item.GetProperty("versions").EnumerateArray().Select(value => value.GetInt32()).ToArray());
            }
            http.DefaultRequestHeaders.Remove(EventHeaderNames.BehaviorVersion);
            http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, "1");
            Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync($"/stateflows/{family}/filtered/old/status")).StatusCode, family);
            http.DefaultRequestHeaders.Remove(EventHeaderNames.BehaviorVersion);
            http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, "2");
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync($"/stateflows/{family}/filtered/new/status")).StatusCode, family);
        }
    }

    [TestMethod]
    public async Task VersionRulesSplitActivityPinsActionsAndIncompatibleEntityFields()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime()
            .AddDefaultInstance(new ActivityClass("split"))
            .AddActivities(a => a
                .AddActivity("split", 1, activity => activity.AddInputPin<int>(_ => { }))
                .AddActivity("split", 2, activity => activity.AddInputPin<int>(_ => { })))
            .AddActions(a => a
                .AddAction("split", 1, _ => Task.CompletedTask, options => options.AddConsumedEvent<VersionedSharedEvent>())
                .AddAction("split", 2, _ => Task.CompletedTask, options => options.AddConsumedEvent<VersionedSharedEvent>()))
            .AddEntities(e => e.AddEntity<IVersionedEntityV1>("split", 1).AddEntity<IVersionedEntityConflict>("split", 2)));
        await using var app = builder.Build();
        app.MapStateflowsMinimalAPIsEndpoints(api => api
            .ConfigureActivities(a => a.ConfigureActivity("split", behavior => behavior
                .ConfigureVersions([1], selected => selected.ConfigureStandardInstances(instances => instances
                    .ConfigureEventEndpoint<TokensInput<int>>(endpoint => endpoint.UpdateRoute(route =>
                        route.Replace("/input/int32", "/input/legacy-int32")))))))
            .ConfigureActions(a => a.ConfigureAction("split", behavior => behavior.ConfigureVersions([1], selected => selected
                .ConfigureEventEndpoint<VersionedSharedEvent>(endpoint => endpoint.UpdateRoute(route =>
                    route.Replace("/versionedSharedEvent", "/legacy-event"))))))
            .ConfigureEntities(e => e.ConfigureEntity("split", behavior => behavior.ConfigureVersions([1], selected => selected
                .ConfigureAllEventEndpoints(endpoint => endpoint.UpdateRoute(route => "/legacy" + route))))));
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(15) };
        foreach (var (version, instance) in new[] { (1, "old"), (2, "new") })
        {
            http.DefaultRequestHeaders.Remove(EventHeaderNames.BehaviorVersion);
            http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, version.ToString());
            var activity = $"/stateflows/activities/split/{instance}/input/";
            Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsJsonAsync(activity +
                (version == 1 ? "legacy-int32" : "int32"), new { tokens = new[] { 1 } })).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.PostAsJsonAsync(activity +
                (version == 1 ? "int32" : "legacy-int32"), new { tokens = new[] { 1 } })).StatusCode);
            var action = $"/stateflows/actions/split/{instance}";
            Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsJsonAsync(action +
                (version == 1 ? "/legacy-event" : "/versionedSharedEvent"), new { @event = new { } })).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.PostAsJsonAsync(action +
                (version == 1 ? "/versionedSharedEvent" : "/legacy-event"), new { @event = new { } })).StatusCode);
            var entity = $"/entities/split/{instance}/sharedValue?implicitInitialization=true";
            Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync("/stateflows" + (version == 1 ? "/legacy" : "") + entity)).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync("/stateflows" + (version == 1 ? "" : "/legacy") + entity)).StatusCode);
        }

        http.DefaultRequestHeaders.Remove(EventHeaderNames.BehaviorVersion);
        http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, "2");
        Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsJsonAsync("/stateflows/activities/split/input/int32", new { tokens = new[] { 1 } })).StatusCode);
    }

    [TestMethod]
    public async Task VersionRulesValidateSelectionsAndRestoreScopesAfterExceptions()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddStateMachines(m => m
            .AddStateMachine("validation", 1, s => s.AddInitialState("start"))
            .AddStateMachine("validation", 2, s => s.AddInitialState("start")))
            .AddEntities(e => e.AddEntity<IVersionRulesHiddenInitializer>("hidden-initializer", 1)
                .AddEntity<IVersionRulesHiddenInitializer>("hidden-initializer", 2)));
        await using var app = builder.Build();
        app.MapStateflowsMinimalAPIsEndpoints(api => api.ConfigureStateMachines(m => m.ConfigureStateMachine("validation", behavior =>
        {
            Assert.ThrowsExactly<ArgumentNullException>(() => behavior.ConfigureVersions(null!, _ => { }));
            Assert.ThrowsExactly<ArgumentNullException>(() => behavior.ConfigureVersions([1], null!));
            Assert.ThrowsExactly<ArgumentException>(() => behavior.ConfigureVersions([], _ => { }));
            Assert.ThrowsExactly<ArgumentException>(() => behavior.ConfigureVersions([0], _ => { }));
            Assert.ThrowsExactly<InvalidOperationException>(() => behavior.ConfigureVersions([1], selected =>
            {
                selected.ConfigureEventEndpoint<Reset>(endpoint => endpoint.Disable());
                throw new InvalidOperationException("test");
            }));
            behavior.ConfigureEventEndpoint<StateMachineInfoRequest>(endpoint => endpoint.UpdateRoute(route => route.Replace("/status", "/info")));
        })).ConfigureEntities(e => e.ConfigureEntity("hidden-initializer", behavior => behavior.ConfigureVersions([1], selected => selected
            .ConfigureAllEventEndpoints(endpoint => endpoint.UpdateRoute(route => "/v1" + route))))));
        var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Select(endpoint => endpoint.RoutePattern.RawText).ToArray();
        CollectionAssert.Contains(routes, "/stateflows/stateMachines/validation/{instance}/info");
        CollectionAssert.DoesNotContain(routes, "/stateflows/stateMachines/validation/{instance}/status");
        CollectionAssert.Contains(routes, "/stateflows/v1/entities/hidden-initializer/{instance}/status");
        CollectionAssert.Contains(routes, "/stateflows/entities/hidden-initializer/{instance}/status");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task VersionRulesShareCompatibleConventionsOrRequireDispatchRegistration(bool compatible)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddStateMachines(m => m
            .AddStateMachine("conventions", 1, s => s.AddInitialState("start", state => state.AddInternalTransition<VersionedSharedEvent>(_ => { })))
            .AddStateMachine("conventions", 2, s => s.AddInitialState("start", state => state.AddInternalTransition<VersionedSharedEvent>(_ => { })))));
        await using var app = builder.Build();
        System.Action<IEndpointConventionBuilder> common = endpoint => endpoint.WithMetadata("version-convention");
        System.Action<IMinimalAPIsBuilder> configure = api => api.ConfigureStateMachines(m =>
            m.ConfigureStateMachine("conventions", behavior => behavior
                .ConfigureVersions([1], selected => selected.ConfigureEventEndpoint<StateMachineInfoRequest>(endpoint => endpoint.ConfigureHandler(common)))
                .ConfigureVersions([2], selected => selected.ConfigureEventEndpoint<StateMachineInfoRequest>(endpoint =>
                    endpoint.ConfigureHandler(compatible ? common : endpoint => endpoint.WithMetadata("different-convention"))))));
        if (!compatible)
        {
            var error = Assert.ThrowsExactly<InvalidOperationException>(() => app.MapStateflowsMinimalAPIsEndpoints(configure));
            StringAssert.Contains(error.Message, "AddStateflowsMinimalAPIs");
            return;
        }

        app.MapStateflowsMinimalAPIsEndpoints(configure);
        var route = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Single(endpoint => endpoint.RoutePattern.RawText ==
                "/stateflows/stateMachines/conventions/{instance}/status");
        Assert.AreEqual(1, route.Metadata.OfType<string>().Count(value => value == "version-convention"));
    }

    [TestMethod]
    public async Task ClassesEndpointsListSortedDistinctDefinitionVersionsForEveryFamily()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime()
            .AddStateMachines(m => m
                .AddStateMachine("discovery-machine", 3, s => s.AddInitialState("start"))
                .AddStateMachine("discovery-machine", 1, s => s.AddInitialState("start")))
            .AddActivities(a => a
                .AddActivity("discovery-activity", 3, a => a.AddInputPin<string>(_ => { }))
                .AddActivity("discovery-activity", 1, a => a.AddInputPin<int>(_ => { })))
            .AddActions(a => a
                .AddAction("discovery-action", 3, _ => Task.CompletedTask)
                .AddAction("discovery-action", 1, _ => Task.CompletedTask))
            .AddEntities(e => e
                .AddEntity<IVersionedEntityV2>("discovery-entity", 3)
                .AddEntity<IVersionedEntityV1>("discovery-entity", 1)));
        var remote = new DiscoveryProvider(new StateMachineClass("discovery-machine"), [3, 2, 2]);
        builder.Services.AddSingleton<IBehaviorProvider>(remote);
        builder.Services.AddSingleton<IBehaviorProvider>(new UnversionedDiscoveryProvider());
        await using var app = builder.Build();
        app.MapStateflowsMinimalAPIsEndpoints();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(15) };
        using var all = JsonDocument.Parse(await http.GetStringAsync("/stateflows/classes"));

        foreach (var (family, type, name, versions) in new[]
                 {
                     ("stateMachines", BehaviorType.StateMachine, "discovery-machine", new[] { 1, 2, 3 }),
                     ("activities", BehaviorType.Activity, "discovery-activity", new[] { 1, 3 }),
                     ("actions", BehaviorType.Action, "discovery-action", new[] { 1, 3 }),
                     ("entities", BehaviorType.Entity, "discovery-entity", new[] { 1, 3 })
                 })
        {
            using var filtered = JsonDocument.Parse(await http.GetStringAsync("/stateflows/classes/" + family));
            Assert.IsTrue(filtered.RootElement.EnumerateArray().All(item => item.GetProperty("type").GetString() == type));
            foreach (var document in new[] { all, filtered })
            {
                var entry = document.RootElement.EnumerateArray().Single(item =>
                    item.GetProperty("type").GetString() == type && item.GetProperty("name").GetString() == name);
                CollectionAssert.AreEqual(versions, entry.GetProperty("versions").EnumerateArray().Select(value => value.GetInt32()).ToArray());
            }
        }

        var unknown = all.RootElement.EnumerateArray().Single(item => item.GetProperty("name").GetString() == "unversioned");
        Assert.AreEqual(0, unknown.GetProperty("versions").GetArrayLength());

        remote.Versions = [5, 2];
        using var refreshed = JsonDocument.Parse(await http.GetStringAsync("/stateflows/classes/stateMachines"));
        var updated = refreshed.RootElement.EnumerateArray().Single(item => item.GetProperty("name").GetString() == "discovery-machine");
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 5 }, updated.GetProperty("versions").EnumerateArray().Select(value => value.GetInt32()).ToArray());
    }

    private sealed class DiscoveryProvider(BehaviorClass behaviorClass, int[] versions) : IBehaviorProvider, IVersionedBehaviorProvider
    {
        public int[] Versions { get; set; } = versions;
        public bool IsLocal => false;
        public IEnumerable<BehaviorClass> BehaviorClasses => [behaviorClass];
        public IReadOnlyDictionary<BehaviorClass, int[]> BehaviorVersions => new Dictionary<BehaviorClass, int[]> { [behaviorClass] = Versions };
        public event Stateflows.Common.Utilities.ActionAsync<IBehaviorProvider>? BehaviorClassesChanged { add { } remove { } }
        public bool TryProvideBehavior(BehaviorId id, out IBehavior behavior)
        {
            behavior = null!;
            return false;
        }
    }

    private sealed class UnversionedDiscoveryProvider : IBehaviorProvider
    {
        public bool IsLocal => false;
        public IEnumerable<BehaviorClass> BehaviorClasses => [new BehaviorClass("Custom", "unversioned")];
        public event Stateflows.Common.Utilities.ActionAsync<IBehaviorProvider>? BehaviorClassesChanged { add { } remove { } }
        public bool TryProvideBehavior(BehaviorId id, out IBehavior behavior)
        {
            behavior = null!;
            return false;
        }
    }

    [TestMethod]
    public async Task EventHeadersSelectVersionAndRejectConflicts()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime()
            .AddStateMachines(m => m
                .AddStateMachine("header-machine", 1, s => s.AddInitialState("start"))
                .AddStateMachine("header-machine", 2, s => s.AddInitialState("start")))
            .AddActivities(a => a
                .AddActivity("header-activity", 1, a => a.AddInputPin<int>(_ => { }))
                .AddActivity("header-activity", 2, a => a.AddInputPin<string>(_ => { })))
            .AddActions(a => a
                .AddAction("header-action", 1, _ => Task.CompletedTask)
                .AddAction("header-action", 2, _ => Task.CompletedTask))
            .AddEntities(e => e
                .AddEntity<IVersionedEntityV1>("header-entity", 1)
                .AddEntity<IVersionedEntityV2>("header-entity", 2)));
        await using var app = builder.Build();
        await app.StartAsync();
        using var scope = app.Services.CreateScope();
        var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
        foreach (var behaviorClass in new BehaviorClass[]
                 {
                     new StateMachineClass("header-machine"), new ActivityClass("header-activity"),
                     new ActionClass("header-action"), new EntityClass("header-entity")
                 })
        {
            Assert.IsTrue(locator.TryLocateBehavior(behaviorClass.ToId("pinned"), out var behavior));
            var header = new Dictionary<string, object> { [EventHeaderNames.BehaviorVersion] = 1 };
            var preview = await behavior.GetStatusAsync(new Dictionary<string, object>
            {
                [EventHeaderNames.BehaviorVersion] = 1,
                [EventHeaderNames.NoImplicitInitialization] = true
            });
            Assert.AreEqual(1, preview.Response.DefinitionVersion, behaviorClass.ToString());
            var expectedInitialization = behaviorClass.Type == BehaviorType.Action ? EventStatus.Consumed : EventStatus.Initialized;
            Assert.AreEqual(expectedInitialization, (await behavior.SendAsync(new Initialize(), header)).Status, behaviorClass.ToString());
            Assert.AreEqual(1, (await behavior.GetStatusAsync()).Response.DefinitionVersion, behaviorClass.ToString());
            Assert.AreEqual(EventStatus.Rejected, (await behavior.SendAsync(new Initialize(),
                new Dictionary<string, object> { [EventHeaderNames.BehaviorVersion] = 2 })).Status, behaviorClass.ToString());
            Assert.AreEqual(1, (await behavior.GetStatusAsync()).Response.DefinitionVersion, behaviorClass.ToString());

            Assert.IsTrue(locator.TryLocateBehavior(behaviorClass.ToId("invalid"), out var invalid));
            foreach (var value in new object[] { 0, -1, "bad", 99 })
                Assert.AreEqual(EventStatus.Rejected, (await invalid.SendAsync(new Initialize(),
                    new Dictionary<string, object> { [EventHeaderNames.BehaviorVersion] = value })).Status, behaviorClass.ToString());
            Assert.AreEqual(expectedInitialization, (await invalid.SendAsync(new Initialize())).Status, behaviorClass.ToString());
            Assert.AreEqual(2, (await invalid.GetStatusAsync()).Response.DefinitionVersion, behaviorClass.ToString());

            Assert.IsTrue(locator.TryLocateBehavior(behaviorClass.ToId("preview"), out var previewBehavior));
            Assert.AreEqual(1, (await previewBehavior.GetStatusAsync(new Dictionary<string, object>
            {
                [EventHeaderNames.BehaviorVersion] = 1,
                [EventHeaderNames.NoImplicitInitialization] = true
            })).Response.DefinitionVersion);
            Assert.AreEqual(expectedInitialization, (await previewBehavior.SendAsync(new Initialize())).Status);
            Assert.AreEqual(2, (await previewBehavior.GetStatusAsync()).Response.DefinitionVersion);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HttpHeaderSelectsVersionBeforeMappingAndRejectsMismatches(bool dispatchOnly)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime()
            .AddStateMachines(m => m
                .AddStateMachine("http-header", 1, s => s
                    .AddInitialState("start", state => state.AddTransition<VersionedOldEvent>("end")).AddState("end"))
                .AddStateMachine("http-header", 2, s => s
                    .AddInitialState("start", state => state.AddTransition<VersionedNewEvent>("end")).AddState("end")))
            .AddActivities(a => a
                .AddActivity("http-header-activity", 1, a => a.AddInputPin<int>(_ => { }))
                .AddActivity("http-header-activity", 2, a => a.AddInputPin<string>(_ => { })))
            .AddActions(a => a
                .AddAction("http-header-action", 1, _ => Task.CompletedTask)
                .AddAction("http-header-action", 2, _ => Task.CompletedTask))
            .AddEntities(e => e
                .AddEntity<IVersionedEntityV1>("http-header-entity", 1)
                .AddEntity<IVersionedEntityV2>("http-header-entity", 2)));
        await using var app = builder.Build();
        app.MapStateflowsMinimalAPIsEndpoints();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(15) };
        var dispatch = dispatchOnly ? "?dispatchOnly=true" : "";
        var initialized = dispatchOnly ? HttpStatusCode.Accepted : HttpStatusCode.OK;
        http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, "1");
        Assert.AreEqual(initialized, (await http.PostAsJsonAsync("/stateflows/stateMachines/http-header/a/versionedOldEvent" + dispatch, new { @event = new { } })).StatusCode);
        Assert.AreEqual(initialized, (await http.PostAsJsonAsync("/stateflows/activities/http-header-activity/a/input/int32" + dispatch, new { tokens = new[] { 1 } })).StatusCode);
        Assert.AreEqual(initialized, (await http.PostAsync("/stateflows/actions/http-header-action/a/initialize" + dispatch, null)).StatusCode);
        Assert.AreEqual(initialized, (await http.GetAsync($"/stateflows/entities/http-header-entity/a/oldValue?implicitInitialization=true&dispatchOnly={dispatchOnly}")).StatusCode);
        // A status read also waits for dispatched initialization to finish before checking mismatches.
        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync("/stateflows/entities/http-header-entity/a/status")).StatusCode);
        http.DefaultRequestHeaders.Remove(EventHeaderNames.BehaviorVersion);
        http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, "2");
        Assert.AreEqual(HttpStatusCode.Conflict, (await http.PostAsJsonAsync("/stateflows/stateMachines/http-header/a/versionedNewEvent" + dispatch, new { @event = new { } })).StatusCode);
        Assert.AreEqual(HttpStatusCode.Conflict, (await http.PostAsJsonAsync("/stateflows/activities/http-header-activity/a/input/string" + dispatch, new { tokens = new[] { "wrong" } })).StatusCode);
        Assert.AreEqual(HttpStatusCode.Conflict, (await http.PostAsync("/stateflows/actions/http-header-action/a/initialize" + dispatch, null)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Conflict, (await http.GetAsync("/stateflows/entities/http-header-entity/a/sharedValue" + dispatch)).StatusCode);
        http.DefaultRequestHeaders.Remove(EventHeaderNames.BehaviorVersion);
        Assert.AreEqual(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("/stateflows/stateMachines/http-header/a/versionedNewEvent" + dispatch, new { @event = new { } })).StatusCode);
        http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, "invalid");
        Assert.AreEqual(HttpStatusCode.Conflict, (await http.GetAsync("/stateflows/stateMachines/http-header/new/status" + dispatch)).StatusCode);
        http.DefaultRequestHeaders.Remove(EventHeaderNames.BehaviorVersion);
        http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, "99");
        Assert.AreEqual(HttpStatusCode.Conflict, (await http.GetAsync("/stateflows/stateMachines/http-header/new/status" + dispatch)).StatusCode);
        http.DefaultRequestHeaders.Remove(EventHeaderNames.BehaviorVersion);
        http.DefaultRequestHeaders.TryAddWithoutValidation(EventHeaderNames.BehaviorVersion, new[] { "1", "2" });
        Assert.AreEqual(HttpStatusCode.Conflict, (await http.GetAsync("/stateflows/stateMachines/http-header/new/status" + dispatch)).StatusCode);
    }

    [TestMethod]
    public async Task ResetModesAndForcedResetHonorVersionPin()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddStateMachines(m => m
            .AddStateMachine("reset-version", 1, s => s.AddInitialState("start"))
            .AddStateMachine("reset-version", 2, s => s.AddInitialState("start"))));
        await using var app = builder.Build();
        await app.StartAsync();
        using var scope = app.Services.CreateScope();
        var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
        Assert.IsTrue(locator.TryLocateBehavior(new BehaviorId(BehaviorType.StateMachine, "reset-version", "a"), out var behavior));
        var old = new Dictionary<string, object> { [EventHeaderNames.BehaviorVersion] = 1 };
        Assert.AreEqual(EventStatus.Initialized, (await behavior.SendAsync(new Initialize(), old)).Status);
        Assert.AreEqual(EventStatus.Consumed, (await behavior.ResetAsync(ResetMode.KeepVersionAndSubscriptions, old)).Status);
        Assert.AreEqual(1, (await behavior.GetStatusAsync(new Dictionary<string, object> { [EventHeaderNames.NoImplicitInitialization] = true })).Response.DefinitionVersion);
        Assert.AreEqual(EventStatus.Initialized, (await behavior.SendAsync(new Initialize(), old)).Status);
        var wrongForced = new Dictionary<string, object>
        {
            [EventHeaderNames.BehaviorVersion] = 2,
            [EventHeaderNames.ForcedReset] = true
        };
        Assert.AreEqual(EventStatus.Rejected, (await behavior.SendAsync(new Initialize(), wrongForced)).Status);
        Assert.AreEqual(1, (await behavior.GetStatusAsync()).Response.DefinitionVersion);
        Assert.AreEqual(EventStatus.Consumed, (await behavior.ResetAsync(ResetMode.Full, old)).Status);
        Assert.AreEqual(EventStatus.Initialized, (await behavior.SendAsync(new Initialize())).Status);
        Assert.AreEqual(2, (await behavior.GetStatusAsync()).Response.DefinitionVersion);
        Assert.AreEqual(EventStatus.Consumed, (await behavior.ResetAsync()).Status);
        Assert.AreEqual(EventStatus.Initialized, (await behavior.SendAsync(new Initialize(), old)).Status);
        Assert.AreEqual(EventStatus.Initialized, (await behavior.SendAsync(new Initialize(),
            new Dictionary<string, object> { [EventHeaderNames.ForcedReset] = true })).Status);
        Assert.AreEqual(2, (await behavior.GetStatusAsync()).Response.DefinitionVersion);
    }

    [TestMethod]
    public async Task VersionsExposeOnlyTheirOwnEndpointsAndShareStandardRoutes()
    {
        System.Action<IEndpointsBuilder> sharedEndpoints = endpoints =>
        {
            endpoints.AddGet("/shared-custom", () => "shared").WithDescription("Shared custom endpoint.");
            endpoints.AddGet("/context", (IBehaviorEndpointContext context) => context.Response());
        };
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddOpenApi();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime()
            .AddDefaultInstance(new StateMachineClass("versioned-http-machine"))
            .AddDefaultInstance(new ActivityClass("versioned-http-activity"))
            .AddPayloads(payloads => payloads
                .AddPayload("oldPin", _ => { })
                .AddPayload("newPin", _ => { })
                .AddPayload("sharedPin", _ => { }))
            .AddStateMachines(m => m
                .AddStateMachine("versioned-http-machine", 1, s => s
                    .AddEndpoints(e => e.AddGet("/old-custom", () => "old"))
                    .AddEndpoints(sharedEndpoints)
                    .AddInitialState("start", v => v
                        .AddEndpoints(e => e.AddGet("/old-state", () => "old"))
                        .AddTransition<VersionedOldEvent>("end")
                        .AddTransition<VersionedSharedEvent>("end"))
                    .AddState("end"))
                .AddStateMachine("versioned-http-machine", 2, s => s
                    .AddEndpoints(e => e.AddGet("/new-custom", () => "new"))
                    .AddEndpoints(sharedEndpoints)
                    .AddInitialState("start", v => v
                        .AddEndpoints(e => e.AddGet("/new-state", () => "new"))
                        .AddTransition<VersionedNewEvent>("end")
                        .AddTransition<VersionedSharedEvent>("end"))
                    .AddState("end")))
            .AddActivities(a => a
                .AddActivity("versioned-http-activity", 1, activity => activity
                    .AddInputPin<int>(_ => { })
                    .AddInputPin<bool>(_ => { })
                    .AddPayloadInputPin(["oldPin", "sharedPin"], _ => { })
                    .AddOutputPin<int>())
                .AddActivity("versioned-http-activity", 2, activity => activity
                    .AddInputPin<string>(_ => { })
                    .AddInputPin<bool>(_ => { })
                    .AddPayloadInputPin(["newPin", "sharedPin"], _ => { })
                    .AddOutputPin<string>()))
            .AddActions(a => a
                .AddAction("versioned-http-action", 1, _ => Task.CompletedTask,
                    options => options.AddConsumedEvent<VersionedOldEvent>().AddConsumedEvent<VersionedSharedEvent>())
                .AddAction("versioned-http-action", 2, _ => Task.CompletedTask,
                    options => options.AddConsumedEvent<VersionedNewEvent>().AddConsumedEvent<VersionedSharedEvent>())
                .AddAction<VersionedOldAction>("versioned-custom-action", 1)
                .AddAction<VersionedNewAction>("versioned-custom-action", 2))
            .AddEntities(e => e
                .AddEntity<IVersionedEntityV1>("versioned-http-entity", 1)
                .AddEntity<IVersionedEntityV2>("versioned-http-entity", 2)));
        await using var app = builder.Build();
        app.MapStateflowsMinimalAPIsEndpoints();
        app.MapOpenApi();
        var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().ToArray();
        Assert.AreEqual(1, routes.Count(endpoint =>
            endpoint.RoutePattern.RawText == "/stateflows/stateMachines/versioned-http-machine/{instance}/status"));
        Assert.AreEqual(1, routes.Count(endpoint =>
            endpoint.RoutePattern.RawText == "/stateflows/stateMachines/versioned-http-machine/{instance}/versionedSharedEvent"));

        var tenant = app.Services.GetRequiredService<ITenantAccessor>();
        tenant.CurrentTenantId = "host";
        var storage = app.Services.GetRequiredService<IStateflowsStorage>();
        foreach (var behaviorClass in new BehaviorClass[]
                 {
                     new StateMachineClass("versioned-http-machine"), new ActivityClass("versioned-http-activity"),
                     new ActionClass("versioned-http-action"), new ActionClass("versioned-custom-action"),
                     new EntityClass("versioned-http-entity")
                 })
        {
            await storage.DehydrateAsync(new StateflowsContext(behaviorClass.ToId("old")) { Version = 1 });
        }

        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var openApi = JsonDocument.Parse(await http.GetStringAsync("/openapi/v1.json"));
        var paths = openApi.RootElement.GetProperty("paths");
        StringAssert.StartsWith(paths.GetProperty("/stateflows/stateMachines/versioned-http-machine/shared-custom")
            .GetProperty("get").GetProperty("description").GetString()!, "Shared custom endpoint.");
        foreach (var (family, name, suffix, method, expected) in new[]
                 {
                     ("stateMachines", "machine", "/{instance}/status", "get", new[] { 1, 2 }),
                     ("stateMachines", "machine", "/{instance}/versionedSharedEvent", "post", new[] { 1, 2 }),
                     ("stateMachines", "machine", "/{instance}/versionedOldEvent", "post", new[] { 1 }),
                     ("stateMachines", "machine", "/{instance}/new-custom", "get", new[] { 2 }),
                     ("stateMachines", "machine", "/shared-custom", "get", new[] { 1, 2 }),
                     ("stateMachines", "machine", "/old-state", "get", new[] { 1 }),
                     ("activities", "activity", "/{instance}/status", "get", new[] { 1, 2 }),
                     ("activities", "activity", "/{instance}/input/int32", "post", new[] { 1 }),
                     ("activities", "activity", "/{instance}/output/string", "get", new[] { 2 }),
                     ("activities", "activity", "/input/boolean", "post", new[] { 1, 2 }),
                     ("activities", "activity", "/input/oldPin", "post", new[] { 1 }),
                     ("activities", "activity", "/{instance}/input/sharedPin", "post", new[] { 1, 2 }),
                     ("actions", "action", "/{instance}/status", "get", new[] { 1, 2 }),
                     ("actions", "action", "/{instance}/versionedNewEvent", "post", new[] { 2 }),
                     ("actions", "custom-action", "/{instance}/old-action", "get", new[] { 1 }),
                     ("entities", "entity", "/{instance}/status", "get", new[] { 1, 2 }),
                     ("entities", "entity", "/{instance}/oldValue", "get", new[] { 1 }),
                     ("entities", "entity", "/{instance}/sharedValue", "get", new[] { 1, 2 }),
                 })
        {
            var behaviorName = name == "custom-action" ? "versioned-custom-action" : $"versioned-http-{name}";
            var path = $"/stateflows/{family}/{behaviorName}{suffix}";
            Assert.IsTrue(paths.TryGetProperty(path, out var item), $"Missing OpenAPI path: {path}");
            Assert.IsTrue(item.TryGetProperty(method, out var operation), $"Missing OpenAPI method: {method} {path}");
            foreach (var parameter in operation.GetProperty("parameters").EnumerateArray())
            {
                var parameterName = parameter.GetProperty("name").GetString();
                if (parameterName is not ("instance" or "implicitInitialization" or "stream"))
                    continue;

                Assert.IsTrue(parameter.TryGetProperty("description", out var description) &&
                    !string.IsNullOrWhiteSpace(description.GetString()), $"{path}: {parameterName}");
                StringAssert.Contains(description.GetString()!,
                    parameterName == "stream" ? "server-sent events" : parameterName == "instance" ? "instance" : "initialization");
            }

            var header = operation.GetProperty("parameters").EnumerateArray().Single(parameter =>
                parameter.GetProperty("in").GetString() == "header" &&
                parameter.GetProperty("name").GetString() == EventHeaderNames.BehaviorVersion);
            CollectionAssert.AreEqual(expected,
                header.GetProperty("schema").GetProperty("enum").EnumerateArray().Select(value => value.GetInt32()).ToArray(), path);
            Assert.AreEqual("integer", header.GetProperty("schema").GetProperty("type").GetString(), path);
            Assert.IsFalse(header.TryGetProperty("required", out var required) && required.GetBoolean(), path);
            StringAssert.Contains(operation.GetProperty("description").GetString()!,
                $"Supported behavior definition versions: {string.Join(", ", expected)}.", path);
        }

        foreach (var (suffix, method, expectedDefault) in new[]
                 {
                     ("status", "get", false),
                     ("versionedSharedEvent", "post", true)
                 })
        {
            var parameter = paths.GetProperty($"/stateflows/stateMachines/versioned-http-machine/{{instance}}/{suffix}")
                .GetProperty(method).GetProperty("parameters").EnumerateArray()
                .Single(parameter => parameter.GetProperty("name").GetString() == "implicitInitialization");
            Assert.AreEqual(expectedDefault, parameter.GetProperty("schema").GetProperty("default").GetBoolean(), suffix);
        }

        using var scope = app.Services.CreateScope();
        var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
        foreach (var behaviorClass in new BehaviorClass[]
                 {
                     new StateMachineClass("versioned-http-machine"), new ActivityClass("versioned-http-activity"),
                     new ActionClass("versioned-http-action"), new EntityClass("versioned-http-entity")
                 })
        {
            Assert.IsTrue(locator.TryLocateBehavior(behaviorClass.ToId("old"), out var oldBehavior));
            Assert.AreEqual(1, (await oldBehavior.GetStatusAsync(new Dictionary<string, object> { [EventHeaderNames.NoImplicitInitialization] = true })).Response.DefinitionVersion);
            Assert.IsTrue(locator.TryLocateBehavior(behaviorClass.ToId("new"), out var newBehavior));
            Assert.AreEqual(2, (await newBehavior.GetStatusAsync(new Dictionary<string, object> { [EventHeaderNames.NoImplicitInitialization] = true })).Response.DefinitionVersion);
        }

        foreach (var (instance, own, other) in new[] { ("old", "old", "new"), ("new", "new", "old") })
        {
            var machine = $"/stateflows/stateMachines/versioned-http-machine/{instance}";
            var machineLinks = await GetLinkPaths(http, machine + "/status?implicitInitialization=true");
            CollectionAssert.Contains(machineLinks, $"{machine}/{own}-custom");
            CollectionAssert.Contains(machineLinks, $"{machine}/{own}-state");
            CollectionAssert.Contains(machineLinks, $"{machine}/shared-custom");
            CollectionAssert.DoesNotContain(machineLinks, "/stateflows/stateMachines/versioned-http-machine/shared-custom");
            CollectionAssert.Contains(machineLinks, $"{machine}/versioned{(instance == "old" ? "Old" : "New")}Event");
            CollectionAssert.Contains(machineLinks, $"{machine}/versionedSharedEvent");
            CollectionAssert.DoesNotContain(machineLinks, $"{machine}/{other}-custom");
            CollectionAssert.DoesNotContain(machineLinks, $"{machine}/{other}-state");
            CollectionAssert.DoesNotContain(machineLinks, $"{machine}/versioned{(instance == "old" ? "New" : "Old")}Event");
            var contextLinks = await GetLinkPaths(http, machine + "/context");
            CollectionAssert.Contains(contextLinks, $"{machine}/{own}-custom");
            CollectionAssert.DoesNotContain(contextLinks, $"{machine}/{other}-custom");

            var activity = $"/stateflows/activities/versioned-http-activity/{instance}";
            var activityLinks = await GetLinkPaths(http, activity + "/status");
            CollectionAssert.Contains(activityLinks, $"{activity}/input/{(instance == "old" ? "int32" : "string")}");
            CollectionAssert.Contains(activityLinks, $"{activity}/input/boolean");
            CollectionAssert.Contains(activityLinks, $"{activity}/input/{own}Pin");
            CollectionAssert.Contains(activityLinks, $"{activity}/input/sharedPin");
            CollectionAssert.DoesNotContain(activityLinks, $"{activity}/input/{(instance == "old" ? "string" : "int32")}");
            CollectionAssert.DoesNotContain(activityLinks, $"{activity}/input/{other}Pin");

            var action = $"/stateflows/actions/versioned-custom-action/{instance}";
            var actionLinks = await GetLinkPaths(http, action + "/status?implicitInitialization=true");
            CollectionAssert.Contains(actionLinks, $"{action}/{own}-action");
            CollectionAssert.DoesNotContain(actionLinks, $"{action}/{other}-action");

            var entity = $"/stateflows/entities/versioned-http-entity/{instance}";
            Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync(entity + $"/{own}Value?implicitInitialization=true")).StatusCode);
            var entityLinks = await GetLinkPaths(http, entity + "/status");
            CollectionAssert.Contains(entityLinks, $"{entity}/{own}Value");
            CollectionAssert.Contains(entityLinks, $"{entity}/sharedValue");
            CollectionAssert.DoesNotContain(entityLinks, $"{entity}/{other}Value");
        }
        var defaultMachineLinks = await GetLinkPaths(http, "/stateflows/stateMachines/versioned-http-machine/status?implicitInitialization=true");
        Assert.IsTrue(defaultMachineLinks.Any(link => link.EndsWith("/new-custom")));
        Assert.IsFalse(defaultMachineLinks.Any(link => link.EndsWith("/old-custom")));
        CollectionAssert.Contains(defaultMachineLinks, "/stateflows/stateMachines/versioned-http-machine/shared-custom");
        CollectionAssert.Contains(defaultMachineLinks, "/stateflows/stateMachines/versioned-http-machine/status");
        CollectionAssert.DoesNotContain(defaultMachineLinks, "/stateflows/stateMachines/versioned-http-machine//shared-custom");
        CollectionAssert.DoesNotContain(defaultMachineLinks, "/stateflows/stateMachines/versioned-http-machine//status");
        var defaultActivityLinks = await GetLinkPaths(http, "/stateflows/activities/versioned-http-activity/status");
        CollectionAssert.Contains(defaultActivityLinks, "/stateflows/activities/versioned-http-activity/input/string");
        CollectionAssert.Contains(defaultActivityLinks, "/stateflows/activities/versioned-http-activity/input/sharedPin");
        CollectionAssert.DoesNotContain(defaultActivityLinks, "/stateflows/activities/versioned-http-activity/input/int32");
        CollectionAssert.DoesNotContain(defaultActivityLinks, "/stateflows/activities/versioned-http-activity//input/string");

        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync("/stateflows/stateMachines/versioned-http-machine/old/status")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("/stateflows/stateMachines/versioned-http-machine/old/versionedNewEvent", new { })).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("/stateflows/stateMachines/versioned-http-machine/new/versionedOldEvent", new { })).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsJsonAsync("/stateflows/stateMachines/versioned-http-machine/old/versionedSharedEvent", new { })).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsJsonAsync("/stateflows/stateMachines/versioned-http-machine/new/versionedSharedEvent", new { })).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync("/stateflows/stateMachines/versioned-http-machine/old/new-custom")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync("/stateflows/stateMachines/versioned-http-machine/new/old-custom")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync("/stateflows/stateMachines/versioned-http-machine/old/old-custom")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync("/stateflows/stateMachines/versioned-http-machine/new/new-custom")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync("/stateflows/stateMachines/versioned-http-machine/old/shared-custom")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync("/stateflows/stateMachines/versioned-http-machine/new/shared-custom")).StatusCode);

        Assert.AreEqual(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("/stateflows/activities/versioned-http-activity/old/input/string", new { tokens = new[] { "x" } })).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("/stateflows/activities/versioned-http-activity/new/input/int32", new { tokens = new[] { 1 } })).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsJsonAsync("/stateflows/activities/versioned-http-activity/old/input/int32", new { tokens = new[] { 1 } })).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsJsonAsync("/stateflows/activities/versioned-http-activity/new/input/string", new { tokens = new[] { "x" } })).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("/stateflows/actions/versioned-http-action/old/versionedNewEvent", new { })).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("/stateflows/actions/versioned-http-action/new/versionedOldEvent", new { })).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsJsonAsync("/stateflows/actions/versioned-http-action/old/versionedOldEvent", new { })).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsJsonAsync("/stateflows/actions/versioned-http-action/new/versionedNewEvent", new { })).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync("/stateflows/entities/versioned-http-entity/old/newValue")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync("/stateflows/entities/versioned-http-entity/new/oldValue")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync("/stateflows/entities/versioned-http-entity/old/oldValue?implicitInitialization=true")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync("/stateflows/entities/versioned-http-entity/new/newValue?implicitInitialization=true")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync("/stateflows/entities/versioned-http-entity/old/sharedValue?implicitInitialization=true")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync("/stateflows/entities/versioned-http-entity/new/sharedValue?implicitInitialization=true")).StatusCode);
    }

    private static async Task<string[]> GetLinkPaths(HttpClient http, string path)
    {
        using var response = await http.GetAsync(path);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var links = body.RootElement.GetProperty("links").EnumerateArray().ToArray();
        foreach (var link in links)
            CollectionAssert.AreEquivalent(new[] { "rel", "href", "method" }, link.EnumerateObject().Select(property => property.Name).ToArray());
        return links.Select(link => link.GetProperty("href").GetString()!).ToArray();
    }

    [TestMethod]
    public async Task SharedEventLinksRespectEachVersionsLifecycle()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime()
            .AddPayloads(payloads => payloads.AddPayload("rolePayload", _ => { }))
            .AddStateMachines(m => m
            .AddStateMachine("versioned-event-role", 1, s => s
                .AddInitializer<VersionedRoleEvent>(_ => Task.FromResult(true))
                .AddPayloadInitializer(["rolePayload"], _ => Task.FromResult(true))
                .AddInitialState("start"))
            .AddStateMachine("versioned-event-role", 2, s => s
                .AddInitialState("start", state => state
                    .AddTransition<VersionedRoleEvent>("end")
                    .AddPayloadTransition(["rolePayload"], "end"))
                .AddState("end"))));
        await using var app = builder.Build();
        app.MapStateflowsMinimalAPIsEndpoints();
        app.Services.GetRequiredService<ITenantAccessor>().CurrentTenantId = "host";
        await app.Services.GetRequiredService<IStateflowsStorage>().DehydrateAsync(
            new StateflowsContext(new StateMachineId("versioned-event-role", "old")) { Version = 1 });
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var oldLinks = await GetLinkPaths(http, "/stateflows/stateMachines/versioned-event-role/old/status");
        var newLinks = await GetLinkPaths(http, "/stateflows/stateMachines/versioned-event-role/new/status?implicitInitialization=true");
        CollectionAssert.Contains(oldLinks, "/stateflows/stateMachines/versioned-event-role/old/versionedRoleEvent");
        CollectionAssert.Contains(newLinks, "/stateflows/stateMachines/versioned-event-role/new/versionedRoleEvent");
        CollectionAssert.Contains(oldLinks, "/stateflows/stateMachines/versioned-event-role/old/rolePayload");
        CollectionAssert.Contains(newLinks, "/stateflows/stateMachines/versioned-event-role/new/rolePayload");
    }

    [TestMethod]
    public void IncompatibleEntityFieldsRequireDispatchRegistration()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddEntities(e => e
            .AddEntity<IVersionedEntityV1>("versioned-http-conflict", 1)
            .AddEntity<IVersionedEntityConflict>("versioned-http-conflict", 2)));
        using var app = builder.Build();
        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => app.MapStateflowsMinimalAPIsEndpoints());
        StringAssert.Contains(exception.Message, "incompatible endpoint");
    }

    [TestMethod]
    public void ConflictingCustomRoutesRequireDispatchRegistration()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddStateMachines(m => m
            .AddStateMachine("versioned-http-custom-conflict", 1, s => s
                .AddEndpoints(e => e.AddGet("/same", () => "one"))
                .AddInitialState("start"))
            .AddStateMachine("versioned-http-custom-conflict", 2, s => s
                .AddEndpoints(e => e.AddGet("/same", () => "two"))
                .AddInitialState("start"))));
        using var app = builder.Build();
        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => app.MapStateflowsMinimalAPIsEndpoints());
        StringAssert.Contains(exception.Message, "AddStateflowsMinimalAPIs");
    }

    [TestMethod]
    public void FluentCustomEndpointsAreIsolatedBetweenHosts()
    {
        var firstBuilder = WebApplication.CreateBuilder();
        firstBuilder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddStateMachines(m => m
            .AddStateMachine("host-isolation", s => s
                .AddEndpoints(e => e.AddGet("/first", () => "first"))
                .AddInitialState("start"))));
        using var first = firstBuilder.Build();
        first.MapStateflowsMinimalAPIsEndpoints();

        var secondBuilder = WebApplication.CreateBuilder();
        secondBuilder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddStateMachines(m => m
            .AddStateMachine("host-isolation", s => s
                .AddEndpoints(e => e.AddGet("/second", () => "second"))
                .AddInitialState("start"))));
        using var second = secondBuilder.Build();
        second.MapStateflowsMinimalAPIsEndpoints();

        var routes = ((IEndpointRouteBuilder)second).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Select(endpoint => endpoint.RoutePattern.RawText).ToArray();
        CollectionAssert.Contains(routes, "/stateflows/stateMachines/host-isolation/{instance}/second");
        CollectionAssert.DoesNotContain(routes, "/stateflows/stateMachines/host-isolation/{instance}/first");
    }
}
