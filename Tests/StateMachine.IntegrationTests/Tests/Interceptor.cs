using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Classes;
using Stateflows.StateMachines.Context.Interfaces;
using StateMachine.IntegrationTests.Utils;

namespace StateMachine.IntegrationTests.Tests
{
    [TestClass]
    public class Interception : StateflowsTestClass
    {
        private readonly FactoryObservations factoryObservations = new();
        public static bool Executed = false;
        public static bool Intercepted = false;
        public static bool GloballyIntercepted = false;

        [TestInitialize]
        public override void Initialize()
        {
            ServiceCollection.AddSingleton(factoryObservations);
            base.Initialize();
        }

        [TestCleanup]
        public override void Cleanup()
            => base.Cleanup();

        public class GlobalInterceptor : BehaviorInterceptor
        {
            public override Task NotificationPublishedAsync<TNotification>(IBehaviorActionContext context, TNotification notification, IDictionary<string, object> headers)
            {
                GloballyIntercepted = true;
                
                return Task.CompletedTask;
            }
        }

        public class Interceptor : BehaviorInterceptor
        {
            public override async Task<EventStatus> ProcessEventAsync<TEvent>(global::Stateflows.Common.Context.Interfaces.IEventContext<TEvent> context, Func<Task<EventStatus>> next)
            {
                try
                {
                    return await next();
                }
                finally
                {
                    Intercepted = true;
                }
            }
        }

        public sealed class FactoryObservations
        {
            public ConcurrentQueue<(StateMachineId Injected, BehaviorId Actual, bool SameScope)> Values { get; } = new();
        }

        public sealed class FactoryInterceptor(IStateMachineContext machine, FactoryObservations observations) : BehaviorInterceptor
        {
            public override Task<EventStatus> ProcessEventAsync<TEvent>(global::Stateflows.Common.Context.Interfaces.IEventContext<TEvent> context, Func<Task<EventStatus>> next)
            {
                observations.Values.Enqueue((machine.Id, context.Behavior.Id,
                    ReferenceEquals(machine.ServiceProvider, context.Behavior.ServiceProvider)));
                return next();
            }
        }

        protected override void InitializeStateflows(IStateflowsBuilder builder)
        {
            builder
                .AddInterceptor<GlobalInterceptor>()
                .AddStateMachines(b => b
                    .AddInterceptor<FactoryInterceptor>()
                    .AddStateMachine("simple", b => b
                        .AddInterceptor<Interceptor>()
                        .AddInterceptor<FactoryInterceptor>()
                        .AddInitialState("initial", b => b
                            .AddOnEntry(c => Executed = true)
                            .AddDefaultTransition<FinalState>()
                        )
                        .AddFinalState()
                    )
                )
                ;
        }

        [TestMethod]
        public async Task InterceptorFactoriesReceiveTheirOwnMachineContext()
        {
            Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("simple", "one"), out var first));
            Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("simple", "two"), out var second));
            var results = await Task.WhenAll(first.SendAsync(new Initialize()), second.SendAsync(new Initialize()));
            Assert.IsTrue(results.All(result => result.Status == EventStatus.Initialized));
            var observed = factoryObservations.Values.ToArray();
            Assert.HasCount(4, observed);
            Assert.IsTrue(observed.All(item => item.Injected.BehaviorId == item.Actual));
            Assert.IsTrue(observed.All(item => item.SameScope));
            Assert.AreEqual(2, observed.Count(item => item.Injected.Instance == "one"));
            Assert.AreEqual(2, observed.Count(item => item.Injected.Instance == "two"));
        }

        [TestMethod]
        public async Task SimpleExecutionOK()
        {
            var initialized = false;
            var finalized = false;
            Executed = false;

            if (StateMachineLocator.TryLocateStateMachine(new StateMachineId("simple", "x"), out var a))
            {
                initialized = (await a.SendAsync(new Initialize())).Status == EventStatus.Initialized;
                finalized = (await a.GetStatusAsync()).Response.BehaviorStatus == BehaviorStatus.Finalized;
            }

            Assert.IsTrue(initialized);
            Assert.IsTrue(finalized);
            Assert.IsTrue(Executed);
            Assert.IsTrue(Intercepted);
            Assert.IsTrue(GloballyIntercepted);
        }
    }
}