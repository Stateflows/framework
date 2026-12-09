using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Enums;
using Stateflows.Extensions.MinimalAPIs;
using Stateflows.Extensions.MinimalAPIs.Attributes;
using Stateflows.Common;
using Stateflows.Common.Interfaces;

namespace Entity.IntegrationTests.Tests
{
    public record CounterIncrement(int Amount);

    public record AccountOpen(string Owner);

    public record AccountRename(string Owner);
    public record CounterQuery(int Offset) : IQuery<int>;
    public record NullCounterQuery : IQuery<string?>;
    public readonly record struct ValueCounterQuery(int Offset) : IQuery<int>;

    public interface IStructuredApiTemplate
    {
        [StructuredField(FieldAccess.Get | FieldAccess.Set)] IStructuredPerson Person { get; set; }
        [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update | CollectionFieldAccess.Delete)] IList<IStructuredPerson> People { get; }
        [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update | CollectionFieldAccess.Delete)] IDictionary<string, IStructuredPerson> Index { get; }
        [StructuredField, NoApiMapping] IRecursiveStructured Root { get; }
        [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update)] IList<List<IStructuredPerson>> Groups { get; }
    }

    public interface IRestrictedCollectionsApiTemplate
    {
        [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert)] IList<int> InsertOnly { get; }
        [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Update)] IList<int> UpdateOnly { get; }
    }

    public interface IAccessApiValue
    {
        [Field(FieldAccess.Get | FieldAccess.Set)] string Name { get; set; }
    }

    public interface IDerivedAccessApiValue : IAccessApiValue
    {
        [Field(FieldAccess.Get)] string Hidden { get; set; }
    }

    public interface IPartiallyAccessibleApiValue
    {
        [Field(FieldAccess.Get | FieldAccess.Set)] string Name { get; set; }
        [Field] string Secret { get; set; }
    }

    public interface IAccessApiContainer
    {
        [StructuredField(FieldAccess.Get | FieldAccess.Set | FieldAccess.Delete)]
        IAccessApiValue? Child { get; set; }
        [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert)] IList<int> Numbers { get; }
    }

    public interface IAccessApiTemplate
    {
        [StructuredField(FieldAccess.Get | FieldAccess.Set | FieldAccess.Delete)] IAccessApiValue? Value { get; set; }
        [StructuredField(FieldAccess.Get | FieldAccess.Set)] IPartiallyAccessibleApiValue Protected { get; set; }
        [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update | CollectionFieldAccess.Delete)]
        IList<IPartiallyAccessibleApiValue> Values { get; }
        [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert)] IList<int> Numbers { get; }
        [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert)] IList<IAccessApiValue> ReadOnlyElements { get; }
        [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update | CollectionFieldAccess.Delete)]
        IList<IAccessApiValue> WritableValues { get; }
        [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update | CollectionFieldAccess.Delete)]
        IDictionary<string, IAccessApiValue> WritableIndex { get; }
        [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update | CollectionFieldAccess.Delete)]
        IList<IAccessApiValue[]> ArrayValues { get; }
        [StructuredField(FieldAccess.Get)] IAccessApiValue ReadOnly { get; }
        [StructuredField(FieldAccess.Get | FieldAccess.Set)] IAccessApiContainer Container { get; set; }
        [StructuredField] IRecursiveStructured Disabled { get; }
    }

    public interface IApiRecursiveBranch
    {
        [Field(FieldAccess.Get)] string Name { get; set; }
        [StructuredField] IApiRecursiveBranch Child { get; }
    }

    public interface IReadableRecursiveBranch
    {
        [Field(FieldAccess.Get)] string Name { get; set; }
        [StructuredField(FieldAccess.Get)] IReadableRecursiveBranch Child { get; }
    }

    public interface IReadableRecursiveTemplate
    {
        [StructuredField(FieldAccess.Get)] IReadableRecursiveBranch Root { get; }
    }

    public interface IRecursiveCollectionBranch
    {
        [Field(FieldAccess.Get)] string Name { get; set; }
        [CollectionField] IList<IRecursiveCollectionBranch> Children { get; }
    }

    public interface IRecursiveCollectionTemplate
    {
        [StructuredField(FieldAccess.Get)] IRecursiveCollectionBranch Root { get; }
    }

    public interface IApiExcludedRecursiveTemplate
    {
        [StructuredField(FieldAccess.Get)] IApiRecursiveBranch Root { get; }
    }

    public interface IConflictingNestedApiTemplate
    {
        [StructuredField(FieldAccess.Get)] IStructuredContact First { get; }
        [StructuredField(FieldAccess.Get)] IStructuredContact Second { get; }
    }

    public interface IConflictingCollectionApiTemplate
    {
        [CollectionField(CollectionFieldAccess.Get)] IList<int> First { get; }
        [CollectionField(CollectionFieldAccess.Get)] IDictionary<string, int> Second { get; }
    }

    public class CounterView
    {
        public int Count { get; set; }
    }

    public class CounterSummary
    {
        public string Text { get; set; } = string.Empty;
    }

    public interface ICounterApiTemplate
    {
        [Field(FieldAccess.Get | FieldAccess.Set)]
        int Count { get; set; }

        [Field(FieldAccess.Get)]
        string Label { get; set; }

        [Field(FieldAccess.Set)]
        string Secret { get; set; }

        [Field(FieldAccess.Get | FieldAccess.Set | FieldAccess.Delete)]
        string? Nickname { get; set; }

        [Field]
        int Hidden { get; set; }

        [Projection(PublishScope.Self)]
        CounterView View => new() { Count = Count };

        [Projection]
        CounterSummary Summary => new() { Text = $"{Secret}:{Count}" };

        [Mutation]
        void Increment(CounterIncrement mutation) { Count += mutation.Amount; }

        [Query]
        int QueryCount(CounterQuery query) => Count + query.Offset;

        [Query]
        string? QueryNull(NullCounterQuery query) => null;
        [Query]
        int QueryValue(ValueCounterQuery query) => Count + query.Offset;
    }

    public interface IAccountApiTemplate
    {
        [Field(FieldAccess.Get)]
        string Owner { get; set; }

        [Mutation]
        void Rename(AccountRename mutation) { Owner = mutation.Owner; }
    }

    public interface IConflictingApiTemplate
    {
        [Field(FieldAccess.Get)]
        string Status { get; set; }
    }

    [NoApiMapping]
    public record HiddenApiMutation(int Amount);

    [NoApiMapping]
    public record struct HiddenApiStructMutation(int Amount);

    [NoApiMapping]
    public class HiddenApiProjection
    {
        public int Count { get; set; }
    }

    public interface IExcludedApiBase
    {
        [Field(FieldAccess.Get | FieldAccess.Set), NoApiMapping]
        int HiddenProperty { get; set; }

        [Field(FieldAccess.Get | FieldAccess.Set)]
        int HiddenGetter
        {
            [NoApiMapping]
            get;
            set;
        }
    }

    public interface IExcludedApiTemplate : IExcludedApiBase
    {
        [Field(FieldAccess.Get | FieldAccess.Set)]
        int Visible { get; set; }

        [Field(FieldAccess.Get | FieldAccess.Set)]
        int HiddenSetter
        {
            get;
            [NoApiMapping]
            set;
        }

        [Field(FieldAccess.Get | FieldAccess.Set)]
        int HiddenAccessors
        {
            [NoApiMapping]
            get;
            [NoApiMapping]
            set;
        }

        [Field(FieldAccess.Get)]
        int HiddenComputed
        {
            [NoApiMapping]
            get => Visible * 2;
        }

        [Projection(PublishScope.Self)]
        HiddenApiProjection View => new() { Count = Visible };

        [Mutation]
        void HiddenMutation(HiddenApiMutation mutation) { Visible += mutation.Amount; }

        [Mutation]
        void HiddenStructMutation(HiddenApiStructMutation mutation) { Visible += mutation.Amount; }
    }

    [TestClass]
    public class MinimalApis
    {
        private WebApplication? app;
        private HttpClient http = null!;

        [TestInitialize]
        public async Task Initialize()
        {
            var port = GetFreePort();
            var builder = WebApplication.CreateBuilder();
            builder.Logging.SetMinimumLevel(LogLevel.Error);
            builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
            builder.Services.AddOpenApi();
            builder.Services.AddStateflows(b => b
                .AddLegacyRuntime()
                .AddEntities(entities => entities
                    .AddEntity<ICounterApiTemplate>("counter")
                    .AddEntity<IExcludedApiTemplate>("excluded")
                    .AddEntity<IPathEntity>("paths")
                    .AddEntity<IAccessApiTemplate>("accessApi", entity => entity.AddDefaultInitializer(context =>
                    {
                        context.Entity.Protected.Name = "visible";
                        context.Entity.Protected.Secret = "secret";
                        var value = EntityValue.Create<IPartiallyAccessibleApiValue>();
                        value.Name = "visible";
                        value.Secret = "secret";
                        context.Entity.Values.Add(value);
                        var readOnly = EntityValue.Create<IAccessApiValue>();
                        readOnly.Name = "initial";
                        context.Entity.ReadOnlyElements.Add(readOnly);
                        context.Entity.ReadOnly.Name = "initial";
                        var derived = EntityValue.Create<IDerivedAccessApiValue>();
                        derived.Name = "base";
                        derived.Hidden = "derived";
                        context.Entity.Value = derived;
                        context.Entity.ArrayValues.Add([readOnly]);
                    }))
                    .AddEntity<IApiExcludedRecursiveTemplate>("excludedRecursive")
                    .AddEntity<IRecursiveCollectionTemplate>("recursiveCollection")
                    .AddEntity<IRestrictedCollectionsApiTemplate>("restrictedCollections", entity => entity
                        .AddDefaultInitializer(context =>
                        {
                            context.Entity.InsertOnly.Add(1);
                            context.Entity.UpdateOnly.Add(2);
                        }))
                    .AddEntity<IBuilderStructuredEntity>("builderPaths", entity => entity
                        .AddStructuredField(template => template.Person, field => field
                            .SetAccess(FieldAccess.Get | FieldAccess.Set)
                            .AddField(person => person.Name, field => field.SetAccess(FieldAccess.Get | FieldAccess.Set))))
                    .AddEntity<IStructuredApiTemplate>("structuredApi", entity => entity
                        .AddDefaultInitializer(context =>
                        {
                            context.Entity.Person.Name = "initial";
                            context.Entity.Person.Contact.Name = "home";
                            context.Entity.Root.Child.Child.Name = "grandchild";
                            var person = EntityValue.Create<IStructuredPerson>();
                            person.Name = "updated";
                            person.Contact.Name = "office";
                            person.Scores.Add(2);
                            person.Scores.Add(3);
                            context.Entity.People.Add(person);
                            context.Entity.Index.Add("one", person);
                            context.Entity.Groups.Add(new List<IStructuredPerson> { person });
                        }))
                    .AddEntity<IAccountApiTemplate>("account", entity => entity
                        .AddInitializer<AccountOpen>(context => context.Entity.Owner = context.InitializationEvent.Owner)
                    )
                )
            );

            app = builder.Build();
            app.MapStateflowsMinimalAPIsEndpoints();
            app.MapOpenApi();
            await app.StartAsync();

            http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        }

        [TestCleanup]
        public async Task Cleanup()
        {
            http.Dispose();
            if (app != null)
            {
                await app.StopAsync();
                await app.DisposeAsync();
            }
        }

        private static int GetFreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static StringContent Body(object @event)
            => new(JsonSerializer.Serialize(new { @event }), Encoding.UTF8, "application/json");

        private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
            => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        private static string[] GetLinks(JsonElement body)
            => body.TryGetProperty("links", out var links)
                ? links.EnumerateArray().Select(l => $"{l.GetProperty("method").GetString()} {l.GetProperty("rel").GetString()}").ToArray()
                : [];

        private static string GetStatusText(JsonElement body)
            => body.GetProperty("metadata").GetProperty("behaviorStatusText").GetString()!;

        [TestMethod]
        public async Task QueryEndpointsUseDirectQueriesAndReadInitializationPolicy()
        {
            const string root = "/stateflows/entities/counter/query-test";
            var before = await http.PostAsync(root + "/queries/counterQuery", Body(new { offset = 2 }));
            Assert.AreEqual(HttpStatusCode.Conflict, before.StatusCode);
            var result = await http.PostAsync(root + "/queries/counterQuery?implicitInitialization=true", Body(new { offset = 2 }));
            Assert.AreEqual(HttpStatusCode.OK, result.StatusCode);
            Assert.AreEqual(2, (await ReadJsonAsync(result)).GetProperty("response").GetInt32());
            var nullResult = await http.PostAsync(root + "/queries/nullCounterQuery", Body(new { }));
            Assert.AreEqual(HttpStatusCode.OK, nullResult.StatusCode);
            Assert.AreEqual(JsonValueKind.Null, (await ReadJsonAsync(nullResult)).GetProperty("response").ValueKind);
            var valueResult = await http.PostAsync(root + "/queries/valueCounterQuery", Body(new { offset = 0 }));
            Assert.AreEqual(HttpStatusCode.OK, valueResult.StatusCode);
            Assert.AreEqual(0, (await ReadJsonAsync(valueResult)).GetProperty("response").GetInt32());
        }

        [TestMethod]
        public async Task DeleteEndpointClearsNullableField()
        {
            const string root = "/stateflows/entities/counter/delete-test";
            Assert.AreEqual(HttpStatusCode.OK, (await http.PutAsync(root + "/nickname", Body("name"))).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await http.DeleteAsync(root + "/nickname")).StatusCode);
            var read = await ReadJsonAsync(await http.GetAsync(root + "/nickname"));
            Assert.AreEqual(JsonValueKind.Null, read.GetProperty("response").GetProperty("value").ValueKind);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await http.DeleteAsync(root + "/count")).StatusCode);
        }

        [TestMethod]
        public async Task StructuredFieldsRoundTripThroughHttp()
        {
            const string root = "/stateflows/entities/structuredApi/a";
            var first = await http.GetAsync(root + "/person?implicitInitialization=true");
            Assert.AreEqual(HttpStatusCode.OK, first.StatusCode);

            var person = new { name = "updated", contact = new { name = "office" }, scores = new[] { 2, 3 } };
            Assert.AreEqual(HttpStatusCode.Conflict, (await http.PutAsync(root + "/person", Body(person))).StatusCode);

            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await http.PutAsync(root + "/people", Body(new[] { person }))).StatusCode);
            var people = await ReadJsonAsync(await http.GetAsync(root + "/people?implicitInitialization=true"));
            Assert.AreEqual("updated", people.GetProperty("response").GetProperty("value")[0].GetProperty("name").GetString());
            Assert.AreEqual("office", people.GetProperty("response").GetProperty("value")[0].GetProperty("contact").GetProperty("name").GetString());

            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await http.PutAsync(root + "/index",
                Body(new Dictionary<string, object> { ["one"] = person }))).StatusCode);
            var index = await ReadJsonAsync(await http.GetAsync(root + "/index"));
            Assert.AreEqual("updated", index.GetProperty("response").GetProperty("value").GetProperty("one").GetProperty("name").GetString());

            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await http.PutAsync(root + "/groups", Body(new[] { new[] { person } }))).StatusCode);
            var groups = await ReadJsonAsync(await http.GetAsync(root + "/groups"));
            Assert.AreEqual("updated", groups.GetProperty("response").GetProperty("value")[0][0].GetProperty("name").GetString());

            Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync(root + "/root")).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.PutAsync(root + "/root",
                Body(new { name = "root", child = new { name = "child" } }))).StatusCode);
        }

        [TestMethod]
        public async Task NestedFieldsAndCollectionElementsUseFieldPaths()
        {
            const string root = "/stateflows/entities/structuredApi/nested";
            var read = await http.GetAsync(root + "/person/contact/name?implicitInitialization=true");
            Assert.AreEqual(HttpStatusCode.OK, read.StatusCode);
            Assert.AreEqual("home", (await ReadJsonAsync(read)).GetProperty("response").GetProperty("value").GetString());
            Assert.AreEqual(HttpStatusCode.OK, (await http.PutAsync(root + "/person/contact/name", Body("new"))).StatusCode);
            read = await http.GetAsync(root + "/person/contact/name");
            Assert.AreEqual("new", (await ReadJsonAsync(read)).GetProperty("response").GetProperty("value").GetString());
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await http.PutAsync(root + "/person/age", Body(8))).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync(root + "/person/contact")).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await http.PutAsync(root + "/people/0/scores/2", Body(4))).StatusCode);
            read = await http.GetAsync(root + "/people/0/scores/2");
            Assert.AreEqual(4, (await ReadJsonAsync(read)).GetProperty("response").GetProperty("value").GetInt32());
            Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync(root + "/groups/0/0/contact/name")).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync(root + "/root/child/child/name")).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync(root + "/person/notRegistered")).StatusCode);
        }

        [TestMethod]
        public async Task BuilderSchemasAndTypedDictionaryKeysAreRespected()
        {
            const string builderRoot = "/stateflows/entities/builderPaths/a/person";
            Assert.AreEqual(HttpStatusCode.OK, (await http.PutAsync(builderRoot + "/name", Body("builder"))).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync(builderRoot + "/unregistered")).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync(builderRoot + "/details/city")).StatusCode);

            const string root = "/stateflows/entities/paths/typed";
            var id = Guid.NewGuid().ToString();
            foreach (var path in new[] { "numbers/42", "flags/true", "identifiers/" + id, "decimals/1.5" })
            {
                Assert.AreEqual(HttpStatusCode.OK, (await http.PutAsync(root + "/" + path, Body(path))).StatusCode, path);
                var response = await http.GetAsync(root + "/" + path);
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, path);
                Assert.AreEqual(path, (await ReadJsonAsync(response)).GetProperty("response").GetProperty("value").GetString(), path);
            }

            Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync(root + "/numbers/not-a-number")).StatusCode);
        }

        [TestMethod]
        public async Task CollectionElementWritesRespectInsertUpdateAndDeletePermissions()
        {
            const string root = "/stateflows/entities/restrictedCollections/a";
            Assert.AreNotEqual(HttpStatusCode.OK, (await http.PutAsync(root + "/insertOnly/0", Body(8))).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await http.PutAsync(root + "/insertOnly/1", Body(3))).StatusCode);
            Assert.AreNotEqual(HttpStatusCode.OK, (await http.PutAsync(root + "/updateOnly/1", Body(8))).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await http.PutAsync(root + "/updateOnly/0", Body(4))).StatusCode);
            Assert.AreNotEqual(HttpStatusCode.OK, (await http.DeleteAsync(root + "/insertOnly/0")).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync(root + "/insertOnly/-1")).StatusCode);
            var read = await ReadJsonAsync(await http.GetAsync(root + "/insertOnly/0"));
            Assert.AreEqual(1, read.GetProperty("response").GetProperty("value").GetInt32());
        }

        [TestMethod]
        public async Task OpenApiDocumentListsConcreteNestedFields()
        {
            var response = await http.GetAsync("/openapi/v1.json");
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            var paths = (await ReadJsonAsync(response)).GetProperty("paths");
            Assert.IsTrue(paths.TryGetProperty("/stateflows/entities/structuredApi/{instance}/person/contact/name", out var name));
            Assert.IsTrue(name.TryGetProperty("get", out _));
            Assert.IsTrue(name.TryGetProperty("put", out _));
            Assert.IsTrue(paths.TryGetProperty("/stateflows/entities/structuredApi/{instance}/people/{peopleIndex}/scores/{scoresIndex}", out var scores));
            Assert.IsTrue(scores.TryGetProperty("get", out _));
            Assert.IsTrue(scores.TryGetProperty("put", out _));
            var parameters = scores.GetProperty("get").GetProperty("parameters").EnumerateArray()
                .Where(parameter => parameter.GetProperty("in").GetString() == "path")
                .Select(parameter => parameter.GetProperty("name").GetString()).ToArray();
            CollectionAssert.IsSubsetOf(new[] { "instance", "peopleIndex", "scoresIndex" }, parameters);
            Assert.IsTrue(paths.TryGetProperty("/stateflows/entities/structuredApi/{instance}/index/{indexKey}/contact/name", out _));
            Assert.IsTrue(paths.TryGetProperty("/stateflows/entities/structuredApi/{instance}/groups/{groupsIndex}/{groupsIndex2}/contact/name", out _));
            Assert.IsTrue(paths.TryGetProperty("/stateflows/entities/paths/{instance}/persons/{personsIndex}/contacts/{contactsKey}/street", out _));
            Assert.IsTrue(paths.TryGetProperty("/stateflows/entities/accessApi/{instance}/numbers", out var numbers));
            Assert.IsTrue(numbers.TryGetProperty("post", out _));
            Assert.IsTrue(paths.TryGetProperty("/stateflows/entities/accessApi/{instance}/container/child", out var child));
            Assert.IsTrue(child.TryGetProperty("get", out _));
            Assert.IsTrue(child.TryGetProperty("put", out _));
            Assert.IsTrue(child.TryGetProperty("delete", out _));
            Assert.IsFalse(paths.TryGetProperty("/stateflows/entities/structuredApi/{instance}/root/child/name", out _));
            Assert.IsTrue(paths.TryGetProperty("/stateflows/entities/excludedRecursive/{instance}/root/name", out _));
            Assert.IsFalse(paths.TryGetProperty("/stateflows/entities/excludedRecursive/{instance}/root/child/name", out _));
            Assert.IsTrue(paths.TryGetProperty("/stateflows/entities/recursiveCollection/{instance}/root/name", out _));
            Assert.IsFalse(paths.TryGetProperty("/stateflows/entities/recursiveCollection/{instance}/root/children", out _));
            foreach (var path in paths.EnumerateObject())
            {
                Assert.IsFalse(path.Name.Contains("fieldFirst"));
                Assert.IsFalse(path.Name.Contains("fieldPath"));
            }
        }

        [TestMethod]
        public async Task StructuredPutEndpointsDescribeTheirRequestBodies()
        {
            var document = await ReadJsonAsync(await http.GetAsync("/openapi/v1.json"));
            JsonElement Resolve(JsonElement schema)
            {
                while (true)
                {
                    if (schema.TryGetProperty("$ref", out var reference))
                        schema = document.GetProperty("components").GetProperty("schemas")
                            .GetProperty(reference.GetString()!.Split('/').Last());
                    else if (schema.TryGetProperty("oneOf", out var variants))
                        schema = variants.EnumerateArray().Single(variant =>
                            !variant.TryGetProperty("type", out var type) || type.GetString() != "null");
                    else
                        return schema;
                }
            }

            var paths = document.GetProperty("paths");
            foreach (var path in new[]
            {
                "/stateflows/entities/accessApi/{instance}/value",
                "/stateflows/entities/accessApi/{instance}/container/child"
            })
            {
                var schema = Resolve(paths.GetProperty(path).GetProperty("put").GetProperty("requestBody")
                    .GetProperty("content").GetProperty("application/json").GetProperty("schema"));
                var eventSchema = Resolve(schema.GetProperty("properties").GetProperty("event"));
                Assert.IsTrue(eventSchema.TryGetProperty("properties", out var properties), $"{path}: {eventSchema}");
                Assert.IsTrue(properties.TryGetProperty("name", out _), path);
            }
        }

        [TestMethod]
        public async Task RecursiveSchemasMustBeExcludedFromMinimalApis()
        {
            var builder = WebApplication.CreateBuilder();
            builder.Services.AddStateflows(b => b.AddLegacyRuntime().AddEntities(entities =>
                entities.AddEntity<IReadableRecursiveTemplate>("recursive")));
            await using var recursiveApp = builder.Build();
            var exception = Assert.ThrowsExactly<InvalidOperationException>(() => recursiveApp.MapStateflowsMinimalAPIsEndpoints());
            StringAssert.Contains(exception.Message, "recursive field schema");
            StringAssert.Contains(exception.Message, "recursive field schema");
        }

        [TestMethod]
        public async Task AccessFlagsProtectAggregatesAndAllowListAppend()
        {
            const string root = "/stateflows/entities/accessApi/access";
            var read = await http.GetAsync(root + "/protected?implicitInitialization=true");
            Assert.AreEqual(HttpStatusCode.OK, read.StatusCode);
            var value = (await ReadJsonAsync(read)).GetProperty("response").GetProperty("value");
            Assert.AreEqual("visible", value.GetProperty("name").GetString());
            Assert.IsFalse(value.TryGetProperty("secret", out _));
            read = await http.GetAsync(root + "/values");
            value = (await ReadJsonAsync(read)).GetProperty("response").GetProperty("value")[0];
            Assert.IsFalse(value.TryGetProperty("secret", out _));
            Assert.AreNotEqual(HttpStatusCode.OK,
                (await http.PutAsync(root + "/protected", Body(new { name = "new", secret = "changed" }))).StatusCode);
            Assert.AreNotEqual(HttpStatusCode.OK,
                (await http.PostAsync(root + "/values", Body(new { name = "new", secret = "changed" }))).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsync(root + "/numbers", Body(4))).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsync(root + "/numbers", Body(5))).StatusCode);
            read = await http.GetAsync(root + "/numbers");
            var numbers = (await ReadJsonAsync(read)).GetProperty("response").GetProperty("value");
            Assert.AreEqual(4, numbers[0].GetInt32());
            Assert.AreEqual(5, numbers[1].GetInt32());
            Assert.AreEqual(HttpStatusCode.OK, (await http.PutAsync(root + "/value", Body(new { name = "new" }))).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await http.DeleteAsync(root + "/value")).StatusCode);
            read = await http.GetAsync(root + "/value");
            Assert.AreEqual(JsonValueKind.Null, (await ReadJsonAsync(read)).GetProperty("response").GetProperty("value").ValueKind);
            Assert.AreEqual(HttpStatusCode.OK, (await http.PutAsync(root + "/container/child", Body(new { name = "nested" }))).StatusCode);
            read = await http.GetAsync(root + "/container/child");
            Assert.AreEqual("nested", (await ReadJsonAsync(read)).GetProperty("response").GetProperty("value").GetProperty("name").GetString());
            Assert.AreEqual(HttpStatusCode.OK, (await http.DeleteAsync(root + "/container/child")).StatusCode);
            read = await http.GetAsync(root + "/container/child");
            Assert.AreEqual(JsonValueKind.Null, (await ReadJsonAsync(read)).GetProperty("response").GetProperty("value").ValueKind);
            Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsync(root + "/container/numbers", Body(9))).StatusCode);
            read = await http.GetAsync(root + "/container/numbers/0");
            Assert.AreEqual(9, (await ReadJsonAsync(read)).GetProperty("response").GetProperty("value").GetInt32());
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync(root + "/disabled/child/name")).StatusCode);
            read = await http.GetAsync("/stateflows/entities/excludedRecursive/a/root?implicitInitialization=true");
            Assert.IsFalse((await ReadJsonAsync(read)).GetProperty("response").GetProperty("value").TryGetProperty("child", out _));
            read = await http.GetAsync("/stateflows/entities/recursiveCollection/a/root?implicitInitialization=true");
            Assert.IsFalse((await ReadJsonAsync(read)).GetProperty("response").GetProperty("value").TryGetProperty("children", out _));
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await http.PutAsync(root + "/readOnly/name", Body("blocked"))).StatusCode);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await http.PutAsync(root + "/readOnlyElements/0/name", Body("blocked"))).StatusCode);

            using var scope = app!.Services.CreateScope();
            Assert.IsTrue(scope.ServiceProvider.GetRequiredService<IEntityLocator>()
                .TryLocateEntity(new EntityId("accessApi", "access"), out var entity));
            Assert.IsFalse(await entity.TrySetAsync("ReadOnly.Name", "blocked"));
            Assert.IsFalse(await entity.TrySetAsync("ReadOnlyElements[0].Name", "blocked"));
            var derived = EntityValue.Create<IDerivedAccessApiValue>();
            derived.Name = "visible";
            derived.Hidden = "hidden";
            Assert.IsFalse(await entity.TrySetAsync<IAccessApiValue>("WritableValues[0]", derived));
            var protectedValue = await entity.TryGetAsync<IPartiallyAccessibleApiValue>("Protected");
            Assert.IsTrue(protectedValue.Success);
            Assert.Throws<InvalidOperationException>(() => _ = protectedValue.FieldValue.Secret);
            Assert.AreEqual(HttpStatusCode.Conflict,
                (await http.PutAsync("/stateflows/entities/builderPaths/a/person",
                    Body(new { name = "allowed", unregistered = "blocked" }))).StatusCode);
        }

        [TestMethod]
        public async Task AggregateReadsUseDeclaredSchemaAndPreserveNestedArrays()
        {
            const string root = "/stateflows/entities/accessApi/aggregate";
            var read = await http.GetAsync(root + "/value?implicitInitialization=true");
            var value = (await ReadJsonAsync(read)).GetProperty("response").GetProperty("value");
            Assert.AreEqual("base", value.GetProperty("name").GetString());
            Assert.IsFalse(value.TryGetProperty("hidden", out _));

            read = await http.GetAsync(root + "/arrayValues");
            value = (await ReadJsonAsync(read)).GetProperty("response").GetProperty("value");
            Assert.AreEqual("initial", value[0][0].GetProperty("name").GetString());
            Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsync(root + "/arrayValues", Body(new[] { new { name = "new" } }))).StatusCode);
            read = await http.GetAsync(root + "/arrayValues/1");
            value = (await ReadJsonAsync(read)).GetProperty("response").GetProperty("value");
            Assert.AreEqual("new", value[0].GetProperty("name").GetString());
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await http.PostAsync(root + "/arrayValues/1", Body(new { name = "extra" }))).StatusCode);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await http.DeleteAsync(root + "/arrayValues/1/0")).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await http.PutAsync(root + "/arrayValues/1/0", Body(new { name = "updated" }))).StatusCode);
            read = await http.GetAsync(root + "/arrayValues/1/0/name");
            Assert.AreEqual("updated", (await ReadJsonAsync(read)).GetProperty("response").GetProperty("value").GetString());
        }

        [TestMethod]
        public async Task ConcurrentListAppendsDoNotOverwriteElements()
        {
            const string root = "/stateflows/entities/accessApi/concurrent/numbers";
            var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(number => http.PostAsync(root, Body(number))));
            foreach (var response in responses)
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            var read = await ReadJsonAsync(await http.GetAsync(root));
            var values = read.GetProperty("response").GetProperty("value").EnumerateArray()
                .Select(item => item.GetInt32()).OrderBy(item => item).ToArray();
            CollectionAssert.AreEqual(Enumerable.Range(0, 8).ToArray(), values);
        }

        [TestMethod]
        public async Task StructuredElementsCanBeInsertedAddressedAndDeleted()
        {
            const string root = "/stateflows/entities/accessApi/elements";
            var person = new { name = "inserted" };
            Assert.AreEqual(HttpStatusCode.OK, (await http.PutAsync(root + "/writableValues/0", Body(person))).StatusCode);
            var read = await http.GetAsync(root + "/writableValues/0/name");
            Assert.AreEqual("inserted", (await ReadJsonAsync(read)).GetProperty("response").GetProperty("value").GetString());
            Assert.AreEqual(HttpStatusCode.OK, (await http.PutAsync(root + "/writableIndex/a%27b", Body(person))).StatusCode);
            read = await http.GetAsync(root + "/writableIndex/a%27b/name");
            Assert.AreEqual("inserted", (await ReadJsonAsync(read)).GetProperty("response").GetProperty("value").GetString());
            Assert.AreEqual(HttpStatusCode.OK, (await http.DeleteAsync(root + "/writableIndex/a%27b")).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await http.DeleteAsync(root + "/writableValues/0")).StatusCode);
            foreach (var key in new[] { "a/b", "a%2Fb", "a\\b" })
            {
                var encoded = Uri.EscapeDataString(key);
                Assert.AreEqual(HttpStatusCode.OK, (await http.PutAsync(root + "/writableIndex/" + encoded, Body(person))).StatusCode, key);
                read = await http.GetAsync(root + "/writableIndex/" + encoded + "/name");
                Assert.AreEqual(HttpStatusCode.OK, read.StatusCode, key);
                Assert.AreEqual("inserted", (await ReadJsonAsync(read)).GetProperty("response").GetProperty("value").GetString(), key);
            }
            read = await http.GetAsync(root + "/writableIndex/a%2Fb/name/");
            Assert.AreEqual(HttpStatusCode.OK, read.StatusCode);
        }

        [TestMethod]
        public async Task NoApiMappingExcludesElementsAndAccessorRoutesWithoutChangingBehavior()
        {
            const string root = "/stateflows/entities/excluded/a";
            Assert.AreEqual(HttpStatusCode.Created,
                (await http.PostAsync(root + "/initialize", Body(new { }))).StatusCode);

            foreach (var field in new[] { "hiddenProperty", "hiddenAccessors", "hiddenComputed" })
            {
                Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync(root + "/" + field)).StatusCode);
                Assert.AreEqual(HttpStatusCode.NotFound, (await http.PutAsync(root + "/" + field, Body(1))).StatusCode);
            }
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await http.GetAsync(root + "/hiddenGetter")).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await http.PutAsync(root + "/hiddenGetter", Body(4))).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync(root + "/hiddenSetter")).StatusCode);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await http.PutAsync(root + "/hiddenSetter", Body(5))).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound,
                (await http.PostAsync(root + "/hiddenApiMutation", Body(new { amount = 1 }))).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound,
                (await http.PostAsync(root + "/hiddenApiStructMutation", Body(new { amount = 1 }))).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync(root + "/hiddenApiProjection")).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync(root + "/hiddenApiProjection?stream=true")).StatusCode);

            var links = GetLinks(await ReadJsonAsync(await http.GetAsync(root + "/status")));
            CollectionAssert.Contains(links, "PUT hiddenGetter");
            CollectionAssert.Contains(links, "GET hiddenSetter");
            CollectionAssert.Contains(links, "GET visible");
            CollectionAssert.Contains(links, "PUT visible");
            foreach (var excluded in new[]
            {
                "GET hiddenGetter", "PUT hiddenSetter", "GET hiddenProperty", "PUT hiddenProperty",
                "GET hiddenAccessors", "PUT hiddenAccessors", "GET hiddenComputed",
                "POST hiddenApiMutation", "POST hiddenApiStructMutation", "GET hiddenApiProjection"
            })
                CollectionAssert.DoesNotContain(links, excluded);

            using var scope = app!.Services.CreateScope();
            using var behavior = scope.ServiceProvider.GetRequiredService<IBehaviorFactory>()
                .CreateBehavior(new EntityId("excluded", "a"));
            Assert.AreEqual(EventStatus.Consumed, (await behavior.SendAsync(new HiddenApiMutation(2))).Status);
            Assert.AreEqual(EventStatus.Consumed, (await behavior.SendAsync(new HiddenApiStructMutation(3))).Status);
            var projection = await behavior.RequestAsync(new ProjectionRequest<HiddenApiProjection>());
            Assert.AreEqual(5, projection.Response.Count, "NoApiMapping must only affect HTTP mapping.");
        }

        [TestMethod]
        public async Task ClassesAndInstancesAreListed()
        {
            StringAssert.Contains(await http.GetStringAsync("/stateflows/classes/entities"), "\"counter\"");

            Assert.AreEqual(HttpStatusCode.Created, (await http.PostAsync("/stateflows/entities/counter/a/initialize", Body(new { }))).StatusCode);

            StringAssert.Contains(await http.GetStringAsync("/stateflows/entities/counter"), "\"a\"");
            StringAssert.Contains(await http.GetStringAsync("/stateflows/entities"), "\"a\"");
        }

        [TestMethod]
        public async Task StandardEndpointsFollowEntityLifecycle()
        {
            var status = await http.GetAsync("/stateflows/entities/counter/a/status");
            Assert.AreEqual(HttpStatusCode.OK, status.StatusCode);
            var body = await ReadJsonAsync(status);
            Assert.AreEqual("NotInitialized", GetStatusText(body));
            CollectionAssert.Contains(GetLinks(body), "POST initialize");
            CollectionAssert.DoesNotContain(GetLinks(body), "POST counterIncrement");

            Assert.AreEqual(HttpStatusCode.Conflict,
                (await http.PostAsync("/stateflows/entities/counter/a/counterIncrement?implicitInitialization=false", Body(new { amount = 1 }))).StatusCode,
                "Mutations without implicit initialization are rejected for an uninitialized entity.");

            var initialize = await http.PostAsync("/stateflows/entities/counter/a/initialize", Body(new { }));
            Assert.AreEqual(HttpStatusCode.Created, initialize.StatusCode);

            body = await ReadJsonAsync(await http.GetAsync("/stateflows/entities/counter/a/status"));
            Assert.AreEqual("Initialized", GetStatusText(body));
            var links = GetLinks(body);
            CollectionAssert.IsSubsetOf(
                new[] { "POST counterIncrement", "GET count", "PUT count", "GET label", "PUT secret", "GET counterView", "GET counterSummary", "GET status", "GET notifications", "DELETE reset" },
                links);
            CollectionAssert.DoesNotContain(links, "POST initialize");
            CollectionAssert.DoesNotContain(links, "GET hidden");

            var reset = await http.DeleteAsync("/stateflows/entities/counter/a");
            Assert.AreEqual(HttpStatusCode.OK, reset.StatusCode);
            Assert.AreEqual("NotInitialized", GetStatusText(await ReadJsonAsync(reset)));

            body = await ReadJsonAsync(await http.GetAsync("/stateflows/entities/counter/a/status"));
            Assert.AreEqual("NotInitialized", GetStatusText(body));
        }

        [TestMethod]
        public async Task MutationsAndFieldsAreExposedAccordingToAccess()
        {
            var mutation = await http.PostAsync("/stateflows/entities/counter/a/counterIncrement", Body(new { amount = 2 }));
            Assert.AreEqual(HttpStatusCode.OK, mutation.StatusCode, await mutation.Content.ReadAsStringAsync());

            var count = await http.GetAsync("/stateflows/entities/counter/a/count");
            Assert.AreEqual(HttpStatusCode.OK, count.StatusCode);
            var body = await ReadJsonAsync(count);
            Assert.AreEqual(2, body.GetProperty("response").GetProperty("value").GetInt32());
            Assert.AreEqual("Count", body.GetProperty("response").GetProperty("name").GetString());

            Assert.AreEqual(HttpStatusCode.OK, (await http.PutAsync("/stateflows/entities/counter/a/count", Body(5))).StatusCode);
            body = await ReadJsonAsync(await http.GetAsync("/stateflows/entities/counter/a/count"));
            Assert.AreEqual(5, body.GetProperty("response").GetProperty("value").GetInt32());

            Assert.AreEqual(HttpStatusCode.OK, (await http.PutAsync("/stateflows/entities/counter/a/secret", Body("s3cret"))).StatusCode);
            body = await ReadJsonAsync(await http.GetAsync("/stateflows/entities/counter/a/counterSummary"));
            Assert.AreEqual("s3cret:5", body.GetProperty("response").GetProperty("text").GetString());

            Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync("/stateflows/entities/counter/a/label")).StatusCode);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await http.PutAsync("/stateflows/entities/counter/a/label", Body("x"))).StatusCode,
                "Fields without Set access have no PUT endpoint.");
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await http.GetAsync("/stateflows/entities/counter/a/secret")).StatusCode,
                "Fields without Get access have no GET endpoint.");
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync("/stateflows/entities/counter/a/hidden")).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.PutAsync("/stateflows/entities/counter/a/hidden", Body(1))).StatusCode);
        }

        [TestMethod]
        public async Task ReadEndpointsDoNotInitializeImplicitlyByDefault()
        {
            Assert.AreEqual(HttpStatusCode.Conflict, (await http.GetAsync("/stateflows/entities/counter/b/count")).StatusCode);
            Assert.AreEqual(HttpStatusCode.Conflict, (await http.GetAsync("/stateflows/entities/counter/b/counterView")).StatusCode);
            Assert.AreEqual("NotInitialized", GetStatusText(await ReadJsonAsync(await http.GetAsync("/stateflows/entities/counter/b/status"))));

            var view = await http.GetAsync("/stateflows/entities/counter/b/counterView?implicitInitialization=true");
            Assert.AreEqual(HttpStatusCode.OK, view.StatusCode);
            Assert.AreEqual(0, (await ReadJsonAsync(view)).GetProperty("response").GetProperty("count").GetInt32());
            Assert.AreEqual("Initialized", GetStatusText(await ReadJsonAsync(await http.GetAsync("/stateflows/entities/counter/b/status"))));
        }

        [TestMethod]
        public async Task InitializersReplaceInitializeEndpoint()
        {
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.PostAsync("/stateflows/entities/account/a/initialize", Body(new { }))).StatusCode);

            var status = await ReadJsonAsync(await http.GetAsync("/stateflows/entities/account/a/status"));
            CollectionAssert.Contains(GetLinks(status), "POST accountOpen");

            var open = await http.PostAsync("/stateflows/entities/account/a/accountOpen", Body(new { owner = "John" }));
            Assert.AreEqual(HttpStatusCode.Created, open.StatusCode, await open.Content.ReadAsStringAsync());

            var owner = await ReadJsonAsync(await http.GetAsync("/stateflows/entities/account/a/owner"));
            Assert.AreEqual("John", owner.GetProperty("response").GetProperty("value").GetString());

            Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsync("/stateflows/entities/account/a/accountRename", Body(new { owner = "Jane" }))).StatusCode);
            owner = await ReadJsonAsync(await http.GetAsync("/stateflows/entities/account/a/owner"));
            Assert.AreEqual("Jane", owner.GetProperty("response").GetProperty("value").GetString());
        }

        [TestMethod]
        public async Task PublishedProjectionStreamsCurrentValueAndRecalculations()
        {
            Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsync("/stateflows/entities/counter/a/counterIncrement", Body(new { amount = 3 }))).StatusCode);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var request = new HttpRequestMessage(HttpMethod.Get, "/stateflows/entities/counter/a/counterView?stream=true");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.AreEqual("text/event-stream", response.Content.Headers.ContentType?.MediaType);

            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));

            var first = await ReadEventAsync(reader, timeout.Token);
            Assert.AreEqual(3, first.GetProperty("payload").GetProperty("count").GetInt32());

            Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsync("/stateflows/entities/counter/a/counterIncrement", Body(new { amount = 4 }))).StatusCode);

            var next = await ReadEventAsync(reader, timeout.Token);
            Assert.AreEqual(7, next.GetProperty("payload").GetProperty("count").GetInt32());
        }

        [TestMethod]
        public async Task UnpublishedProjectionIgnoresStreamOutsideDispatchMode()
        {
            Assert.AreEqual(HttpStatusCode.Created, (await http.PostAsync("/stateflows/entities/counter/a/initialize", Body(new { }))).StatusCode);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var response = await http.GetAsync("/stateflows/entities/counter/a/counterSummary?stream=true", timeout.Token);

            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.AreEqual("application/json", response.Content.Headers.ContentType?.MediaType);
            Assert.AreEqual(":0", (await ReadJsonAsync(response)).GetProperty("response").GetProperty("text").GetString());
        }

        [TestMethod]
        public async Task ConflictingRoutesFailMapping()
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.SetMinimumLevel(LogLevel.Error);
            builder.Services.AddStateflows(b => b
                .AddLegacyRuntime()
                .AddEntities(entities => entities
                    .AddEntity<IConflictingApiTemplate>("conflicting")
                )
            );

            await using var conflictingApp = builder.Build();

            var exception = Assert.ThrowsExactly<InvalidOperationException>(() => conflictingApp.MapStateflowsMinimalAPIsEndpoints());
            StringAssert.Contains(exception.Message, "GET /entities/conflicting/{instance}/status");
        }

        [TestMethod]
        public async Task ConflictingConfiguredNestedRoutesFailMapping()
        {
            var builder = WebApplication.CreateBuilder();
            builder.Services.AddStateflows(b => b.AddLegacyRuntime().AddEntities(entities =>
                entities.AddEntity<IConflictingNestedApiTemplate>("nestedConflict")));
            await using var conflictingApp = builder.Build();
            var exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
                conflictingApp.MapStateflowsMinimalAPIsEndpoints(api => api.ConfigureEntities(entities =>
                    entities.ConfigureEntity("nestedConflict", entity =>
                        entity.ConfigureEventEndpoint<FieldStateRequest<string>>(endpoint =>
                            endpoint.UpdateRoute(route => route.Replace("/second/", "/first/")))))));
            StringAssert.Contains(exception.Message, "conflicts with endpoint");
        }

        [TestMethod]
        public async Task ConflictingCollectionParametersFailMapping()
        {
            var builder = WebApplication.CreateBuilder();
            builder.Services.AddStateflows(b => b.AddLegacyRuntime().AddEntities(entities =>
                entities.AddEntity<IConflictingCollectionApiTemplate>("collectionConflict")));
            await using var conflictingApp = builder.Build();
            var exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
                conflictingApp.MapStateflowsMinimalAPIsEndpoints(api => api.ConfigureEntities(entities =>
                    entities.ConfigureEntity("collectionConflict", entity =>
                        entity.ConfigureEventEndpoint<FieldStateRequest<int>>(endpoint =>
                            endpoint.UpdateRoute(route => route.Replace("/second/", "/first/")))))));
            StringAssert.Contains(exception.Message, "conflicts with endpoint");
        }

        private static async Task<JsonElement> ReadEventAsync(StreamReader reader, CancellationToken cancellationToken)
        {
            while (true)
            {
                var line = await reader.ReadLineAsync(cancellationToken);
                if (line == null)
                {
                    throw new EndOfStreamException("Event stream ended unexpectedly.");
                }

                if (line.StartsWith("data: "))
                {
                    return JsonDocument.Parse(line["data: ".Length..]).RootElement;
                }
            }
        }
    }
}
