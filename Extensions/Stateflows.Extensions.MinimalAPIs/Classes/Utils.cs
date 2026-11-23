using System.Diagnostics;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Utilities;
using Stateflows.Activities;
using Stateflows.StateMachines;

namespace Stateflows.Extensions.MinimalAPIs;

internal static class Utils
{
    internal static string ToResource(this string behaviorType)
        => behaviorType switch
        {
            BehaviorType.StateMachine => "stateMachines",
            BehaviorType.Activity => "activities",
            BehaviorType.Action => "actions",
            BehaviorType.Entity => "entities",
            _ => $"{behaviorType.ToCamelCase()}s"
        };
    
    internal static IEnumerable<HateoasLink> ToHateoasLinks(this BehaviorInfo behaviorInfo, string method, string path, Dictionary<string, List<(HateoasLink, BehaviorStatus[])>> hateoasLinks)
    {
        var links = new List<HateoasLink>();

        if (behaviorInfo is null)
        {
            Debug.WriteLine($"~~~> {method} {path} - ToHateoasLinks(): BehaviorInfo is null, returning empty links.");
            
            return links;
        }
        
        if (hateoasLinks is null)
        {
            Debug.WriteLine($"~~~> {method} {path} - ToHateoasLinks(): HateoasLinks dictionary is null, returning empty links.");
            
            return links;
        }
        
        links.AddRange(
            behaviorInfo.ExpectedEvents.SelectMany(expectedEvent =>
                hateoasLinks.TryGetValue($"{behaviorInfo.Id.Name}:{(behaviorInfo.Id.Instance == string.Empty ? "default" : "standard")}:event:{expectedEvent.ToShortName().ToCamelCase()}", out var eventLinks)
                    ? eventLinks.ToInstanceLinks(DependencyInjection.ApiRoutePrefix, behaviorInfo)
                    : []
            )
        );
        
        if (hateoasLinks.TryGetValue(behaviorInfo.Id.Name, out var globalLinks))
        {
            links.AddRange(globalLinks.ToInstanceLinks(DependencyInjection.ApiRoutePrefix, behaviorInfo));
        }
        
        if (behaviorInfo is StateMachineInfo { CurrentStates: not null } stateMachineInfo)
        {
            links.AddRange(
                stateMachineInfo.CurrentStates.GetAllNodes().SelectMany(node =>
                    hateoasLinks.TryGetValue($"{behaviorInfo.Id.Name}:{(behaviorInfo.Id.Instance == string.Empty ? "default" : "standard")}:node:{node.Value}", out var stateLinks)
                        ? stateLinks.ToInstanceLinks(DependencyInjection.ApiRoutePrefix, behaviorInfo)
                        : []
                )
            );
        }
        
        if (behaviorInfo is ActivityInfo { ActiveNodes: not null } activityInfo)
        {
            links.AddRange(
                activityInfo.ActiveNodes.GetAllNodes().SelectMany(node =>
                    hateoasLinks.TryGetValue($"{behaviorInfo.Id.Name}:{(behaviorInfo.Id.Instance == string.Empty ? "default" : "standard")}:node:{node.Value}", out var nodeLinks)
                        ? nodeLinks.ToInstanceLinks(DependencyInjection.ApiRoutePrefix, behaviorInfo)
                        : []
                )
            );
        }

        return links.DistinctBy(link => (link.Rel, link.Href, link.Method));
    }

    internal static IDictionary<string, object> ToMetadata(this BehaviorInfo behaviorInfo)
    {
        if (behaviorInfo is null)
        {
            return new Dictionary<string, object>();
        }
        
        var metadata = new Dictionary<string, object>
        {
            { nameof(behaviorInfo.Id).ToCamelCase(), behaviorInfo.Id },
            { nameof(behaviorInfo.BehaviorStatus).ToCamelCase(), behaviorInfo.BehaviorStatus },
            { nameof(behaviorInfo.DefinitionVersion).ToCamelCase(), behaviorInfo.DefinitionVersion },
            { nameof(behaviorInfo.BehaviorStatusText).ToCamelCase(), behaviorInfo.BehaviorStatusText },
            { nameof(behaviorInfo.ExpectedEvents).ToCamelCase(), behaviorInfo.ExpectedEvents }
        };
        
        switch (behaviorInfo)
        {
            case StateMachineInfo stateMachineInfo:
                if (stateMachineInfo.CurrentStates != null)
                {
                    metadata.Add(nameof(stateMachineInfo.CurrentStates).ToCamelCase(), stateMachineInfo.CurrentStates);
                }

                break;
            case ActivityInfo activityInfo:
                if (activityInfo.ActiveNodes != null)
                {
                    metadata.Add(nameof(activityInfo.ActiveNodes).ToCamelCase(), activityInfo.ActiveNodes);
                }

                break;
        }

        foreach (var metadataKeyValue in behaviorInfo.Metadata)
        {
            metadata.TryAdd(metadataKeyValue.Key, metadataKeyValue.Value);
        }

        if (behaviorInfo.Properties.Count > 0)
        {
            metadata["properties"] = behaviorInfo.Properties;
        }

        return metadata;
    }

    private static IEnumerable<HateoasLink> ToInstanceLinks(this IEnumerable<(HateoasLink, BehaviorStatus[])> links, string routePrefix, BehaviorInfo behaviorInfo)
        => links
            .Where(link => (link.Item1.DefinitionStatuses is { } statuses
                    ? statuses.TryGetValue(behaviorInfo.DefinitionVersion, out var allowed) && allowed.Contains(behaviorInfo.BehaviorStatus)
                    : link.Item2.Contains(behaviorInfo.BehaviorStatus)) &&
                (link.Item1.DefinitionVersions == null || link.Item1.DefinitionVersions.Contains(behaviorInfo.DefinitionVersion)) &&
                (link.Item1.IsDefaultInstance == null || link.Item1.IsDefaultInstance == (behaviorInfo.Id.Instance == string.Empty)))
            .Select(link => new HateoasLink
            {
                Rel = link.Item1.Rel,
                Href = $"/{routePrefix}{link.Item1.Href.Replace("{instance}", behaviorInfo.Id.Instance)}",
                Method = link.Item1.Method
            });
    
    public static IResult ToResult<TResponse>(this RequestResult<TResponse> result, string method, string path, IEnumerable<EventHolder> notifications, BehaviorInfo behaviorInfo, Dictionary<string, List<(HateoasLink, BehaviorStatus[])>> customHateoasLinks)
    {
        var response = new ResponseBody<TResponse>(result, notifications, behaviorInfo.ToHateoasLinks(method, path, customHateoasLinks), behaviorInfo.ToMetadata());
        var jsonResult = PayloadJson.SerializeObject(response);
        return jsonResult.ToResult(result.Status);
    }
    
    public static IResult ToResult(this SendResult result, string method, string path, IEnumerable<EventHolder> notifications, BehaviorInfo behaviorInfo, Dictionary<string, List<(HateoasLink, BehaviorStatus[])>> customHateoasLinks)
    {
        var response = new ResponseBody(result, notifications, behaviorInfo.ToHateoasLinks(method, path, customHateoasLinks), behaviorInfo.ToMetadata());
        var jsonResult = PayloadJson.SerializeObject(response);
        return jsonResult.ToResult(result.Status);
    }

    internal static IResult ToResult(this string jsonResult, EventStatus eventStatus)
        => eventStatus switch
        {
            EventStatus.Initialized => Results.Content(jsonResult, "application/json", statusCode: 201), // 201 created
            EventStatus.NotInitialized => Results.Content(jsonResult, "application/json", statusCode: 409),
            EventStatus.Undelivered => Results.Content(jsonResult, "application/json", statusCode: 404),
            EventStatus.Rejected => Results.Content(jsonResult, "application/json", statusCode: 409),
            EventStatus.Invalid => Results.Content(jsonResult, "application/json", statusCode: 400),
            EventStatus.Deferred => Results.Content(jsonResult, "application/json", statusCode: 202), // 202 accepted
            EventStatus.Accepted => Results.Content(jsonResult, "application/json", statusCode: 202),
            EventStatus.Consumed => Results.Content(jsonResult, "application/json", statusCode: 200),
            EventStatus.Duplicated => Results.Content(jsonResult, "application/json", statusCode: 200),
            EventStatus.NotConsumed => Results.Content(jsonResult, "application/json", statusCode: 409),
            EventStatus.Failed => Results.Content(jsonResult, "application/json", statusCode: 500), // 500 server error
            EventStatus.Forwarded => Results.Content(jsonResult, "application/json", statusCode: 202), // 202 accepted
            EventStatus.Overloaded => Results.Content(jsonResult, "application/json", statusCode: 503), // 503 service unavailable, retryable
            _ => Results.Content(jsonResult, "application/json", statusCode: 500), // 500 server error
        };

    internal static string GetEventName<TEvent>()
        => Event<TEvent>.Name.ToShortName().ToCamelCase();

    internal static bool IsEventEmpty(Type eventType)
    {
        var type = eventType;
        while (type != null && type != typeof(object))
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            if (type.GetFields(flags).Length != 0) return false;
            if (type.GetProperties(flags).Length != 0) return false;
            if (type.GetMethods(flags).Any(m => !m.IsSpecialName)) return false;
            if (type.GetEvents(flags).Length != 0) return false;
            type = type.BaseType;
        }
        return true;
    }

    internal static async Task<(bool Success, IResult? Result)> AuthorizeEventAsync(Type eventType, IServiceProvider serviceProvider, HttpContext context)
    {
        var authorizeAttributes = eventType.GetCustomAttributes().OfType<IAuthorizeData>().ToArray();
        if (authorizeAttributes.Any())
        {
            return await AuthorizationHelper.AuthorizeAsync(authorizeAttributes, serviceProvider, context);
        }

        return (true, null);
    }
}