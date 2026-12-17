using System.Net;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Stateflows;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using Stateflows.Payloads;
using Stateflows.Extensions.MinimalAPIs;
using Stateflows.StateMachines;
using Stateflows.Tools.Dashboard.Inspection;

namespace Orleans.IntegrationTests;

public sealed record PublishWatchedNotifications(int Count);
public sealed record RequestWatchedNotifications(int Count) : IRequest<WatchedNotificationsReply>;
public sealed record WatchedNotificationsReply(int Count);
public sealed record WatchedNotification(int Index);
public sealed record PublishRetainedTopic(string Topic, int Index);

[TestClass]
public sealed class NotificationWatchDeliveryTests
{
    [TestMethod]
    public async Task DashboardHttpHeadersApplyOnlyToOptedInRequests()
    {
        var received = new System.Collections.Concurrent.ConcurrentQueue<(string Trace, string? Actor)>();
        await using var app = CreateApp(false, headers => received.Enqueue((
            (string)headers[TraceHeaders.TraceId], headers.GetValueOrDefault(TraceHeaders.ExternalActorId) as string)));
        await app.StartAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            async Task<HttpStatusCode> SendAsync(string prefix, string? trace, string? actor)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post,
                    $"/{prefix}/stateMachines/watch-delivery/http-trace/publishWatchedNotifications")
                {
                    Content = JsonContent.Create(new { @event = new { count = 0 } })
                };
                if (trace != null) request.Headers.Add(TraceHeaders.TraceId, trace);
                if (actor != null) request.Headers.Add(TraceHeaders.ExternalActorId, actor);
                using var response = await http.SendAsync(request);
                return response.StatusCode;
            }

            var trace = Guid.NewGuid().ToString("D");
            Assert.AreEqual(HttpStatusCode.OK, await SendAsync("traced", trace, "mobile-app"));
            Assert.AreEqual(HttpStatusCode.BadRequest, await SendAsync("traced", "invalid", null));
            Assert.AreEqual(HttpStatusCode.BadRequest, await SendAsync("traced", trace, "bad actor"));
            Assert.AreEqual(HttpStatusCode.OK, await SendAsync("traced", null, "web-ui"));
            Assert.AreEqual(HttpStatusCode.OK, await SendAsync("stateflows", trace, "mobile-app"));
            var observations = received.ToArray();
            Assert.HasCount(3, observations);
            Assert.AreEqual((trace, "mobile-app"), observations[0]);
            Assert.AreEqual("web-ui", observations[1].Actor);
            Assert.IsTrue(Guid.TryParse(observations[1].Trace, out _));
            Assert.AreNotEqual(trace, observations[1].Trace);
            Assert.AreNotEqual(trace, observations[2].Trace);
            Assert.IsNull(observations[2].Actor);
        }
        finally { await app.StopAsync(); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [Timeout(60_000)]
    public async Task DashboardWatchRelayUsesNotificationTraceAndRegistrationActor(bool orleans)
    {
        var received = new System.Collections.Concurrent.ConcurrentQueue<Dictionary<string, object>>();
        IWatcher? watcher = null;
        IBehavior? publisher = null;
        IBehavior? relay = null;
        await using var app = CreateApp(orleans, received.Enqueue, onTracedWatch: async () =>
        {
            watcher = await publisher!.WatchAsync<WatchedNotification>(async _ =>
            {
                var result = await relay!.SendAsync(new PublishWatchedNotifications(0));
                Assert.AreEqual(EventStatus.Consumed, result.Status);
            });
        });
        await app.StartAsync();
        try
        {
            using var scope = app.Services.CreateScope();
            var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
            publisher = await LocateAsync(locator, new StateMachineId("watch-delivery", "publisher"));
            relay = await LocateAsync(locator, new StateMachineId("watch-delivery", "relay"));
            using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            using var registration = new HttpRequestMessage(HttpMethod.Post,
                "/traced/stateMachines/watch-delivery/registration/publishWatchedNotifications")
            {
                Content = JsonContent.Create(new { @event = new { count = 0 } })
            };
            var registrationTrace = Guid.NewGuid().ToString("D");
            registration.Headers.Add(TraceHeaders.TraceId, registrationTrace);
            registration.Headers.Add(TraceHeaders.ExternalActorId, "relay-system");
            using var response = await http.SendAsync(registration);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.IsNotNull(watcher);

            var publishTrace = Guid.NewGuid().ToString("D");
            Assert.AreEqual(EventStatus.Consumed, (await publisher.SendAsync(new PublishWatchedNotifications(1),
                new Dictionary<string, object>
                {
                    [TraceHeaders.TraceId] = publishTrace,
                    [TraceHeaders.ExternalActorId] = "mobile-app"
                })).Status);
            await watcher.WaitForDeliveryAsync().WaitAsync(TimeSpan.FromSeconds(10));

            var observations = received.ToArray();
            Assert.HasCount(3, observations);
            Assert.AreEqual(registrationTrace, observations[0][TraceHeaders.TraceId]);
            Assert.AreEqual("mobile-app", observations[1][TraceHeaders.ExternalActorId]);
            Assert.AreEqual(publishTrace, observations[2][TraceHeaders.TraceId]);
            Assert.AreEqual("relay-system", observations[2][TraceHeaders.ExternalActorId]);
            Assert.IsFalse(observations[2].ContainsKey(EventHeaderNames.SenderId));
        }
        finally
        {
            if (watcher is not null) await watcher.DisposeAsync();
            relay?.Dispose();
            publisher?.Dispose();
            await app.StopAsync();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [Timeout(60_000)]
    public async Task PositiveTtlWithoutSendTimeCanBeDelivered(bool orleans)
    {
        await using var app = CreateApp(orleans);
        await app.StartAsync();
        try
        {
            using var behavior = app.Services.GetRequiredService<IBehaviorFactory>()
                .CreateBehavior(new StateMachineId("watch-delivery", "ttl"));
            var result = await behavior.SendAsync(new PublishWatchedNotifications(0),
                new Dictionary<string, object> { [EventHeaderNames.TimeToLive] = 60 });
            Assert.AreEqual(EventStatus.Consumed, result.Status);
        }
        finally { await app.StopAsync(); }
    }

    [TestMethod]
    public async Task LegacyWatchImplementationsSupportWildcardSelections()
    {
        var implementation = new LegacyWatches();
        IWatches watches = implementation;
        await using var watcher = await watches.WatchAsync(
            new[] { new NotificationWatch("example"), new NotificationWatch("example", "*") }, _ => { });
        CollectionAssert.AreEqual(new[] { "example" }, implementation.Names);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            watches.WatchAsync(new[] { new NotificationWatch("example", "alpha:*") }, _ => { }));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [Timeout(60_000)]
    public async Task TopicWatchesFilterLiveAndReplayLatestMatchingRetained(bool orleans)
    {
        var probe = new WatchInterceptorProbe();
        await using var app = CreateApp(orleans, watchInterceptor: probe);
        await app.StartAsync();
        try
        {
            using var scope = app.Services.CreateScope();
            using var behavior = await LocateAsync(scope.ServiceProvider.GetRequiredService<IBehaviorLocator>(),
                new StateMachineId("watch-delivery", "topics"));
            await behavior.SendAsync(new PublishRetainedTopic("alpha:one", 10));
            await behavior.SendAsync(new PublishRetainedTopic("beta:one", 11));
            await behavior.SendAsync(new PublishRetainedTopic("", 12));
            var received = new List<int>();
            var delivered = new List<(Guid EventId, Guid DeliveryId)>();
            var name = Event<WatchedNotification>.Name;
            probe.Actor.Value = "first";
            await using var watcher = await behavior.WatchAsync(
                new[] { new NotificationWatch(name, "alpha:*"), new NotificationWatch(name, "alpha:+") },
                holder =>
                {
                    received.Add(((EventHolder<WatchedNotification>)holder).Payload.Index);
                    delivered.Add((holder.Id, (Guid)holder.Headers[EventHeaderNames.DeliveryId]));
                });
            await watcher.WaitForDeliveryAsync().WaitAsync(TimeSpan.FromSeconds(10));
            CollectionAssert.AreEqual(new[] { 10 }, received);
            var replay = new TaskCompletionSource<(Guid EventId, Guid DeliveryId)>(TaskCreationOptions.RunContinuationsAsynchronously);
            probe.Actor.Value = "second";
            await using (var replayWatcher = await behavior.WatchAsync(
                new[] { new NotificationWatch(name, "alpha:*") },
                holder => { replay.TrySetResult((holder.Id, (Guid)holder.Headers[EventHeaderNames.DeliveryId])); }))
            {
                var delivery = await replay.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.AreEqual(delivered[0].EventId, delivery.EventId);
                Assert.AreNotEqual(delivered[0].DeliveryId, delivery.DeliveryId);
            }
            probe.Actor.Value = null;

            await behavior.SendAsync(new PublishWatchedNotifications(4));
            await watcher.WaitForDeliveryAsync().WaitAsync(TimeSpan.FromSeconds(10));
            CollectionAssert.AreEqual(new[] { 10, 0, 2 }, received);
            Assert.AreEqual(3, delivered.Select(delivery => delivery.DeliveryId).Distinct().Count());
            var observed = probe.Deliveries.ToArray();
            Assert.HasCount(4, observed);
            var first = observed.Where(delivery => delivery.Actor == "first").ToArray();
            var second = observed.Single(delivery => delivery.Actor == "second");
            CollectionAssert.AreEqual(received.ToArray(), first.Select(delivery => delivery.Index).ToArray());
            Assert.AreEqual(10, second.Index);
            CollectionAssert.AreEqual(delivered.Select(delivery => delivery.DeliveryId).ToArray(),
                first.Select(delivery => delivery.DeliveryId).ToArray());
            Assert.AreEqual(1, first.Select(delivery => delivery.WatchId).Distinct().Count());
            Assert.AreNotEqual(first[0].WatchId, second.WatchId);
            Assert.AreEqual(10, (await behavior.NextAsync<WatchedNotification>("alpha:*").WaitAsync(TimeSpan.FromSeconds(10))).Index);
            Assert.AreEqual(12, (await behavior.NextAsync<WatchedNotification>("*").WaitAsync(TimeSpan.FromSeconds(10))).Index);
            await using var stream = behavior.StreamAsync<WatchedNotification>("alpha:*").GetAsyncEnumerator();
            Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.AreEqual(10, stream.Current.Index);
            await Assert.ThrowsAsync<ArgumentException>(() => behavior.WatchAsync<WatchedNotification>("alpha:**", _ => { }));

            var beta = new List<int>();
            await using var otherWatcher = await behavior.WatchAsync<WatchedNotification>("beta:*", notification => beta.Add(notification.Index));
            await otherWatcher.WaitForDeliveryAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await watcher.DisposeAsync();
            await behavior.SendAsync(new PublishWatchedNotifications(2));
            await otherWatcher.WaitForDeliveryAsync().WaitAsync(TimeSpan.FromSeconds(10));
            CollectionAssert.AreEqual(new[] { 11, 1 }, beta);
            CollectionAssert.AreEqual(new[] { 10, 0, 2 }, received);
        }
        finally { await app.StopAsync(); }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    [Timeout(60_000)]
    public async Task HttpNotificationSelectionSupportsNamesAndTopicPatterns(bool orleans, bool payload)
    {
        await using var app = CreateApp(orleans);
        await app.StartAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            var endpoint = payload ? "watchedEvent" : "publishWatchedNotifications";
            var body = new
            {
                @event = new { count = 4 },
                requestedNotifications = new object[]
                {
                    "unmatched",
                    new { name = Event<WatchedNotification>.Name, topic = "alpha:*" },
                    new { name = Event<WatchedNotification>.Name, topic = "alpha:+" }
                }
            };
            using var response = await http.PostAsJsonAsync($"/stateflows/stateMachines/watch-delivery/topics/{endpoint}", body);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            CollectionAssert.AreEqual(new[] { 0, 2 }, json.RootElement.GetProperty("notifications").EnumerateArray()
                .Select(notification => notification.GetProperty("payload").GetProperty("index").GetInt32()).ToArray());

            using var invalid = await http.PostAsJsonAsync($"/stateflows/stateMachines/watch-delivery/topics/{endpoint}",
                new { @event = new { count = 1 }, requestedNotifications = new[] { new { name = Event<WatchedNotification>.Name, topic = "alpha:**" } } });
            Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);

            using var allTopics = await http.PostAsJsonAsync($"/stateflows/stateMachines/watch-delivery/all-topics/{endpoint}",
                new { @event = new { count = 2 }, requestedNotifications = new[] { new { name = Event<WatchedNotification>.Name } } });
            Assert.AreEqual(HttpStatusCode.OK, allTopics.StatusCode);
            using var allTopicsBody = JsonDocument.Parse(await allTopics.Content.ReadAsStringAsync());
            Assert.AreEqual(2, allTopicsBody.RootElement.GetProperty("notifications").GetArrayLength());

            using var missingName = await http.PostAsJsonAsync($"/stateflows/stateMachines/watch-delivery/topics/{endpoint}",
                new { @event = new { count = 1 }, requestedNotifications = new[] { new { topic = "*" } } });
            Assert.AreEqual(HttpStatusCode.BadRequest, missingName.StatusCode);
        }
        finally { await app.StopAsync(); }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    [Timeout(60_000)]
    public async Task SseNotificationSelectionFiltersTopics(bool orleans, bool payload)
    {
        await using var app = CreateApp(orleans);
        await app.StartAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var endpoint = payload ? "watchedEvent" : "publishWatchedNotifications";
            using var message = new HttpRequestMessage(HttpMethod.Post,
                $"/stateflows/stateMachines/watch-delivery/topic-sse/{endpoint}?stream=true")
            {
                Content = JsonContent.Create(new
                {
                    @event = new { count = 4 },
                    requestedNotifications = new[] { new { name = Event<WatchedNotification>.Name, topic = "alpha:*" } }
                })
            };
            using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellation.Token);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellation.Token));
            var indices = new List<int>();
            for (var index = 0; index < 2; index++)
            {
                Assert.AreEqual($"event: {Event<WatchedNotification>.Name}", await reader.ReadLineAsync(cancellation.Token));
                var data = await reader.ReadLineAsync(cancellation.Token);
                Assert.IsNotNull(data);
                StringAssert.StartsWith(data, "data: ");
                using var json = JsonDocument.Parse(data[6..]);
                indices.Add(json.RootElement.GetProperty("payload").GetProperty("index").GetInt32());
                Assert.AreEqual("", await reader.ReadLineAsync(cancellation.Token));
            }
            CollectionAssert.AreEqual(new[] { 0, 2 }, indices);
            cancellation.Cancel();
        }
        finally { await app.StopAsync(); }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    [Timeout(60_000)]
    public async Task DeliveryBarrierAwaitsSseFlushAttemptWithoutRetry(bool orleans, bool fail)
    {
        await using var app = CreateApp(orleans);
        await app.StartAsync();
        using var output = new GatedFlushStream(fail);
        try
        {
            using var behavior = app.Services.GetRequiredService<IBehaviorFactory>()
                .CreateBehavior(new StateMachineId("watch-delivery", "flush"));
            var context = new DefaultHttpContext();
            context.Response.Body = output;
            await using var watcher = await behavior.WatchAsync(
                [Event<WatchedNotification>.Name], notification => context.WriteEventAsync(notification));
            Assert.AreEqual(EventStatus.Consumed, (await behavior.SendAsync(new PublishWatchedNotifications(1))).Status);
            await output.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var barrier = watcher.WaitForDeliveryAsync();
            Assert.IsFalse(barrier.IsCompleted, "SSE delivery must wait for the flush attempt, not just enqueue the frame.");
            output.Release.TrySetResult();
            await barrier.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(1, output.Attempts, "Failed SSE writes must not be retried.");
        }
        finally
        {
            output.Release.TrySetResult();
            await app.StopAsync();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [Timeout(60_000)]
    public async Task BarrierWaitsForAsyncCallbacksWithoutBlockingPublisherOrIndependentWatch(bool orleans)
    {
        await using var app = CreateApp(orleans);
        await app.StartAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            using var behavior = app.Services.GetRequiredService<IBehaviorFactory>()
                .CreateBehavior(new StateMachineId("watch-delivery", "barrier"));
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var consumed = new List<int>();
            await using var slow = await behavior.WatchAsync<WatchedNotification>(async notification =>
            {
                entered.TrySetResult();
                await release.Task;
                await Task.Yield();
                consumed.Add(notification.Index);
            });
            var fastCount = 0;
            await using var fast = await behavior.WatchAsync<WatchedNotification>(_ =>
                Interlocked.Increment(ref fastCount));

            Assert.AreEqual(EventStatus.Consumed,
                (await behavior.SendAsync(new PublishWatchedNotifications(8)).WaitAsync(TimeSpan.FromSeconds(10))).Status);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await fast.WaitForDeliveryAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(8, fastCount, "An independent watch must not wait for a slow watch.");
            var barrier = slow.WaitForDeliveryAsync();
            Assert.IsFalse(barrier.IsCompleted, "Dispatch or observer acknowledgment alone must not satisfy the barrier.");
            release.TrySetResult();
            await barrier.WaitAsync(TimeSpan.FromSeconds(10));
            CollectionAssert.AreEqual(Enumerable.Range(0, 8).ToArray(), consumed.ToArray());
        }
        finally
        {
            release.TrySetResult();
            await app.StopAsync();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [Timeout(60_000)]
    public async Task CallbackCanSendBackToPublisherAndFailureIsNotRetried(bool orleans)
    {
        await using var app = CreateApp(orleans);
        await app.StartAsync();
        try
        {
            using var behavior = app.Services.GetRequiredService<IBehaviorFactory>()
                .CreateBehavior(new StateMachineId("watch-delivery", "callback"));
            var attempts = 0;
            var returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var watcher = await behavior.WatchAsync<WatchedNotification>(async _ =>
            {
                Interlocked.Increment(ref attempts);
                var result = await behavior.GetStatusAsync();
                Assert.AreEqual(EventStatus.Consumed, result.Status);
                returned.TrySetResult();
                throw new InvalidOperationException("Best-effort callback failure.");
            });
            Assert.AreEqual(EventStatus.Consumed, (await behavior.SendAsync(new PublishWatchedNotifications(1))).Status);
            await watcher.WaitForDeliveryAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await returned.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(1, attempts);
            await watcher.WaitForDeliveryAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(1, attempts, "A delivery barrier must not retry a failed callback.");
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(false, true, false)]
    [DataRow(true, false, false)]
    [DataRow(true, true, false)]
    [DataRow(false, false, true)]
    [DataRow(false, true, true)]
    [DataRow(true, false, true)]
    [DataRow(true, true, true)]
    [Timeout(60_000)]
    public async Task JsonResponseContainsEveryNotificationFromSendOrRequest(bool orleans, bool request, bool payload)
    {
        await using var app = CreateApp(orleans);
        await app.StartAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            for (var iteration = 0; iteration < 3; iteration++)
            {
                var endpoint = payload
                    ? request ? "watchedQuery" : "watchedEvent"
                    : request ? "requestWatchedNotifications" : "publishWatchedNotifications";
                using var response = await http.PostAsJsonAsync(
                    $"/stateflows/stateMachines/watch-delivery/json-{iteration}/{endpoint}",
                    new
                    {
                        @event = new { count = 64 },
                        requestedNotifications = new[] { Event<WatchedNotification>.Name }
                    });
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                var indices = body.RootElement.GetProperty("notifications").EnumerateArray()
                    .Select(notification => notification.GetProperty("payload").GetProperty("index").GetInt32()).ToArray();
                CollectionAssert.AreEqual(Enumerable.Range(0, 64).ToArray(), indices);
            }
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(false, true, false)]
    [DataRow(true, false, false)]
    [DataRow(true, true, false)]
    [DataRow(false, false, true)]
    [DataRow(false, true, true)]
    [DataRow(true, false, true)]
    [DataRow(true, true, true)]
    [Timeout(60_000)]
    public async Task SseFramesContainEveryNotificationInOrderForSendOrRequest(bool orleans, bool request, bool payload)
    {
        await using var app = CreateApp(orleans);
        await app.StartAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var endpoint = payload
                ? request ? "watchedQuery" : "watchedEvent"
                : request ? "requestWatchedNotifications" : "publishWatchedNotifications";
            using var message = new HttpRequestMessage(HttpMethod.Post,
                $"/stateflows/stateMachines/watch-delivery/sse/{endpoint}?stream=true")
            {
                Content = JsonContent.Create(new
                {
                    @event = new { count = 64 },
                    requestedNotifications = new[] { Event<WatchedNotification>.Name }
                })
            };
            using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellation.Token);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.AreEqual("text/event-stream", response.Content.Headers.ContentType?.MediaType);
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellation.Token));
            var received = new List<int>();
            while (received.Count < 64)
            {
                var eventLine = await reader.ReadLineAsync(cancellation.Token);
                Assert.AreEqual($"event: {Event<WatchedNotification>.Name}", eventLine);
                var dataLine = await reader.ReadLineAsync(cancellation.Token);
                Assert.IsNotNull(dataLine);
                StringAssert.StartsWith(dataLine, "data: ");
                using var body = JsonDocument.Parse(dataLine[6..]);
                received.Add(body.RootElement.GetProperty("payload").GetProperty("index").GetInt32());
                Assert.AreEqual("", await reader.ReadLineAsync(cancellation.Token));
            }
            CollectionAssert.AreEqual(Enumerable.Range(0, 64).ToArray(), received.ToArray());
            cancellation.Cancel();
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private static WebApplication CreateApp(bool orleans, Action<Dictionary<string, object>>? observeTrace = null,
        IStateflowsClientInterceptor? watchInterceptor = null, Func<Task>? onTracedWatch = null)
    {
        var listeners = Enumerable.Range(0, 3).Select(_ => new TcpListener(IPAddress.Loopback, 0)).ToArray();
        int[] ports;
        try
        {
            foreach (var listener in listeners) listener.Start();
            ports = listeners.Select(listener => ((IPEndPoint)listener.LocalEndpoint).Port).ToArray();
        }
        finally
        {
            foreach (var listener in listeners) listener.Stop();
        }
        var builder = WebApplication.CreateBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.WebHost.UseUrls($"http://127.0.0.1:{ports[0]}");
        builder.Services.AddStateflows(sf =>
        {
            if (!orleans)
                sf.AddLegacyRuntime();
            if (observeTrace != null)
                sf.AddDashboardInspection(new InspectionOptions { EnableTraceHeaders = true });
            if (watchInterceptor != null)
                sf.AddClientInterceptor(_ => watchInterceptor);
            sf.UseFullNamesFor(TypedElements.None)
            .AddPayloads(events => events
                .AddPayload("watchedEvent", ev => ev.AddField("count", FieldType.Int32))
                .AddRequest<WatchedNotificationsReply>("watchedQuery", ev => ev.AddField("count", FieldType.Int32)))
            .AddStateMachines(machines => machines.AddStateMachine("watch-delivery", machine => machine
                .AddInitialState("ready", state => state
                    .AddInternalPayloadTransition(["watchedEvent"], transition => transition.AddEffect(context =>
                    {
                        for (var index = 0; index < context.Event.Get<int>("count"); index++)
                            context.Behavior.Publish(new WatchedNotification(index), builder => builder.WithTopic(Topic(index)));
                    }))
                    .AddInternalPayloadTransition(["watchedQuery"], transition => transition.AddEffect(context =>
                    {
                        for (var index = 0; index < context.Event.Get<int>("count"); index++)
                            context.Behavior.Publish(new WatchedNotification(index), builder => builder.WithTopic(Topic(index)));
                        context.Event.Respond(new WatchedNotificationsReply(context.Event.Get<int>("count")));
                    }))
                    .AddInternalTransition<PublishWatchedNotifications>(transition => transition.AddEffect(context =>
                    {
                        observeTrace?.Invoke(new Dictionary<string, object>(context.Headers!));
                        for (var index = 0; index < context.Event.Count; index++)
                            context.Behavior.Publish(new WatchedNotification(index), builder => builder.WithTopic(Topic(index)));
                    }))
                    .AddInternalTransition<RequestWatchedNotifications>(transition => transition.AddEffect(context =>
                    {
                        for (var index = 0; index < context.Event.Count; index++)
                            context.Behavior.Publish(new WatchedNotification(index), builder => builder.WithTopic(Topic(index)));
                        context.Event.Respond(new WatchedNotificationsReply(context.Event.Count));
                    }))
                    .AddInternalTransition<PublishRetainedTopic>(transition => transition.AddEffect(context =>
                        context.Behavior.Publish(new WatchedNotification(context.Event.Index),
                            builder => builder.WithTopic(context.Event.Topic).Retain()))))));
        });
        if (orleans)
        {
            var cluster = Guid.NewGuid().ToString("N");
            builder.Host.UseOrleans(silo => silo.UseLocalhostClustering(ports[1], ports[2], null, cluster, cluster)
                .AddMemoryGrainStorageAsDefault().UseInMemoryReminderService().AddStateflowsRuntime());
        }
        var app = builder.Build();
        app.MapStateflowsMinimalAPIsEndpoints();
        if (observeTrace != null)
            app.MapStateflowsMinimalAPIsEndpoints(api =>
            {
                api.SetApiRoutePrefix("traced").UseDashboardTraceHeaders();
                if (onTracedWatch != null)
                    api.ConfigureAllEndpoints(endpoint => endpoint.ConfigureHandler(handler =>
                        handler.AddEndpointFilter(async (context, next) =>
                        {
                            await onTracedWatch();
                            return await next(context);
                        })));
            });
        return app;
    }

    private static string Topic(int index)
        => index % 2 == 0 ? "alpha:one" : "beta:one";

    private static async Task<IBehavior> LocateAsync(IBehaviorLocator locator, BehaviorId id)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        IBehavior behavior;
        while (!locator.TryLocateBehavior(id, out behavior))
            await Task.Delay(50, timeout.Token);
        return behavior;
    }

    private sealed class WatchInterceptorProbe : IStateflowsClientInterceptor
    {
        private readonly ConditionalWeakTable<WatchRegistrationContext, string> watchActors = new();
        internal readonly AsyncLocal<string?> Actor = new();
        internal readonly System.Collections.Concurrent.ConcurrentQueue<(string? Actor, Guid WatchId, Guid DeliveryId, int Index)> Deliveries = new();

        public void OnWatchRegistered(WatchRegistrationContext context)
        {
            if (Actor.Value is { } actor)
                watchActors.Add(context, actor);
        }

        public Task DeliverNotificationAsync<TNotification>(WatchRegistrationContext context, TNotification notification,
            IDictionary<string, object> headers, Func<Task> next)
        {
            Assert.AreEqual(typeof(WatchedNotification), typeof(TNotification));
            var payload = (WatchedNotification)(object)notification!;
            watchActors.TryGetValue(context, out var actor);
            Deliveries.Enqueue((actor, context.WatchId, (Guid)headers[EventHeaderNames.DeliveryId], payload.Index));
            return next();
        }

        public Task DispatchEventAsync<TEvent>(BehaviorId targetBehaviorId, TEvent @event,
            IDictionary<string, object> headers, Func<Task> next) => next();
    }

    private sealed class LegacyWatches : IWatches
    {
        public string[] Names { get; private set; } = [];

        public Task<IWatcher> WatchAsync(string[] names, Func<EventHolder, Task> asyncHandler, DateTime? replayNotificationsSince = null)
        {
            Names = names;
            return Task.FromResult<IWatcher>(new NoopWatcher());
        }

        public Task<IWatcher> WatchAsync<TNotification>(Func<TNotification, Task> asyncHandler, DateTime? replayNotificationsSince = null)
            => throw new NotSupportedException();
    }

    private sealed class NoopWatcher : IWatcher
    {
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class GatedFlushStream(bool fail) : MemoryStream
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Attempts;

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Attempts);
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            if (fail)
                throw new IOException("Simulated disconnected SSE client.");
            await base.FlushAsync(cancellationToken);
        }
    }
}
