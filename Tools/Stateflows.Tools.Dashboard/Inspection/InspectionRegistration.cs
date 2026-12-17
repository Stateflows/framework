using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Stateflows.Actions;
using Stateflows.Activities;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Registration.Interfaces;
using Stateflows.Entities;
using Stateflows.StateMachines;
using Stateflows.Tools.Dashboard.Inspection.Definitions;
using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Stateflows.Tools.Dashboard.Inspection;

/// <summary>Registers the opt-in Svelte dashboard independently of the application's behavior endpoints.</summary>
public static class InspectionRegistration
{
    private const string Mount = "/stateflows/inspection";
    private static readonly TimeSpan ProbeLimit = TimeSpan.FromSeconds(2);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public static IStateflowsBuilder AddDashboardInspection(this IStateflowsBuilder builder, InspectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.TraceEntryLimit <= 0) throw new ArgumentOutOfRangeException(nameof(options.TraceEntryLimit));
        if (options.EnableTraceCollection && !options.EnableTraceHeaders)
            throw new InvalidOperationException("Trace collection requires EnableTraceHeaders.");
        builder.ServiceCollection.AddSingleton(options);
        builder.ServiceCollection.TryAddSingleton<DefinitionCatalog>();
        builder.ServiceCollection.TryAddSingleton<LiveDebugger>();
        builder.ServiceCollection.TryAddSingleton<IDashboardTraceStore, MemoryTraceStore>();
        builder.ServiceCollection.TryAddSingleton<TraceCollection>();
        if (options.EnableTraceHeaders)
        {
            builder.AddInterceptor(provider => ActivatorUtilities.CreateInstance<TraceHeaderInterceptor>(provider));
            builder.AddClientInterceptor<TraceHeaderInterceptor>();
        }
        if (!options.EnableLiveDebugging && !options.EnableTraceCollection) return builder;
        builder.ServiceCollection.TryAddScoped<TraceEventCapture>();
        builder.ServiceCollection.TryAddScoped<DebugObserver>();
        return builder
            .AddInterceptor(provider => provider.GetRequiredService<DebugObserver>())
            .AddStateMachines(machines => machines.AddObserver<MachineDebugObserver>())
            .AddActivities(activities => activities.AddObserver<ActivityDebugObserver>())
            .AddActions(actions => actions.AddObserver<ActionDebugObserver>())
            .AddEntities(entities => entities.AddObserver<EntityDebugObserver>());
    }

    public static async Task MapDashboardInspectionAsync(this IEndpointRouteBuilder app)
    {
        MapInspectionEndpoints(app, useDashboardAccess: false);
        await app.ServiceProvider.GetRequiredService<DefinitionCatalog>().LoadAsync(app.ServiceProvider);
    }

    internal static void MapInspectionEndpoints(IEndpointRouteBuilder app, bool useDashboardAccess)
    {
        var options = app.ServiceProvider.GetRequiredService<InspectionOptions>();
        if (options.EnableLiveDebugging && !app.ServiceProvider.GetRequiredService<IHostEnvironment>().IsDevelopment())
            throw new InvalidOperationException("Live inspection may only be mapped in a development host.");
        var catalog = app.ServiceProvider.GetRequiredService<DefinitionCatalog>();

        var api = app.MapGroup(Mount + "/api/v1").RequireAuthorization(options.ReadPolicy);
        if (useDashboardAccess) api.WithMetadata(DashboardAccess.Endpoint).RequireAuthorization(DashboardAccess.Scheme);
        api.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            await catalog.LoadAsync(app.ServiceProvider);
            return await next(context);
        });
        api.MapGet("/definitions", (Access access) =>
        {
            bool Visible(string type, string name) => access.Allows(new(type, name, "", 0));
            bool HiddenEmbed(string? type, string? name) => type is not null && name is not null && !Visible(type, name);
            return Results.Json(new
            {
                machines = catalog.Machines.Where(x => Visible(BehaviorType.StateMachine, x.Name)).Select(x => x with
                {
                    States = x.States.Select(s => HiddenEmbed(s.BehaviorType, s.BehaviorName)
                        ? s with { BehaviorType = null, BehaviorName = null, BehaviorImplementation = null } : s).ToArray()
                }),
                activities = catalog.Activities.Where(x => Visible(BehaviorType.Activity, x.Name)).Select(x => x with
                {
                    Nodes = x.Nodes.Select(n => HiddenEmbed(n.BehaviorType, n.BehaviorName)
                        ? n with { BehaviorType = null, BehaviorName = null, BehaviorImplementation = null } : n).ToArray()
                }),
                actions = catalog.Actions.Where(x => Visible(x.Type, x.Name)),
                entities = catalog.Entities.Where(x => Visible(BehaviorType.Entity, x.Name)).Select(x =>
                    HiddenEmbed(x.ParentType, x.ParentName) ? x with { ParentType = null, ParentName = null } : x),
                liveDebugging = options.EnableLiveDebugging,
                traceCollection = options.EnableTraceCollection
            }, Json);
        });
        api.MapGet("/instances", async (string type, string name, int version, int? offset,
            Access access, HttpContext http, IBehaviorLocator locator, LiveDebugger debugger) =>
        {
            var scope = new InspectionScope(type, name, "", version);
            if (!Known(catalog, scope) || !access.Allows(scope)) return Results.NotFound();
            if (offset is < 0) return Results.BadRequest();
            if (Stateless(catalog, scope)) return Results.Ok(new { coverage = "stateless" });
            var ids = await InstanceIdsAsync(http, access, scope);
            if (ids is null) return Results.Ok(new { coverage = "unavailable" });
            var authorized = ids.Where(id => access.Allows(scope with { Instance = id.Instance }))
                .Distinct().OrderBy(id => id.Instance, StringComparer.Ordinal).ToArray();
            const int pageSize = 16;
            var start = offset ?? 0;
            var batch = authorized.Skip(start).Take(pageSize).ToArray();
            var instances = new List<object>();
            var unknown = 0;
            var elapsed = Stopwatch.StartNew();
            foreach (var id in batch)
            {
                http.RequestAborted.ThrowIfCancellationRequested();
                var status = debugger.IsPaused(access.Tenant, id) ? null
                    : await ProbeAsync(() => ReadStatusAsync(locator, id), ProbeLimit - elapsed.Elapsed, http);
                if (status is null || status.Version <= 0) unknown++;
                else if (status.Version == version) instances.Add(new { id.Instance, status.Status, status.ObservedAt });
            }
            return Results.Ok(new { coverage = unknown > 0 ? "partial" : "available", instances, unknown,
                nextOffset = start < authorized.Length - batch.Length ? (int?)(start + batch.Length) : null });
        });
        api.MapGet("/status", async (string type, string name, string? instance, int version,
            Access access, HttpContext http, IBehaviorLocator locator, LiveDebugger debugger) =>
        {
            var scope = new InspectionScope(type, name, instance ?? "", version);
            if (!Known(catalog, scope) || !access.Allows(scope) || Stateless(catalog, scope)) return Results.NotFound();
            if (debugger.IsPaused(access.Tenant, scope.ToId())) return Results.Conflict(new { error = "Execution is paused." });
            var ids = await InstanceIdsAsync(http, access, scope);
            if (ids is null) return Results.StatusCode(503);
            if (!ids.Contains(scope.ToId())) return Results.NotFound();
            if (await ProbeAsync(() => ReadStatusAsync(locator, scope.ToId()), ProbeLimit, http) is not { Version: > 0 } status)
                return Results.StatusCode(503);
            if (status.Version != scope.Version)
                return access.Allows(scope with { Version = status.Version })
                    ? Results.Ok(status with { States = null, ActiveNodes = null }) : Results.NotFound();
            if (scope.Type == BehaviorType.Entity && access.AllowsValues(scope)
                && !debugger.IsPaused(access.Tenant, scope.ToId()))
                status = status with { Values = await ReadEntityFieldsAsync(catalog, options, locator, scope, http) };
            return Results.Ok(status);
        });

        if (options.EnableTraceCollection)
        {
            var traces = api.MapGroup("/traces");
            traces.MapGet("/", (Guid? traceId, Access access, IDashboardTraceStore store, TraceCollection collection) =>
                Results.Ok(TraceSnapshot(access, store, collection, traceId)));
            traces.MapGet("/stream", StreamTracesAsync);
            traces.MapDelete("/", (TraceCollection collection) =>
            {
                collection.Clear();
                return Results.NoContent();
            }).RequireAuthorization(options.LivePolicy);
            traces.MapPost("/resume", (TraceCollection collection) =>
            {
                collection.SetEnabled(true);
                return Results.NoContent();
            }).RequireAuthorization(options.LivePolicy);
            traces.MapPost("/pause", (TraceCollection collection) =>
            {
                collection.SetEnabled(false);
                return Results.NoContent();
            }).RequireAuthorization(options.LivePolicy);
        }

        if (options.EnableLiveDebugging)
        {
            var live = api.MapGroup("/live").RequireAuthorization(options.LivePolicy);
            live.MapPost("/", (Breakpoint target, Access access, LiveDebugger debugger) =>
            {
                if (target.Scope is not { } scope || !Valid(scope) || !access.Allows(scope)
                    || access.Owner is not { } owner) return Results.NotFound();
                if (!IsTarget(catalog, target) || Stateless(catalog, scope))
                    return Results.BadRequest(new { error = "Unsupported breakpoint target." });
                return debugger.Attach(access.Tenant, owner, target, access.AllowsValues(scope)) is { } id
                    ? Results.Ok(new { id }) : Results.Conflict(new { error = "Instance is already attached or live capacity is full." });
            });
            live.MapGet("/{id:guid}", (Guid id, Access access, LiveDebugger debugger) =>
                AuthorizedScope(id, access, debugger) is { } scope &&
                debugger.Read(id, access.Tenant, access.Owner!, access.AllowsValues(scope)) is { } snapshot
                    ? Results.Ok(snapshot) : Results.NotFound());
            live.MapGet("/{id:guid}/stream", StreamLiveAsync);
            live.MapPost("/{id:guid}/heartbeat", (Guid id, Access access, LiveDebugger debugger) =>
                AuthorizedScope(id, access, debugger) is not null && debugger.Renew(id, access.Tenant, access.Owner!)
                    ? Results.NoContent() : Results.NotFound());
            live.MapPut("/{id:guid}/breakpoints", (Guid id, BreakpointChange change, Access access, LiveDebugger debugger) =>
            {
                if (AuthorizedScope(id, access, debugger) is not { } scope) return Results.NotFound();
                if (!IsTarget(catalog, new(scope, change.Operation, change.ElementId)))
                    return Results.BadRequest(new { error = "Unsupported breakpoint target." });
                return debugger.ChangeBreakpoint(id, access.Tenant, access.Owner!,
                    new(change.Operation, change.ElementId), change.Enabled) ? Results.NoContent() : Results.NotFound();
            });
            live.MapPost("/{id:guid}/continue/{pauseId:guid}", (Guid id, Guid pauseId, Access access, LiveDebugger debugger) =>
                Command(id, "continue", pauseId, access, debugger));
            live.MapPost("/{id:guid}/step/{pauseId:guid}", (Guid id, Guid pauseId, Access access, LiveDebugger debugger) =>
                Command(id, "step", pauseId, access, debugger));
            live.MapDelete("/{id:guid}", (Guid id, Access access, LiveDebugger debugger) =>
                Command(id, "detach", null, access, debugger));
        }

        var assets = Path.Combine(AppContext.BaseDirectory, "InspectionDashboard");
        var index = Path.Combine(assets, "index.html");
        app.MapGet(Mount, () => Results.Redirect(Mount + "/index.html"));
        app.MapGet(Mount + "/index.html", () => File.Exists(index)
            ? Results.File(index, "text/html; charset=utf-8") : Results.NotFound("Build the inspection frontend first."));
        var contentTypes = new FileExtensionContentTypeProvider();
        app.MapGet(Mount + "/assets/{name}", (string name) =>
        {
            if (name.Length > 160 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_'))
                || !contentTypes.TryGetContentType(name, out var mime)) return Results.NotFound();
            var path = Path.Combine(assets, "assets", name);
            return File.Exists(path) ? Results.File(path, mime) : Results.NotFound();
        });
    }

    private static object TraceSnapshot(Access access, IDashboardTraceStore store, TraceCollection collection, Guid? traceId)
    {
        var snapshot = store.Snapshot();
        var entries = snapshot.Entries.Where(entry => entry.Tenant == access.Tenant && entry.Behavior is { } behavior &&
            access.Allows(new(behavior.Type, behavior.Name, behavior.Instance, entry.Version ?? 0)))
            .Select(entry =>
            {
                var scope = new InspectionScope(entry.Behavior!.Value.Type, entry.Behavior.Value.Name,
                    entry.Behavior.Value.Instance, entry.Version ?? 0);
                var senderAllowed = entry.Sender is not { } sender || access.Allows(new(sender.Type, sender.Name, sender.Instance, 0));
                var ownerAllowed = entry.OwnerId is not { } owner || access.Allows(new(owner.Type, owner.Name, owner.Instance, 0));
                var parentAllowed = entry.ParentId is not { } parent || access.Allows(new(parent.Type, parent.Name, parent.Instance, 0));
                return entry with
                {
                    Tenant = "", Sender = senderAllowed ? entry.Sender : null, Actor = senderAllowed ? entry.Actor : null,
                    OwnerId = ownerAllowed ? entry.OwnerId : null, ParentId = parentAllowed ? entry.ParentId : null,
                    Data = entry.Data is null || senderAllowed && ownerAllowed && parentAllowed && access.AllowsValues(scope)
                        ? entry.Data : new("not-authorized")
                };
            }).ToArray();
        var state = collection.State;
        var summaries = entries.GroupBy(entry => entry.TraceId).Select(group => new
        {
            traceId = group.Key,
            lastObserved = group.Max(entry => entry.Timestamp),
            executions = group.Count(entry => entry.Kind == "execution.start"),
            firstExecution = group.Where(entry => entry.Kind == "execution.start").OrderBy(entry => entry.Timestamp)
                .Select(entry => new { behavior = entry.Behavior, eventName = entry.Name }).FirstOrDefault(),
            behaviors = group.Where(entry => entry.Behavior is not null).Select(entry => entry.Behavior!.Value)
                .Distinct().ToArray()
        }).OrderByDescending(item => item.lastObserved).ToArray();
        return new { enabled = state.Enabled, evicted = snapshot.Evicted, failures = state.Failures,
            traces = summaries, entries = traceId is null ? [] : entries.Where(entry => entry.TraceId == traceId).ToArray() };
    }

    private static async Task StreamTracesAsync(IDashboardTraceStore store, TraceCollection collection, HttpContext http,
        IHostApplicationLifetime lifetime)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
        var token = cancellation.Token;
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-store";
        http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();
        try
        {
            while (!token.IsCancellationRequested)
            {
                var storeChange = store.Snapshot().Changed;
                var stateChange = collection.State.Changed;
                await http.Response.WriteAsync("data: changed\n\n", token);
                await http.Response.Body.FlushAsync(token);
                try { await Task.WhenAny(storeChange, stateChange).WaitAsync(TimeSpan.FromSeconds(15), token); }
                catch (TimeoutException) { }
                await Task.Delay(TimeSpan.FromMilliseconds(150), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private static async Task StreamLiveAsync(Guid id, Access access, LiveDebugger debugger, HttpContext http,
        IHostApplicationLifetime lifetime)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
        var token = cancellation.Token;
        if (AuthorizedScope(id, access, debugger) is not { } scope)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-store";
        http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();
        Task? previous = null;
        bool? previousValueAccess = null;
        try
        {
            while (!token.IsCancellationRequested && access.Allows(scope))
            {
                var values = access.AllowsValues(scope);
                if (debugger.Observe(id, access.Tenant, access.Owner!, values) is not { } snapshot) break;
                var (view, changed) = snapshot;
                var message = previous != changed || previousValueAccess != values
                    ? $"data: {JsonSerializer.Serialize(view, Json)}\n\n" : ": heartbeat\n\n";
                await http.Response.WriteAsync(message, token);
                await http.Response.Body.FlushAsync(token);
                previous = changed;
                previousValueAccess = values;
                var remaining = view.ExpiresAt - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero) continue;
                var heartbeat = TimeSpan.FromSeconds(15);
                try { await changed.WaitAsync(remaining < heartbeat ? remaining : heartbeat, token); }
                catch (TimeoutException) { }
            }
            if (!token.IsCancellationRequested)
            {
                await http.Response.WriteAsync("data: null\n\n", token);
                await http.Response.Body.FlushAsync(token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private sealed record Access(ClaimsPrincipal Principal, string Tenant, InspectionOptions Options)
    {
        public string? Owner => Principal.FindFirstValue(ClaimTypes.NameIdentifier);
        public bool Allows(InspectionScope scope) => Options.CanInspect(Principal, Tenant, scope.ToId());
        public bool AllowsValues(InspectionScope scope) => Options.CanReadValues(Principal, Tenant, scope.ToId());

        public static ValueTask<Access> BindAsync(HttpContext context, System.Reflection.ParameterInfo parameter)
        {
            var services = context.RequestServices;
            return ValueTask.FromResult(new Access(context.User,
                services.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId(),
                services.GetRequiredService<InspectionOptions>()));
        }
    }

    private static bool Valid(InspectionScope? scope)
        => scope is { Version: > 0 } && scope.Type is { Length: > 0 and <= 128 }
            && scope.Name is { Length: > 0 and <= 1024 } && scope.Instance is { Length: <= 1024 };

    private static bool Known(DefinitionCatalog catalog, InspectionScope scope)
        => Valid(scope) && catalog.Versions(scope.Type, scope.Name).Contains(scope.Version);

    private static bool Stateless(DefinitionCatalog catalog, InspectionScope scope)
        => catalog.Actions.Any(x => x.Type == scope.Type && x.Name == scope.Name && x.Version == scope.Version && x.Stateless == true);

    private static bool IsTarget(DefinitionCatalog catalog, Breakpoint target)
    {
        var (scope, operation, element) = target;
        if (!catalog.Versions(scope.Type, scope.Name).Contains(scope.Version)) return false;
        return operation switch
        {
            "event" => element is null && !catalog.Actions.Any(x => x.Type == scope.Type && x.Name == scope.Name),
            "action.invoke" => element is null && catalog.Actions.Any(x => x.Type == scope.Type && x.Name == scope.Name),
            "transition.guard" or "transition.effect" => catalog.Machines.Any(x => scope.Type == BehaviorType.StateMachine
                && x.Name == scope.Name && x.Version == scope.Version && x.Transitions.Any(e => e.Id == element)),
            "state.entry" or "state.exit" => catalog.Machines.Any(x => scope.Type == BehaviorType.StateMachine
                && x.Name == scope.Name && x.Version == scope.Version && x.States.Any(e => e.Id == element)),
            "state.entry.action" or "state.exit.action" => element is not null && catalog.Machines.Any(x =>
                scope.Type == BehaviorType.StateMachine && x.Name == scope.Name && x.Version == scope.Version &&
                x.States.Any(e => (operation == "state.entry.action" ? e.EntryActionIds : e.ExitActionIds).Contains(element))),
            "state.do" => catalog.Machines.Any(x => scope.Type == BehaviorType.StateMachine
                && x.Name == scope.Name && x.Version == scope.Version && x.States.Any(e => e.Id == element && e.BehaviorName is not null)),
            "node.execute" => catalog.Activities.Any(x => scope.Type == BehaviorType.Activity && x.Name == scope.Name
                && x.Version == scope.Version && x.Nodes.Any(e => e.Id == element)),
            "flow.activate" or "flow.transform" or "flow.guard" => catalog.Activities.Any(x => scope.Type == BehaviorType.Activity && x.Name == scope.Name
                && x.Version == scope.Version && x.Flows.Any(e => e.Id == element)),
            "entity.mutation" => catalog.Entities.Any(x => scope.Type == BehaviorType.Entity && x.Name == scope.Name
                && x.Version == scope.Version && x.Members.Any(e => e.Id == element && e.Kind == "mutation")),
            "entity.field" => catalog.Entities.Any(x => scope.Type == BehaviorType.Entity && x.Name == scope.Name
                && x.Version == scope.Version && x.Members.Any(e => e.Id == element && e.Kind == "field")),
            _ => false
        };
    }

    private sealed record InstanceStatus(string Status, int Version, string Outcome, string[]? States,
        string[]? ActiveNodes, DateTimeOffset ObservedAt, ValueSnapshot[]? Values = null);

    private static Dictionary<string, object> ReadHeaders() => new() { [EventHeaderNames.NoImplicitInitialization] = true };

    private static async Task<T?> ProbeAsync<T>(Func<Task<T?>> read, TimeSpan remaining, HttpContext http) where T : class
    {
        if (remaining <= TimeSpan.Zero) return null;
        try { return await read().WaitAsync(remaining, http.RequestAborted); }
        catch (TimeoutException)
        {
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(InspectionRegistration))
                .LogDebug("Inspection runtime probe exceeded its time budget");
            return null;
        }
    }

    private static async Task<InstanceStatus?> ReadStatusAsync(IBehaviorLocator locator, BehaviorId id)
    {
        if (!locator.TryLocateBehavior(id, out var behavior)) return null;
        using (behavior)
        {
            var headers = ReadHeaders();
            if (id.Type == BehaviorType.StateMachine)
            {
                var result = await behavior.RequestAsync(new StateMachineInfoRequest(), headers);
                return result.Response is { } info ? Status(info, result.Status,
                    info.CurrentStates?.GetAllNodes().Select(node => node.Value).ToArray(), null) : null;
            }
            if (id.Type == BehaviorType.Activity)
            {
                var result = await behavior.RequestAsync(new ActivityInfoRequest(), headers);
                return result.Response is { } info ? Status(info, result.Status, null,
                    info.ActiveNodes?.GetAllNodes().Skip(1).Select(node => node.Value).ToArray() ?? []) : null;
            }
            var generic = await behavior.GetStatusAsync(headers);
            return generic.Response is { } value ? Status(value, generic.Status, null, null) : null;
        }
    }

    private static InstanceStatus Status(BehaviorInfo info, EventStatus outcome, string[]? states, string[]? activeNodes)
        => new(info.BehaviorStatus.ToString(), info.DefinitionVersion, outcome.ToString(), states, activeNodes, DateTimeOffset.UtcNow);

    private static async Task<ValueSnapshot[]> ReadEntityFieldsAsync(DefinitionCatalog catalog, InspectionOptions options,
        IBehaviorLocator locator, InspectionScope scope, HttpContext http)
    {
        var id = scope.ToId();
        var fields = catalog.Entities.Single(x => x.Name == scope.Name && x.Version == scope.Version).Members;
        var rules = options.Values.Where(rule => rule.Behavior == id.BehaviorClass && rule.ReadField is not null
            && fields.Any(field => field.Kind == "field" && field.Name == rule.Name &&
                field.Type == rule.Type.Name && (field.Access?.Split(", ").Contains("Get") ?? false))).Take(8).ToArray();
        var values = new List<ValueSnapshot>();
        var elapsed = Stopwatch.StartNew();
        foreach (var rule in rules)
            values.Add(await ProbeAsync(() => ReadFieldAsync(rule, locator, scope), ProbeLimit - elapsed.Elapsed, http)
                ?? new(rule.Name, "entity field read", "unavailable", null));
        return values.ToArray();
    }

    private static async Task<ValueSnapshot?> ReadFieldAsync(InspectionValueRule rule, IBehaviorLocator locator, InspectionScope scope)
    {
        if (!locator.TryLocateBehavior(scope.ToId(), out var behavior)) return null;
        using (behavior)
        {
            var headers = ReadHeaders();
            headers[EventHeaderNames.BehaviorVersion] = scope.Version;
            return await rule.ReadField!(behavior, headers);
        }
    }

    private static async Task<BehaviorId[]?> InstanceIdsAsync(HttpContext http, Access access, InspectionScope scope)
    {
        var services = http.RequestServices;
        if (services.GetService<IStateflowsStorage>() is not { } storage) return null;
        var tenant = services.GetRequiredService<ITenantAccessor>();
        var previous = tenant.CurrentTenantId;
        tenant.CurrentTenantId = access.Tenant;
        try { return (await storage.GetAllContextIdsAsync([scope.ToId().BehaviorClass])).ToArray(); }
        catch (NotSupportedException error)
        {
            services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>().CreateLogger(nameof(InspectionRegistration))
                .LogWarning("Inspection instance discovery unavailable ({ErrorType})", error.GetType().Name);
            return null;
        }
        finally { tenant.CurrentTenantId = previous; }
    }

    private static InspectionScope? AuthorizedScope(Guid id, Access access, LiveDebugger debugger)
        => access.Owner is { } owner && debugger.Scope(id, access.Tenant, owner) is { } scope && access.Allows(scope)
            ? scope : null;

    private static IResult Command(Guid id, string command, Guid? pauseId, Access access, LiveDebugger debugger)
        => AuthorizedScope(id, access, debugger) is not null &&
           debugger.Command(id, access.Tenant, access.Owner!, command, pauseId)
            ? Results.NoContent() : Results.NotFound();
}
