using Stateflows.Common;
using Stateflows.Common.Attributes;
using StateMachine.IntegrationTests.Utils;

namespace StateMachine.IntegrationTests.Tests;

public enum InjectedStatus
{
    Zero,
    One
}

public class NullableEnumAccessorGuard(
    [GlobalValue("zero")] IValue<InjectedStatus?> zero,
    [GlobalValue("one")] IValue<InjectedStatus?> one,
    [GlobalValue("null")] IValue<InjectedStatus?> empty) : IDefaultTransitionGuard
{
    public async Task<bool> GuardAsync()
    {
        var zeroResult = await zero.TryGetAsync();
        var oneResult = await one.TryGetAsync();
        var nullResult = await empty.TryGetAsync();

        return zeroResult.Success && zeroResult.Value == InjectedStatus.Zero
            && oneResult.Success && oneResult.Value == InjectedStatus.One
            && nullResult.Success && nullResult.Value is null;
    }
}

public class NullableEnumDirectGuard(
    [GlobalValue("zero")] InjectedStatus? zero,
    [GlobalValue("one")] InjectedStatus? one,
    [GlobalValue("null")] InjectedStatus? empty) : IDefaultTransitionGuard
{
    public Task<bool> GuardAsync()
        => Task.FromResult(zero == InjectedStatus.Zero && one == InjectedStatus.One && empty is null);
}

[TestClass]
public class NullableEnumInjection : StateflowsTestClass
{
    [TestInitialize]
    public override void Initialize() => base.Initialize();

    [TestCleanup]
    public override void Cleanup() => base.Cleanup();

    protected override void InitializeStateflows(IStateflowsBuilder builder)
    {
        builder.AddStateMachines(machines => machines
            .AddStateMachine("nullable-enum-accessor", machine => machine
                .AddInitialState("initial", state => state
                    .AddOnEntry(StoreValues)
                    .AddDefaultTransition("passed", transition => transition.AddGuard<NullableEnumAccessorGuard>()))
                .AddState("passed"))
            .AddStateMachine("nullable-enum-direct", machine => machine
                .AddInitialState("initial", state => state
                    .AddOnEntry(StoreValues)
                    .AddDefaultTransition("passed", transition => transition.AddGuard<NullableEnumDirectGuard>()))
                .AddState("passed")));
    }

    private static async Task StoreValues(IStateActionContext context)
    {
        await context.Behavior.Values.SetAsync("zero", InjectedStatus.Zero);
        await context.Behavior.Values.SetAsync("one", InjectedStatus.One);
        await context.Behavior.Values.SetAsync<InjectedStatus?>("null", null);
    }

    [TestMethod]
    public Task NullableEnumAccessorInjection()
        => AssertInjectionSucceeds("nullable-enum-accessor");

    [TestMethod]
    public Task NullableEnumDirectInjection()
        => AssertInjectionSucceeds("nullable-enum-direct");

    private async Task AssertInjectionSucceeds(string name)
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId(name, "x"), out var machine));

        var result = await machine.SendAsync(new Initialize());

        Assert.AreEqual(EventStatus.Initialized, result.Status);
        Assert.AreEqual("passed", (await machine.GetStatusAsync()).Response?.CurrentStates?.Value);
    }
}
