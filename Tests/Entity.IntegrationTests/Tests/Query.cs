using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using StateMachine.IntegrationTests.Utils;
using Stateflows.Common.Classes;
using Stateflows.Common.Context.Interfaces;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Registration.Interfaces;
using Stateflows.Payloads;
using Stateflows.StateMachines;

namespace Entity.IntegrationTests.Tests;

public record QueryUpdate(int Value);
public record QuerySnapshot(int First, int Second);
public record GetFirstQuery(bool UpperCase) : IQuery<string>;
public record DerivedGetFirstQuery(bool UpperCase) : GetFirstQuery(UpperCase);
public record SnapshotQuery(int Offset) : IQuery<QuerySnapshot>;
public record PrefixQuery(string Prefix) : IQuery<string>;
public record FormatQuery(int Value) : IQuery<string>;
public record FailedQuery : IQuery<int>;
public record UnknownQuery : IQuery<int>;
public record MutatingQuery(bool InPlace) : IQuery<int>;
public record NullQuery : IQuery<string?>;
public record ItemsCountQuery : IQuery<int>;
public record AsyncResultQuery : IQuery<Task<int>>;
public record MultipleResultQuery : IQuery<int>, IQuery<string>;
public readonly record struct StructQuery(int Offset) : IQuery<int>;
public interface IAbstractQueryContract : IQuery<int>;
public abstract record AbstractQuery : IQuery<int>;
public record QueryRelatedEntity;

public interface IQueryBase
{
    [Field]
    int First { get; set; }

    [Query]
    string GetFirst(GetFirstQuery query) => query.UpperCase ? $"VALUE:{First}" : $"value:{First}";
}

public interface IQueryEntity : IQueryBase
{
    [Field]
    int Second { get; set; }

    [CollectionField]
    IList<int> Items { get; }

    [Mutation]
    void Update(QueryUpdate value)
    {
        First = value.Value;
        Second = value.Value;
    }

    [Query]
    QuerySnapshot Snapshot(SnapshotQuery query) => new(First + query.Offset, Second + query.Offset);

    [Query]
    string? GetNull(NullQuery query) => null;

    [Query]
    int GetItemsCount(ItemsCountQuery query) => Items.Count;

    [Query]
    int InvalidWrite(MutatingQuery query)
    {
        if (query.InPlace)
            Items.Add(99);
        else
            First = 99;
        return First;
    }
}

public interface IProjectionWriteEntity
{
    [Field(FieldAccess.Get)]
    int Value { get; set; }

    [CollectionField(CollectionFieldAccess.Get)]
    IList<int> Items { get; }
}

public interface IInvalidVoidQuery
{
    [Query] void Invalid(int value) { }
}

public interface IInvalidAsyncQuery
{
    [Query] Task<int> Invalid(int value) => Task.FromResult(value);
}

public interface IInvalidParameterQuery
{
    [Query] int Invalid() => 0;
}

public interface IInvalidRefQuery
{
    [Query] int Invalid(ref int value) => value;
}

public interface IInvalidGenericQuery
{
    [Query] int Invalid<T>(T value) => 0;
}

public interface IInvalidValueTaskQuery
{
    [Query] ValueTask<int> Invalid(int value) => ValueTask.FromResult(value);
}

public interface IInvalidAbstractQuery
{
    [Query] int Invalid(int value);
}

public interface IDuplicateQuery
{
    [Query] int First(ItemsCountQuery value) => 0;
    [Query] int Second(ItemsCountQuery value) => 0;
}

public interface IMismatchedQuery
{
    [Query] int Invalid(GetFirstQuery query) => 0;
}

public interface IMultipleResultQuery
{
    [Query] int Invalid(MultipleResultQuery query) => 0;
}

public interface IInterfaceQueryEntity
{
    [Query] int Read(IAbstractQueryContract query) => 0;
}

public class ShortCircuitQueryInterceptor : BehaviorInterceptor
{
    public override Task<EventStatus> ProcessEventAsync<TEvent>(IEventContext<TEvent> context, Func<Task<EventStatus>> next)
        => context.Event is GetFirstQuery
            ? Task.FromResult(EventStatus.Consumed)
            : next();
}

[TestClass]
public class Query : StateflowsTestClass
{
    [TestInitialize]
    public override void Initialize() => base.Initialize();

    [TestCleanup]
    public override void Cleanup() => base.Cleanup();

    protected override void InitializeStateflows(IStateflowsBuilder builder)
        => builder.AddEntities(entities => entities
            .AddEntity<IQueryEntity>("query", entity => entity
                .AddDefaultInitializer(context =>
                {
                    context.Entity.First = 1;
                    context.Entity.Second = 1;
                    context.Entity.Items.Add(1);
                    context.Entity.Items.Add(2);
                })
                .AddQuery<PrefixQuery, string>((entity, query) => $"{query.Prefix}:{entity.First}:{entity.Second}")
                .AddQuery<FormatQuery, string>((entity, query) => $"{query.Value}:{entity.First}")
                .AddQuery<StructQuery, int>((entity, query) => entity.First + query.Offset)
                .AddQuery<FailedQuery, int>((entity, query) => throw new InvalidOperationException("query failed")))
            .AddEntity<IProjectionWriteEntity>("projectionSetter", entity => entity
                .AddDefaultInitializer(context => context.Entity.Items.Add(1))
                .AddMutation<QueryUpdate>(context => context.Entity.Value = context.MutationEvent.Value)
                .AddProjection<int>(template =>
                {
                    if (template.Value > 0) template.Value = 5;
                    return template.Value;
                }))
            .AddEntity<IProjectionWriteEntity>("projectionInPlace", entity => entity
                .AddDefaultInitializer(context => context.Entity.Items.Add(1))
                .AddMutation<QueryUpdate>(context => context.Entity.Value = context.MutationEvent.Value)
                .AddProjection<int>(template =>
                {
                    if (template.Value > 0) template.Items.Add(5);
                    return template.Value;
                }))
            .AddEntity<IQueryEntity>("shortCircuit", entity => entity
                .AddInterceptor<ShortCircuitQueryInterceptor>()));

    private IEntityBehavior Locate(string name, string instance = "x")
    {
        Assert.IsTrue(ServiceProvider.GetRequiredService<IEntityLocator>()
            .TryLocateEntity(new EntityClass(name).ToId(instance), out var entity));
        return entity;
    }

    [TestClass]
    public class RelatedEntityQueries : StateflowsTestClass
    {
        [TestInitialize]
        public override void Initialize() => base.Initialize();

        [TestCleanup]
        public override void Cleanup() => base.Cleanup();

        protected override void InitializeStateflows(IStateflowsBuilder builder)
            => builder.AddStateMachines(machines => machines.AddStateMachine("query-operations", machine => machine
                .AddEntity<IQueryEntity>(entity => entity
                    .AddDefaultInitializer(context => context.Entity.First = 4)
                    .AddQuery<FailedQuery, int>((_, _) => throw new InvalidOperationException("query failed")))
                .AddInitialState("initial", state => state.AddTransition<QueryRelatedEntity>("done",
                    transition => transition.AddEffect(async context =>
                    {
                        var operations = context.Behavior;
                        var noInitialization = new Dictionary<string, object> { [EventHeaderNames.NoImplicitInitialization] = true };
                        Assert.IsFalse((await operations.TryQueryAsync<IQueryEntity, GetFirstQuery, string>(new(true), noInitialization)).Success);
                        var named = await operations.TryQueryAsync<GetFirstQuery, string>(Entity<IQueryEntity>.Name, new(true));
                        Assert.AreEqual((true, "VALUE:4"), named);
                        var typed = await operations.TryQueryAsync<IQueryEntity, GetFirstQuery, string>(new(false));
                        Assert.AreEqual((true, "value:4"), typed);
                        var nullResult = await operations.TryQueryAsync<IQueryEntity, NullQuery, string?>(new());
                        Assert.IsTrue(nullResult.Success);
                        Assert.IsNull(nullResult.Result);
                        Assert.IsFalse((await operations.TryQueryAsync<IQueryEntity, FailedQuery, int>(new())).Success);
                        Assert.IsFalse((await operations.TryQueryAsync<IQueryEntity, UnknownQuery, int>(new())).Success);
                        Assert.IsFalse((await operations.TryQueryAsync<GetFirstQuery, string>("missing", new(true))).Success);
                        IQuery<int> invalid = new MultipleResultQuery();
                        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                            () => operations.TryQueryAsync<IQuery<int>, int>("missing", invalid));
                        await Assert.ThrowsExactlyAsync<ArgumentNullException>(
                            () => operations.TryQueryAsync<GetFirstQuery, string>("missing", null!));
                    })))
                .AddState("done")));

        [TestMethod]
        public async Task QueryOperationsFollowEntityBehaviorSemantics()
        {
            Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("query-operations", "one"), out var machine));
            Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new QueryRelatedEntity())).Status);
        }
    }

    [TestMethod]
    public async Task QueriesUseParametersCurrentStateAndRegularRequests()
    {
        var entity = Locate("query");
        var upper = await entity.TryQueryAsync<GetFirstQuery, string>(new(true));
        var lower = await entity.TryQueryAsync<GetFirstQuery, string>(new(false));
        Assert.IsTrue(upper.Success);
        Assert.AreEqual("VALUE:1", upper.Result);
        Assert.AreEqual("value:1", lower.Result);

        var direct = await entity.RequestAsync(new PrefixQuery("prefix"));
        Assert.AreEqual(EventStatus.Consumed, direct.Status);
        Assert.AreEqual("prefix:1:1", direct.Response);
        var derived = await entity.RequestAsync(new DerivedGetFirstQuery(true));
        Assert.AreEqual(EventStatus.NotConsumed, derived.Status);
        Assert.IsTrue(await entity.TryMutateAsync(new QueryUpdate(7)));
        var snapshot = await entity.TryQueryAsync<SnapshotQuery, QuerySnapshot>(new(3));
        Assert.IsTrue(snapshot.Success);
        Assert.AreEqual(new QuerySnapshot(10, 10), snapshot.Result);
        var formatted = await entity.TryQueryAsync<FormatQuery, string>(new(3));
        Assert.AreEqual("3:7", formatted.Result);
        Assert.AreEqual(11, (await entity.RequestAsync(new StructQuery(4))).Response);
        Assert.AreEqual(11, (await entity.TryQueryAsync<StructQuery, int>(new(4))).Result);
    }

    [TestMethod]
    public async Task RepeatedEventIdDoesNotDeduplicateQueries()
    {
        var entity = Locate("query");
        var headers = new Dictionary<string, object> { [EventHeaderNames.EventId] = Guid.NewGuid() };
        Assert.AreEqual("value:1", (await entity.TryQueryAsync<GetFirstQuery, string>(new(false), headers)).Result);
        Assert.IsTrue(await entity.TryMutateAsync(new QueryUpdate(8)));
        var result = await entity.TryQueryAsync<GetFirstQuery, string>(new(false), headers);
        Assert.IsTrue(result.Success);
        Assert.AreEqual("value:8", result.Result);
    }

    [TestMethod]
    public async Task QueryDistinguishesNullFailureAndMissingHandler()
    {
        var entity = Locate("query");
        var nullResult = await entity.TryQueryAsync<NullQuery, string?>(new NullQuery());
        Assert.IsTrue(nullResult.Success);
        Assert.IsNull(nullResult.Result);
        Assert.IsFalse((await entity.TryQueryAsync<FailedQuery, int>(new())).Success);
        Assert.IsFalse((await entity.TryQueryAsync<UnknownQuery, int>(new())).Success);
        Assert.IsFalse((await Locate("shortCircuit").TryQueryAsync<GetFirstQuery, string>(new(true))).Success);
    }

    [TestMethod]
    public async Task QueryCallerRejectsMultipleResultContractsEvenWhenPassedAsInterface()
    {
        var entity = Locate("query");
        IQuery<int> query = new MultipleResultQuery();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => entity.TryQueryAsync<IQuery<int>, int>(query));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => entity.TryQueryAsync<MultipleResultQuery, int>(new()));
    }

    [TestMethod]
    public void QueryEventNamesCannotCollideWithPayloads()
    {
        var exception = Assert.ThrowsExactly<ArgumentException>(() =>
        {
            var services = new ServiceCollection();
            services.AddStateflows(builder => builder
                .AddPayloads(payloads => payloads.AddPayload(Event<GetFirstQuery>.Name, payload => { }))
                .AddEntities(entities => entities.AddEntity<IQueryEntity>("query")));
            services.BuildServiceProvider().GetRequiredService<IEntitiesRegister>();
        });
        StringAssert.Contains(exception.Message, "already used by a payload");
    }

    [TestMethod]
    public async Task QueryHonorsInitializationHeaders()
    {
        var entity = Locate("query");
        var headers = new Dictionary<string, object>
        {
            [EventHeaderNames.NoImplicitInitialization] = true
        };
        var response = await entity.RequestAsync(new GetFirstQuery(true), headers);
        Assert.AreEqual(EventStatus.NotInitialized, response.Status);
        Assert.IsFalse((await entity.TryQueryAsync<GetFirstQuery, string>(new(true), headers)).Success);
        Assert.IsTrue((await entity.TryQueryAsync<GetFirstQuery, string>(new(true))).Success);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task QueryCannotChangeFields(bool inPlace)
    {
        var entity = Locate("query");
        Assert.IsTrue((await entity.TryQueryAsync<SnapshotQuery, QuerySnapshot>(new(0))).Success);
        var response = await entity.RequestAsync(new MutatingQuery(inPlace));
        Assert.AreEqual(EventStatus.Failed, response.Status);
        var snapshot = await entity.TryQueryAsync<SnapshotQuery, QuerySnapshot>(new(0));
        Assert.AreEqual(new QuerySnapshot(1, 1), snapshot.Result);
        var itemCount = await entity.TryQueryAsync<ItemsCountQuery, int>(new ItemsCountQuery());
        Assert.IsTrue(itemCount.Success);
        Assert.AreEqual(2, itemCount.Result);
    }

    [DataTestMethod]
    [DataRow("projectionSetter")]
    [DataRow("projectionInPlace")]
    public async Task ProjectionCannotChangeFields(string name)
    {
        var entity = Locate(name);
        Assert.IsTrue((await entity.TryGetProjectionAsync<int>()).Success);
        Assert.IsFalse(await entity.TryMutateAsync(new QueryUpdate(1)));
        var field = await entity.TryGetAsync<int>("Value");
        Assert.IsTrue(field.Success);
        Assert.AreEqual(0, field.FieldValue);
        var items = await entity.TryGetAsync<IList<int>>("Items");
        CollectionAssert.AreEqual(new[] { 1 }, items.FieldValue.ToArray());
    }

    [TestMethod]
    public async Task ConcurrentQueriesNeverObservePartiallyAppliedMutations()
    {
        var entity = Locate("query");
        Assert.IsTrue((await entity.TryQueryAsync<SnapshotQuery, QuerySnapshot>(new(0))).Success);
        var writes = Enumerable.Range(1, 30).Select(async value =>
            Assert.IsTrue(await entity.TryMutateAsync(new QueryUpdate(value))));
        var reads = Enumerable.Range(0, 60).Select(async _ =>
        {
            var result = await entity.TryQueryAsync<SnapshotQuery, QuerySnapshot>(new(0));
            Assert.IsTrue(result.Success);
            Assert.AreEqual(result.Result.First, result.Result.Second);
        });
        await Task.WhenAll(writes.Concat(reads));
    }

    private static Exception DefinitionError(EntitiesBuildAction build)
    {
        var exception = Assert.Throws<Exception>(() =>
        {
            var services = new ServiceCollection();
            services.AddStateflows(builder => builder.AddEntities(build));
            services.BuildServiceProvider().GetRequiredService<IEntitiesRegister>();
        });
        while (exception is TargetInvocationException { InnerException: not null } wrapped)
            exception = wrapped.InnerException;
        return exception;
    }

    [TestMethod]
    public void InvalidAndDuplicateQueriesAreRejected()
    {
        EntitiesBuildAction[] invalid =
        [
            entities => entities.AddEntity<IInvalidVoidQuery>("bad"),
            entities => entities.AddEntity<IInvalidAsyncQuery>("bad"),
            entities => entities.AddEntity<IInvalidParameterQuery>("bad"),
            entities => entities.AddEntity<IInvalidRefQuery>("bad"),
            entities => entities.AddEntity<IInvalidGenericQuery>("bad"),
            entities => entities.AddEntity<IInvalidValueTaskQuery>("bad"),
            entities => entities.AddEntity<IInvalidAbstractQuery>("bad"),
            entities => entities.AddEntity<IDuplicateQuery>("bad"),
            entities => entities.AddEntity<IMismatchedQuery>("bad"),
            entities => entities.AddEntity<IMultipleResultQuery>("bad"),
            entities => entities.AddEntity<IInterfaceQueryEntity>("bad"),
            entities => entities.AddEntity<IProjectionWriteEntity>("bad", entity => entity
                .AddQuery<AbstractQuery, int>((_, _) => 0)),
            entities => entities.AddEntity<IQueryEntity>("bad", entity => entity
                .AddQuery<GetFirstQuery, string>((_, _) => "duplicate")),
            entities => entities.AddEntity<IQueryEntity>("bad", entity => entity
                .AddQuery<AsyncResultQuery, Task<int>>((_, value) => Task.FromResult(1))),
            entities => entities.AddEntity<IQueryEntity>("bad", entity => entity
                .AddQuery<MultipleResultQuery, int>((_, _) => 0)),
            entities => entities.AddEntity<IQueryEntity>("bad", entity => entity
                .AddMutation<GetFirstQuery>(_ => { })),
            entities => entities.AddEntity<IQueryEntity>("bad", entity => entity
                .AddInitializer<GetFirstQuery>(_ => { })),
            entities => entities.AddEntity<IProjectionWriteEntity>("bad", entity => entity
                .AddMutation<GetFirstQuery>(_ => { })
                .AddQuery<GetFirstQuery, string>((_, _) => "")),
            entities => entities.AddEntity<IProjectionWriteEntity>("bad", entity => entity
                .AddInitializer<GetFirstQuery>(_ => { })
                .AddQuery<GetFirstQuery, string>((_, _) => "")),
            entities => entities.AddEntity<IProjectionWriteEntity>("bad", entity => entity
                .AddMutation<UnknownQuery>(_ => { })),
            entities => entities.AddEntity<IProjectionWriteEntity>("bad", entity => entity
                .AddInitializer<UnknownQuery>(_ => { }))
        ];
        foreach (var build in invalid)
            Assert.IsInstanceOfType<InvalidOperationException>(DefinitionError(build));
    }
}
