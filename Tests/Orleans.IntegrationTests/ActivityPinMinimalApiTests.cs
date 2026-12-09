using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Stateflows;
using Stateflows.Actions;
using Stateflows.Activities;
using Stateflows.Common;
using Stateflows.Common.Classes;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Utilities;
using Stateflows.Interfaces;
using Stateflows.Extensions.MinimalAPIs;
using Stateflows.Extensions.MinimalAPIs.Attributes;
using Stateflows.Payloads;
using CollisionA = Orleans.IntegrationTests.ActivityPinTypesA;
using CollisionB = Orleans.IntegrationTests.ActivityPinTypesB;

namespace Orleans.IntegrationTests;

[TestClass]
public sealed class ActivityPinMinimalApiTests
{
    public sealed class PayloadPinEndpointInterceptor : EndpointDefinitionInterceptor
    {
        public static readonly ConcurrentBag<string> BeforeRoutes = [];
        public static readonly ConcurrentBag<string> AfterRoutes = [];

        public override bool BeforePayloadEndpointDefinition(BehaviorClass behaviorClass, PayloadDefinition eventDefinition,
            bool isDefaultInstance, ref string method, ref string route)
        {
            if (behaviorClass.Name == "pin-payload" && eventDefinition.Name == "pinMessage")
                BeforeRoutes.Add(route);
            return true;
        }

        public override void AfterPayloadEndpointDefinition(BehaviorClass behaviorClass, PayloadDefinition eventDefinition,
            bool isDefaultInstance, string method, string route, IEndpointConventionBuilder routeHandlerBuilder)
        {
            if (behaviorClass.Name == "pin-payload" && eventDefinition.Name == "pinMessage")
                AfterRoutes.Add(route);
        }
    }

    private WebApplication app = null!;
    private HttpClient http = null!;
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentBag<int> received = [];

    [TestInitialize]
    public async Task Initialize()
    {
        PayloadPinEndpointInterceptor.BeforeRoutes.Clear();
        PayloadPinEndpointInterceptor.AfterRoutes.Clear();
        var ports = GetPorts();
        var cluster = Guid.NewGuid().ToString("N");
        var builder = WebApplication.CreateBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.WebHost.UseUrls($"http://127.0.0.1:{ports[0]}");
        builder.Services.AddAuthentication("pin-test")
            .AddScheme<AuthenticationSchemeOptions, PinAuthenticationHandler>("pin-test", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddOpenApi();
        builder.Services.AddStateflowsMinimalAPIs();
        builder.Host.UseOrleans(silo => silo
            .UseLocalhostClustering(ports[1], ports[2], null, cluster, cluster)
            .UseInMemoryReminderService()
            .AddMemoryGrainStorageAsDefault()
            .AddStateflowsRuntime());
        builder.Services.AddStateflows(sf => sf
            .AddDefaultInstance(new ActivityClass("pin-default"))
            .AddPayloads(events => events
                .AddPayload("pinMessage", payload => payload.AddField("value", FieldType.Int32))
                .AddPayload("pinReply", _ => { })
                .AddRequest("pinQuery", "pinReply", _ => { }))
            .AddActions(actions => actions
                .AddAction("versioned-action", 1, _ => Task.CompletedTask)
                .AddAction("versioned-action", 2, _ => Task.CompletedTask, options => options.SetIsStateless(true)))
            .AddActivities(activities => activities
                .AddActivity("pin-http", activity => activity
                    .AddInputPin<int>(pin => pin.AddFlow("numbers"))
                    .AddInputPin<string>(pin => pin.AddFlow<OutputPin<string>>())
                    .AddOutputPin<int>().AddOutputPin<string>()
                    .AddAction("numbers", async context =>
                    {
                        var values = context.GetTokensOfType<int>().ToArray();
                        foreach (var value in values) received.Add(value);
                        if (values.Contains(-1))
                        {
                            started.TrySetResult();
                            await release.Task;
                        }
                        foreach (var value in values)
                            context.Behavior.Publish(value, _ => { }, new Dictionary<string, object>
                            {
                                [EventHeaderNames.Topic] = value % 2 == 0 ? "numbers:even" : "numbers:odd"
                            });
                        context.PassTokensOfTypeOn<int>();
                    }, node => node.AddFlow<int, OutputPin<int>>().Reentrant())
                    .AddInputPin<HiddenPin>(_ => { }).AddOutputPin<HiddenPin>())
                .AddActivity("pin-default", activity => activity
                    .AddInputPin<int>(pin => pin.AddFlow("publish"))
                    .AddAction("publish", context =>
                    {
                        foreach (var value in context.GetTokensOfType<int>()) context.Behavior.Publish(value, _ => { });
                        context.PassAllTokensOn();
                        return Task.CompletedTask;
                    }, node => node.AddFlow<int, OutputPin<int>>()).AddOutputPin<int>())
                .AddActivity("pin-nested", activity => activity
                    .AddInputPin<int>(pin => pin.AddFlow("inner"))
                    .AddStructuredActivity("inner", scope => scope
                        .AddInputPin<int>(pin => pin.AddFlow("inner-int"))
                        .AddInputPin<string>(pin => pin.AddFlow("inner-string"))
                        .AddOutputPin<int>("inner-int").AddOutputPin<string>("inner-string"))
                    .AddOutputPin<int>())
                .AddActivity("pin-versions", 1, activity => activity
                    .AddInputPin<int>(pin => pin.AddFlow<OutputPin<int>>()).AddOutputPin<int>())
                .AddActivity("pin-versions", 2, activity => activity
                    .AddInputPin<string>(pin => pin.AddFlow<OutputPin<string>>()).AddOutputPin<string>())
                .AddActivity("pin-version-busy", 1, activity => activity
                    .AddInputPin<int>(pin => pin.AddFlow("wait"))
                    .AddAction("wait", async _ => { started.TrySetResult(); await release.Task; }))
                .AddActivity("pin-version-busy", 2, activity => activity
                    .AddInputPin<int>(_ => { }))
                .AddActivity("pin-dispatch", 1, activity => activity
                    .AddInputPin<int>(pin => pin.AddFlow("wait"))
                    .AddAction("wait", async context =>
                    {
                        var values = context.GetTokensOfType<int>().ToArray();
                        foreach (var value in values) received.Add(value);
                        if (values.Contains(-1))
                        {
                            started.TrySetResult();
                            await release.Task;
                        }
                    }, node => node.Reentrant()))
                .AddActivity("pin-dispatch", 2, activity => activity.AddInputPin<string>(_ => { }))
                .AddActivity("pin-version-failed", 1, activity => activity
                    .AddDefaultInitializer(_ => Task.FromResult(false))
                    .AddInputPin<int>(_ => { }))
                .AddActivity("pin-version-failed", 2, activity => activity
                    .AddInputPin<int>(_ => { }))
                .AddActivity("pin-removed", 1, activity => activity
                    .AddInputPin<int>(pin => pin.AddFlow<OutputPin<int>>()).AddOutputPin<int>())
                .AddActivity("pin-removed", 2, activity => activity
                    .AddInitial(initial => initial.AddControlFlow<FinalNode>()).AddFinal())
                .AddActivity("pin-secure", activity => activity
                    .AddInputPin<SecurePin>(pin => pin.AddFlow("publish"))
                    .AddAction("publish", context =>
                    {
                        foreach (var value in context.GetTokensOfType<SecurePin>()) context.Behavior.Publish(value, _ => { });
                        context.PassAllTokensOn();
                        return Task.CompletedTask;
                    }, node => node.AddFlow<SecurePin, OutputPin<SecurePin>>()).AddOutputPin<SecurePin>())
                .AddActivity("pin-secure-output", activity => activity
                    .AddInputPin<int>(pin => pin.AddFlow("produce"))
                    .AddAction("produce", context =>
                    {
                        context.Output(new SecurePin(42));
                        context.Output(new HiddenPin());
                        return Task.CompletedTask;
                    }, node => node.AddFlow<SecurePin, OutputPin<SecurePin>>()
                        .AddFlow<HiddenPin, OutputPin<HiddenPin>>())
                    .AddOutputPin<SecurePin>().AddOutputPin<HiddenPin>())
                .AddActivity("pin-configured", activity => activity
                    .AddInputPin<int>(pin => pin.AddFlow<OutputPin<int>>()).AddOutputPin<int>())
                .AddActivity("pin-payload", activity => activity
                    .AddPayloadInputPin(["pinMessage"], pin => pin.AddFlow("publish"))
                    .AddAction("publish", context =>
                    {
                        foreach (var value in context.GetTokensOfType<Payload>())
                            context.Behavior.Publish(value, _ => { }, new Dictionary<string, object>
                            {
                                [EventHeaderNames.Topic] = "payload:message"
                            });
                        context.PassAllTokensOn();
                        return Task.CompletedTask;
                    }, node => node.AddPayloadFlow(["pinMessage"], "pin-message-output"))
                    .AddPayloadOutputPin(["pinMessage"], "pin-message-output", _ => { })
                    .AddPayloadInputPin(["pinQuery"], _ => { }))));

        app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapOpenApi();
        app.MapStateflowsMinimalAPIsEndpoints(api => api
            .AddEndpointDefinitionInterceptor<PayloadPinEndpointInterceptor>()
            .ConfigureActivities(activities => activities
                .ConfigureActivity("pin-dispatch", activity => activity
                    .ConfigureEventEndpoint<TokensInput<int>>(endpoint => endpoint.UpdateRoute(route => route.Replace("/input/int32", "/input/shared")))
                    .ConfigureEventEndpoint<TokensInput<string>>(endpoint => endpoint.UpdateRoute(route => route.Replace("/input/string", "/input/shared"))))
                .ConfigureActivity("pin-configured", activity => activity
                .ConfigureStandardInstances(instances => instances
                    .ConfigureEventEndpoint<TokensInput<int>>(endpoint => endpoint.UpdateRoute(_ => "/custom/input/{instance}"))))));
        await app.StartAsync();
        http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{ports[0]}") };
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        release.TrySetResult();
        http?.Dispose();
        if (app != null)
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private static int[] GetPorts()
    {
        var listeners = Enumerable.Range(0, 3).Select(_ => new TcpListener(IPAddress.Loopback, 0)).ToArray();
        try
        {
            foreach (var listener in listeners) listener.Start();
            return listeners.Select(listener => ((IPEndPoint)listener.LocalEndpoint).Port).ToArray();
        }
        finally
        {
            foreach (var listener in listeners) listener.Stop();
        }
    }

    private static StringContent Batch<T>(params T[] tokens)
        => new(JsonSerializer.Serialize(new { tokens }), Encoding.UTF8, "application/json");

    private static string Route(string suffix, string instance = "a")
        => $"/stateflows/activities/pin-http/{instance}/{suffix}";

    [TestMethod]
    [Timeout(60_000)]
    public async Task SharedVersionDispatchUsesLiveDefinitionWithoutBlockingStreamAdmission()
    {
        const string root = "/stateflows/activities/pin-dispatch/a/input/shared";
        using var request = new HttpRequestMessage(HttpMethod.Post, root) { Content = Batch(-1) };
        request.Headers.Add(EventHeaderNames.BehaviorVersion, "1");
        var ordinary = http.SendAsync(request);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.IsFalse(ordinary.IsCompleted);
            using var streamed = await http.PostAsync(root + "?sendAsStream=true", Batch(5)).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(HttpStatusCode.Accepted, streamed.StatusCode, await streamed.Content.ReadAsStringAsync());
            Assert.IsFalse(ordinary.IsCompleted);
            using var mismatch = new HttpRequestMessage(HttpMethod.Post, root + "?sendAsStream=true") { Content = Batch("wrong") };
            mismatch.Headers.Add(EventHeaderNames.BehaviorVersion, "2");
            Assert.AreEqual(HttpStatusCode.Conflict, (await http.SendAsync(mismatch).WaitAsync(TimeSpan.FromSeconds(5))).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest,
                (await http.PostAsync(root + "?sendAsStream=true", Batch("wrong")).WaitAsync(TimeSpan.FromSeconds(5))).StatusCode);
        }
        finally
        {
            release.TrySetResult();
            await ordinary.WaitAsync(TimeSpan.FromSeconds(15));
        }
        CollectionAssert.Contains(received.ToArray(), 5);
        using var current = await http.PostAsync("/stateflows/activities/pin-dispatch/new/input/shared", Batch("new"));
        Assert.AreEqual(HttpStatusCode.OK, current.StatusCode, await current.Content.ReadAsStringAsync());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [Timeout(60_000)]
    public async Task DispatchOnlyUsesLiveDefinitionWithoutWaitingForEarlierWork(bool stream)
    {
        const string root = "/stateflows/activities/pin-dispatch/a/input/shared";
        using var request = new HttpRequestMessage(HttpMethod.Post, root) { Content = Batch(-1) };
        request.Headers.Add(EventHeaderNames.BehaviorVersion, "1");
        var ordinary = http.SendAsync(request);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(15));
            using var dispatch = new HttpRequestMessage(HttpMethod.Post, root + $"?dispatchOnly=true&stream={stream}")
            {
                Content = Batch(5)
            };
            dispatch.Headers.Add(EventHeaderNames.BehaviorVersion, "1");
            using var response = await http.SendAsync(dispatch).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(HttpStatusCode.Accepted, response.StatusCode, await response.Content.ReadAsStringAsync());
            if (stream)
                Assert.AreEqual("", await response.Content.ReadAsStringAsync());
            else
            {
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Assert.AreEqual("Dispatched", body.RootElement.GetProperty("statusText").GetString());
                Assert.IsFalse(body.RootElement.TryGetProperty("notifications", out _));
                Assert.IsFalse(body.RootElement.TryGetProperty("response", out _));
            }
            Assert.IsFalse(ordinary.IsCompleted);
            using var mismatch = new HttpRequestMessage(HttpMethod.Post, root + "?dispatchOnly=true")
            {
                Content = Batch("wrong")
            };
            mismatch.Headers.Add(EventHeaderNames.BehaviorVersion, "2");
            using var rejected = await http.SendAsync(mismatch).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(HttpStatusCode.Conflict, rejected.StatusCode);
            Assert.IsFalse(ordinary.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
            using var completed = await ordinary.WaitAsync(TimeSpan.FromSeconds(15));
        }
    }

    private static async Task<JsonElement> ReadSseAsync(StreamReader reader, CancellationToken token)
    {
        while (await reader.ReadLineAsync(token) is { } line)
            if (line.StartsWith("data: ", StringComparison.Ordinal))
                return JsonDocument.Parse(line[6..]).RootElement.Clone();
        throw new EndOfStreamException("Output SSE ended before a notification arrived.");
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task InputReturnsOnlyRequestedTokensAndNotifications()
    {
        var json = JsonSerializer.Serialize(new
        {
            tokens = new[] { 1, 2 },
            requestedTokens = new[] { typeof(int).GetTokenName(), "missing" },
            requestedNotifications = new[] { Event<int>.Name }
        });
        var input = await http.PostAsync(Route("input/int32"), new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.AreEqual(HttpStatusCode.OK, input.StatusCode, await input.Content.ReadAsStringAsync());
        using var body = JsonDocument.Parse(await input.Content.ReadAsStringAsync());
        CollectionAssert.AreEqual(new[] { 1, 2 }, body.RootElement.GetProperty("tokens").EnumerateArray()
            .Select(token => token.GetProperty("payload").GetInt32()).ToArray());
        CollectionAssert.AreEqual(new[] { 1, 2 }, body.RootElement.GetProperty("notifications").EnumerateArray()
            .Select(item => item.GetProperty("payload").GetInt32()).ToArray());
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task InputOmitsUnrequestedTokensAndNotifications()
    {
        using var response = await http.PostAsync(Route("input/int32"), Batch(7));
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.IsFalse(body.RootElement.TryGetProperty("tokens", out _));
        Assert.IsFalse(body.RootElement.TryGetProperty("notifications", out _));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [DoNotParallelize]
    public async Task NotificationExamplesUseConfiguredEventNames(bool fullNames)
    {
        var previousNames = StateflowsSettings.FullNames;
        try
        {
            StateflowsSettings.FullNames = fullNames ? TypedElements.All : TypedElements.None;
            using var openApi = JsonDocument.Parse(await http.GetStringAsync("/openapi/v1.json"));
            foreach (var (path, body) in new[]
            {
                ("/stateflows/activities/pin-http/{instance}/input/int32", "{\"tokens\":[3]}"),
                ("/stateflows/activities/pin-payload/{instance}/input/pinMessage", "{\"event\":{\"value\":3}}")
            })
            {
                var schema = openApi.RootElement.GetProperty("paths").GetProperty(path).GetProperty("post")
                    .GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema");
                if (schema.TryGetProperty("$ref", out var reference))
                    schema = openApi.RootElement.GetProperty("components").GetProperty("schemas")
                        .GetProperty(reference.GetString()!.Split('/').Last());
                var notifications = schema.GetProperty("properties").GetProperty("requestedNotifications");
                var name = notifications.GetProperty("example")[0].GetString();
                Assert.AreEqual(fullNames ? typeof(BehaviorInfo).FullName : nameof(BehaviorInfo), name);
                var alternatives = notifications.GetProperty("items").GetProperty("oneOf");
                Assert.AreEqual(name, alternatives[0].GetProperty("example").GetString());
                Assert.AreEqual(name, alternatives[1].GetProperty("properties").GetProperty("name").GetProperty("example").GetString());
                Assert.AreEqual("*", alternatives[1].GetProperty("properties").GetProperty("topic").GetProperty("example").GetString());

                var request = System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject();
                request["requestedNotifications"] = new System.Text.Json.Nodes.JsonArray(name);
                using var response = await http.PostAsync(path.Replace("{instance}", "example"),
                    new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json"));
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
            }
        }
        finally
        {
            StateflowsSettings.FullNames = previousNames;
        }
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task RequestedTokensMustContainStrings()
    {
        using var response = await http.PostAsync(Route("input/int32"),
            new StringContent("{\"tokens\":[1],\"requestedTokens\":[null]}", Encoding.UTF8, "application/json"));
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task SendAsStreamReturnsAcceptedWhileAnOrdinaryInputIsStillExecuting()
    {
        var ordinary = http.PostAsync(Route("input/int32"), Batch(-1));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var stream = await http.PostAsync(Route("input/int32?sendAsStream=true"), Batch(5))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(HttpStatusCode.Accepted, stream.StatusCode, await stream.Content.ReadAsStringAsync());
        Assert.AreEqual("Accepted", JsonDocument.Parse(await stream.Content.ReadAsStringAsync()).RootElement.GetProperty("statusText").GetString());
        Assert.IsFalse(ordinary.IsCompleted);
        release.TrySetResult();
        Assert.AreEqual(HttpStatusCode.OK, (await ordinary.WaitAsync(TimeSpan.FromSeconds(10))).StatusCode);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task InputStreamsRequestedTokensAndNotifications()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var json = JsonSerializer.Serialize(new
        {
            tokens = new[] { 4 },
            requestedTokens = new[] { typeof(int).GetTokenName() },
            requestedNotifications = new[] { Event<int>.Name }
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, Route("input/int32?stream=true"))
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        using var output = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation.Token);
        Assert.AreEqual("text/event-stream", output.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await output.Content.ReadAsStreamAsync(cancellation.Token));
        var notification = await ReadSseAsync(reader, cancellation.Token);
        var second = await ReadSseAsync(reader, cancellation.Token);
        Assert.AreEqual(4, notification.GetProperty("payload").GetInt32());
        Assert.AreEqual(4, second.GetProperty("payload").GetInt32());
        Assert.AreEqual(typeof(int).GetTokenName(), second.GetProperty("name").GetString());
        cancellation.Cancel();
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task StreamReportsRejectedInput()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Post, Route("input/int32?stream=true&implicitInitialization=false"))
        {
            Content = Batch(4)
        };
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        Assert.AreEqual("event: error", await reader.ReadLineAsync(timeout.Token));
        var error = await ReadSseAsync(reader, timeout.Token);
        Assert.AreEqual("NotConsumed", error.GetProperty("statusText").GetString());
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task AdmissionIgnoresRequestedTokensAndNotifications()
    {
        var json = JsonSerializer.Serialize(new { tokens = new[] { 8 }, requestedTokens = new[] { typeof(int).GetTokenName() },
            requestedNotifications = new[] { Event<int>.Name } });
        using var response = await http.PostAsync(Route("input/int32?sendAsStream=true"), new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.AreEqual(HttpStatusCode.Accepted, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.IsFalse(body.RootElement.TryGetProperty("tokens", out _));
        Assert.IsFalse(body.RootElement.TryGetProperty("notifications", out _));
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task TokenTypeAuthorizationAppliesToInput()
    {
        const string root = "/stateflows/activities/pin-secure/a";
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await http.PostAsync(root + "/input/securePin", Batch(new SecurePin(1)))).StatusCode);
        http.DefaultRequestHeaders.Add("X-Pin-User", "reader");
        Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsync(root + "/input/securePin", Batch(new SecurePin(2)))).StatusCode);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [Timeout(60_000)]
    public async Task OutputTokenAuthorizationAppliesBeforeResponseStarts(bool stream)
    {
        var root = $"/stateflows/activities/pin-secure-output/a/input/int32?stream={stream.ToString().ToLowerInvariant()}";
        var json = JsonSerializer.Serialize(new { tokens = new[] { 1 }, requestedTokens = new[] { typeof(SecurePin).GetTokenName() } });
        using var rejected = await http.PostAsync(root, new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.AreEqual(HttpStatusCode.Unauthorized, rejected.StatusCode);

        http.DefaultRequestHeaders.Add("X-Pin-User", "reader");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Post, root)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        if (stream)
        {
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
            var token = await ReadSseAsync(reader, timeout.Token);
            Assert.AreEqual(42, token.GetProperty("payload").GetProperty("value").GetInt32());
        }
        else
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            Assert.AreEqual(42, body.RootElement.GetProperty("tokens")[0].GetProperty("payload").GetProperty("value").GetInt32());
        }
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task NoApiMappingOutputIsNotReturned()
    {
        var json = JsonSerializer.Serialize(new { tokens = new[] { 1 }, requestedTokens = new[] { typeof(HiddenPin).GetTokenName() } });
        using var response = await http.PostAsync("/stateflows/activities/pin-secure-output/a/input/int32",
            new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.IsFalse(body.RootElement.TryGetProperty("tokens", out _));
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task TypedInputFiltersNotificationsByTopicWithoutFilteringTokens()
    {
        var json = JsonSerializer.Serialize(new
        {
            tokens = new[] { 1, 2 },
            requestedTokens = new[] { typeof(int).GetTokenName() },
            requestedNotifications = new[] { new { name = Event<int>.Name, topic = "numbers:even" } }
        });
        using var response = await http.PostAsync(Route("input/int32"),
            new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        CollectionAssert.AreEqual(new[] { 1, 2 }, body.RootElement.GetProperty("tokens").EnumerateArray()
            .Select(token => token.GetProperty("payload").GetInt32()).ToArray());
        CollectionAssert.AreEqual(new[] { 2 }, body.RootElement.GetProperty("notifications").EnumerateArray()
            .Select(notification => notification.GetProperty("payload").GetInt32()).ToArray());
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task PayloadPinsUseNamedEndpointsAndDecodeRegisteredPayloads()
    {
        const string root = "/stateflows/activities/pin-payload/a";
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var invalid = await http.PostAsync(root + "/input/pinMessage",
            new StringContent("{\"event\":{\"value\":\"invalid\"}}", Encoding.UTF8, "application/json"), cancellation.Token);
        Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var invalidNames = await http.PostAsync(root + "/input/pinMessage",
            new StringContent("{\"event\":{\"value\":12},\"requestedTokens\":[\"pinMessage\",123]}", Encoding.UTF8, "application/json"), cancellation.Token);
        Assert.AreEqual(HttpStatusCode.BadRequest, invalidNames.StatusCode);

        using var input = await http.PostAsync(root + "/input/pinMessage",
            new StringContent("{\"event\":{\"value\":12},\"requestedTokens\":[\"pinMessage\"],\"requestedNotifications\":[{\"name\":\"pinMessage\",\"topic\":\"payload:*\"}]}", Encoding.UTF8, "application/json"), cancellation.Token);
        Assert.AreEqual(HttpStatusCode.OK, input.StatusCode, await input.Content.ReadAsStringAsync());
        var responseBody = JsonDocument.Parse(await input.Content.ReadAsStringAsync());
        CollectionAssert.Contains(responseBody.RootElement.GetProperty("links").EnumerateArray()
            .Select(link => link.GetProperty("rel").GetString()).ToArray(), "input/pinMessage");
        Assert.AreEqual(12, responseBody.RootElement.GetProperty("tokens")[0].GetProperty("payload").GetProperty("value").GetInt32());
        Assert.AreEqual(12, responseBody.RootElement.GetProperty("notifications")[0].GetProperty("payload").GetProperty("value").GetInt32());

        var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Select(endpoint => endpoint.RoutePattern.RawText!).ToArray();
        CollectionAssert.DoesNotContain(routes, "/stateflows/activities/pin-payload/{instance}/input/pinQuery");
        Assert.AreEqual(1, PayloadPinEndpointInterceptor.BeforeRoutes.Count);
        Assert.AreEqual(1, PayloadPinEndpointInterceptor.AfterRoutes.Count);

        using var openApi = JsonDocument.Parse(await http.GetStringAsync("/openapi/v1.json"));
        var paths = openApi.RootElement.GetProperty("paths");
        var inputField = paths.GetProperty("/stateflows/activities/pin-payload/{instance}/input/pinMessage")
            .GetProperty("post").GetProperty("requestBody").GetProperty("content").GetProperty("application/json")
            .GetProperty("schema").GetProperty("properties").GetProperty("event").GetProperty("properties").GetProperty("value");
        AssertSchemaType(inputField, "integer");
        Assert.IsFalse(paths.TryGetProperty("/stateflows/activities/pin-payload/{instance}/output/pinMessage", out _));
        Assert.IsTrue(paths.GetProperty("/stateflows/activities/pin-payload/{instance}/input/pinMessage")
            .GetProperty("post").GetProperty("requestBody").GetProperty("content").GetProperty("application/json")
            .GetProperty("schema").GetProperty("properties").TryGetProperty("requestedTokens", out _));
        foreach (var path in new[] { "/stateflows/activities/pin-payload/{instance}/input/pinMessage",
                                    "/stateflows/activities/pin-http/{instance}/input/int32" })
        {
            var operation = paths.GetProperty(path).GetProperty("post");
            var schema = operation.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema");
            if (schema.TryGetProperty("$ref", out var reference))
            {
                var name = reference.GetString()!.Split('/').Last();
                schema = openApi.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(name);
            }
            var alternatives = schema.GetProperty("properties").GetProperty("requestedNotifications").GetProperty("items").GetProperty("oneOf");
            Assert.AreEqual(2, alternatives.GetArrayLength());
            AssertSchemaType(alternatives[0], "string");
            AssertSchemaType(alternatives[1], "object");
            Assert.IsTrue(operation.GetProperty("responses").GetProperty("200").GetProperty("content")
                .GetProperty("application/json").GetProperty("schema").GetProperty("properties").TryGetProperty("tokens", out _));
            Assert.IsTrue(operation.GetProperty("responses").GetProperty("200").GetProperty("content")
                .TryGetProperty("text/event-stream", out _));
        }
    }

    [TestMethod]
    public async Task CollidingTokenRouteNamesFailMappingExplicitly()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddActivities(activities =>
            activities.AddActivity("collision", activity => activity
                .AddInputPin<CollisionA.Token>(_ => { })
                .AddInputPin<CollisionB.Token>(_ => { }))));
        await using var collisionApp = builder.Build();
        var exception = Assert.Throws<InvalidOperationException>(() => collisionApp.MapStateflowsMinimalAPIsEndpoints());
        StringAssert.Contains(exception.Message, "same endpoint");
        StringAssert.Contains(exception.Message, "input/token");
    }

    [TestMethod]
    public void PayloadPinRouteCollisionWithTypedPinFailsMappingExplicitly()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddStateflows(sf => sf
            .AddLegacyRuntime()
            .AddPayloads(events => events.AddPayload("int32", _ => { }))
            .AddActivities(activities => activities.AddActivity("payload-collision", activity => activity
                .AddInputPin<int>(_ => { })
                .AddPayloadInputPin(["int32"], _ => { }))));
        using var collisionApp = builder.Build();
        var exception = Assert.Throws<InvalidOperationException>(() => collisionApp.MapStateflowsMinimalAPIsEndpoints());
        StringAssert.Contains(exception.Message, "same endpoint");
        StringAssert.Contains(exception.Message, "input/int32");
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("{\"tokens\":null}")]
    [DataRow("{\"tokens\":[\"bad\"]}")]
    public async Task InvalidTypedBatchesDoNotInjectTokens(string json)
    {
        var response = await http.PostAsync(Route("input/int32"), new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.AreEqual(0, received.Count);
    }

    [TestMethod]
    public async Task ImplicitInitializationCanBeSuppressed()
    {
        var response = await http.PostAsync(Route("input/int32?implicitInitialization=false", "cold"), Batch(1));
        Assert.AreEqual(HttpStatusCode.Conflict, response.StatusCode);
        Assert.AreEqual(0, received.Count);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task DefaultInstanceAndConfiguredRoutesWorkIndependentlyOfTheLastVisitedActivity()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var json = JsonSerializer.Serialize(new { tokens = new[] { 9 }, requestedTokens = new[] { typeof(int).GetTokenName() } });
        using var output = await http.PostAsync("/stateflows/activities/pin-default/input/int32", new StringContent(json, Encoding.UTF8, "application/json"), cancellation.Token);
        Assert.AreEqual(HttpStatusCode.OK, output.StatusCode);
        using var body = JsonDocument.Parse(await output.Content.ReadAsStringAsync());
        Assert.AreEqual(9, body.RootElement.GetProperty("tokens")[0].GetProperty("payload").GetInt32());
        Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsync("/stateflows/custom/input/a", Batch(2), cancellation.Token)).StatusCode);
        cancellation.Cancel();
    }

    [TestMethod]
    public void EndpointDiscoveryUsesRootPinsFromAllDefinitionsAndHonorsExclusions()
    {
        var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Select(endpoint => endpoint.RoutePattern.RawText!).ToArray();
        CollectionAssert.Contains(routes, "/stateflows/activities/pin-http/{instance}/input/int32");
        CollectionAssert.DoesNotContain(routes, "/stateflows/activities/pin-http/{instance}/output/string");
        CollectionAssert.Contains(routes, "/stateflows/activities/pin-payload/{instance}/input/pinMessage");
        CollectionAssert.DoesNotContain(routes, "/stateflows/activities/pin-payload/{instance}/output/pinMessage");
        CollectionAssert.DoesNotContain(routes, "/stateflows/activities/pin-http/{instance}/input/hiddenPin");
        CollectionAssert.DoesNotContain(routes, "/stateflows/activities/pin-payload/{instance}/input/payload");
        CollectionAssert.DoesNotContain(routes, "/stateflows/activities/pin-payload/{instance}/output/pinQuery");
        CollectionAssert.DoesNotContain(routes, "/stateflows/activities/pin-nested/{instance}/input/string");
        CollectionAssert.DoesNotContain(routes, "/stateflows/activities/pin-nested/{instance}/output/string");
        Assert.AreEqual(1, routes.Count(route => route == "/stateflows/activities/pin-versions/{instance}/input/string"));
        CollectionAssert.Contains(routes, "/stateflows/activities/pin-versions/{instance}/input/int32");
        CollectionAssert.Contains(routes, "/stateflows/activities/pin-removed/{instance}/input/int32");
        CollectionAssert.DoesNotContain(routes, "/stateflows/activities/pin-removed/{instance}/output/int32");
        CollectionAssert.DoesNotContain(routes, "/stateflows/custom/output/{instance}");
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task VersionSpecificPinsUseTheSelectedOrleansDefinition()
    {
        using var status = JsonDocument.Parse(await http.GetStringAsync("/stateflows/activities/pin-versions/a/status"));
        var links = status.RootElement.GetProperty("links").EnumerateArray()
            .Select(link => link.GetProperty("href").GetString()).ToArray();
        CollectionAssert.Contains(links, "/stateflows/activities/pin-versions/a/input/string");
        CollectionAssert.DoesNotContain(links, "/stateflows/activities/pin-versions/a/input/int32");
        Assert.AreEqual(HttpStatusCode.NotFound,
            (await http.PostAsync("/stateflows/activities/pin-versions/a/input/int32", Batch(1))).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK,
            (await http.PostAsync("/stateflows/activities/pin-versions/a/input/string", Batch("value"))).StatusCode);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task VersionHeaderSelectsOlderDefinitionForOrdinaryAndStreamedInputs()
    {
        using (var preview = JsonDocument.Parse(await http.GetStringAsync("/stateflows/activities/pin-versions/ordinary/status")))
            Assert.AreEqual(2, preview.RootElement.GetProperty("metadata").GetProperty("definitionVersion").GetInt32());
        http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, "1");
        using (var preview = JsonDocument.Parse(await http.GetStringAsync("/stateflows/activities/pin-versions/ordinary/status")))
            Assert.AreEqual(1, preview.RootElement.GetProperty("metadata").GetProperty("definitionVersion").GetInt32());
        Assert.AreEqual(HttpStatusCode.OK,
            (await http.PostAsync("/stateflows/activities/pin-versions/ordinary/input/int32", Batch(1))).StatusCode);
        Assert.AreEqual(HttpStatusCode.Accepted,
            (await http.PostAsync("/stateflows/activities/pin-versions/streamed/input/int32?sendAsStream=true", Batch(2))).StatusCode);
        using (var preview = JsonDocument.Parse(await http.GetStringAsync("/stateflows/activities/pin-versions/latest/status")))
            Assert.AreEqual(1, preview.RootElement.GetProperty("metadata").GetProperty("definitionVersion").GetInt32());
        var noInitialization = await http.PostAsync(
            "/stateflows/activities/pin-versions/uninitialized/input/int32?implicitInitialization=false", Batch(3));
        using (var preview = JsonDocument.Parse(await noInitialization.Content.ReadAsStringAsync()))
            Assert.AreEqual(1, preview.RootElement.GetProperty("metadata").GetProperty("definitionVersion").GetInt32());

        http.DefaultRequestHeaders.Remove(EventHeaderNames.BehaviorVersion);
        Assert.AreEqual(HttpStatusCode.Conflict,
            (await http.PostAsync("/stateflows/activities/pin-versions/unpinned/input/int32?sendAsStream=true", Batch(1))).StatusCode);
        Assert.AreEqual(HttpStatusCode.Conflict,
            (await http.PostAsync("/stateflows/activities/pin-versions/ordinary/input/string?sendAsStream=true", Batch("wrong"))).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK,
            (await http.PostAsync("/stateflows/activities/pin-versions/latest/input/string", Batch("latest"))).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK,
            (await http.PostAsync("/stateflows/activities/pin-versions/uninitialized/input/string", Batch("latest"))).StatusCode);
        http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, "2");
        Assert.AreEqual(HttpStatusCode.Conflict,
            (await http.PostAsync("/stateflows/activities/pin-versions/ordinary/input/string", Batch("wrong"))).StatusCode);
        Assert.AreEqual(HttpStatusCode.Conflict,
            (await http.PostAsync("/stateflows/activities/pin-versions/streamed/input/string?sendAsStream=true", Batch("wrong"))).StatusCode);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task VersionHeaderPreservesStatefulActionAndRejectsDuplicateMismatch()
    {
        using var scope = app.Services.CreateScope();
        var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
        Assert.IsTrue(locator.TryLocateBehavior(new BehaviorId(BehaviorType.Action, "versioned-action", "a"), out var action));
        var id = Guid.NewGuid();
        var headers = new Dictionary<string, object>
        {
            [EventHeaderNames.BehaviorVersion] = 1,
            [EventHeaderNames.EventId] = id
        };
        Assert.AreEqual(EventStatus.Consumed, (await action.SendAsync(new Initialize(), headers)).Status);
        Assert.AreEqual(1, (await action.GetStatusAsync()).Response.DefinitionVersion);
        headers[EventHeaderNames.BehaviorVersion] = 2;
        Assert.AreEqual(EventStatus.Rejected, (await action.SendAsync(new Initialize(), headers)).Status);
        Assert.AreEqual(1, (await action.GetStatusAsync()).Response.DefinitionVersion);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task RejectedInputDoesNotPinUninitializedActivitySession()
    {
        using var scope = app.Services.CreateScope();
        var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
        Assert.IsTrue(locator.TryLocateBehavior(new ActivityId("pin-versions", "rejected"), out var activity));
        var headers = new Dictionary<string, object> { [EventHeaderNames.BehaviorVersion] = 1 };
        Assert.AreEqual(EventStatus.Rejected, (await activity.SendAsync(new TokensInput<string>().Add("wrong"), headers)).Status);
        headers[EventHeaderNames.BehaviorVersion] = 2;
        Assert.AreEqual(EventStatus.Consumed, (await activity.SendAsync(new TokensInput<string>().Add("accepted"), headers)).Status);
        Assert.AreEqual(2, (await activity.GetStatusAsync()).Response.DefinitionVersion);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task FailedInitializationDoesNotPinActivitySession()
    {
        using var scope = app.Services.CreateScope();
        var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
        Assert.IsTrue(locator.TryLocateBehavior(new ActivityId("pin-version-failed", "a"), out var activity));
        var headers = new Dictionary<string, object> { [EventHeaderNames.BehaviorVersion] = 1 };
        var first = await activity.SendAsync(new Initialize(), headers);
        Assert.AreNotEqual(EventStatus.Initialized, first.Status);
        headers[EventHeaderNames.BehaviorVersion] = 2;
        Assert.AreEqual(EventStatus.Initialized, (await activity.SendAsync(new Initialize(), headers)).Status);
        Assert.AreEqual(2, (await activity.GetStatusAsync()).Response.DefinitionVersion);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task MismatchedFinalizeDoesNotInterruptActiveStream()
    {
        using var scope = app.Services.CreateScope();
        var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
        var id = new ActivityId("pin-version-busy", "a");
        IBehavior activity;
        using var discoveryTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!locator.TryLocateBehavior(id, out activity))
            await Task.Delay(50, discoveryTimeout.Token);
        var headers = new Dictionary<string, object>
        {
            [EventHeaderNames.BehaviorVersion] = 1,
            [EventHeaderNames.Stream] = true
        };
        Assert.AreEqual(EventStatus.Accepted, (await activity.SendAsync(new TokensInput<int>().Add(1), headers)).Status);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var rejected = await activity.SendAsync(new Stateflows.Common.Finalize { Mode = FinalizationMode.Immediate },
            new Dictionary<string, object> { [EventHeaderNames.BehaviorVersion] = 2 }).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(EventStatus.Rejected, rejected.Status);
        release.TrySetResult();
        Assert.AreEqual(1, (await activity.GetStatusAsync()).Response.DefinitionVersion);
    }

    private static void AssertSchemaType(JsonElement schema, string expectedType)
    {
        var type = schema.GetProperty("type");
        var matches = type.ValueKind == JsonValueKind.Array
            ? type.EnumerateArray().Any(item => item.GetString() == expectedType)
            : type.GetString() == expectedType;
        Assert.IsTrue(matches, $"Expected schema type '{expectedType}', got {type}.");
    }

    private sealed class PinAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            => Task.FromResult(Request.Headers.TryGetValue("X-Pin-User", out var user)
                ? AuthenticateResult.Success(new AuthenticationTicket(
                    new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, user.ToString())], Scheme.Name)), Scheme.Name))
                : AuthenticateResult.NoResult());
    }

}

[NoApiMapping]
public sealed class HiddenPin;

[Authorize]
public sealed record SecurePin(int Value);
