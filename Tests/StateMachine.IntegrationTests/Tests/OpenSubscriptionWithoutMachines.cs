using Microsoft.Extensions.DependencyInjection;
using Stateflows.Actions;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using StateMachine.IntegrationTests.Utils;

namespace StateMachine.IntegrationTests.Tests;

[TestClass]
public sealed class OpenSubscriptionWithoutMachines : StateflowsTestClass
{
    [TestInitialize]
    public override void Initialize() => base.Initialize();

    [TestCleanup]
    public override void Cleanup() => base.Cleanup();

    protected override void InitializeStateflows(IStateflowsBuilder builder)
        => builder.AddActions(actions => actions.AddAction("only-action", _ => Task.CompletedTask));

    [TestMethod]
    public async Task RelayIsRegisteredWithoutApplicationStateMachines()
    {
        ServiceProvider.GetRequiredService<ITenantAccessor>().CurrentTenantId =
            ServiceProvider.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId();
        var subscriber = ServiceProvider.GetRequiredService<IStateflowsSubscriber>();
        await subscriber.SubscribeAsync<int>(new ActionId("only-action", "receiver"), "orders:*");
        await subscriber.UnsubscribeAsync<int>(new ActionId("only-action", "receiver"), "orders:*");
    }
}
