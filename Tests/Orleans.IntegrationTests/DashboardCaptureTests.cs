using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Stateflows;
using Stateflows.Actions;
using Stateflows.Common;
using Stateflows.StateMachines;
using Stateflows.Tools.Dashboard.Inspection;

namespace Orleans.IntegrationTests;

[TestClass]
public sealed class DashboardCaptureTests
{
    private const string Api = "/stateflows/inspection/api/v1/traces/";
    private const string Token = "dashboard-capture-test-credential-123456";

    [AttributeUsage(AttributeTargets.Property)]
    private sealed class PrivateAttribute : Attribute;
    private sealed record Message([property: Private] string Secret, int Value);
    private sealed class Masker : IStateflowsObfuscator
    {
        public object? Obfuscate(object? value, MemberInfo? member)
            => member?.GetCustomAttribute<PrivateAttribute>() is not null || value is string text && text == "private"
                ? "***" : value;
    }

    private sealed class FailingObfuscator : IStateflowsObfuscator
    {
        public object? Obfuscate(object? value, MemberInfo? member) => throw new InvalidOperationException("private");
    }

    [TestMethod]
    public async Task CaptureUsesInjectedObfuscatorAndValueAuthorizationWithoutChangingTheMessage()
    {
        var canRead = true;
        await using var app = CreateApp(new Masker(), () => canRead);
        await app.StartAsync();
        using var http = Client(app);
        (await http.PostAsync(Api + "resume", null)).EnsureSuccessStatusCode();
        var trace = Guid.NewGuid();
        var message = new Message("private", 17);
        var mutableHeader = new List<int> { 2 };
        await SendAsync(app, trace, message, new() { ["custom"] = "private", ["copied"] = mutableHeader });
        mutableHeader.Add(9);
        var stored = app.Services.GetRequiredService<IDashboardTraceStore>().Snapshot().Entries
            .Single(entry => entry.TraceId == trace && entry.Kind == "execution.start");
        Assert.AreEqual("captured", stored.Data?.Status);
        Assert.AreEqual("***", stored.Data!.Event!.Value.GetProperty("Secret").GetString());
        Assert.AreEqual("***", stored.Data.Headers!.Value.GetProperty("custom").GetString());
        Assert.AreEqual(1, stored.Data.Headers.Value.GetProperty("copied").GetProperty("$values").GetArrayLength());
        Assert.AreEqual("private", message.Secret);
        Assert.IsFalse(stored.Data.Event.Value.GetRawText().Contains("private"));
        var visible = await SnapshotAsync(http, trace);
        Assert.AreEqual("captured", Execution(visible).GetProperty("data").GetProperty("status").GetString());
        canRead = false;
        var hidden = Execution(await SnapshotAsync(http, trace)).GetProperty("data");
        Assert.AreEqual("not-authorized", hidden.GetProperty("status").GetString());
        Assert.AreEqual(JsonValueKind.Null, hidden.GetProperty("event").ValueKind);
        Assert.AreEqual(JsonValueKind.Null, hidden.GetProperty("headers").ValueKind);
        Assert.IsFalse(hidden.GetRawText().Contains("custom"));
    }

    [TestMethod]
    public async Task OwnershipMetadataAndCapturedHeadersRespectRelatedBehaviorVisibility()
    {
        await using var app = CreateApp();
        await app.StartAsync();
        using var http = Client(app);
        var store = app.Services.GetRequiredService<IDashboardTraceStore>();
        foreach (var hidden in new[] { "owner", "parent", "neither" })
        {
            BehaviorId owner = new StateMachineId(hidden == "owner" ? "hidden" : "owner", "one");
            BehaviorId parent = new StateMachineId(hidden == "parent" ? "hidden" : "parent", "two");
            var trace = Guid.NewGuid();
            store.Append(new(trace, "host", DateTimeOffset.UtcNow, "execution.start", Guid.NewGuid(),
                new ActionId("capture", "child"), 1,
                Data: new("captured", Headers: JsonSerializer.SerializeToElement(new { owner, parent })),
                OwnerId: owner, ParentId: parent));
            var entry = Execution(await SnapshotAsync(http, trace));
            Assert.AreEqual(hidden == "owner", entry.GetProperty("ownerId").ValueKind == JsonValueKind.Null);
            Assert.AreEqual(hidden == "parent", entry.GetProperty("parentId").ValueKind == JsonValueKind.Null);
            Assert.AreEqual(hidden == "neither" ? "captured" : "not-authorized",
                entry.GetProperty("data").GetProperty("status").GetString());
            Assert.IsFalse(entry.GetRawText().Contains("\"hidden\""));
        }
    }

    [TestMethod]
    public async Task FailedAndOversizedCapturesNeverStoreTheOriginalDataOrFailExecution()
    {
        foreach (var failing in new[] { false, true })
        {
            await using var app = CreateApp(failing ? new FailingObfuscator() : new NoOpStateflowsObfuscator());
            await app.StartAsync();
            using var http = Client(app);
            (await http.PostAsync(Api + "resume", null)).EnsureSuccessStatusCode();
            var trace = Guid.NewGuid();
            await SendAsync(app, trace, failing ? "private" : new string('x', 70 * 1024));
            var data = Execution(await SnapshotAsync(http, trace)).GetProperty("data");
            Assert.AreEqual(failing ? "unavailable" : "too-large", data.GetProperty("status").GetString());
            Assert.AreEqual(JsonValueKind.Null, data.GetProperty("event").ValueKind);
            Assert.AreEqual(JsonValueKind.Null, data.GetProperty("headers").ValueKind);
        }
    }

    [TestMethod]
    public async Task ClearDoesNotChangeCollectionStateAndPreClearAttemptsCannotReappear()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = CreateApp(execute: async () => { entered.TrySetResult(); await release.Task; });
        await app.StartAsync();
        using var http = Client(app);
        using (var anonymous = Client(app, false))
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.DeleteAsync(Api)).StatusCode);
        (await http.PostAsync(Api + "resume", null)).EnsureSuccessStatusCode();
        var pending = SendAsync(app, Guid.NewGuid(), "in-flight");
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            (await http.DeleteAsync(Api)).EnsureSuccessStatusCode();
            Assert.IsTrue((await SnapshotAsync(http)).GetProperty("enabled").GetBoolean());
        }
        finally { release.TrySetResult(); }
        await pending;
        Assert.IsEmpty(app.Services.GetRequiredService<IDashboardTraceStore>().Snapshot().Entries);
        await SendAsync(app, Guid.NewGuid(), "after-clear");
        Assert.IsNotEmpty(app.Services.GetRequiredService<IDashboardTraceStore>().Snapshot().Entries);
        (await http.PostAsync(Api + "pause", null)).EnsureSuccessStatusCode();
        (await http.DeleteAsync(Api)).EnsureSuccessStatusCode();
        var paused = await SnapshotAsync(http);
        Assert.IsFalse(paused.GetProperty("enabled").GetBoolean());
        Assert.AreEqual(0, paused.GetProperty("traces").GetArrayLength());
    }

    private static WebApplication CreateApp(IStateflowsObfuscator? obfuscator = null, Func<bool>? canRead = null,
        Func<Task>? execute = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Stateflows:Dashboard:AccessToken"] = Token
        });
        if (obfuscator is not null) builder.Services.AddSingleton(obfuscator);
        builder.Services.AddStateflows(sf => sf.AddLegacyRuntime().AddDashboard()
            .AddDashboardInspection(new InspectionOptions
            {
                EnableTraceHeaders = true, EnableTraceCollection = true,
                CanInspect = (_, tenant, id) => tenant == "host" && id.Name != "hidden",
                CanReadValues = (_, _, _) => canRead?.Invoke() ?? true
            })
            .AddActions(actions => actions.AddAction("capture", _ => execute?.Invoke() ?? Task.CompletedTask)));
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseStateflowsDashboard();
        return app;
    }

    private static HttpClient Client(WebApplication app, bool authenticated = true)
    {
        var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        if (authenticated) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        return http;
    }

    private static async Task SendAsync<T>(WebApplication app, Guid trace, T message, Dictionary<string, object>? headers = null)
    {
        using var scope = app.Services.CreateScope();
        var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
        Assert.IsTrue(locator.TryLocateBehavior(new ActionId("capture", Guid.NewGuid().ToString("N")), out var behavior));
        using (behavior)
        {
            headers ??= [];
            headers[TraceHeaders.TraceId] = trace.ToString("D");
            Assert.AreEqual(EventStatus.Consumed, (await behavior.SendAsync(message, headers)).Status);
        }
    }

    private static async Task<JsonElement> SnapshotAsync(HttpClient http, Guid? trace = null)
    {
        using var response = await http.GetAsync(trace is null ? Api : $"{Api}?traceId={trace}");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private static JsonElement Execution(JsonElement snapshot)
        => snapshot.GetProperty("entries").EnumerateArray().Single(entry => entry.GetProperty("kind").GetString() == "execution.start");
}
