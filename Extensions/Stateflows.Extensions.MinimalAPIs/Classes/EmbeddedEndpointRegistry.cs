using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Extensions;

namespace Stateflows.Extensions.MinimalAPIs;

internal sealed class EmbeddedEndpointRegistry(EntityVisitor? entities)
{
    private sealed class Entry(RouteGroupBuilder group, int order)
    {
        public RouteGroupBuilder Group { get; } = group;
        public int Order { get; } = order;
    }

    private readonly Dictionary<object, Entry> entries = new();
    private readonly Dictionary<object, EmbeddedEndpointDispatchGroup> groups = new();
    private int nextOrder;

    private EntityVisitor.EntityDefinition Definition(BehaviorClass owner, string entityName)
    {
        var definitions = entities?.GetEmbeddedDefinitions(owner, entityName);
        if (definitions == null || definitions.Count == 0)
            throw new InvalidOperationException($"Embedded entity '{entityName}' is not registered for '{owner.Type} {owner.Name}'.");
        return definitions.MaxBy(item => item.Version)!;
    }

    internal EntityVisitor.EntityEndpoint Find(BehaviorClass owner, string entityName, string key, string kind,
        Type? type = null, Type? resultType = null)
    {
        var definition = Definition(owner, entityName);
        if (definition.EndpointErrors.TryGetValue(key, out var error))
            throw new InvalidOperationException(error);
        if (!definition.Endpoints.TryGetValue(key, out var endpoint) || endpoint.Kind != kind ||
            type != null && endpoint.Type != type || resultType != null && endpoint.ResultType != resultType ||
            kind is "mutation" or "projection" or "query" && !EntityVisitor.IsMappable(endpoint.Type))
            throw new InvalidOperationException($"Entity operation '{key}' is not exposable on embedded entity '{entityName}'.");
        return endpoint;
    }

    internal (EntityVisitor.EntityEndpoint Definition, string Suffix, Func<HttpContext, bool>? Match) FindField(
        BehaviorClass owner, string entityName, string fieldName, string method, Type? type)
    {
        var kind = method switch
        {
            "GET" => "field-get",
            "PUT" => "field-set",
            "DELETE" => "field-delete",
            _ => throw new InvalidOperationException($"Unsupported field operation '{method}'.")
        };
        var definition = Definition(owner, entityName);
        var key = $"{kind}:{fieldName}";
        if (definition.Endpoints.ContainsKey(key))
            return (Find(owner, entityName, key, kind, type), "/" + fieldName.ToCamelCase(), null);
        foreach (var routes in definition.NestedFieldRoutes)
        {
            if (!fieldName.StartsWith(routes.RootName, StringComparison.Ordinal) ||
                fieldName.Length <= routes.RootName.Length ||
                fieldName[routes.RootName.Length] is not ('.' or '['))
                continue;
            foreach (var operation in routes.Operations())
            {
                if (operation.Method == method && (type == null || operation.Type == type) &&
                    operation.TryGetLiteralRoute(fieldName, out var suffix, out var keys))
                    return (new EntityVisitor.EntityEndpoint(kind, operation.Type, false, operation.Authorization.ToArray(), () => { }),
                        suffix, keys.Count == 0 ? null : context => operation.MatchesLiteralKeys(context, keys));
            }
        }
        throw new InvalidOperationException($"Entity field operation '{method} {fieldName}' is not exposable on embedded entity '{entityName}'.");
    }

    internal RouteGroupBuilder Register<TEvent>(
        IEndpointRouteBuilder routes, IBehaviorClassVisitor visitor, Interceptor interceptor,
        BehaviorClass owner, bool hasDefaultInstance, string? scopeName, string entityName, string suffix,
        string method, string operationKey, IAuthorizeData[] authorization, Delegate handler,
        PayloadDefinition? payload = null)
    {
        var mapping = EndpointMappingScope.Current
            ?? throw new InvalidOperationException("Embedded entity endpoints must be registered while visiting a behavior definition.");
        if (routes.ServiceProvider.GetService<BehaviorVersionDispatchRegistration>() == null)
            throw new InvalidOperationException("Call services.AddStateflowsMinimalAPIs() before building the application to expose embedded entity endpoints.");
        var entitySegment = entityName.ToShortName().Split('+').Last();
        if (entitySegment.Length > 1 && entitySegment[0] == 'I' && char.IsUpper(entitySegment[1]))
            entitySegment = entitySegment.Substring(1);
        if (entitySegment.EndsWith("Entity", StringComparison.Ordinal))
            entitySegment = entitySegment.Substring(0, entitySegment.Length - "Entity".Length);
        if (entitySegment.Length == 0)
            throw new InvalidOperationException($"Embedded entity name '{entityName}' cannot be normalized to a route segment.");
        var pattern = $"/{entitySegment.ToCamelCase()}{suffix}";
        var key = (owner, entityName, operationKey, typeof(TEvent), pattern,
            string.Join("|", authorization.Select(a => $"{a.Policy}/{a.Roles}/{a.AuthenticationSchemes}")));
        if (!groups.TryGetValue(key, out var dispatchGroup))
            groups.Add(key, dispatchGroup = new EmbeddedEndpointDispatchGroup());
        var entryKey = (key, scopeName, mapping.Version);
        if (!entries.TryGetValue(entryKey, out var entry))
            entries.Add(entryKey, entry = new Entry(routes.MapGroup(""), nextOrder++));

        void Map(bool isDefaultInstance)
        {
            var actualMethod = method;
            var route = $"/{owner.Type.ToResource()}/{owner.Name}" +
                (isDefaultInstance ? "" : "/{instance}") + pattern;
            var enabled = payload == null
                ? interceptor.BeforeEventEndpointDefinition<TEvent>(owner, isDefaultInstance, ref actualMethod, ref route)
                : interceptor.BeforePayloadEndpointDefinition(owner, payload, isDefaultInstance, ref actualMethod, ref route);
            if (!enabled)
                return;
            var endpoint = entry.Group.MapBehaviorMethods(route, [actualMethod], handler,
                identityOverride: (entryKey, isDefaultInstance),
                embeddedBranch: new EmbeddedEndpointDispatchBranch(dispatchGroup, owner, scopeName, entry.Order))
                .WithMetadata(new EndpointMetadata
                {
                    BehaviorClass = owner,
                    Pattern = pattern,
                    ScopeName = scopeName,
                    HateoasLinks = visitor.HateoasLinks
                })
                .WithTags($"{owner.Type} {owner.Name}");
            if (authorization.Length > 0)
                endpoint.RequireAuthorization(authorization);
            endpoint = owner.Type switch
            {
                BehaviorType.StateMachine => endpoint.AddEndpointFilter<StateMachineEndpointFilter>(),
                BehaviorType.Activity => endpoint.AddEndpointFilter<ActivityEndpointFilter>(),
                _ => throw new InvalidOperationException("Embedded entity endpoints are supported only by state machines and activities.")
            };
            if (payload == null)
                interceptor.AfterEventEndpointDefinition<TEvent>(owner, isDefaultInstance, actualMethod, route, endpoint);
            else
            {
                PayloadEndpoints.ConfigureEndpoint(endpoint, owner, payload, interceptor.ValidationSchemaMappers);
                interceptor.AfterPayloadEndpointDefinition(owner, payload, isDefaultInstance, actualMethod, route, endpoint);
            }
            visitor.HateoasLinks.AddLink(owner.Name, new HateoasLink
            {
                Rel = suffix.TrimStart('/'),
                Href = route,
                Method = actualMethod,
                IsDefaultInstance = isDefaultInstance
            }, [BehaviorStatus.Initialized], scopeName ?? "",
                scopeName == null
                    ? (isDefaultInstance ? "default" : "standard")
                    : (isDefaultInstance ? "default:node" : "standard:node"));
        }

        Map(false);
        if (hasDefaultInstance)
            Map(true);
        return entry.Group;
    }
}
