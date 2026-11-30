using StateMachine.IntegrationTests.Utils;
using Activity.IntegrationTests.Classes.Events;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Classes;

namespace Activity.IntegrationTests.Tests
{
    [TestClass]
    public class Output : StateflowsTestClass
    {
        private bool Executed1 = false;
        private readonly List<int> structuredOutput = [];
        private bool structuredFinalized;
        private readonly OutputProbe outputProbe = new();

        [TestInitialize]
        public override void Initialize()
        {
            ServiceCollection.AddSingleton<IBehaviorInterceptor>(outputProbe);
            base.Initialize();
        }

        [TestCleanup]
        public override void Cleanup()
            => base.Cleanup();

        protected override void InitializeStateflows(IStateflowsBuilder builder)
        {
            builder
                .AddActivities(b => b
                    .AddActivity("structured", b => b
                        .AddInitial(b => b
                            .AddControlFlow("main")
                        )
                        .AddStructuredActivity("main", b => b
                            .AddInitial(b => b
                                .AddControlFlow("action1")
                            )
                            .AddAction("action1",
                                async c =>
                                {
                                    c.Output(42);
                                },
                                b => b.AddFlow<int, OutputPin<int>>()
                            )
                            .AddOutputPin<int>()
                            .AddFlow<int>("final")
                        )
                        .AddAcceptEventAction<SomeEvent>(b => b
                            .AddControlFlow("final")
                        )
                        .AddAction("final", async c =>
                        {
                            Executed1 = c.GetTokensOfType<int>().Any();
                        })
                    )
                    .AddActivity("structured-wait", b => b
                        .AddInitial(initial => initial.AddControlFlow("scope"))
                        .AddStructuredActivity("scope", scope => scope
                            .AddOnFinalize(_ => { structuredFinalized = true; return Task.CompletedTask; })
                            .AddInitial(initial => initial.AddControlFlow("generate").AddControlFlow("wait"))
                            .AddAction("generate", c =>
                            {
                                c.Output(42);
                                return Task.CompletedTask;
                            }, action => action.AddFlow<int, OutputPin<int>>())
                            .AddAcceptEventAction<Finish>("wait", _ => Task.CompletedTask,
                                accept => accept.AddControlFlow(FinalNode.Name))
                            .AddOutputPin<int>()
                            .AddFinal()
                            .AddFlow<int>("sink"))
                        .AddAction("sink", c =>
                        {
                            Assert.IsTrue(structuredFinalized);
                            structuredOutput.AddRange(c.GetTokensOfType<int>());
                            return Task.CompletedTask;
                        }))
                )
                ;
        }

        [TestMethod]
        public async Task OutputFromStructuredActivity()
        {
            if (ActivityLocator.TryLocateActivity(new ActivityId("structured", "x"), out var a))
            {
                await a.SendAsync(new SomeEvent());
            }

            Assert.IsTrue(Executed1);
        }

        [TestMethod]
        public async Task StructuredOutputIsReleasedOnlyAfterFinalization()
        {
            Assert.IsTrue(ActivityLocator.TryLocateActivity(new ActivityId("structured-wait", "x"), out var activity));
            await activity.SendAsync(new Stateflows.Common.Initialize());
            Assert.IsFalse(structuredFinalized);
            Assert.AreEqual(0, structuredOutput.Count);

            await activity.SendAsync(new Finish());
            Assert.IsTrue(structuredFinalized);
            CollectionAssert.AreEqual(new[] { 42 }, structuredOutput);
            Assert.AreEqual(0, outputProbe.Count);
        }

        private sealed class OutputProbe : BehaviorInterceptor
        {
            public int Count;
            public override Task TokenOutputAsync<TToken>(IBehaviorActionContext context, TToken token)
            {
                Interlocked.Increment(ref Count);
                return Task.CompletedTask;
            }
        }

        public sealed class Finish;
    }
}