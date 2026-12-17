using Stateflows.Common;
using Stateflows.Common.Interfaces;
using Stateflows.Activities;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Enums;
using Microsoft.Extensions.DependencyInjection;
using StateMachine.IntegrationTests.Classes.Events;
using StateMachine.IntegrationTests.Utils;
using Stateflows.ResetTests;

namespace StateMachine.IntegrationTests.Tests
{
    [TestClass]
    public class Reset : StateflowsTestClass
    {
        private bool? StateEntered = null;
        private bool instantEntityWritten;
        private bool instantActivityEntityWritten;
        private readonly TaskCompletionSource<BehaviorId> entryAction = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<BehaviorId> effectAction = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<BehaviorId> effectActivity = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ResetNestingScenarios nesting = new();

        public interface IResetEntity
        {
            [Field(FieldAccess.Get | FieldAccess.Set)]
            int Count { get; set; }
        }

        public sealed class ExitChild;
        public sealed class Finish;

        [TestInitialize]
        public override void Initialize()
            => base.Initialize();

        [TestCleanup]
        public override void Cleanup()
            => base.Cleanup();

        protected override void InitializeStateflows(IStateflowsBuilder builder)
        {
            builder
                .AddStateMachines(b => b
                    .AddStateMachine("reset", b => b
                        .AddInitializer<SomeEvent>(async c => true)
                        .AddInitialState("state1", b => b
                            .AddOnEntry(c => StateEntered = true)
                        )
                    )
                    .AddStateMachine("cascade", b => b
                        .AddFinalizationResetPolicy()
                        .AddEntity<IResetEntity>("counter")
                        .AddInitialState("active", state => state
                            .AddOnEntry(async c =>
                            {
                                if (!await c.Behavior.TrySetFieldAsync("counter", nameof(IResetEntity.Count), 7))
                                    throw new InvalidOperationException("Failed to initialize the embedded entity.");
                            })
                            .AddOnEntryAction(async c =>
                            {
                                await c.Behavior.Values.SetAsync("value", 7);
                                entryAction.TrySetResult(c.Behavior.Id);
                            })
                            .AddDoActivity(activity => activity.AddAcceptEventAction<SomeEvent>(_ => Task.CompletedTask))
                            .AddTransition<ExitChild>("waiting", transition => transition
                                .AddEffectAction(async c =>
                                {
                                    await c.Behavior.Values.SetAsync("value", 7);
                                    effectAction.TrySetResult(c.Behavior.Id);
                                })
                                .AddEffectActivity(activity => activity
                                    .AddInputPin<ExitChild>(pin => pin.AddFlow("work"))
                                    .AddAction("work", async c =>
                                    {
                                        await c.Behavior.Values.SetAsync("value", 7);
                                        effectActivity.TrySetResult(c.Behavior.Id);
                                    }))))
                        .AddState("waiting", state => state.AddTransition<Finish>("final"))
                        .AddFinalState("final"))
                    .AddStateMachine("nested-cascade", b => b
                        .AddInitialState("active", state => state
                            .AddOnEntry(c => c.Behavior.Values.SetAsync("parent", 1))
                            .AddSubmachine(child => child
                            .AddEntity<IResetEntity>("nested")
                            .AddInitialState("inside", inner => inner.AddOnEntry(async c =>
                            {
                                await c.Behavior.Values.SetAsync("child", 1);
                                if (!await c.Behavior.TrySetFieldAsync("nested", nameof(IResetEntity.Count), 8))
                                    throw new InvalidOperationException("Failed to initialize nested entity.");
                            })))))
                    .AddStateMachine("instant-cascade", b => b
                        .AddFinalizationResetPolicy()
                        .AddEntity<IResetEntity>("counter")
                        .AddInitialState("active", state => state
                            .AddOnEntry(async c =>
                            {
                                instantEntityWritten = await c.Behavior.TrySetFieldAsync("counter", nameof(IResetEntity.Count), 9);
                            })
                            .AddDefaultTransition("final"))
                        .AddFinalState("final"))
                )
                ;
            builder.AddActivities(activities => activities.AddActivity("instant-activity-cascade", activity => activity
                .AddFinalizationResetPolicy()
                .AddEntity<IResetEntity>("counter")
                .AddInitial(initial => initial.AddControlFlow("write"))
                .AddAction("write", async c =>
                {
                    instantActivityEntityWritten = await c.Behavior.TrySetFieldAsync("counter", nameof(IResetEntity.Count), 9);
                }, action => action.AddControlFlow<FinalNode>())
                .AddFinal()));
            nesting.Register(builder);
        }

        [TestMethod]
        public async Task ResettingInitialized()
        {
            StateMachineInfo? currentState1 = null;
            StateMachineInfo? currentState2 = null;
            EventStatus? resetResponse = null;

            if (StateMachineLocator.TryLocateStateMachine(new StateMachineId("reset", "x"), out var sm))
            {
                await sm.SendAsync(new SomeEvent());

                currentState1 = (await sm.GetStatusAsync()).Response;

                resetResponse = (await sm.ResetAsync()).Status;

                currentState2 = (await sm.GetStatusAsync()).Response;
            }

            Assert.AreEqual(BehaviorStatus.Initialized, currentState1?.BehaviorStatus);
            Assert.AreEqual("state1", currentState1?.CurrentStates.Value);
            Assert.IsTrue(StateEntered);
            Assert.AreEqual(BehaviorStatus.NotInitialized, currentState2?.BehaviorStatus);
            Assert.AreNotEqual("state1", currentState2?.CurrentStates.Value);
            Assert.AreEqual(EventStatus.Consumed, resetResponse);
        }

        [TestMethod]
        public async Task ResettingNotInitialized()
        {
            StateMachineInfo? currentState1 = null;
            StateMachineInfo? currentState2 = null;
            EventStatus? resetStatus = null;

            if (StateMachineLocator.TryLocateStateMachine(new StateMachineId("reset", "x"), out var sm))
            {
                currentState1 = (await sm.GetStatusAsync()).Response;

                resetStatus = (await sm.ResetAsync()).Status;

                currentState2 = (await sm.GetStatusAsync()).Response;
            }

            Assert.AreEqual(BehaviorStatus.NotInitialized, currentState1?.BehaviorStatus);
            Assert.AreNotEqual("state1", currentState1?.CurrentStates.Value);
            Assert.AreEqual(BehaviorStatus.NotInitialized, currentState2?.BehaviorStatus);
            Assert.AreNotEqual("state1", currentState2?.CurrentStates.Value);
            Assert.AreEqual(EventStatus.Rejected, resetStatus);
        }

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ResetCascadesToExitedChildrenAndEntities(bool finalization)
        {
            var locator = ServiceProvider.GetRequiredService<IBehaviorLocator>();
            Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId("cascade", "one"), out var machine));
            Assert.IsTrue(locator.TryLocateBehavior(new ActivityId("cascade.active.do", "one"), out var activity));
            Assert.IsTrue(locator.TryLocateBehavior(new EntityId("cascade.entity.counter", "one"), out var entity));
            using (machine)
            using (activity)
            using (entity)
            {
                Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
                var actionId = await entryAction.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.IsTrue(locator.TryLocateBehavior(actionId, out var action));
                using (action)
                {
                    await WaitForStatus(action, BehaviorStatus.Initialized);
                    await WaitForStatus(activity, BehaviorStatus.Initialized);
                    Assert.AreEqual(BehaviorStatus.Initialized, (await entity.GetStatusAsync()).Response.BehaviorStatus);
                    Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new ExitChild())).Status);
                    await WaitForStatus(activity, BehaviorStatus.Finalized);
                    var effectActionId = await effectAction.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    var effectActivityId = await effectActivity.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    Assert.IsTrue(locator.TryLocateBehavior(effectActionId, out var effectActionBehavior));
                    Assert.IsTrue(locator.TryLocateBehavior(effectActivityId, out var effectActivityBehavior));
                    using (effectActionBehavior)
                    using (effectActivityBehavior)
                    {
                        await WaitForStatus(effectActionBehavior, BehaviorStatus.Initialized);
                        var effectActivityStatus = (await effectActivityBehavior.GetStatusAsync(new Dictionary<string, object>
                            { [EventHeaderNames.NoImplicitInitialization] = true })).Response.BehaviorStatus;
                        Assert.IsTrue(effectActivityStatus is BehaviorStatus.Initialized or BehaviorStatus.Finalized);

                        if (finalization)
                        {
                            Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new Finish())).Status);
                            await WaitForStatus(machine, BehaviorStatus.NotInitialized);
                        }
                        else
                        {
                            Assert.AreEqual(EventStatus.Consumed, (await machine.ResetAsync()).Status);
                        }

                        await WaitForStatus(action, BehaviorStatus.NotInitialized);
                        await WaitForStatus(activity, BehaviorStatus.NotInitialized);
                        await WaitForStatus(entity, BehaviorStatus.NotInitialized);
                        await WaitForStatus(effectActionBehavior, BehaviorStatus.NotInitialized);
                        await WaitForStatus(effectActivityBehavior, BehaviorStatus.NotInitialized);
                    }
                }
            }
        }

        private static async Task WaitForStatus(IBehavior behavior, BehaviorStatus expected)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while ((await behavior.GetStatusAsync(new Dictionary<string, object>
                { [EventHeaderNames.NoImplicitInitialization] = true })).Response.BehaviorStatus != expected)
                await Task.Delay(20, timeout.Token);
        }

        [TestMethod]
        public async Task ResetCascadesThroughSubmachineToItsEntity()
        {
            var locator = ServiceProvider.GetRequiredService<IBehaviorLocator>();
            Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId("nested-cascade", "one"), out var machine));
            Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId("nested-cascade.active.submachine", "one"), out var child));
            Assert.IsTrue(locator.TryLocateBehavior(new EntityId("nested-cascade.active.submachine.entity.nested", "one"), out var entity));
            using (machine)
            using (child)
            using (entity)
            {
                Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
                await WaitForStatus(child, BehaviorStatus.Initialized);
                await WaitForStatus(entity, BehaviorStatus.Initialized);
                Assert.AreEqual(EventStatus.Consumed, (await machine.ResetAsync()).Status);
                await WaitForStatus(child, BehaviorStatus.NotInitialized);
                await WaitForStatus(entity, BehaviorStatus.NotInitialized);
            }
        }

        [TestMethod]
        public async Task FinalizationBeforeFirstPersistenceResetsEntity()
        {
            var locator = ServiceProvider.GetRequiredService<IBehaviorLocator>();
            Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId("instant-cascade", "one"), out var machine));
            Assert.IsTrue(locator.TryLocateBehavior(new EntityId("instant-cascade.entity.counter", "one"), out var entity));
            using (machine)
            using (entity)
            {
                Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
                Assert.IsTrue(instantEntityWritten);
                await WaitForStatus(entity, BehaviorStatus.NotInitialized);
            }
        }

        [TestMethod]
        public async Task ActivityFinalizationBeforeFirstPersistenceResetsEntity()
        {
            var locator = ServiceProvider.GetRequiredService<IBehaviorLocator>();
            Assert.IsTrue(locator.TryLocateBehavior(new ActivityId("instant-activity-cascade", "one"), out var activity));
            Assert.IsTrue(locator.TryLocateBehavior(new EntityId("instant-activity-cascade.entity.counter", "one"), out var entity));
            using (activity)
            using (entity)
            {
                Assert.AreEqual(EventStatus.Initialized, (await activity.SendAsync(new Initialize())).Status);
                Assert.IsTrue(instantActivityEntityWritten);
                await WaitForStatus(entity, BehaviorStatus.NotInitialized);
            }
        }

        [DataTestMethod]
        [DataRow(ResetMode.KeepVersionAndSubscriptions, 1)]
        [DataRow(ResetMode.KeepSubscriptions, 0)]
        [DataRow(ResetMode.Full, 0)]
        public async Task ResetModePropagatesToChildren(ResetMode mode, int expectedVersion)
        {
            var locator = ServiceProvider.GetRequiredService<IBehaviorLocator>();
            var storage = ServiceProvider.GetRequiredService<IStateflowsStorage>();
            Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId("nested-cascade", "one"), out var machine));
            Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId("nested-cascade.active.submachine", "one"), out var child));
            Assert.IsTrue(locator.TryLocateBehavior(new EntityId("nested-cascade.active.submachine.entity.nested", "one"), out var entity));
            using (machine)
            using (child)
            using (entity)
            {
                Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
                await WaitForStatus(child, BehaviorStatus.Initialized);
                await WaitForStatus(entity, BehaviorStatus.Initialized);
                ServiceProvider.GetRequiredService<ITenantAccessor>().CurrentTenantId =
                    ServiceProvider.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId();
                Assert.IsTrue((await storage.HydrateAsync(machine.Id)).GlobalValues.Count > 0);
                Assert.IsTrue((await storage.HydrateAsync(child.Id)).GlobalValues.Count > 0);
                Assert.AreEqual(EventStatus.Consumed, (await machine.ResetAsync(mode)).Status);
                Assert.AreEqual(expectedVersion, (await storage.HydrateAsync(child.Id)).Version);
                Assert.AreEqual(expectedVersion, (await storage.HydrateAsync(entity.Id)).Version);
                Assert.AreEqual(0, (await storage.HydrateAsync(machine.Id)).GlobalValues.Count);
                Assert.AreEqual(0, (await storage.HydrateAsync(child.Id)).GlobalValues.Count);
            }
        }

        [TestMethod]
        public async Task ResetClearsEmbeddedActionValuesWhenKeepingVersion()
        {
            var locator = ServiceProvider.GetRequiredService<IBehaviorLocator>();
            var storage = ServiceProvider.GetRequiredService<IStateflowsStorage>();
            Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId("cascade", "one"), out var machine));
            Assert.IsTrue(locator.TryLocateBehavior(new ActivityId("cascade.active.do", "one"), out var activity));
            using (machine)
            using (activity)
            {
                Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
                var actionId = await entryAction.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.IsTrue(locator.TryLocateBehavior(actionId, out var action));
                using (action)
                {
                    await WaitForStatus(action, BehaviorStatus.Initialized);
                    await WaitForStatus(activity, BehaviorStatus.Initialized);
                    ServiceProvider.GetRequiredService<ITenantAccessor>().CurrentTenantId =
                        ServiceProvider.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId();
                    Assert.IsTrue((await storage.HydrateAsync(actionId)).GlobalValues.Count > 0);
                    Assert.AreEqual(EventStatus.Consumed, (await machine.ResetAsync(ResetMode.KeepVersionAndSubscriptions)).Status);
                    Assert.AreEqual(0, (await storage.HydrateAsync(actionId)).GlobalValues.Count);
                }
            }
        }

        [TestMethod]
        public async Task ResetFindsPreviouslyUntrackedHostedChildren()
        {
            var locator = ServiceProvider.GetRequiredService<IBehaviorLocator>();
            var storage = ServiceProvider.GetRequiredService<IStateflowsStorage>();
            Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId("nested-cascade", "one"), out var machine));
            Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId("nested-cascade.active.submachine", "one"), out var child));
            Assert.IsTrue(locator.TryLocateBehavior(new EntityId("nested-cascade.active.submachine.entity.nested", "one"), out var entity));
            using (machine)
            using (child)
            using (entity)
            {
                Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
                await WaitForStatus(child, BehaviorStatus.Initialized);
                await WaitForStatus(entity, BehaviorStatus.Initialized);
                ServiceProvider.GetRequiredService<ITenantAccessor>().CurrentTenantId =
                    ServiceProvider.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId();
                var previousContext = await storage.HydrateAsync(machine.Id);
                previousContext.OwnedBehaviors.Clear();
                await storage.DehydrateAsync(previousContext);
                Assert.AreEqual(EventStatus.Consumed, (await machine.ResetAsync()).Status);
                await WaitForStatus(child, BehaviorStatus.NotInitialized);
                await WaitForStatus(entity, BehaviorStatus.NotInitialized);
            }
        }

        [TestMethod]
        public async Task ResetFailsWithoutDeletingParentWhenChildCannotBeLocated()
        {
            var locator = ServiceProvider.GetRequiredService<IBehaviorLocator>();
            var storage = ServiceProvider.GetRequiredService<IStateflowsStorage>();
            Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId("reset", "one"), out var machine));
            using (machine)
            {
                Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new SomeEvent())).Status);
                ServiceProvider.GetRequiredService<ITenantAccessor>().CurrentTenantId =
                    ServiceProvider.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId();
                var context = await storage.HydrateAsync(machine.Id);
                context.OwnedBehaviors.Add(new StateMachineId("missing-child", "one"));
                await storage.DehydrateAsync(context);
                Assert.AreEqual(EventStatus.Failed, (await machine.ResetAsync()).Status);
                await WaitForStatus(machine, BehaviorStatus.Initialized);
            }
        }

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public Task ResetCascadesThroughLifecycleBehaviors(bool finalization)
            => nesting.CheckLifecycleAsync(ServiceProvider.GetRequiredService<IBehaviorLocator>(), finalization);

        [TestMethod]
        public Task ResetCascadesThroughHostedAndActivityBehaviors()
            => nesting.CheckHostedAndNestedAsync(ServiceProvider.GetRequiredService<IBehaviorLocator>());

        [TestMethod]
        public Task ResetCascadesThroughDefaultTransitionBehaviors()
            => nesting.CheckDefaultTransitionsAsync(ServiceProvider.GetRequiredService<IBehaviorLocator>());

        [TestMethod]
        public Task ResetCascadesToEveryRepeatedEffectInstance()
            => nesting.CheckRepeatedEffectsAsync(ServiceProvider.GetRequiredService<IBehaviorLocator>());

        [TestMethod]
        public Task ResetCascadesThroughTypedHostedBehaviors()
            => nesting.CheckTypedHostedAsync(ServiceProvider.GetRequiredService<IBehaviorLocator>());
    }
}