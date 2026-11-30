using System.Reflection;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.DependencyInjection;
using StateMachine.IntegrationTests.Utils;
using Stateflows.Common.Utilities;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Registration.Interfaces;

namespace Entity.IntegrationTests.Tests;

public interface IStructuredContact
{
    [Field(FieldAccess.Get | FieldAccess.Set)]
    string Name { get; set; }

    [Field(FieldAccess.Get)]
    int NameLength => Name.Length;
}

public sealed class ConcreteContact : IStructuredContact
{
    public string Name { get; set; } = "";
}

public interface IBuilderStructuredDetails
{
    string City { get; set; }
}

public interface IBuilderStructuredPerson
{
    string Name { get; set; }
    IBuilderStructuredDetails Details { get; set; }
    IList<int> Scores { get; }
    string Unregistered { get; set; }
}

public record UpdateBuilderStructured(string Name);
public record AddConcreteContact;
public record AddConcreteDictionaryContact;

public interface IBuilderStructuredEntity
{
    IBuilderStructuredPerson Person { get; set; }
}

public interface IOrdinaryPolymorphicValue
{
    string Text { get; set; }
}

public sealed class OrdinaryPolymorphicValue : IOrdinaryPolymorphicValue
{
    public string Text { get; set; } = "";
}

public sealed class OrdinaryPolymorphicHolder
{
    public IOrdinaryPolymorphicValue Value { get; set; } = null!;
}

public record RenameStructuredContact(string Name);
public record StructuredWriteQuery : IQuery<int>;
public record RenameStructuredListContact(string Name);
public record RenameStructuredDictionaryContact(string Name);
public record StructuredContactSnapshot(string Name, int TotalLength);

public interface IStructuredEntity
{
    [StructuredField]
    IStructuredContact Contact { get; }

    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update)]
    IList<IStructuredContact> Contacts { get; }

    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update)]
    IDictionary<string, IStructuredContact> ContactsByName { get; }

    [Field]
    int TotalLength => Contact.NameLength + Contacts[0].NameLength + ContactsByName["one"].NameLength;

    [Projection]
    StructuredContactSnapshot Snapshot => new(Contact.Name, TotalLength);

    [Mutation]
    void Rename(RenameStructuredContact update) => Contact.Name = update.Name;

    [Mutation]
    void RenameList(RenameStructuredListContact update) => Contacts[0].Name = update.Name;

    [Mutation]
    void RenameDictionary(RenameStructuredDictionaryContact update) => ContactsByName["one"].Name = update.Name;

    [Mutation]
    void AddConcrete(AddConcreteContact update) => Contacts.Add(new ConcreteContact { Name = "invalid" });

    [Mutation]
    void AddConcreteDictionary(AddConcreteDictionaryContact update) => ContactsByName["invalid"] = new ConcreteContact();

    [Query]
    int InvalidReadOnlyWrite(StructuredWriteQuery query)
    {
        Contact.Name = "changed";
        return Contact.NameLength;
    }
}

public interface IInvalidStructuredProjection
{
    [Projection] string Snapshot => "";
}

public interface IInvalidStructuredMutation
{
    [Mutation] void Update(int value) { }
}

public interface IInvalidStructuredQuery
{
    [Field] int Value { get; set; }
    [Query] int Query(int value) => value;
}

public interface IInvalidStructuredCollection
{
    [Field] List<int> Items { get; set; }
}

public interface IInvalidStructuredEntity<T>
{
    [Field] T Value { get; set; }
}

public interface IWritableStructuredEntity
{
    [StructuredField] IStructuredContact Contact { get; set; }
}

public interface IIncorrectStructuredAttributeEntity
{
    [StructuredField] int Value { get; set; }
}

public interface IIncorrectFieldAttributeEntity
{
    [Field] IStructuredContact Contact { get; }
}

public interface IIncorrectMarkerInterfaceField
{
    [Field] IDisposable Value { get; set; }
}

public interface IStructuredEntityWithWriteAccess
{
    [Field(FieldAccess.Get | FieldAccess.Set)] IStructuredContact Contact { get; }
}

public interface IConcreteStructuredEntity
{
    [Field] ConcreteContact Contact { get; set; }
}

public interface IStructuredPerson
{
    [Field(FieldAccess.Get), DefaultValue(7)] int Age { get; set; }
    [Field(FieldAccess.Get | FieldAccess.Set)] string Name { get; set; }
    [StructuredField(FieldAccess.Get | FieldAccess.Set)] IStructuredContact Contact { get; set; }
    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update)] IList<int> Scores { get; }
    [Field(FieldAccess.Get)] int Score => Scores.Sum();
}

public interface IStructuredTree
{
    [Field(FieldAccess.Get)] string Name { get; set; }
    [CollectionField(CollectionFieldAccess.Get)] IList<IStructuredTree> Children { get; }
}

public interface IRecursiveStructured
{
    [Field(FieldAccess.Get)] string Name { get; set; }
    [StructuredField(FieldAccess.Get)] IRecursiveStructured Child { get; }
    [CollectionField(CollectionFieldAccess.Get)] IList<int> Items { get; }
}

public interface IStructuredConcreteElements
{
    [CollectionField] IList<List<int>> Items { get; }
}

public record SetRecursiveName(string Name);
public record ReadRecursive(bool ChangeItems) : IQuery<int>;
public record RecursiveSnapshot(string Name);

public interface IRecursiveEntity
{
    [StructuredField(FieldAccess.Get)] IRecursiveStructured Root { get; }
    [Projection] RecursiveSnapshot Snapshot => new(Root.Child.Child.Name ?? "");
    [Mutation] void Update(SetRecursiveName update) => Root.Child.Child.Name = update.Name;
    [Query] int Read(ReadRecursive query)
    {
        var child = Root.Child.Child.Child;
        if (query.ChangeItems)
            child.Items.Add(1);
        return child.Items.Count;
    }
}

public interface IDerivedStructuredPerson : IStructuredPerson
{
    [Field] string Surname { get; set; }
}

public record UpdateAutomaticValues(string Name, int Score);
public record AutomaticSnapshot(string Name, string Contact, int Total);

public interface IPathContact
{
    [Field(FieldAccess.Get | FieldAccess.Set), Required, StringLength(12)]
    string Street { get; set; }
    [Field(FieldAccess.Get)] string ReadOnly { get; set; }
    [Field] string Hidden { get; set; }
}

public interface IPathPerson
{
    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update | CollectionFieldAccess.Delete)]
    IDictionary<string, IPathContact> Contacts { get; }
}

public record PathSnapshot(string Street, int Total);

public interface IPathEntity
{
    [StructuredField(FieldAccess.Get | FieldAccess.Set)] IPathContact Contact { get; set; }
    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update)] IList<int> Invoices { get; }
    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update)] IDictionary<string, int> Items { get; }
    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update)] IList<IPathPerson> Persons { get; }
    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update)] IDictionary<int, string> Numbers { get; }
    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update)] IDictionary<bool, string> Flags { get; }
    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update)] IDictionary<Guid, string> Identifiers { get; }
    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update)] IDictionary<double, string> Decimals { get; }
    [Field] int Total => Invoices.Contains(-2) ? throw new InvalidOperationException("computed failure") : Invoices.Sum() + Items.Values.Sum();
    [Projection] PathSnapshot Snapshot => new(Contact.Street, Total);
}

public sealed class PathObserver(List<(Type Template, Type Value, string Name)> writes) : IEntityObserver
{
    public async Task OnFieldSetAsync<TTemplate, TField>(IFieldSetObservationContext<TTemplate, TField> context, Func<Task> next)
    {
        writes.Add((typeof(TTemplate), typeof(TField), context.FieldName));
        await next();
    }

    public Task OnMutationAsync<TTemplate, TMutation>(IMutationObservationContext<TTemplate, TMutation> context, Func<Task> next) => next();
    public Task OnComputedFieldAsync<TTemplate, TField>(IComputedFieldObservationContext<TTemplate> context, Func<Task<TField>> next) => next();
    public Task OnProjectionAsync<TTemplate, TProjection>(IProjectionObservationContext<TTemplate> context, Func<Task<TProjection>> next) => next();
}

public interface IAutomaticStructuredEntity
{
    [StructuredField(FieldAccess.Get)] IStructuredPerson Person { get; }
    [CollectionField(CollectionFieldAccess.Get)] IList<IStructuredPerson> People { get; }
    [CollectionField(CollectionFieldAccess.Get)] IDictionary<string, IStructuredPerson> Index { get; }
    [StructuredField(FieldAccess.Get)] IStructuredTree Tree { get; }
    [Field] int Total => Person.Score + People[0].Score + Index["x"].Score;
    [Projection] AutomaticSnapshot Snapshot => new(Person.Name, Person.Contact.Name, Total);
    [Projection] IStructuredPerson PersonProjection => Person;
    [Mutation]
    void Update(UpdateAutomaticValues update)
    {
        Person.Contact.Name = update.Name;
        Person.Scores.Add(update.Score);
        People[0].Scores.Add(update.Score);
        Index["x"].Scores.Add(update.Score);
    }
}

[TestClass]
public class StructuredFields : StateflowsTestClass
{
    private readonly List<(Type Template, Type Value, string Name)> observedWrites = [];

    [TestInitialize]
    public override void Initialize() => base.Initialize();

    [TestCleanup]
    public override void Cleanup() => base.Cleanup();

    protected override void InitializeStateflows(IStateflowsBuilder builder)
        => builder.AddEntities(entities => entities
            .AddEntity<IStructuredEntity>("structured", entity => entity
                .AddDefaultInitializer(context =>
                {
                    context.Entity.Contact.Name = "a";
                    var listContact = EntityValue.Create<IStructuredContact>();
                    listContact.Name = "b";
                    context.Entity.Contacts.Add(listContact);
                    var dictionaryContact = EntityValue.Create<IStructuredContact>();
                    dictionaryContact.Name = "c";
                    context.Entity.ContactsByName.Add("one", dictionaryContact);
                }))
            .AddEntity<IRecursiveEntity>("recursive")
            .AddEntity<IPathEntity>("paths", entity => entity
                .AddObserver((services, context) => new PathObserver(observedWrites))
                .AddDefaultInitializer(context =>
                {
                    context.Entity.Contact.Street = "initial";
                    context.Entity.Contact.ReadOnly = "readonly";
                    context.Entity.Invoices.Add(2);
                    context.Entity.Items.Add("O'Neil\\street", 3);
                    context.Entity.Numbers.Add(-3, "number");
                    context.Entity.Flags.Add(true, "boolean");
                    context.Entity.Identifiers.Add(Guid.Parse("00000000-0000-0000-0000-000000000001"), "guid");
                    context.Entity.Decimals.Add(1e100, "large");
                    var person = EntityValue.Create<IPathPerson>();
                    var contact = EntityValue.Create<IPathContact>();
                    contact.Street = "nested";
                    person.Contacts.Add("default", contact);
                    context.Entity.Persons.Add(person);
                }))
            .AddEntity<IBuilderStructuredEntity>("builderStructured", entity => entity
                .AddStructuredField(template => template.Person, field => field
                    .SetAccess(FieldAccess.Get | FieldAccess.Set)
                    .AddField(person => person.Name, field => field.SetAccess(FieldAccess.Get | FieldAccess.Set))
                    .AddCollectionField(person => person.Scores, field => field.SetAccess(CollectionFieldAccess.Get | CollectionFieldAccess.Insert))
                    .AddStructuredField(person => person.Details, details => details.SetAccess(FieldAccess.Get).AddField(detail => detail.City, field => field.SetAccess(FieldAccess.Get))))
                .AddProjection<IBuilderStructuredPerson>(entity => entity.Person)
                .AddMutation<UpdateBuilderStructured>(context =>
                {
                    context.Entity.Person.Name = context.MutationEvent.Name;
                    context.Entity.Person.Details.City = "Paris";
                    context.Entity.Person.Scores.Add(7);
                }))
            .AddEntity<IAutomaticStructuredEntity>("automatic", entity => entity
                .AddDefaultInitializer(context =>
                {
                    context.Entity.Person.Name = "person";
                    context.Entity.Person.Contact.Name = "contact";
                    var item = EntityValue.Create<IStructuredPerson>();
                    item.Name = "list";
                    item.Contact.Name = "list contact";
                    context.Entity.People.Add(item);
                    var indexed = EntityValue.Create<IStructuredPerson>();
                    indexed.Name = "index";
                    indexed.Contact.Name = "index contact";
                    context.Entity.Index.Add("x", indexed);
                    context.Entity.Tree.Name = "root";
                    var child = EntityValue.Create<IStructuredTree>();
                    child.Name = "child";
                    context.Entity.Tree.Children.Add(child);
                })));

    [TestMethod]
    public void FactoryValuesSerializeWithoutGeneratedTypeNames()
    {
        var person = EntityValue.Create<IStructuredPerson>();
        person.Name = "person";
        person.Contact.Name = "contact";
        person.Scores.Add(5);

        var serialized = StateflowsJsonConverter.SerializePolymorphicObject(person);
        Assert.IsFalse(serialized.Contains("generatedProxy", StringComparison.OrdinalIgnoreCase));
        var copy = StateflowsJsonConverter.DeserializeObject<IStructuredPerson>(serialized);
        Assert.AreEqual("contact", copy.Contact.Name);
        Assert.AreEqual(5, copy.Score);
        Assert.IsInstanceOfType<IStructuredPerson>(StateflowsJsonConverter.DeserializeObject(serialized));
        Assert.IsInstanceOfType<IStructuredPerson>(StateflowsJsonConverter.DeserializeObject<object>(serialized));
        var clone = StateflowsJsonConverter.Clone(person);
        Assert.AreEqual("contact", clone.Contact.Name);
        clone.Contact.Name = "clone";
        Assert.AreEqual("contact", person.Contact.Name);

        var plain = StateflowsJsonConverter.SerializeObject(person, useCamelCase: true);
        StringAssert.Contains(plain, "\"name\":\"person\"");
        StringAssert.Contains(plain, "\"contact\":");
        Assert.IsFalse(plain.Contains("interfaceType", StringComparison.OrdinalIgnoreCase));
        var plainCopy = StateflowsJsonConverter.DeserializeObject<IStructuredPerson>(plain);
        Assert.AreEqual("contact", plainCopy.Contact.Name);
        Assert.AreEqual(5, plainCopy.Score);

        var ordinary = StateflowsJsonConverter.Clone(new OrdinaryPolymorphicHolder
        {
            Value = new OrdinaryPolymorphicValue { Text = "unchanged" }
        });
        Assert.IsInstanceOfType<OrdinaryPolymorphicValue>(ordinary.Value);
        Assert.AreEqual("unchanged", ordinary.Value.Text);
    }

    [TestMethod]
    public void RecursiveValuesAreLazyAndRoundTrip()
    {
        var value = EntityValue.Create<IRecursiveStructured>();
        Assert.IsNotNull(value.Child.Child);
        var plain = StateflowsJsonConverter.SerializeObject(value);
        StringAssert.Contains(plain, "\"Child\":null");
        value.Child.Child.Name = "grandchild";
        var copy = StateflowsJsonConverter.Clone(value);
        Assert.AreEqual("grandchild", copy.Child.Child.Name);
        Assert.IsNotNull(copy.Child.Child.Child);

        var collection = EntityValue.Create<IStructuredConcreteElements>();
        collection.Items.Add([1, 2]);
        CollectionAssert.AreEqual(new[] { 1, 2 }, StateflowsJsonConverter.Clone(collection).Items[0]);
    }

    [TestMethod]
    public async Task RecursiveValuesTrackChangesAndReadOnlyAccess()
    {
        Assert.IsTrue(ServiceProvider.GetRequiredService<IEntityLocator>()
            .TryLocateEntity(new EntityClass("recursive").ToId("x"), out var entity));
        Assert.AreEqual("", (await entity.TryGetProjectionAsync<RecursiveSnapshot>()).Projection.Name);
        var read = await entity.TryQueryAsync<ReadRecursive, int>(new(false));
        Assert.IsTrue(read.Success);
        Assert.AreEqual(0, read.Result);
        Assert.IsFalse((await entity.TryQueryAsync<ReadRecursive, int>(new(true))).Success);
        Assert.IsTrue(await entity.TryMutateAsync(new SetRecursiveName("updated")));
        Assert.AreEqual("updated", (await entity.TryGetProjectionAsync<RecursiveSnapshot>()).Projection.Name);
        Assert.IsTrue((await entity.TryGetAsync<IRecursiveStructured>("Root")).Success);
        Assert.AreEqual("updated", (await entity.TryGetAsync<string>("Root.Child.Child.Name")).FieldValue);
        Assert.AreEqual(0, (await entity.TryGetAsync<IList<int>>("Root.Child.Child.Child.Items")).FieldValue.Count);
    }

    [TestMethod]
    public async Task AutomaticallyInitializedValuesAndFactoryValuesSurviveRequests()
    {
        Assert.IsTrue(ServiceProvider.GetRequiredService<IEntityLocator>()
            .TryLocateEntity(new EntityClass("automatic").ToId("x"), out var entity));
        var initial = await entity.TryGetProjectionAsync<AutomaticSnapshot>();
        Assert.IsTrue(initial.Success);
        Assert.AreEqual(new AutomaticSnapshot("person", "contact", 0), initial.Projection);

        Assert.IsTrue(await entity.TryMutateAsync(new UpdateAutomaticValues("changed", 3)));
        var changed = await entity.TryGetProjectionAsync<AutomaticSnapshot>();
        Assert.IsTrue(changed.Success);
        Assert.AreEqual(new AutomaticSnapshot("person", "changed", 9), changed.Projection);
        var projectedPerson = await entity.TryGetProjectionAsync<IStructuredPerson>();
        Assert.IsTrue(projectedPerson.Success);
        Assert.AreEqual("changed", projectedPerson.Projection.Contact.Name);

        Assert.IsTrue((await entity.TryGetAsync<IStructuredPerson>("Person")).Success);
        Assert.AreEqual(7, (await entity.TryGetAsync<int>("Person.Age")).FieldValue);
        Assert.AreEqual("changed", (await entity.TryGetAsync<string>("Person.Contact.Name")).FieldValue);
        Assert.AreEqual(3, (await entity.TryGetAsync<int>("Person.Score")).FieldValue);
        var people = await entity.TryGetAsync<IList<IStructuredPerson>>("People");
        Assert.IsTrue(people.Success);
        Assert.AreEqual(3, people.FieldValue[0].Score);
        Assert.AreEqual("child", (await entity.TryGetAsync<string>("Tree.Children[0].Name")).FieldValue);

        var replacement = EntityValue.Create<IDerivedStructuredPerson>();
        replacement.Name = "replacement";
        replacement.Surname = "family";
        replacement.Contact.Name = "new contact";
        replacement.Scores.Add(2);
        Assert.IsFalse(await entity.TrySetAsync<IStructuredPerson>("Person", replacement));
    }

    [TestMethod]
    public async Task StructuredValueChangesRefreshDependentProjectionsAndRejectConcreteValues()
    {
        Assert.IsTrue(ServiceProvider.GetRequiredService<IEntityLocator>()
            .TryLocateEntity(new EntityClass("structured").ToId("x"), out var entity));
        Assert.AreEqual(new StructuredContactSnapshot("a", 3),
            (await entity.TryGetProjectionAsync<StructuredContactSnapshot>()).Projection);
        Assert.IsTrue(await entity.TryMutateAsync(new RenameStructuredContact("alice")));
        Assert.AreEqual(new StructuredContactSnapshot("alice", 7),
            (await entity.TryGetProjectionAsync<StructuredContactSnapshot>()).Projection);
        Assert.IsTrue(await entity.TryMutateAsync(new RenameStructuredListContact("bob")));
        Assert.AreEqual(new StructuredContactSnapshot("alice", 9),
            (await entity.TryGetProjectionAsync<StructuredContactSnapshot>()).Projection);
        Assert.IsTrue(await entity.TryMutateAsync(new RenameStructuredDictionaryContact("bob")));
        Assert.AreEqual(new StructuredContactSnapshot("alice", 11),
            (await entity.TryGetProjectionAsync<StructuredContactSnapshot>()).Projection);
        Assert.IsFalse((await entity.TryQueryAsync<StructuredWriteQuery, int>(new())).Success);
        Assert.IsFalse(await entity.TryMutateAsync(new AddConcreteContact()));
        Assert.IsFalse(await entity.TryMutateAsync(new AddConcreteDictionaryContact()));
        Assert.IsFalse(await entity.TrySetAsync<IList<IStructuredContact>>("Contacts", [new ConcreteContact()]));
        Assert.IsFalse(await entity.TrySetAsync<IDictionary<string, IStructuredContact>>(
            "ContactsByName", new Dictionary<string, IStructuredContact> { ["bad"] = new ConcreteContact() }));
        Assert.AreEqual(new StructuredContactSnapshot("alice", 11),
            (await entity.TryGetProjectionAsync<StructuredContactSnapshot>()).Projection);
    }

    [TestMethod]
    public async Task BuilderStructuredFieldsWorkWithoutAttributes()
    {
        Assert.IsTrue(ServiceProvider.GetRequiredService<IEntityLocator>()
            .TryLocateEntity(new EntityClass("builderStructured").ToId("x"), out var entity));
        Assert.IsTrue(await entity.TryMutateAsync(new UpdateBuilderStructured("builder")));
        var result = await entity.TryGetProjectionAsync<IBuilderStructuredPerson>();
        Assert.IsTrue(result.Success);
        Assert.AreEqual("builder", (await entity.TryGetAsync<string>("Person.Name")).FieldValue);
        Assert.AreEqual("Paris", (await entity.TryGetAsync<string>("Person.Details.City")).FieldValue);
        Assert.AreEqual(7, (await entity.TryGetAsync<int>("Person.Scores[0]")).FieldValue);
        Assert.IsTrue(await entity.TrySetAsync("Person.Scores[1]", 8));
        Assert.AreEqual(8, (await entity.TryGetAsync<int>("Person.Scores[1]")).FieldValue);
        Assert.IsFalse(await entity.TrySetAsync("Person.Scores[0]", 8));
        Assert.IsFalse(await entity.TrySetAsync("Person.Scores", (IList<int>)new List<int>()));
        Assert.IsTrue(await entity.TrySetAsync("Person.Name", "edited"));
        Assert.IsFalse(await entity.TrySetAsync("Person.Details.City", "London"));
        Assert.IsFalse(await entity.TrySetAsync("Person", result.Projection));
        var copy = StateflowsJsonConverter.Clone(result.Projection);
        Assert.AreEqual("Paris", copy.Details.City);
        Assert.Throws<InvalidOperationException>(() => copy.Unregistered = "not configured");
    }

    [TestMethod]
    public async Task FieldPathsReadWriteAndRefreshDependentProjections()
    {
        Assert.IsTrue(ServiceProvider.GetRequiredService<IEntityLocator>()
            .TryLocateEntity(new EntityClass("paths").ToId("x"), out var entity));

        Assert.AreEqual("initial", (await entity.TryGetAsync<string>("Contact.Street")).FieldValue);
        Assert.AreEqual(2, (await entity.TryGetAsync<int>("Invoices[0]")).FieldValue);
        Assert.AreEqual(3, (await entity.TryGetAsync<int>(@"Items['O\'Neil\\street']")).FieldValue);
        Assert.AreEqual("nested", (await entity.TryGetAsync<string>("Persons[0].Contacts['default'].Street")).FieldValue);
        Assert.AreEqual("number", (await entity.TryGetAsync<string>("Numbers[-3]")).FieldValue);
        Assert.AreEqual("boolean", (await entity.TryGetAsync<string>("Flags[true]")).FieldValue);
        Assert.AreEqual("guid", (await entity.TryGetAsync<string>("Identifiers['00000000-0000-0000-0000-000000000001']")).FieldValue);
        Assert.AreEqual("large", (await entity.TryGetAsync<string>("Decimals[1e100]")).FieldValue);

        Assert.IsTrue(await entity.TrySetAsync("Contact.Street", "changed"));
        Assert.IsTrue(await entity.TrySetAsync("Invoices[0]", 7));
        Assert.IsTrue(await entity.TrySetAsync(@"Items['O\'Neil\\street']", 4));
        Assert.IsTrue(await entity.TrySetAsync("Persons[0].Contacts['default'].Street", "office"));
        CollectionAssert.Contains(observedWrites, (typeof(IPathEntity), typeof(string), "Persons[0].Contacts['default'].Street"));
        CollectionAssert.Contains(observedWrites, (typeof(IPathEntity), typeof(int), "Invoices[0]"));
        Assert.AreEqual("office", (await entity.TryGetAsync<string>("Persons[0].Contacts['default'].Street")).FieldValue);
        Assert.AreEqual(new PathSnapshot("changed", 11), (await entity.TryGetProjectionAsync<PathSnapshot>()).Projection);
        Assert.IsTrue((await entity.TryGetAsync<IList<IPathPerson>>("Persons")).Success);
        var replacement = EntityValue.Create<IPathPerson>();
        var replacementContact = EntityValue.Create<IPathContact>();
        replacementContact.Street = "replacement";
        replacement.Contacts.Add("default", replacementContact);
        Assert.IsFalse(await entity.TrySetAsync("Persons[0]", replacement));
        Assert.AreEqual("office", (await entity.TryGetAsync<string>("Persons[0].Contacts['default'].Street")).FieldValue);
        Assert.IsFalse(await entity.TrySetAsync("Persons[1]", replacement));
        Assert.IsFalse(await entity.TrySetAsync("Invoices", (IList<int>)new List<int> { 9 }));
        Assert.IsTrue(await entity.TrySetAsync("Invoices[0]", 9));
        Assert.AreEqual(new PathSnapshot("changed", 13), (await entity.TryGetProjectionAsync<PathSnapshot>()).Projection);
    }

    [TestMethod]
    public async Task FieldPathsEnforceAccessTypesValidationAndExistingEntries()
    {
        Assert.IsTrue(ServiceProvider.GetRequiredService<IEntityLocator>()
            .TryLocateEntity(new EntityClass("paths").ToId("invalid"), out var entity));
        Assert.IsTrue((await entity.TryGetAsync<IPathContact>("Contact")).Success);
        Assert.IsTrue((await entity.TryGetAsync<IPathPerson>("Persons[0]")).Success);
        Assert.IsTrue((await entity.TryGetAsync<IDictionary<string, IPathContact>>("Persons[0].Contacts")).Success);
        Assert.IsFalse((await entity.TryGetAsync<string>("Contact.Hidden")).Success);
        Assert.IsFalse(await entity.TrySetAsync("Contact.ReadOnly", "no"));
        Assert.IsFalse(await entity.TrySetAsync("Contact.Hidden", "no"));
        Assert.IsFalse((await entity.TryGetAsync<int>("Contact.Street")).Success);
        Assert.IsFalse(await entity.TrySetAsync("Contact.Street", 123));
        Assert.IsFalse(await entity.TrySetAsync("Invoices[2]", 1));
        foreach (var path in new[] { "Contact..Street", "Contact.Street.", "Invoices[-1]", "Invoices[1]",
            "Items['missing']", "Items[3]", "Items['unterminated]", @"Items['bad\q']", "Flags['true']",
            "Numbers['-3']", "Persons[0].Contacts['missing'].Street" })
        {
            Assert.IsFalse((await entity.TryGetAsync<string>(path)).Success, path);
            Assert.IsFalse(await entity.TrySetAsync(path, "no"), path);
        }
        var invalid = await entity.SendAsync(new FieldState<string> { Name = "Contact.Street", Value = "" });
        Assert.AreEqual(Stateflows.Common.EventStatus.Invalid, invalid.Status);
        Assert.AreEqual("initial", (await entity.TryGetAsync<string>("Contact.Street")).FieldValue);
        Assert.AreEqual(new PathSnapshot("initial", 5), (await entity.TryGetProjectionAsync<PathSnapshot>()).Projection);
        Assert.IsFalse(await entity.TrySetAsync("Invoices[0]", -2));
        Assert.AreEqual(2, (await entity.TryGetAsync<int>("Invoices[0]")).FieldValue);
        Assert.AreEqual(new PathSnapshot("initial", 5), (await entity.TryGetProjectionAsync<PathSnapshot>()).Projection);
    }

    [TestMethod]
    public void InvalidStructuredMembersAreRejected()
    {
        Assert.Throws<InvalidOperationException>(() => EntityValue.Create<IInvalidStructuredQuery>());
        EntitiesBuildAction[] invalid =
        [
            entities => entities.AddEntity<IInvalidStructuredEntity<IInvalidStructuredProjection>>("bad"),
            entities => entities.AddEntity<IInvalidStructuredEntity<IInvalidStructuredMutation>>("bad"),
            entities => entities.AddEntity<IInvalidStructuredEntity<IInvalidStructuredQuery>>("bad"),
            entities => entities.AddEntity<IInvalidStructuredEntity<IList<IInvalidStructuredCollection>>>("bad"),
            entities => entities.AddEntity<IInvalidStructuredEntity<IDictionary<string, IInvalidStructuredQuery>>>("bad"),
            entities => entities.AddEntity<IInvalidStructuredEntity<IList<List<IInvalidStructuredQuery>>>>("bad"),
            entities => entities.AddEntity<IInvalidStructuredEntity<IDictionary<IStructuredContact, int>>>("bad"),
            entities => entities.AddEntity<IInvalidStructuredEntity<IList<Dictionary<IStructuredContact, int>>>>("bad"),
            entities => entities.AddEntity<IIncorrectStructuredAttributeEntity>("bad"),
            entities => entities.AddEntity<IIncorrectFieldAttributeEntity>("bad"),
            entities => entities.AddEntity<IIncorrectMarkerInterfaceField>("bad"),
            entities => entities.AddEntity<IStructuredEntityWithWriteAccess>("bad"),
            entities => entities.AddEntity<IConcreteStructuredEntity>("bad"),
            entities => entities.AddEntity<IInvalidStructuredEntity<IList<ConcreteContact>>>("bad"),
            entities => entities.AddEntity<IBuilderStructuredEntity>("bad", entity => entity.AddField(template => template.Person)),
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
