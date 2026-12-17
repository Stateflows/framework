using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Stateflows;
using Stateflows.Common;
using Stateflows.Common.Utilities;
using Stateflows.Entities;
using Stateflows.Entities.Attributes;

namespace Orleans.IntegrationTests;

[TestClass]
public sealed class StateflowsObfuscationTests
{
    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
    private sealed class PrivateAttribute : Attribute;

    private sealed class Sample
    {
        [Private] public int Account { get; set; } = 42;
        [Private] public string Secret = "private";
        public Sample? Child { get; set; }
        public List<Sample> Items { get; set; } = [];
        public Dictionary<string, object?> Headers { get; set; } = [];
        [JsonProperty("CustomName")] public string Name { get; set; } = "example";
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public int Default { get; set; }
        [JsonIgnore] public string Ignored => throw new InvalidOperationException();
    }

    private sealed class Masker(string mask) : IStateflowsObfuscator
    {
        public object? Obfuscate(object? value, MemberInfo? member)
            => member?.GetCustomAttribute<PrivateAttribute>() is not null || value is string text && text == "private"
                ? mask : value;
    }

    public interface SecretFields
    {
        [Field, Private] string Secret { get; set; }
    }

    [TestMethod]
    public void EntityValuesKeepTheirSerializationAndExposeTheirInterfacePropertyAttributes()
    {
        var value = EntityValue.Create<SecretFields>();
        value.Secret = "entity-sensitive";
        var noop = new NoOpStateflowsObfuscator();
        Assert.AreEqual(StateflowsJsonConverter.SerializeObject(value),
            StateflowsJsonConverter.SerializeObfuscatedObject(value, noop));
        Assert.AreEqual(StateflowsJsonConverter.SerializePolymorphicObject(value),
            StateflowsJsonConverter.SerializeObfuscatedPolymorphicObject(value, noop));
        var normal = StateflowsJsonConverter.SerializeObfuscatedObject(value, new Masker("***"));
        var polymorphic = StateflowsJsonConverter.SerializeObfuscatedPolymorphicObject(value, new Masker("***"));
        Assert.AreEqual("***", (string?)JObject.Parse(normal)["Secret"]);
        Assert.IsFalse(polymorphic.Contains("entity-sensitive"));
        Assert.IsTrue(polymorphic.Contains("***"));
        Assert.AreEqual("entity-sensitive", value.Secret);
    }

    [TestMethod]
    public void NoOpPreservesNormalAndPolymorphicSerializationIncludingLoopsAndCollections()
    {
        var value = new Sample { Headers = { ["MixedCase"] = new[] { 1, 2 }, ["Nullable"] = null } };
        value.Child = value;
        var obfuscator = new NoOpStateflowsObfuscator();
        foreach (var camel in new[] { false, true })
        {
            Assert.AreEqual(StateflowsJsonConverter.SerializeObject(value, camel),
                StateflowsJsonConverter.SerializeObfuscatedObject(value, obfuscator, camel));
            Assert.AreEqual(StateflowsJsonConverter.SerializePolymorphicObject(value, camel),
                StateflowsJsonConverter.SerializeObfuscatedPolymorphicObject(value, obfuscator, camel));
        }
    }

    [TestMethod]
    public void AttributesMaskNestedMembersAndCollectionValuesWithoutChangingInput()
    {
        var value = new Sample
        {
            Child = new Sample(),
            Items = [new Sample()],
            Headers = { ["Sensitive"] = "private", ["Nested"] = new Sample() }
        };
        var json = JObject.Parse(StateflowsJsonConverter.SerializeObfuscatedObject(value, new Masker("***")));
        Assert.AreEqual("***", (string?)json["Account"]);
        Assert.AreEqual("***", (string?)json["Secret"]);
        Assert.AreEqual("***", (string?)json["Child"]!["Account"]);
        Assert.AreEqual("***", (string?)json["Items"]![0]!["Secret"]);
        Assert.AreEqual("***", (string?)json["Headers"]!["Sensitive"]);
        Assert.AreEqual("***", (string?)json["Headers"]!["Nested"]!["Account"]);
        Assert.IsNull(json["Default"]);
        Assert.AreEqual(42, value.Account);
        Assert.AreEqual("private", value.Items[0].Secret);
        Assert.AreEqual("private", value.Headers["Sensitive"]);
        Assert.AreEqual("masked", StateflowsJsonConverter.DeserializeObject<string>(
            StateflowsJsonConverter.SerializeObfuscatedPolymorphicObject("private", new Masker("masked"))));
    }

    [TestMethod]
    public async Task ObfuscatorsAndFormattingAreIsolatedBetweenConcurrentSerializations()
    {
        var tasks = Enumerable.Range(0, 20).Select(index => Task.Run(() =>
        {
            var mask = $"mask-{index}";
            var json = JObject.Parse(StateflowsJsonConverter.SerializeObfuscatedPolymorphicObject(
                new Sample(), new Masker(mask), index % 2 == 0,
                index % 2 == 0 ? Formatting.Indented : Formatting.None));
            Assert.AreEqual(mask, (string?)json[index % 2 == 0 ? "account" : "Account"]);
        }));
        await Task.WhenAll(tasks);
    }

    [TestMethod]
    public void ClientRegistrationSuppliesReplaceableDefault()
    {
        var services = new ServiceCollection();
        services.AddStateflowsClient(_ => { });
        using (var provider = services.BuildServiceProvider())
            Assert.IsInstanceOfType<NoOpStateflowsObfuscator>(provider.GetRequiredService<IStateflowsObfuscator>());
        var custom = new Masker("***");
        services = new ServiceCollection();
        services.AddSingleton<IStateflowsObfuscator>(custom);
        services.AddStateflowsClient(_ => { });
        using var replaced = services.BuildServiceProvider();
        Assert.AreSame(custom, replaced.GetRequiredService<IStateflowsObfuscator>());
    }
}
