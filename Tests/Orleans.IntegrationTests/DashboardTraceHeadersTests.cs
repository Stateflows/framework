using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Stateflows;
using Stateflows.Actions;
using Stateflows.Common;
using Stateflows.Common.Classes;
using Stateflows.Common.Context.Interfaces;
using Stateflows.Tools.Dashboard.Inspection;

namespace Orleans.IntegrationTests;

[TestClass]
public sealed class DashboardTraceHeadersTests
{
    [TestMethod]
    public void DefaultTraceStoreEvictsOldestAndRejectsOversizedEntries()
    {
        using var host = Host.CreateDefaultBuilder().ConfigureServices(services =>
            services.AddStateflows(builder => builder.AddLegacyRuntime()
                .AddDashboardInspection(new InspectionOptions { TraceEntryLimit = 2 }))).Build();
        var store = host.Services.GetRequiredService<IDashboardTraceStore>();
        var trace = Guid.NewGuid();
        TraceEntry Entry(string name) => new(trace, "host", DateTimeOffset.UtcNow, "operation",
            Behavior: new ActionId("test", "one"), Name: name);

        store.Append(Entry("first"));
        store.Append(Entry("second"));
        store.Append(Entry("third"));
        store.Append(Entry(new string('x', 257)));
        var snapshot = store.Snapshot();
        CollectionAssert.AreEqual(new[] { "second", "third" }, snapshot.Entries.Select(item => item.Name).ToArray());
        Assert.AreEqual(2L, snapshot.Evicted);
    }

    [TestMethod]
    public async Task OutgoingSendJoinsIncomingTraceWithoutInheritingExternalActor()
    {
        var observations = new List<Dictionary<string, object>>();
        const string source = "trace-source", receiver = "trace-receiver";
        var instance = Guid.NewGuid().ToString("N");
        BehaviorId sourceId = new ActionId(source, instance);
        using var host = Host.CreateDefaultBuilder().ConfigureServices(services =>
            services.AddStateflows(builder => builder.AddLegacyRuntime()
                .AddDashboardInspection(new InspectionOptions { EnableTraceHeaders = true })
                .AddInterceptor(_ => new ReceiptProbe(observations))
                .AddActions(actions => actions.AddAction(receiver, _ => Task.CompletedTask)
                    .AddAction(source, async context =>
                    {
                        var locator = context.Behavior.ServiceProvider.GetRequiredService<IBehaviorLocator>();
                        if (!locator.TryLocateBehavior(new ActionId(receiver, instance), out var target))
                            throw new InvalidOperationException("Trace receiver is not registered.");
                        using (target)
                            await target.SendAsync("downstream");
                    })))).Build();
        await host.StartAsync();
        try
        {
            using var scope = host.Services.CreateScope();
            var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
            Assert.IsTrue(locator.TryLocateBehavior(sourceId, out var behavior));
            using (behavior)
            {
                var supplied = Guid.NewGuid().ToString("D");
                Assert.AreEqual(EventStatus.Consumed, (await behavior.SendAsync("root", new Dictionary<string, object>
                {
                    [TraceHeaders.TraceId] = supplied,
                    [TraceHeaders.ExternalActorId] = "mobile-app",
                    [EventHeaderNames.SenderId] = new BehaviorId(BehaviorType.Action, "spoofed", instance)
                })).Status);
                Assert.AreEqual(EventStatus.Consumed, (await behavior.SendAsync("independent")).Status);

                Assert.HasCount(4, observations);
                Assert.AreEqual(supplied, observations[0][TraceHeaders.TraceId]);
                Assert.AreEqual("mobile-app", observations[0][TraceHeaders.ExternalActorId]);
                Assert.IsFalse(observations[0].ContainsKey(EventHeaderNames.SenderId));
                Assert.AreEqual(supplied, observations[1][TraceHeaders.TraceId]);
                Assert.AreEqual(sourceId, observations[1][EventHeaderNames.SenderId]);
                Assert.IsFalse(observations[1].ContainsKey(TraceHeaders.ExternalActorId));
                var independent = observations[2][TraceHeaders.TraceId];
                Assert.AreNotEqual(supplied, independent);
                Assert.AreEqual(independent, observations[3][TraceHeaders.TraceId]);
            }
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private sealed class ReceiptProbe(List<Dictionary<string, object>> observations)
        : BehaviorInterceptor
    {
        public override Task<EventStatus> ProcessEventAsync<TEvent>(IEventContext<TEvent> context, Func<Task<EventStatus>> next)
        {
            if (context.Event is string)
                observations.Add(new Dictionary<string, object>(context.Headers!));
            return next();
        }
    }
}
