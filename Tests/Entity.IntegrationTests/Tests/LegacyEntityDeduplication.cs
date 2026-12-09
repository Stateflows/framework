using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using StateMachine.IntegrationTests.Utils;

namespace Entity.IntegrationTests.Tests;

[TestClass]
public sealed class LegacyEntityDeduplication : StateflowsTestClass
{
    [TestInitialize]
    public override void Initialize() => base.Initialize();

    [TestCleanup]
    public override void Cleanup() => base.Cleanup();

    protected override void InitializeStateflows(IStateflowsBuilder builder) =>
        builder.AddEntities(entities => entities.AddEntity<IQueryEntity>("legacy-entity-dedup"));

    [TestMethod]
    public async Task RepeatedEntityMutationIsDeduplicatedButQueryStillRuns()
    {
        var locator = ServiceProvider.GetRequiredService<IEntityLocator>();
        Assert.IsTrue(locator.TryLocateEntity(new EntityClass("legacy-entity-dedup").ToId("same"), out var entity));
        using (entity)
        {
            var headers = new Dictionary<string, object> { [EventHeaderNames.EventId] = Guid.NewGuid() };
            Assert.AreEqual(EventStatus.Consumed, (await entity.SendAsync(new QueryUpdate(7), headers)).Status);
            Assert.AreEqual(EventStatus.Duplicated, (await entity.SendAsync(new QueryUpdate(7), headers)).Status);
            var query = new Dictionary<string, object> { [EventHeaderNames.EventId] = Guid.NewGuid() };
            Assert.AreEqual("value:7", (await entity.RequestAsync(new GetFirstQuery(false), query)).Response);
            Assert.AreEqual("value:7", (await entity.RequestAsync(new GetFirstQuery(false), query)).Response);
        }
    }
}
