using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using System.ComponentModel.DataAnnotations;
using StateMachine.IntegrationTests.Utils;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Registration.Interfaces;

namespace Entity.IntegrationTests.Tests;

public record AddCollectionItem(int Value);
public record SetCollectionValue(string Key, int Value);
public record FailedCollectionChange;
public record CollectionSnapshot(int Count, int Total);

public interface IConcreteCollectionFields
{
    [Field]
    List<int> Items { get; set; }
}

public interface IBuilderConcreteCollectionFields
{
    Dictionary<string, int> Items { get; set; }
}

public interface IInvalidCollectionFieldAttribute
{
    [Field] IList<int> Items { get; }
}

public interface IInvalidCollectionSetter
{
    [CollectionField] IDictionary<string, int> Items { get; set; }
}

public interface IInvalidCollectionType
{
    [CollectionField] int Value { get; set; }
}

public interface IInvalidStructuredCollectionAttribute
{
    [Field] IList<int> Items { get; }
}

public interface IInvalidWritableStructuredCollection
{
    [CollectionField] IList<int> Items { get; set; }
}

public interface IBuilderCollectionEntity
{
    IList<int> Items { get; }
}

public interface IDeleteDetails
{
    [Field(FieldAccess.Get | FieldAccess.Delete)] string? Optional { get; set; }
    [Field(FieldAccess.Get)] string? Protected { get; set; }
    [Field(FieldAccess.Get | FieldAccess.Delete), Required] string? Required { get; set; }
    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Delete)] IDictionary<string, int> Numbers { get; }
}

public interface IDeleteEntity
{
    [Field(FieldAccess.Get | FieldAccess.Delete)] string? Name { get; set; }
    [Field(FieldAccess.Get | FieldAccess.Delete)] int? Number { get; set; }
    [StructuredField(FieldAccess.Get | FieldAccess.Set)] IDeleteDetails Details { get; set; }
    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Delete)] IList<int> Items { get; }
    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Update | CollectionFieldAccess.Delete)] IList<IDeleteDetails> People { get; }
    [CollectionField(CollectionFieldAccess.Get)] IDictionary<string, int> Protected { get; }
    [Field] int Total => Items.Count == 0 ? throw new InvalidOperationException("empty") : Items.Sum();
    [Projection] string Snapshot => $"{Name ?? "null"}:{Details.Optional ?? "null"}:{Total}:{Details.Numbers.Count}:{People.Count}";
}

public interface IInvalidDeleteValue { [Field(FieldAccess.Delete)] int Value { get; set; } }
public interface IInvalidDeleteReference { [Field(FieldAccess.Delete)] string Value { get; set; } }
public interface IInvalidDeleteComputed { [Field(FieldAccess.Delete)] int? Value => 1; }
public interface IInvalidDeleteNested { [Field(FieldAccess.Delete)] string Value { get; set; } }
public interface IBuilderDeleteEntity { string? Value { get; set; } int NonNullable { get; set; } }
public interface IBuilderDeleteDetails { string? Value { get; set; } int NonNullable { get; set; } IList<int> Items { get; } }
public interface IBuilderDeleteRoot { IBuilderDeleteDetails Details { get; set; } }

public interface ICollectionAccessEntity
{
    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert)] IList<int> InsertList { get; }
    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Update)] IList<int> UpdateList { get; }
    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert)] IDictionary<string, int> InsertMap { get; }
    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Update)] IDictionary<string, int> UpdateMap { get; }
    [CollectionField(CollectionFieldAccess.Insert | CollectionFieldAccess.Update)] IList<int> WriteOnly { get; }
    [Field] int Total => InsertList.Contains(-1) ? throw new InvalidOperationException("invalid total") : InsertList.Sum() + InsertMap.Values.Sum();
    [Projection] int Snapshot => Total;
}

public interface ICollectionFieldsEntity
{
    [CollectionField]
    IList<int> Items { get; }

    [CollectionField]
    IDictionary<string, int> Values { get; }

    [Field]
    int Total => Items.Sum() + Values.Values.Sum();

    [Projection]
    CollectionSnapshot Snapshot => new(Items.Count + Values.Count, Total);

    [Mutation]
    void Add(AddCollectionItem update) => Items.Add(update.Value);

    [Mutation]
    void Set(SetCollectionValue update) => Values[update.Key] = update.Value;

    [Mutation]
    void Fail(FailedCollectionChange update)
    {
        Items.Add(99);
        Values["failed"] = 99;
        throw new InvalidOperationException("Failed after changing collections.");
    }
}

[TestClass]
public class CollectionFields : StateflowsTestClass
{
    [TestInitialize]
    public override void Initialize() => base.Initialize();

    [TestCleanup]
    public override void Cleanup() => base.Cleanup();

    protected override void InitializeStateflows(IStateflowsBuilder builder)
        => builder.AddEntities(entities => entities
            .AddEntity<ICollectionFieldsEntity>("collections")
            .AddEntity<ICollectionAccessEntity>("collectionAccess", entity => entity.AddDefaultInitializer(context =>
            {
                context.Entity.InsertList.Add(1);
                context.Entity.UpdateList.Add(1);
                context.Entity.InsertMap.Add("existing", 1);
                context.Entity.UpdateMap.Add("existing", 1);
                context.Entity.WriteOnly.Add(1);
            }))
            .AddEntity<IBuilderCollectionEntity>("collectionBuilder", entity => entity
                .AddCollectionField(template => template.Items,
                    field => field.SetAccess(CollectionFieldAccess.Get | CollectionFieldAccess.Insert)))
            .AddEntity<IBuilderDeleteEntity>("deleteBuilder", entity => entity
                .AddField(item => item.Value, field => field.SetAccess(FieldAccess.Get | FieldAccess.Delete))
                .AddDefaultInitializer(context => context.Entity.Value = "builder"))
            .AddEntity<IBuilderDeleteRoot>("deleteNestedBuilder", entity => entity
                .AddStructuredField(item => item.Details, child => child
                    .SetAccess(FieldAccess.Get | FieldAccess.Set)
                    .AddField(item => item.Value, field => field.SetAccess(FieldAccess.Get | FieldAccess.Delete))
                    .AddCollectionField(item => item.Items, field => field.SetAccess(CollectionFieldAccess.Get | CollectionFieldAccess.Delete)))
                .AddDefaultInitializer(context =>
                {
                    context.Entity.Details.Value = "nested";
                    context.Entity.Details.Items.Add(4);
                }))
            .AddEntity<IDeleteEntity>("delete", entity => entity.AddDefaultInitializer(context =>
            {
                context.Entity.Name = "name";
                context.Entity.Number = 3;
                context.Entity.Details.Optional = "optional";
                context.Entity.Details.Protected = "protected";
                context.Entity.Details.Required = "required";
                context.Entity.Details.Numbers.Add("one", 1);
                context.Entity.Items.Add(2);
                context.Entity.Items.Add(3);
                var person = EntityValue.Create<IDeleteDetails>();
                person.Optional = "person";
                context.Entity.People.Add(person);
                context.Entity.Protected.Add("one", 1);
            })));

    [TestMethod]
    public void ConcreteCollectionFieldsAreRejected()
    {
        var exception = Assert.Throws<Exception>(() =>
        {
            var services = new ServiceCollection();
            services.AddStateflows(builder => builder.AddEntities(
                entities => entities.AddEntity<IConcreteCollectionFields>("invalid")));
            services.BuildServiceProvider().GetRequiredService<IEntitiesRegister>();
        });
        while (exception is TargetInvocationException { InnerException: not null } wrapped)
            exception = wrapped.InnerException;
        Assert.IsInstanceOfType<InvalidOperationException>(exception);
        StringAssert.Contains(exception.Message, "must use a collection interface");

        var builderException = Assert.Throws<Exception>(() =>
        {
            var services = new ServiceCollection();
            services.AddStateflows(builder => builder.AddEntities(entities =>
                entities.AddEntity<IBuilderConcreteCollectionFields>("invalid",
                    entity => entity.AddField(template => template.Items))));
            services.BuildServiceProvider().GetRequiredService<IEntitiesRegister>();
        });
        while (builderException is TargetInvocationException { InnerException: not null } wrapped)
            builderException = wrapped.InnerException;
        Assert.IsInstanceOfType<InvalidOperationException>(builderException);
        StringAssert.Contains(builderException.Message, "must use a collection interface");
    }

    [TestMethod]
    public async Task MutatingCollectionsRefreshesComputedFieldsAndProjections()
    {
        Assert.IsTrue(ServiceProvider.GetRequiredService<IEntityLocator>()
            .TryLocateEntity(new EntityClass("collections").ToId("x"), out var entity));

        var initial = await entity.TryGetProjectionAsync<CollectionSnapshot>();
        Assert.IsTrue(initial.Success);
        Assert.AreEqual(new CollectionSnapshot(0, 0), initial.Projection);

        Assert.IsTrue(await entity.TryMutateAsync(new AddCollectionItem(3)));
        var first = await entity.TryGetProjectionAsync<CollectionSnapshot>();
        Assert.IsTrue(first.Success);
        Assert.AreEqual(new CollectionSnapshot(1, 3), first.Projection);

        Assert.IsTrue(await entity.TryMutateAsync(new SetCollectionValue("first", 5)));
        var second = await entity.TryGetProjectionAsync<CollectionSnapshot>();
        Assert.IsTrue(second.Success);
        Assert.AreEqual(new CollectionSnapshot(2, 8), second.Projection);

        Assert.IsFalse(await entity.TryMutateAsync(new FailedCollectionChange()));
        var afterFailure = await entity.TryGetProjectionAsync<CollectionSnapshot>();
        Assert.IsTrue(afterFailure.Success);
        Assert.AreEqual(new CollectionSnapshot(2, 8), afterFailure.Projection);
    }

    [TestMethod]
    public void InvalidCollectionDeclarationsAreRejected()
    {
        Assert.Throws<InvalidOperationException>(() => EntityValue.Create<IInvalidStructuredCollectionAttribute>());
        Assert.Throws<InvalidOperationException>(() => EntityValue.Create<IInvalidWritableStructuredCollection>());
        EntitiesBuildAction[] invalid =
        [
            entities => entities.AddEntity<IInvalidCollectionFieldAttribute>("bad"),
            entities => entities.AddEntity<IInvalidCollectionSetter>("bad"),
            entities => entities.AddEntity<IInvalidCollectionType>("bad"),
            entities => entities.AddEntity<IBuilderCollectionEntity>("bad", entity => entity.AddField(value => value.Items)),
            entities => entities.AddEntity<IInvalidCollectionSetter>("bad", entity => entity.AddCollectionField(value => value.Items))
        ];
        foreach (var build in invalid)
        {
            var exception = Assert.Throws<Exception>(() =>
            {
                var services = new ServiceCollection();
                services.AddStateflows(builder => builder.AddEntities(build));
                services.BuildServiceProvider().GetRequiredService<IEntitiesRegister>();
            });
            while (exception is TargetInvocationException { InnerException: not null } wrapped)
                exception = wrapped.InnerException;
            Assert.IsInstanceOfType<InvalidOperationException>(exception);
        }
    }

    [TestMethod]
    public async Task CollectionPathsEnforceInsertUpdateAndReadIndependently()
    {
        Assert.IsTrue(ServiceProvider.GetRequiredService<IEntityLocator>()
            .TryLocateEntity(new EntityClass("collectionAccess").ToId("x"), out var entity));
        Assert.AreEqual(2, (await entity.TryGetProjectionAsync<int>()).Projection);
        Assert.IsFalse(await entity.TrySetAsync("InsertList[0]", 8));
        Assert.IsTrue(await entity.TrySetAsync("InsertList[1]", 2));
        Assert.IsFalse(await entity.TrySetAsync("InsertList[3]", 9));
        Assert.IsTrue(await entity.TrySetAsync("UpdateList[0]", 5));
        Assert.IsFalse(await entity.TrySetAsync("UpdateList[1]", 5));
        Assert.IsFalse(await entity.TrySetAsync("InsertMap['existing']", 8));
        Assert.IsTrue(await entity.TrySetAsync("InsertMap['new']", 3));
        Assert.IsTrue(await entity.TrySetAsync("UpdateMap['existing']", 5));
        Assert.IsFalse(await entity.TrySetAsync("UpdateMap['new']", 5));
        Assert.AreEqual(7, (await entity.TryGetProjectionAsync<int>()).Projection);
        Assert.IsFalse((await entity.TryGetAsync<int>("InsertList[2]")).Success);
        Assert.IsFalse((await entity.TryGetAsync<int>("InsertMap['missing']")).Success);
        Assert.IsFalse((await entity.TryGetAsync<int>("WriteOnly[0]")).Success);
        Assert.IsFalse((await entity.TryGetAsync<IList<int>>("WriteOnly")).Success);
        Assert.IsTrue(await entity.TrySetAsync("WriteOnly[1]", 2));
        Assert.IsFalse(await entity.TrySetAsync("InsertList", (IList<int>)new List<int>()));
        Assert.IsFalse(await entity.TrySetAsync("InsertList[2]", -1));
        Assert.AreEqual(7, (await entity.TryGetProjectionAsync<int>()).Projection);
        Assert.IsFalse((await entity.TryGetAsync<int>("InsertList[2]")).Success);
    }

    [TestMethod]
    public async Task BuilderCollectionFieldUsesCollectionAccess()
    {
        Assert.IsTrue(ServiceProvider.GetRequiredService<IEntityLocator>()
            .TryLocateEntity(new EntityClass("collectionBuilder").ToId("x"), out var entity));
        Assert.IsTrue(await entity.TrySetAsync("Items[0]", 7));
        Assert.AreEqual(7, (await entity.TryGetAsync<int>("Items[0]")).FieldValue);
        Assert.AreEqual(1, (await entity.TryGetAsync<IList<int>>("Items")).FieldValue?.Count ?? 0);
        Assert.AreEqual(1, (await entity.TryGetAsync<IList<int>?>("Items")).FieldValue?.Count ?? 0);
        Assert.IsFalse(await entity.TrySetAsync("Items[0]", 8));
        Assert.IsFalse(await entity.TrySetAsync("Items", (IList<int>)new List<int>()));
    }

    [TestMethod]
    public async Task DeleteClearsFieldsAndRemovesElementsWithTracking()
    {
        Assert.IsTrue(ServiceProvider.GetRequiredService<IEntityLocator>()
            .TryLocateEntity(new EntityClass("delete").ToId("x"), out var entity));
        Assert.AreEqual("name:optional:5:1:1", (await entity.TryGetProjectionAsync<string>()).Projection);
        Assert.IsTrue(await entity.TryDeleteFieldAsync("Name"));
        Assert.IsNull((await entity.TryGetAsync<string?>("Name")).FieldValue);
        Assert.IsTrue(await entity.TryDeleteFieldAsync("Number"));
        Assert.IsNull((await entity.TryGetAsync<int?>("Number")).FieldValue);
        Assert.IsTrue(await entity.TryDeleteFieldAsync("Details.Optional"));
        Assert.IsTrue(await entity.TryDeleteFieldAsync("Items[0]"));
        Assert.AreEqual(3, (await entity.TryGetAsync<int>("Items[0]")).FieldValue);
        Assert.IsTrue(await entity.TryDeleteFieldAsync("Details.Numbers['one']"));
        Assert.IsTrue(await entity.TryDeleteFieldAsync("People[0].Optional"));
        Assert.IsNull((await entity.TryGetAsync<string?>("People[0].Optional")).FieldValue);
        Assert.IsTrue(await entity.TryDeleteFieldAsync("People[0]"));
        Assert.AreEqual("null:null:3:0:0", (await entity.TryGetProjectionAsync<string>()).Projection);
        Assert.IsFalse(await entity.TryDeleteFieldAsync("Items[0]"));
        Assert.AreEqual(3, (await entity.TryGetAsync<int>("Items[0]")).FieldValue);
        Assert.AreEqual("null:null:3:0:0", (await entity.TryGetProjectionAsync<string>()).Projection);
    }

    [TestMethod]
    public async Task DeleteRejectsInvalidOrForbiddenTargetsAndHonorsValidation()
    {
        Assert.IsTrue(ServiceProvider.GetRequiredService<IEntityLocator>()
            .TryLocateEntity(new EntityClass("delete").ToId("reject"), out var entity));
        foreach (var path in new[] { "Details", "Items", "Protected['one']", "Details.Protected", "Items[2]",
            "Details.Numbers['missing']", "People[1].Optional", "Details..Optional", "Unknown", "" })
            Assert.IsFalse(await entity.TryDeleteFieldAsync(path), path);
        var invalid = await entity.SendAsync(new DeleteField { Name = "Details.Required" });
        Assert.AreEqual(EventStatus.Invalid, invalid.Status);
        Assert.AreEqual("required", (await entity.TryGetAsync<string?>("Details.Required")).FieldValue);
        Assert.AreEqual("name:optional:5:1:1", (await entity.TryGetProjectionAsync<string>()).Projection);
    }

    [TestMethod]
    public async Task BuilderDeleteAccessAppliesToScalarFields()
    {
        foreach (var (entityName, path) in new[] { ("deleteBuilder", "Value"), ("deleteNestedBuilder", "Details.Value") })
        {
            Assert.IsTrue(ServiceProvider.GetRequiredService<IEntityLocator>()
                .TryLocateEntity(new EntityClass(entityName).ToId("x"), out var entity));
            Assert.IsTrue(await entity.TryDeleteFieldAsync(path));
            var value = await entity.TryGetAsync<string?>(path);
            Assert.IsTrue(value.Success);
            Assert.IsNull(value.FieldValue);
            if (entityName == "deleteNestedBuilder")
            {
                Assert.IsTrue(await entity.TryDeleteFieldAsync("Details.Items[0]"));
                Assert.AreEqual(0, (await entity.TryGetAsync<IList<int>>("Details.Items")).FieldValue.Count);
            }
        }
    }

    [TestMethod]
    public void DeleteAccessRequiresWritableNullableFields()
    {
        Assert.Throws<InvalidOperationException>(() => EntityValue.Create<IInvalidDeleteNested>());
        EntitiesBuildAction[] invalid =
        [
            entities => entities.AddEntity<IInvalidDeleteValue>("bad"),
            entities => entities.AddEntity<IInvalidDeleteReference>("bad"),
            entities => entities.AddEntity<IInvalidDeleteComputed>("bad"),
            entities => entities.AddEntity<IBuilderDeleteEntity>("bad", entity =>
                entity.AddField(item => item.NonNullable, field => field.SetAccess(FieldAccess.Delete))),
            entities => entities.AddEntity<IBuilderDeleteRoot>("bad", entity =>
                entity.AddStructuredField(item => item.Details, child =>
                    child.AddField(item => item.NonNullable, field => field.SetAccess(FieldAccess.Delete))))
        ];
        foreach (var build in invalid)
        {
            var exception = Assert.Throws<Exception>(() =>
            {
                var services = new ServiceCollection();
                services.AddStateflows(builder => builder.AddEntities(build));
                services.BuildServiceProvider().GetRequiredService<IEntitiesRegister>();
            });
            while (exception is TargetInvocationException { InnerException: not null } wrapped)
                exception = wrapped.InnerException;
            Assert.IsInstanceOfType<InvalidOperationException>(exception);
        }
    }
}
