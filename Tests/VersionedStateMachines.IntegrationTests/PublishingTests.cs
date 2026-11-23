using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Stateflows.Common;

namespace VersionedStateMachines.IntegrationTests;

[TestClass]
public sealed class PublishingTests
{
    private WebApplicationFactory<Program> factory = null!;
    private HttpClient http = null!;
    private const string Api = "/stateflows/stateMachines/DocumentPublishing";

    [TestInitialize]
    public void Initialize()
    {
        factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Development"));
        http = factory.CreateClient();
        http.Timeout = TimeSpan.FromSeconds(15);
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        http.Dispose();
        await factory.DisposeAsync();
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task DefinitionsHaveDistinctWorkflowsEndpointsAndLinks(int version)
    {
        var root = $"{Api}/{Guid.NewGuid():N}";
        using var submit = new HttpRequestMessage(HttpMethod.Post, root + "/submit")
        {
            Content = EventBody()
        };
        if (version == 1)
            submit.Headers.Add(EventHeaderNames.BehaviorVersion, "1");
        using var submitted = await http.SendAsync(submit);
        Assert.AreEqual(HttpStatusCode.OK, submitted.StatusCode, await submitted.Content.ReadAsStringAsync());
        var snapshot = await Snapshot(root + "/summary");
        Assert.AreEqual(version, snapshot.GetProperty("metadata").GetProperty("definitionVersion").GetInt32());
        CollectionAssert.Contains(States(snapshot), version == 1 ? "ReadyToPublish" : "InReview");
        var ownPolicy = version == 1 ? "/direct-publishing" : "/review-policy";
        var otherPolicy = version == 1 ? "/review-policy" : "/direct-publishing";
        CollectionAssert.Contains(Links(snapshot), root + ownPolicy);
        CollectionAssert.DoesNotContain(Links(snapshot), root + otherPolicy);
        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync(root + ownPolicy)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync(root + otherPolicy)).StatusCode);
        using (var policy = JsonDocument.Parse(await http.GetStringAsync(root + "/policy")))
            Assert.AreEqual(version == 1 ? JsonValueKind.String : JsonValueKind.Object, policy.RootElement.ValueKind);

        if (version == 2)
        {
            CollectionAssert.Contains(Links(snapshot), root + "/review-checklist");
            Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync(root + "/review-checklist")).StatusCode);
            Assert.AreEqual(HttpStatusCode.Conflict, (await http.PostAsync(root + "/publish", EventBody())).StatusCode);
            CollectionAssert.Contains(States(await Snapshot(root + "/status")), "InReview");
            Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsync(root + "/reject", EventBody())).StatusCode);
            CollectionAssert.Contains(States(await Snapshot(root + "/status")), "Draft");
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync(root + "/review-checklist")).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsync(root + "/submit", EventBody())).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsync(root + "/approve", EventBody())).StatusCode);
        }
        else
        {
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.PostAsync(root + "/approve", EventBody())).StatusCode);
        }

        var ready = await Snapshot(root + "/summary");
        CollectionAssert.Contains(States(ready), "ReadyToPublish");
        CollectionAssert.DoesNotContain(Links(ready), root + "/review-checklist");
        Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync(root + "/review-checklist")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsync(root + "/publish", EventBody())).StatusCode);
        var published = await Snapshot(root + "/summary");
        CollectionAssert.Contains(States(published), "Published");
        Assert.AreEqual(version, published.GetProperty("metadata").GetProperty("definitionVersion").GetInt32());
    }

    [TestMethod]
    public async Task VersionHeadersPreviewWithoutPinningAndRejectMismatchesWithoutChangingState()
    {
        var root = $"{Api}/{Guid.NewGuid():N}";
        http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, "1");
        Assert.AreEqual(1, (await Snapshot(root + "/status")).GetProperty("metadata").GetProperty("definitionVersion").GetInt32());
        http.DefaultRequestHeaders.Clear();
        Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsync(root + "/submit", EventBody())).StatusCode);
        Assert.AreEqual(2, (await Snapshot(root + "/status")).GetProperty("metadata").GetProperty("definitionVersion").GetInt32());

        foreach (var header in new[] { "1", "invalid", "0", "99" })
        {
            http.DefaultRequestHeaders.Remove(EventHeaderNames.BehaviorVersion);
            http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, header);
            Assert.AreEqual(HttpStatusCode.Conflict, (await http.PostAsync(root + "/approve", EventBody())).StatusCode);
            Assert.AreEqual(HttpStatusCode.Conflict, (await http.GetAsync(root + "/summary")).StatusCode);
        }

        http.DefaultRequestHeaders.Clear();
        var unchanged = await Snapshot(root + "/status");
        CollectionAssert.Contains(States(unchanged), "InReview");
        Assert.AreEqual(2, unchanged.GetProperty("metadata").GetProperty("definitionVersion").GetInt32());
        http.DefaultRequestHeaders.Add(EventHeaderNames.BehaviorVersion, "2");
        Assert.AreEqual(HttpStatusCode.OK, (await http.PostAsync(root + "/approve", EventBody())).StatusCode);
    }

    [TestMethod]
    public async Task ScalarAndOpenApiExposeTheUnionOfVersionedEndpoints()
    {
        foreach (var endpoint in new[] { "/stateflows/classes", "/stateflows/classes/stateMachines" })
        {
            using var classes = JsonDocument.Parse(await http.GetStringAsync(endpoint));
            var workflow = classes.RootElement.EnumerateArray().Single(item =>
                item.GetProperty("type").GetString() == "StateMachine" &&
                item.GetProperty("name").GetString() == "DocumentPublishing");
            CollectionAssert.AreEqual(new[] { 1, 2 }, workflow.GetProperty("versions").EnumerateArray().Select(version => version.GetInt32()).ToArray());
        }

        using var scalar = await http.GetAsync("/scalar/v1");
        Assert.AreEqual(HttpStatusCode.OK, scalar.StatusCode);
        using var response = await http.GetAsync("/openapi/v1.json");
        var body = await response.Content.ReadAsStringAsync();
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, body);
        using var document = JsonDocument.Parse(body);
        var paths = document.RootElement.GetProperty("paths").EnumerateObject().Select(path => path.Name).ToArray();
        foreach (var suffix in new[] { "/summary", "/policy", "/direct-publishing", "/review-policy", "/review-checklist", "/submit", "/approve", "/publish" })
            Assert.AreEqual(1, paths.Count(path => path == Api + "/{instance}" + suffix), suffix);

        foreach (var path in document.RootElement.GetProperty("paths").EnumerateObject()
                     .Where(path => path.Name.StartsWith(Api, StringComparison.Ordinal)))
        {
            foreach (var operation in path.Value.EnumerateObject())
            {
                var expected = path.Name.EndsWith("/direct-publishing") ? new[] { 1 }
                    : new[] { "/review-policy", "/review-checklist", "/approve", "/reject" }.Any(path.Name.EndsWith) ? new[] { 2 }
                    : new[] { 1, 2 };
                StringAssert.Contains(operation.Value.GetProperty("description").GetString()!,
                    $"Supported behavior definition versions: {string.Join(", ", expected)}.");
                if (!path.Name.Contains("{instance}"))
                    continue;

                var header = operation.Value.GetProperty("parameters").EnumerateArray().Single(parameter =>
                    parameter.GetProperty("in").GetString() == "header" &&
                    parameter.GetProperty("name").GetString() == EventHeaderNames.BehaviorVersion);
                CollectionAssert.AreEqual(expected,
                    header.GetProperty("schema").GetProperty("enum").EnumerateArray().Select(version => version.GetInt32()).ToArray(),
                    path.Name);
            }
        }
        Assert.AreEqual(2, document.RootElement.GetProperty("paths").GetProperty(Api + "/{instance}/policy")
            .GetProperty("get").GetProperty("responses").GetProperty("200").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema").GetProperty("oneOf").GetArrayLength());
    }

    private static StringContent EventBody() => new("{}", Encoding.UTF8, "application/json");

    private async Task<JsonElement> Snapshot(string path)
    {
        using var response = await http.GetAsync(path);
        var body = await response.Content.ReadAsStringAsync();
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, body);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    private static string[] States(JsonElement snapshot)
        => [snapshot.GetProperty("metadata").GetProperty("currentStates").GetProperty("root").GetProperty("value").GetString()!];

    private static string[] Links(JsonElement snapshot)
        => snapshot.GetProperty("links").EnumerateArray().Select(link => link.GetProperty("href").GetString()!).ToArray();
}
