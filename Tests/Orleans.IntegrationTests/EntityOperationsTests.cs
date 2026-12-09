using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Stateflows;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using Stateflows.Entities;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Enums;
using Stateflows.StateMachines;

namespace Orleans.IntegrationTests;

public sealed partial class BehaviorNotificationTests
{
    [TestMethod]
    public async Task StructuredFieldChangesSurviveOrleansRequests()
    {
        var ports = GetFreeTcpPorts(2);
        var cluster = Guid.NewGuid().ToString("N");
        using var host = Host.CreateDefaultBuilder()
            .ConfigureServices(services => services.AddStateflows(builder => builder
                .AddEntities(entities => entities.AddEntity<IStructuredContactEntity>("structured-contact", entity => entity
                    .AddDefaultInitializer(context =>
                    {
                        context.Entity.Contact.Name = "initial";
                        context.Entity.Note = "initial note";
                        var contact = EntityValue.Create<IListContact>();
                        contact.Name = "list";
                        context.Entity.Contacts.Add(contact);
                    })))))
            .ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Error))
            .UseOrleans(silo => silo
                .UseLocalhostClustering(ports[0], ports[1], clusterId: cluster, serviceId: cluster)
                .AddMemoryGrainStorageAsDefault()
                .UseInMemoryReminderService()
                .AddStateflowsRuntime())
            .Build();

        await host.StartAsync();
        try
        {
            using var entity = host.Services.GetRequiredService<IBehaviorFactory>()
                .CreateBehavior(new EntityId("structured-contact", "one"));
            var before = await entity.RequestAsync(new ProjectionRequest<StructuredContactProjection>());
            Assert.AreEqual("initial", before.Response.Name);
            Assert.AreEqual(EventStatus.Consumed, (await entity.SendAsync(new RenameStructuredContact("updated"))).Status);
            var after = await entity.RequestAsync(new ProjectionRequest<StructuredContactProjection>());
            Assert.AreEqual(EventStatus.Consumed, after.Status);
            Assert.AreEqual("updated", after.Response.Name);
            Assert.AreEqual(7, after.Response.NameLength);
            Assert.AreEqual("updated", after.Response.ListName);

            var read = await entity.RequestAsync(new FieldStateRequest<IStructuredContact> { Name = "Contact" });
            Assert.AreEqual(EventStatus.Consumed, read.Status);
            Assert.AreEqual("updated", read.Response.Value.Name);
            var child = await entity.RequestAsync(new FieldStateRequest<string> { Name = "Contact.Name" });
            Assert.AreEqual(EventStatus.Consumed, child.Status);
            Assert.AreEqual("updated", child.Response.Value);
            Assert.AreEqual(EventStatus.Consumed,
                (await entity.SendAsync(new FieldState<string> { Name = "Contact.Name", Value = "path update" })).Status);
            Assert.AreEqual("path update",
                (await entity.RequestAsync(new ProjectionRequest<StructuredContactProjection>())).Response.Name);
            Assert.AreEqual(EventStatus.Consumed,
                (await entity.SendAsync(new FieldState<string> { Name = "Contact.Name", Value = "updated" })).Status);
            var list = await entity.RequestAsync(new FieldStateRequest<IList<IListContact>> { Name = "Contacts" });
            Assert.AreEqual(EventStatus.Consumed, list.Status);
            Assert.AreEqual("updated", list.Response.Value[0].Name);
            var listChild = await entity.RequestAsync(new FieldStateRequest<string> { Name = "Contacts[0].Name" });
            Assert.AreEqual(EventStatus.Consumed, listChild.Status);
            Assert.AreEqual("updated", listChild.Response.Value);
            var inserted = EntityValue.Create<IListContact>();
            inserted.Name = "inserted";
            Assert.AreEqual(EventStatus.Consumed,
                (await entity.SendAsync(new FieldState<IListContact> { Name = "Contacts[1]", Value = inserted })).Status);
            Assert.AreEqual("inserted",
                (await entity.RequestAsync(new FieldStateRequest<string> { Name = "Contacts[1].Name" })).Response.Value);
            Assert.AreEqual(EventStatus.Consumed, (await entity.SendAsync(new DeleteField { Name = "Contacts[1]" })).Status);
            Assert.AreEqual(1, (await entity.RequestAsync(new FieldStateRequest<IList<IListContact>> { Name = "Contacts" })).Response.Value.Count);
            Assert.AreEqual(EventStatus.Consumed, (await entity.SendAsync(new DeleteField { Name = "Note" })).Status);
            var note = await entity.RequestAsync(new FieldStateRequest<string?> { Name = "Note" });
            Assert.AreEqual(EventStatus.Consumed, note.Status);
            Assert.IsNull(note.Response.Value);
            var projection = await entity.RequestAsync(new ProjectionRequest<IStructuredContact>());
            Assert.AreEqual(EventStatus.Consumed, projection.Status);
            Assert.AreEqual("updated", projection.Response.Name);
            var recursive = await entity.RequestAsync(new FieldStateRequest<string> { Name = "Recursive.Child.Child.Name" });
            Assert.AreEqual(EventStatus.Consumed, recursive.Status);
            Assert.AreEqual("updated", recursive.Response.Value);

            var replacement = EntityValue.Create<IStructuredContact>();
            replacement.Name = "replacement";
            var write = await entity.SendAsync(new FieldState<IStructuredContact> { Name = "Contact", Value = replacement });
            Assert.AreEqual(EventStatus.Rejected, write.Status);
            var replaced = await entity.RequestAsync(new ProjectionRequest<StructuredContactProjection>());
            Assert.AreEqual("updated", replaced.Response.Name);
            Assert.AreEqual(7, replaced.Response.NameLength);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    public interface IStructuredContact
    {
        [Field(FieldAccess.Get | FieldAccess.Set)] string Name { get; set; }
        [Field] int NameLength => Name.Length;
    }

    public interface IListContact
    {
        [Field(FieldAccess.Get | FieldAccess.Set)] string Name { get; set; }
    }

    public interface IStructuredContactEntity
    {
        [StructuredField(FieldAccess.Get | FieldAccess.Set)] IStructuredContact Contact { get; set; }
        [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update | CollectionFieldAccess.Delete)] IList<IListContact> Contacts { get; }
        [Field(FieldAccess.Get | FieldAccess.Delete)] string? Note { get; set; }
        [StructuredField(FieldAccess.Get)] IRecursiveContact Recursive { get; }
        [Field] int NameLength => Contact.NameLength;
        [Projection] StructuredContactProjection Snapshot => new(Contact.Name, NameLength, Contacts[0].Name);
        [Projection] IStructuredContact ContactProjection => Contact;
        [Mutation] void Rename(RenameStructuredContact update)
        {
            Contact.Name = update.Name;
            Contacts[0].Name = update.Name;
            Recursive.Child.Child.Name = update.Name;
        }
    }

    public interface IRecursiveContact
    {
        [Field(FieldAccess.Get)] string Name { get; set; }
        [StructuredField(FieldAccess.Get)] IRecursiveContact Child { get; }
    }

    public record RenameStructuredContact(string Name);
    public record StructuredContactProjection(string Name, int NameLength, string ListName);

    [TestMethod]
    public async Task EntityQueryRequestsRunAgainWithTheSameEventId()
    {
        var ports = GetFreeTcpPorts(2);
        var cluster = Guid.NewGuid().ToString("N");
        using var host = Host.CreateDefaultBuilder()
            .ConfigureServices(services => services.AddStateflows(builder => builder
                .AddEntities(entities => entities.AddEntity<IQueryCounter>("query-counter"))))
            .ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Error))
            .UseOrleans(silo => silo
                .UseLocalhostClustering(ports[0], ports[1], clusterId: cluster, serviceId: cluster)
                .AddMemoryGrainStorageAsDefault()
                .UseInMemoryReminderService()
                .AddStateflowsRuntime())
            .Build();

        await host.StartAsync();
        try
        {
            using var entity = host.Services.GetRequiredService<IBehaviorFactory>()
                .CreateBehavior(new EntityId("query-counter", "one"));
            var headers = new Dictionary<string, object>
            {
                [EventHeaderNames.EventId] = Guid.NewGuid()
            };
            var first = await entity.RequestAsync(new ReadQueryCounter(true), headers);
            Assert.AreEqual(EventStatus.Consumed, first.Status);
            Assert.AreEqual(0, first.Response);
            Assert.AreEqual(EventStatus.Consumed, (await entity.SendAsync(new UpdateQueryCounter(5))).Status);
            var second = await entity.RequestAsync(new ReadQueryCounter(true), headers);
            Assert.AreEqual(EventStatus.Consumed, second.Status);
            Assert.AreEqual(5, second.Response);
            var nullResult = await entity.RequestAsync(new ReadNullQuery());
            Assert.AreEqual(EventStatus.Consumed, nullResult.Status);
            Assert.IsNull(nullResult.Response);
            var valueQuery = await entity.RequestAsync(new ReadCounterOffset(2), headers);
            Assert.AreEqual(EventStatus.Consumed, valueQuery.Status);
            Assert.AreEqual(7, valueQuery.Response);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    public interface IQueryCounter
    {
        [Field] int Count { get; set; }
        [Mutation] void Update(UpdateQueryCounter value) => Count = value.Value;
        [Query] int Read(ReadQueryCounter query) => query.Include ? Count : 0;
        [Query] int ReadOffset(ReadCounterOffset query) => Count + query.Offset;
        [Query] string? ReadNull(ReadNullQuery query) => null;
    }

    public record UpdateQueryCounter(int Value);
    public record ReadQueryCounter(bool Include) : IQuery<int>;
    public record ReadNullQuery : IQuery<string?>;
    public readonly record struct ReadCounterOffset(int Offset) : IQuery<int>;

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RelatedEntityCommitIsIndependentOfSourceOutcome(bool failSource)
    {
        var ports = GetFreeTcpPorts(2);
        var cluster = Guid.NewGuid().ToString("N");
        using var host = Host.CreateDefaultBuilder()
            .ConfigureServices(services => services.AddStateflows(builder => builder
                .AddStateMachines(machines => machines.AddStateMachine("entity-operations", machine => machine
                    .AddEntity<IIndependentCounter>()
                    .AddInitialState("initial", state => state.AddTransition<UpdateIndependentCounter>("done",
                        transition => transition.AddEffect(async context =>
                        {
                            if (!await context.Behavior.TrySetFieldAsync<IIndependentCounter, int>(
                                    nameof(IIndependentCounter.Count), 5))
                                throw new InvalidOperationException("Entity update failed.");
                            if (failSource)
                                throw new InvalidOperationException("Source failed after the entity update.");
                        })))
                    .AddState("done")))))
            .ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Error))
            .UseOrleans(silo => silo
                .UseLocalhostClustering(ports[0], ports[1], clusterId: cluster, serviceId: cluster)
                .AddMemoryGrainStorageAsDefault()
                .UseInMemoryReminderService()
                .AddStateflowsRuntime())
            .Build();

        await host.StartAsync();
        try
        {
            var factory = host.Services.GetRequiredService<IBehaviorFactory>();
            using var source = factory.CreateBehavior(new StateMachineId("entity-operations", "one"));
            using var entity = factory.CreateBehavior(new EntityId(
                $"entity-operations.entity.{Entity<IIndependentCounter>.Name}", "one"));
            Assert.AreEqual(EventStatus.Initialized, (await source.SendAsync(new Initialize())).Status);
            Assert.AreEqual(failSource ? EventStatus.Failed : EventStatus.Consumed,
                (await source.SendAsync(new UpdateIndependentCounter())).Status);
            var count = await entity.RequestAsync(new FieldStateRequest<int> { Name = nameof(IIndependentCounter.Count) });
            Assert.AreEqual(5, count.Response!.Value);
            Assert.AreEqual(failSource ? "initial" : "done",
                (await source.RequestAsync(new StateMachineInfoRequest())).Response.CurrentStates.Value);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    public interface IIndependentCounter
    {
        [Field(FieldAccess.Get | FieldAccess.Set)]
        int Count { get; set; }
    }

    public sealed class UpdateIndependentCounter;

    [TestMethod]
    public async Task RelatedEntityDeleteUsesNameAndTemplateOverloads()
    {
        var ports = GetFreeTcpPorts(2);
        var cluster = Guid.NewGuid().ToString("N");
        using var host = Host.CreateDefaultBuilder()
            .ConfigureServices(services => services.AddStateflows(builder => builder
                .AddStateMachines(machines => machines.AddStateMachine("entity-delete", machine => machine
                    .AddEntity<IDeleteRelatedEntity>(entity => entity.AddDefaultInitializer(context =>
                    {
                        context.Entity.Name = "initial";
                        context.Entity.Items.Add(5);
                    }))
                    .AddInitialState("initial", state => state.AddTransition<DeleteRelated>("done",
                        transition => transition.AddEffect(async context =>
                        {
                            var operations = context.Behavior;
                            if (!await operations.TryDeleteFieldAsync<IDeleteRelatedEntity>("Name") ||
                                !await operations.TryDeleteFieldAsync(Entity<IDeleteRelatedEntity>.Name, "Items[0]") ||
                                await operations.TryDeleteFieldAsync<IDeleteRelatedEntity>("Items[0]") ||
                                await operations.TryDeleteFieldAsync("missing", "Name"))
                                throw new InvalidOperationException("Unexpected delete result.");
                        })))
                    .AddState("done")))))
            .ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Error))
            .UseOrleans(silo => silo
                .UseLocalhostClustering(ports[0], ports[1], clusterId: cluster, serviceId: cluster)
                .AddMemoryGrainStorageAsDefault()
                .UseInMemoryReminderService()
                .AddStateflowsRuntime())
            .Build();

        await host.StartAsync();
        try
        {
            var factory = host.Services.GetRequiredService<IBehaviorFactory>();
            using var source = factory.CreateBehavior(new StateMachineId("entity-delete", "one"));
            using var entity = factory.CreateBehavior(new EntityId(
                $"entity-delete.entity.{Entity<IDeleteRelatedEntity>.Name}", "one"));
            Assert.AreEqual(EventStatus.Initialized, (await source.SendAsync(new Initialize())).Status);
            Assert.AreEqual(EventStatus.Consumed, (await source.SendAsync(new DeleteRelated())).Status);
            var name = await entity.RequestAsync(new FieldStateRequest<string?> { Name = "Name" });
            Assert.AreEqual(EventStatus.Consumed, name.Status);
            Assert.IsNull(name.Response!.Value);
            var items = await entity.RequestAsync(new FieldStateRequest<IList<int>> { Name = "Items" });
            Assert.AreEqual(0, items.Response!.Value.Count);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    public interface IDeleteRelatedEntity
    {
        [Field(FieldAccess.Get | FieldAccess.Delete)] string? Name { get; set; }
        [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Delete)] IList<int> Items { get; }
    }

    public sealed class DeleteRelated;
}
