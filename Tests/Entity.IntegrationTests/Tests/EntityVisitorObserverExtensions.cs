using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.DependencyInjection;
using StateMachine.IntegrationTests.Utils;
using Stateflows.Common;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Enums;

namespace Entity.IntegrationTests.Tests;

public record ObservabilityChange(int Value);
public record ObservabilityFailure : IQuery<int>;
public record ObservabilityNull : IQuery<string?>;
public record ObservabilityCount(int Add) : IQuery<int>
{
    public override string ToString() => Add.ToString();
}
public record ObservabilityFormat(int Value) : IQuery<string>;
public readonly record struct ObservabilityStructQuery(int Value) : IQuery<int>;

public sealed class InvalidObservedContract : IQuery<int>
{
    [Newtonsoft.Json.JsonConstructor]
    public InvalidObservedContract(int missing) { }
    public int Value { get; set; }
}

public interface IValidationDetails
{
    [Field] InvalidObservedContract Broken { get; set; }
}

public interface IValidationEntity
{
    [StructuredField] IValidationDetails Details { get; }
    [Query] int Read(InvalidObservedContract input) => 0;
}

public interface IDefaultStructuredEntity
{
    [StructuredField] IStructuredPerson Person { get; }
    [CollectionField] IList<IStructuredTree> Trees { get; }
}

public interface IExtendedObservationEntity
{
    [Field(FieldAccess.Get | FieldAccess.Delete)] string? Name { get; set; }
    [Field(FieldAccess.Get | FieldAccess.Delete), Required] string? Required { get; set; }
    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update | CollectionFieldAccess.Delete)]
    IList<int> Items { get; }
    [CollectionField(CollectionFieldAccess.Get)] IList<int> Protected { get; }
    [StructuredField(FieldAccess.Get | FieldAccess.Set)] IDeleteDetails Details { get; set; }

    [Mutation] void Change(ObservabilityChange value) => Items.Add(value.Value);
    [Field] int Total => Items.Contains(-1) ? throw new InvalidOperationException("computed failure") : Items.Sum();
    [Projection] string Snapshot => $"{Name}:{Items.Count}";
    [Query] int Count(ObservabilityCount query) => Items.Count + query.Add;
    [Query] string? Null(ObservabilityNull query) => null;
    [Query] int Fail(ObservabilityFailure query) => throw new InvalidOperationException("query failure");
}

public sealed class ExtendedObservationLog
{
    public List<string> Entries { get; } = [];
    public List<object?> Results { get; } = [];
    public string? Violation { get; set; }
}

public sealed class ExtendedObserver(ExtendedObservationLog log, string name) : IEntityObserver
{
    public async Task OnFieldSetAsync<TTemplate, TField>(IFieldSetObservationContext<TTemplate, TField> context, Func<Task> next)
    {
        log.Entries.Add($"set:{name}:{context.FieldName}:before");
        await next();
        log.Entries.Add($"set:{name}:{context.FieldName}:after");
    }

    public async Task OnFieldDeleteAsync<TTemplate>(IFieldDeleteObservationContext<TTemplate> context, Func<Task> next)
    {
        Assert.AreEqual(typeof(IExtendedObservationEntity), typeof(TTemplate));
        log.Entries.Add($"delete:{name}:{context.FieldName}:before");
        if (name == "global" && log.Violation == "delete-missing")
            return;
        await next();
        if (name == "global" && log.Violation == "delete-double")
            await next();
        log.Entries.Add($"delete:{name}:{context.FieldName}:after");
    }

    public async Task OnCollectionChangeAsync<TTemplate, TElement>(
        ICollectionChangeObservationContext<TTemplate, TElement> context, Func<Task> next)
    {
        Assert.AreEqual(typeof(IExtendedObservationEntity), typeof(TTemplate));
        Assert.AreEqual(typeof(int), typeof(TElement));
        log.Entries.Add($"{context.Kind}:{name}:{context.FieldName}:{context.Value}:before");
        if (name == "global" && log.Violation == "collection-missing")
            return;
        if (name == "global" && log.Violation == "collection-swallow")
        {
            try { await next(); }
            catch (InvalidOperationException) { }
            return;
        }
        await next();
        log.Entries.Add($"{context.Kind}:{name}:{context.FieldName}:{context.Value}:after");
    }

    public async Task OnQueryAsync<TTemplate, TQuery, TResult>(IQueryObservationContext<TTemplate, TQuery> context, Func<Task<TResult>> next)
    {
        Assert.AreEqual(typeof(IExtendedObservationEntity), typeof(TTemplate));
        log.Entries.Add($"query:{name}:{typeof(TQuery).Name}:{context.Query}:before");
        if (name == "global" && log.Violation == "query-missing")
            return;
        if (name == "global" && log.Violation == "query-swallow")
        {
            try { await next(); }
            catch (InvalidOperationException) { }
            return;
        }
        log.Results.Add(await next());
        if (name == "global" && log.Violation == "query-double")
            await next();
        log.Entries.Add($"query:{name}:{typeof(TQuery).Name}:{context.Query}:after");
    }

    public Task OnMutationAsync<TTemplate, TMutation>(IMutationObservationContext<TTemplate, TMutation> context, Func<Task> next) => next();
    public Task OnComputedFieldAsync<TTemplate, TField>(IComputedFieldObservationContext<TTemplate> context, Func<Task<TField>> next) => next();
    public Task OnProjectionAsync<TTemplate, TProjection>(IProjectionObservationContext<TTemplate> context, Func<Task<TProjection>> next) => next();
}

public sealed class ExtendedVisitor : EntityVisitor
{
    public List<string> Order { get; } = [];
    public Dictionary<string, StructuredFieldDefinition> Structured { get; } = [];
    public Dictionary<string, (CollectionFieldAccess Access, CollectionFieldDefinition Definition)> Collections { get; } = [];
    public List<(Type Query, Type Result, string Id)> Queries { get; } = [];

    public override Task FieldAddedAsync<TTemplate, TField>(string id, string name, int version, string field, bool hasDefault, TField value, bool computed, FieldAccess access)
    {
        Order.Add($"{name}:field:{field}");
        return Task.CompletedTask;
    }
    public override Task StructuredFieldAddedAsync<TTemplate, TField>(string id, string name, int version, string field, StructuredFieldDefinition definition)
    {
        Order.Add($"{name}:structured:{field}");
        Structured[$"{name}.{field}"] = definition;
        return Task.CompletedTask;
    }
    public override Task CollectionFieldAddedAsync<TTemplate, TCollection>(string id, string name, int version, string field,
        CollectionFieldAccess access, CollectionFieldDefinition definition)
    {
        Order.Add($"{name}:collection:{field}");
        Collections[$"{name}.{field}"] = (access, definition);
        return Task.CompletedTask;
    }
    public override Task ProjectionAddedAsync<TTemplate, TProjection>(string id, string name, int version, PublishScope scope)
    {
        Order.Add($"{name}:projection");
        return Task.CompletedTask;
    }
    public override Task QueryAddedAsync<TTemplate, TQuery, TResult>(string id, string name, int version)
    {
        Order.Add($"{name}:query");
        RecordQuery<TQuery, TResult>(id);
        return Task.CompletedTask;
    }

    private void RecordQuery<TQuery, TResult>(string id) where TQuery : IQuery<TResult>
        => Queries.Add((typeof(TQuery), typeof(TResult), id));
}

[TestClass]
public class EntityVisitorObserverExtensions : StateflowsTestClass
{
    private readonly ExtendedObservationLog log = new();

    [TestInitialize] public override void Initialize() => base.Initialize();
    [TestCleanup] public override void Cleanup() => base.Cleanup();

    protected override void InitializeStateflows(IStateflowsBuilder builder)
        => builder.AddEntities(entities => entities
            .AddObserver((services, context) => new ExtendedObserver(log, "global"))
            .AddEntity<IExtendedObservationEntity>("extended", entity => entity
                .AddObserver((services, context) => new ExtendedObserver(log, "local"))
                .AddDefaultInitializer(context =>
                {
                    context.Entity.Name = "initial";
                    context.Entity.Required = "required";
                    context.Entity.Details.Optional = "nested";
                    context.Entity.Details.Numbers.Add("one", 4);
                    context.Entity.Items.Add(1);
                })
                .AddQuery<ObservabilityFormat, string>((entity, query) => $"{query.Value}:{entity.Items.Count}")
                .AddQuery<ObservabilityStructQuery, int>((entity, query) => query.Value + entity.Items.Count))
            .AddEntity<IRecursiveEntity>("recursiveVisit")
            .AddEntity<IStructuredEntity>("attributedVisit")
            .AddEntity<IDefaultStructuredEntity>("defaultVisit")
            .AddEntity<IBuilderStructuredEntity>("builderVisit", entity => entity
                .AddStructuredField(template => template.Person, field => field
                    .AddField(person => person.Name, field => field.SetAccess(FieldAccess.Get | FieldAccess.Set))
                    .AddCollectionField(person => person.Scores, field => field.SetAccess(CollectionFieldAccess.Insert))
                    .AddStructuredField(person => person.Details, child => child.AddField(detail => detail.City, field => field.SetAccess(FieldAccess.Get))))));

    private IEntityBehavior Locate()
    {
        Assert.IsTrue(ServiceProvider.GetRequiredService<IEntityLocator>().TryLocateEntity(new EntityClass("extended").ToId("x"), out var entity));
        return entity;
    }

    [TestMethod]
    public async Task VisitorsDescribeAttributedBuilderRecursiveAndCollectionDefinitions()
    {
        var visitor = new ExtendedVisitor();
        await ServiceProvider.GetRequiredService<IEntitiesRegister>().VisitEntitiesAsync(visitor);

        var root = visitor.Structured["recursiveVisit.Root"];
        var child = root.Fields.Single(field => field.Name == "Child").Structured!;
        Assert.AreEqual(root.Id, child.ReferenceId);
        Assert.AreEqual(0, child.Fields.Count);
        var contact = visitor.Structured["attributedVisit.Contact"];
        Assert.AreEqual(FieldAccess.Get | FieldAccess.Set, contact.Fields.Single(field => field.Name == "Name").Access);
        Assert.IsTrue(contact.Fields.Single(field => field.Name == "NameLength").IsComputed);
        var age = visitor.Structured["defaultVisit.Person"].Fields.Single(field => field.Name == "Age");
        Assert.IsTrue(age.HasDefaultValue);
        Assert.AreEqual(7, age.DefaultValue);
        var tree = visitor.Collections["defaultVisit.Trees"].Definition.StructuredElement!;
        var recursiveElement = tree.Fields.Single(field => field.Name == "Children").Collection!.StructuredElement!;
        Assert.AreEqual(tree.Id, recursiveElement.ReferenceId);
        var person = visitor.Structured["builderVisit.Person"];
        Assert.AreEqual(3, person.Fields.Count);
        Assert.AreEqual(FieldAccess.Get | FieldAccess.Set, person.Fields.Single(field => field.Name == "Name").Access);
        Assert.AreEqual(CollectionFieldAccess.Insert, person.Fields.Single(field => field.Name == "Scores").CollectionAccess);
        Assert.AreEqual(FieldAccess.Get, person.Fields.Single(field => field.Name == "Details").Structured!.Fields.Single().Access);
        var map = visitor.Collections["attributedVisit.ContactsByName"];
        Assert.AreEqual(typeof(string), map.Definition.KeyType);
        Assert.AreEqual(typeof(IStructuredContact), map.Definition.ElementType);
        Assert.IsNotNull(map.Definition.StructuredElement);
        Assert.IsTrue(map.Access.HasFlag(CollectionFieldAccess.Update));
        Assert.IsTrue(visitor.Order.IndexOf("attributedVisit:field:Contact") < visitor.Order.IndexOf("attributedVisit:structured:Contact"));
        Assert.IsTrue(visitor.Order.IndexOf("extended:projection") < visitor.Order.IndexOf("extended:query"));
        var queries = visitor.Queries.Where(query => query.Query == typeof(ObservabilityCount) || query.Query == typeof(ObservabilityFormat)).ToArray();
        Assert.AreEqual(2, queries.Length);
        Assert.AreNotEqual(queries[0].Id, queries[1].Id);
        Assert.AreEqual(typeof(int), queries.Single(query => query.Query == typeof(ObservabilityCount)).Result);
        Assert.AreEqual(typeof(string), queries.Single(query => query.Query == typeof(ObservabilityFormat)).Result);
        var valueQuery = visitor.Queries.Single(query => query.Query == typeof(ObservabilityStructQuery));
        Assert.AreEqual(typeof(int), valueQuery.Result);
        StringAssert.Contains(valueQuery.Id, typeof(ObservabilityStructQuery).AssemblyQualifiedName!);
    }

    [TestMethod]
    public async Task SerializationValidationDiscoversQueryAndStructuredChildContracts()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddStateflows(builder => builder.AddStartupSerializationValidation()
            .AddEntities(entities => entities.AddEntity<IValidationEntity>("validation")));
        using var provider = services.BuildServiceProvider();
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => provider.GetRequiredService<StartupSerializationValidator>().ValidateAsync());
        StringAssert.Contains(error.Message, "entity query parameter");
        StringAssert.Contains(error.Message, "field Details.Broken");
        StringAssert.Contains(error.Message, "SER003");
    }

    [TestMethod]
    public async Task ObserversWrapDirectChangesAndQueriesOnlyAfterValidation()
    {
        var entity = Locate();
        Assert.IsTrue((await entity.TryQueryAsync<ObservabilityCount, int>(new(2))).Success);
        CollectionAssert.AreEqual(new[] { "query:global:ObservabilityCount:2:before", "query:local:ObservabilityCount:2:before", "query:local:ObservabilityCount:2:after", "query:global:ObservabilityCount:2:after" }, log.Entries);
        CollectionAssert.AreEqual(new object[] { 3, 3 }, log.Results);
        log.Entries.Clear();
        log.Results.Clear();
        var nullResult = await entity.TryQueryAsync<ObservabilityNull, string?>(new());
        Assert.IsTrue(nullResult.Success);
        Assert.IsNull(nullResult.Result);
        Assert.AreEqual(2, log.Results.Count);
        Assert.IsTrue(log.Results.All(result => result == null));

        log.Entries.Clear();
        Assert.IsTrue(await entity.TrySetAsync("Items[1]", 5));
        CollectionAssert.AreEqual(new[] { "Insert:global:Items[1]:5:before", "Insert:local:Items[1]:5:before", "set:global:Items[1]:before", "set:local:Items[1]:before", "set:local:Items[1]:after", "set:global:Items[1]:after", "Insert:local:Items[1]:5:after", "Insert:global:Items[1]:5:after" }, log.Entries);
        log.Entries.Clear();
        Assert.IsTrue(await entity.TrySetAsync("Items[0]", 7));
        Assert.IsTrue(log.Entries.First().StartsWith("Update:global:Items[0]:7"));
        log.Entries.Clear();
        Assert.IsTrue(await entity.TryDeleteFieldAsync("Items[0]"));
        CollectionAssert.AreEqual(new[] { "Delete:global:Items[0]:0:before", "Delete:local:Items[0]:0:before", "Delete:local:Items[0]:0:after", "Delete:global:Items[0]:0:after" }, log.Entries);
        log.Entries.Clear();
        Assert.AreEqual(EventStatus.Consumed, (await entity.SendAsync(new AppendField<int> { Name = "Items", Value = 6 })).Status);
        Assert.IsTrue(log.Entries.First().StartsWith("Insert:global:Items[1]:6"));
        log.Entries.Clear();
        Assert.IsTrue(await entity.TryDeleteFieldAsync("Details.Optional"));
        CollectionAssert.AreEqual(new[] { "delete:global:Details.Optional:before", "delete:local:Details.Optional:before", "delete:local:Details.Optional:after", "delete:global:Details.Optional:after" }, log.Entries);
        log.Entries.Clear();
        Assert.IsTrue(await entity.TryDeleteFieldAsync("Name"));
        Assert.IsTrue(log.Entries.First().StartsWith("delete:global:Name"));
        log.Entries.Clear();
        Assert.IsTrue(await entity.TryDeleteFieldAsync("Details.Numbers['one']"));
        Assert.IsTrue(log.Entries.First().StartsWith("Delete:global:Details.Numbers['one']:0"));
        log.Entries.Clear();
        Assert.IsFalse(await entity.TryDeleteFieldAsync("Required"));
        Assert.IsFalse(await entity.TrySetAsync("Protected[0]", 9));
        Assert.IsFalse(await entity.TryDeleteFieldAsync("Items[99]"));
        Assert.IsTrue(await entity.TryMutateAsync(new ObservabilityChange(10)));
        Assert.AreEqual(0, log.Entries.Count);
    }

    [TestMethod]
    public async Task ObserverViolationsAndQueryFailuresFailWithoutChangingState()
    {
        var entity = Locate();
        Assert.IsTrue((await entity.TryQueryAsync<ObservabilityCount, int>(new(0))).Success);
        log.Violation = "collection-missing";
        Assert.IsFalse(await entity.TrySetAsync("Items[0]", 7));
        Assert.AreEqual(1, (await entity.TryGetAsync<int>("Items[0]")).FieldValue);
        log.Violation = "collection-swallow";
        Assert.IsFalse(await entity.TrySetAsync("Items[0]", -1));
        Assert.AreEqual(1, (await entity.TryGetAsync<int>("Items[0]")).FieldValue);
        log.Violation = "delete-missing";
        Assert.IsFalse(await entity.TryDeleteFieldAsync("Name"));
        log.Violation = "delete-double";
        Assert.IsFalse(await entity.TryDeleteFieldAsync("Name"));
        Assert.AreEqual("initial", (await entity.TryGetAsync<string>("Name")).FieldValue);
        log.Violation = "query-missing";
        Assert.IsFalse((await entity.TryQueryAsync<ObservabilityCount, int>(new(0))).Success);
        log.Violation = "query-double";
        Assert.IsFalse((await entity.TryQueryAsync<ObservabilityCount, int>(new(0))).Success);
        log.Violation = "query-swallow";
        Assert.IsFalse((await entity.TryQueryAsync<ObservabilityFailure, int>(new())).Success);
        log.Violation = null;
        Assert.IsTrue((await entity.TryQueryAsync<ObservabilityCount, int>(new(0))).Success);
    }
}
