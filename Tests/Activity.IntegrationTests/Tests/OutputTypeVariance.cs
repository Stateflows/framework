using Activity.IntegrationTests.Classes.Tokens;
using Stateflows.Common;
using StateMachine.IntegrationTests.Utils;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Concurrent;
using Stateflows.Common.Classes;

namespace Activity.IntegrationTests.Tests
{
    [TestClass]
    public class OutputTypeVariance : StateflowsTestClass
    {
        private bool contextSelectionExecuted;
        private List<string> runtimeSelectedDogNames = [];
        private List<string> runtimeSelectedIAnimalNames = [];
        private List<string> watchedDogNames = [];
        private List<string> watchedIAnimalNames = [];
        private readonly OutputProbe outputProbe = new();
        private readonly OutputProbe typeOutputProbe = new();
        private readonly OutputProbe localOutputProbe = new();

        [TestInitialize]
        public override void Initialize()
        {
            contextSelectionExecuted = false;
            runtimeSelectedDogNames = [];
            runtimeSelectedIAnimalNames = [];
            watchedDogNames = [];
            watchedIAnimalNames = [];
            ServiceCollection.AddSingleton<IBehaviorInterceptor>(outputProbe);
            base.Initialize();
        }

        [TestCleanup]
        public override void Cleanup()
            => base.Cleanup();

        protected override void InitializeStateflows(IStateflowsBuilder builder)
        {
            builder
                .AddActivities(activities => activities
                    .AddActivity("runtime-context-selection", activity => activity
                        .AddInitial(initial => initial
                            .AddControlFlow("produce")
                        )
                        .AddAction(
                            "produce",
                            async c =>
                            {
                                Animal dog = new Dog { Name = "Rex", Breed = "Labrador" };
                                Animal cat = new Cat { Name = "Mittens", Color = "Black" };

                                c.Output(dog);
                                c.Output(cat);
                                c.Output("hello");
                            },
                            flow => flow
                                .AddFlow<Animal>("consume")
                                .AddFlow<string>("string-sink")
                        )
                        .AddAction(
                            "consume",
                            async c =>
                            {
                                contextSelectionExecuted = true;
                                runtimeSelectedDogNames = c.GetTokensOfType<Dog>().Select(dog => dog.Name).ToList();
                                runtimeSelectedIAnimalNames = c.GetTokensOfType<IAnimal>().Select(animal => animal.Name).OrderBy(name => name).ToList();
                            }
                        )
                        .AddAction("string-sink", async _ => { })
                    )
                    .AddActivity("runtime-output-variance", activity => activity
                        .AddInterceptor(_ => localOutputProbe)
                        .AddInitial(initial => initial
                            .AddControlFlow("main")
                        )
                        .AddInterceptor(_ => typeOutputProbe)
                        .AddAction(
                            "main",
                            async c =>
                            {
                                Animal dog = new Dog { Name = "Rex", Breed = "Labrador" };
                                Animal cat = new Cat { Name = "Mittens", Color = "Black" };

                                c.Output(dog);
                                c.Output(cat);
                                c.Output("hello");
                            },
                            flow => flow
                                .AddFlow<Animal, OutputPin<IAnimal>>()
                                .AddFlow<Dog, OutputPin<Dog>>()
                                .AddFlow<string, OutputPin<string>>()
                                .AddControlFlow<FinalNode>()
                        )
                        .AddOutputPin<IAnimal>(pin => pin.SetTimeToLive(300))
                        .AddOutputPin<Dog>(pin => pin.SetTimeToLive(300))
                        .AddOutputPin<string>(pin => pin.SetTimeToLive(300))
                        .AddFinal()
                    )
                )
                ;
        }

        [TestMethod]
        public async Task InterceptorObservesEachRootPinTokenWithThePinType()
        {
            Assert.IsTrue(ActivityLocator.TryLocateActivity(new ActivityId("runtime-output-variance", "x"), out var activity));
            Assert.AreEqual(EventStatus.Initialized, (await activity.SendAsync(new Initialize())).Status);

            var tokens = outputProbe.Tokens.ToArray();
            Assert.HasCount(4, tokens);
            Assert.AreEqual(2, tokens.Count(item => item.Type == typeof(IAnimal)));
            Assert.AreEqual(1, tokens.Count(item => item.Type == typeof(Dog)));
            Assert.AreEqual(1, tokens.Count(item => item.Type == typeof(string) && Equals(item.Token, "hello")));
            Assert.IsTrue(tokens.All(item => item.Behavior == activity.Id));
            CollectionAssert.AreEquivalent(tokens, typeOutputProbe.Tokens.ToArray());
            CollectionAssert.AreEquivalent(tokens, localOutputProbe.Tokens.ToArray());
        }

        [TestMethod]
        [DataRow("global")]
        [DataRow("type")]
        [DataRow("local")]
        public async Task OutputInterceptorFailureFailsActivityExecution(string scope)
        {
            (scope switch
            {
                "global" => outputProbe,
                "type" => typeOutputProbe,
                "local" => localOutputProbe,
                _ => throw new ArgumentOutOfRangeException(nameof(scope))
            }).Fail = true;
            Assert.IsTrue(ActivityLocator.TryLocateActivity(new ActivityId("runtime-output-variance", "x"), out var activity));
            Assert.AreEqual(EventStatus.Failed, (await activity.SendAsync(new Initialize())).Status);
        }

        private sealed class OutputProbe : BehaviorInterceptor
        {
            public readonly ConcurrentQueue<(Type Type, object Token, BehaviorId Behavior)> Tokens = new();
            public bool Fail;

            public override async Task TokenOutputAsync<TToken>(IBehaviorActionContext context, TToken token)
            {
                await Task.Yield();
                if (Fail)
                    throw new InvalidOperationException("Output interception failed.");
                Tokens.Enqueue((typeof(TToken), token!, context.Behavior.Id));
            }
        }

        [TestMethod]
        public async Task ContextGetTokensOfTypeUsesRuntimePayloadType()
        {
            if (ActivityLocator.TryLocateActivity(new ActivityId("runtime-context-selection", "x"), out var activity))
            {
                await activity.SendAsync(new Initialize());
            }

            Assert.IsTrue(contextSelectionExecuted, "Consumer action should execute.");
            CollectionAssert.AreEqual(new[] { "Rex" }, runtimeSelectedDogNames);
            CollectionAssert.AreEqual(new[] { "Mittens", "Rex" }, runtimeSelectedIAnimalNames);
        }

        [TestMethod]
        public async Task GetOutputAsyncQueriesDeclaredNotificationTypes()
        {
            IEnumerable<EventHolder>? outputResult = null;
            IEnumerable<Dog>? dogOutputResult = null;
            IEnumerable<IAnimal>? iAnimalOutputResult = null;

            if (ActivityLocator.TryLocateActivity(new ActivityId("runtime-output-variance", "x"), out var activity))
            {
                await activity.SendAsync(new Initialize());
                outputResult = await activity.GetOutputAsync([Event<Dog>.Name], DateTime.MinValue);
                dogOutputResult = await activity.GetOutputAsync<Dog>(DateTime.MinValue);
                iAnimalOutputResult = await activity.GetOutputAsync<IAnimal>(DateTime.MinValue);
            }

            Assert.IsNotNull(outputResult);
            Assert.IsNotNull(dogOutputResult);
            Assert.IsNotNull(iAnimalOutputResult);

            CollectionAssert.AreEqual(
                new[] { "Rex" },
                outputResult.Cast<EventHolder<Dog>>().Select(holder => holder.Payload.Name).ToArray()
            );
            CollectionAssert.AreEqual(
                new[] { "Rex" },
                dogOutputResult.Select(dog => dog.Name).ToArray()
            );
            CollectionAssert.AreEqual(
                new[] { "Mittens", "Rex" },
                iAnimalOutputResult.Select(animal => animal.Name).OrderBy(name => name).ToArray()
            );
        }

        [TestMethod]
        public async Task WatchOutputAsyncReceivesIndividualNotificationPayloads()
        {
            if (ActivityLocator.TryLocateActivity(new ActivityId("runtime-output-variance", "x"), out var activity))
            {
                await using var dogs = await activity.WatchOutputAsync<Dog>(dog =>
                {
                    watchedDogNames.Add(dog.Name);
                });

                await using var animals = await activity.WatchOutputAsync<IAnimal>(animal =>
                {
                    watchedIAnimalNames.Add(animal.Name);
                });

                await activity.SendAsync(new Initialize());
                await dogs.WaitForDeliveryAsync();
                await animals.WaitForDeliveryAsync();
            }

            CollectionAssert.AreEqual(new[] { "Rex" }, watchedDogNames);
            CollectionAssert.AreEquivalent(new[] { "Mittens", "Rex" }, watchedIAnimalNames);
        }
    }
}
