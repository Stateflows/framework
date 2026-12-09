using Stateflows;
using Stateflows.Activities;
using Stateflows.Common;
using Stateflows.Common.Utilities;

namespace Orleans.IntegrationTests;

[TestClass]
public sealed class OutputNotificationSerializationTests
{
    [TestMethod]
    public void EventMetadataIsReadFromCurrentHeaders()
    {
        var sender = new BehaviorId("StateMachine", "source", "one");
        var id = Guid.NewGuid();
        var sentAt = DateTime.UtcNow;
        var holder = 42.ToEventHolder();
        holder.Headers[EventHeaderNames.EventId] = id.ToString();
        holder.Headers[EventHeaderNames.Retain] = true;
        holder.Headers[EventHeaderNames.TimeToLive] = 37;
        holder.Headers[EventHeaderNames.SentAt] = sentAt;
        holder.Headers[EventHeaderNames.SenderId] = sender;

        Assert.AreEqual(id, holder.Id);
        Assert.IsInstanceOfType<string>(holder.Headers[EventHeaderNames.EventId]);
        Assert.IsTrue(holder.Retained);
        Assert.AreEqual(37, holder.TimeToLive);
        Assert.AreEqual(sentAt, holder.SentAt);
        Assert.AreEqual(sender, holder.SenderId);

        holder.Headers[EventHeaderNames.Retain] = false;
        holder.Headers[EventHeaderNames.TimeToLive] = 9;
        holder.Headers.Remove(EventHeaderNames.SentAt);
        holder.Headers.Remove(EventHeaderNames.SenderId);
        Assert.IsFalse(holder.Retained);
        Assert.AreEqual(9, holder.TimeToLive);
        Assert.AreEqual(default, holder.SentAt);
        Assert.IsNull(holder.SenderId);
        holder.Headers[EventHeaderNames.SentAt] = 12;
        Assert.ThrowsExactly<InvalidOperationException>(() => _ = holder.SentAt);
    }

    [TestMethod]
    public void PositiveTtlStampsMissingSendTimeWithoutReplacingExplicitTime()
    {
        var headers = new Dictionary<string, object> { [EventHeaderNames.TimeToLive] = 60 };
        var before = DateTime.Now;
        var holder = 42.ToEventHolder(headers);
        Assert.IsTrue(holder.SentAt >= before && holder.SentAt <= DateTime.Now);
        Assert.IsFalse(headers.ContainsKey(EventHeaderNames.SentAt));

        var explicitTime = before.AddMinutes(-2);
        headers[EventHeaderNames.SentAt] = explicitTime;
        Assert.AreEqual(explicitTime, 42.ToEventHolder(headers).SentAt);
        headers[EventHeaderNames.TimeToLive] = 0;
        headers.Remove(EventHeaderNames.SentAt);
        Assert.AreEqual(default, 42.ToEventHolder(headers).SentAt);
    }

    [TestMethod]
    public void MetadataSurvivesJsonAndOrleansTransport()
    {
        var sender = new BehaviorId("StateMachine", "source", "one");
        var source = 42.ToEventHolder(sender);
        source.Headers[EventHeaderNames.SentAt] = DateTime.UtcNow;
        source.Headers[EventHeaderNames.Retain] = true;
        source.Headers[EventHeaderNames.TimeToLive] = 37;
        var json = System.Text.Json.JsonSerializer.Serialize(new { source.Payload, source.Headers });
        var fromJson = System.Text.Json.JsonSerializer.Deserialize<EventHolder<int>>(json)!;
        var clone = StateflowsJsonConverter.Clone(source);
        var jsonClone = StateflowsJsonConverter.Clone(fromJson);
        var merged = fromJson.ToTypedEventHolder(new Dictionary<string, object> { ["custom"] = "value" });
        OrleansEventHolder jsonWire = fromJson;
        EventHolder fromJsonWire = jsonWire;
        OrleansEventHolder<int> typedJsonWire = fromJson;
        EventHolder<int> fromTypedJsonWire = typedJsonWire;
        OrleansEventHolder wire = source;
        wire.Id = Guid.NewGuid();
        wire.SenderId = null;
        wire.SentAt = default;
        wire.Retained = false;
        wire.TimeToLive = 0;
        EventHolder fromWire = wire;
        foreach (var restored in new EventHolder[] { fromJson, clone, jsonClone, merged, fromWire, fromJsonWire, fromTypedJsonWire })
        {
            Assert.AreEqual(source.Id, restored.Id);
            Assert.AreEqual(sender, restored.SenderId);
            Assert.AreEqual(source.SentAt, restored.SentAt);
            Assert.IsTrue(restored.Retained);
            Assert.AreEqual(37, restored.TimeToLive);
        }
    }

    [TestMethod]
    public void OrleansTransportDoesNotRestoreMetadataFromSeparateFields()
    {
        var source = 42.ToEventHolder(new BehaviorId("StateMachine", "source", "one"));
        source.Headers[EventHeaderNames.SentAt] = DateTime.UtcNow;
        source.Headers[EventHeaderNames.Retain] = true;
        source.Headers[EventHeaderNames.TimeToLive] = 37;
        OrleansEventHolder wire = source;
        wire.Headers.Clear();
        EventHolder restored = wire;
        Assert.AreEqual(Guid.Empty, restored.Id);
        Assert.AreEqual(default, restored.SentAt);
        Assert.IsNull(restored.SenderId);
        Assert.IsFalse(restored.Retained);
        Assert.AreEqual(0, restored.TimeToLive);

        OrleansEventHolder<int> typedWire = source;
        typedWire.Headers.Clear();
        EventHolder<int> typedRestored = typedWire;
        Assert.AreEqual(Guid.Empty, typedRestored.Id);
        Assert.AreEqual(default, typedRestored.SentAt);
        Assert.IsNull(typedRestored.SenderId);
        Assert.IsFalse(typedRestored.Retained);
        Assert.AreEqual(0, typedRestored.TimeToLive);
    }

    [TestMethod]
    public void JsonDoesNotRestoreMetadataFromSeparateFields()
    {
        var json = "{\"Payload\":42,\"Id\":\"a5f0702d-e0ba-492a-b8e8-0178bdb53d9e\"," +
                   "\"SentAt\":\"2026-01-01T00:00:00Z\",\"SenderId\":{\"Instance\":\"one\"}," +
                   "\"Retained\":true,\"TimeToLive\":37}";
        var restored = StateflowsJsonConverter.DeserializeObject<EventHolder<int>>(json);
        Assert.AreEqual(Guid.Empty, restored.Id);
        Assert.AreEqual(default, restored.SentAt);
        Assert.IsNull(restored.SenderId);
        Assert.IsFalse(restored.Retained);
        Assert.AreEqual(0, restored.TimeToLive);
    }

    [TestMethod]
    public void RawOutputPayloadTypesAndMetadataSurviveTransport()
    {
        AssertRoundTrip(42);
        AssertRoundTrip(42L);
        AssertRoundTrip(1.25);
        AssertRoundTrip(1.25m);
        AssertRoundTrip("text");
        AssertRoundTrip<string?>(null);
        AssertRoundTrip<int?>(null);
        AssertRoundTrip<IOutput>(new Output { Value = 7 });
    }

    private static void AssertRoundTrip<T>(T payload)
    {
        var source = payload.ToEventHolder(new ActivityId("output", "a"));
        source.Headers[EventHeaderNames.Retain] = true;
        source.Headers[EventHeaderNames.SentAt] = DateTime.Now;
        source.Headers[EventHeaderNames.TimeToLive] = 37;
        OrleansEventHolder transport = source;
        EventHolder restored = transport;
        Assert.IsInstanceOfType<EventHolder<T>>(restored);
        Assert.AreEqual(source.Name, restored.Name);
        Assert.AreEqual(source.Id, restored.Id);
        Assert.AreEqual(source.SenderId, restored.SenderId);
        Assert.AreEqual(source.SentAt, restored.SentAt);
        Assert.IsTrue(restored.Retained);
        Assert.AreEqual(37, restored.TimeToLive);
        Assert.AreEqual(37, EventHeaderValues.GetInt32(restored.Headers, EventHeaderNames.TimeToLive));
        if (payload is IOutput output)
            Assert.AreEqual(output.Value, ((EventHolder<T>)restored).Payload is IOutput result ? result.Value : -1);
        else
            Assert.AreEqual(payload, ((EventHolder<T>)restored).Payload);
    }

    [TestMethod]
    public void GenericTransportDeserializesRawPrimitiveUsingItsDeclaredType()
    {
        OrleansEventHolder<int> transport = 42.ToEventHolder();
        EventHolder<int> restored = transport;
        Assert.AreEqual(42, restored.Payload);
    }

    [TestMethod]
    public void JsonElementPayloadSurvivesTransportAndCloning()
    {
        using var document = System.Text.Json.JsonDocument.Parse("{\"items\":[1,true,\"text\"]}");
        var source = document.RootElement.Clone().ToEventHolder();
        OrleansEventHolder transport = source;
        var restored = (EventHolder<System.Text.Json.JsonElement>)(EventHolder)transport;
        var clone = StateflowsJsonConverter.Clone(source);
        Assert.AreEqual(source.Payload.GetRawText(), restored.Payload.GetRawText());
        Assert.AreEqual(source.Payload.GetRawText(), clone.Payload.GetRawText());
    }

    [TestMethod]
    public void ExistingTransportEnvelopesRemainReadable()
    {
        OrleansEventHolder transport = new Output { Value = 7 }.ToEventHolder();
        transport.PayloadType = null;
        EventHolder restored = transport;
        Assert.AreEqual(7, ((EventHolder<Output>)restored).Payload.Value);
    }

    public interface IOutput
    {
        int Value { get; }
    }

    public sealed class Output : IOutput
    {
        public int Value { get; set; }
    }
}
