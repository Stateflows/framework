using Stateflows.Common;

namespace Stateflows.Extensions.MinimalAPIs;

internal class ResponseBody(SendResult result, IEnumerable<EventHolder> notifications, IEnumerable<HateoasLink> links, IDictionary<string, object> metadata)
{
    public EventStatus Status { get; } = result.Status;
        
    public string StatusText { get; } = Enum.GetName(typeof(EventStatus), result.Status)!;

    public EventValidation EventValidation { get; } = result.Validation;
    
    public bool ShouldSerializeEventValidation()
        => !(EventValidation?.IsValid ?? true);
    
    public IEnumerable<EventHolder> Notifications { get; } = notifications;
    
    public bool ShouldSerializeNotifications()
        => Notifications.Any();

    public IEnumerable<HateoasLink> Links { get; } = links;
        
        public bool ShouldSerializeLinks()
            => Links.Any();
        
    public IDictionary<string, object> Metadata { get; } = metadata;

    public bool ShouldSerializeMetadata()
        => Metadata.Any();
}

internal class ResponseBody<TResponse>(RequestResult<TResponse> result, IEnumerable<EventHolder> notifications, IEnumerable<HateoasLink> links, IDictionary<string, object> metadata, bool includeDefaultResponse = false)
    : ResponseBody(result, notifications, links, metadata)
{
    public new EventStatus Status { get; } = result.Status;
        
    public new string StatusText { get; } = Enum.GetName(typeof(EventStatus), result.Status)!;
    
    public TResponse Response { get; } = result.Response;
    
    public bool ShouldSerializeResponse()
        => includeDefaultResponse && result.HasResponse || !EqualityComparer<TResponse>.Default.Equals(Response, default);
}

internal sealed class ActivityInputResponseBody(SendResult result, IEnumerable<EventHolder> notifications,
    IEnumerable<TokenHolder> tokens, IEnumerable<HateoasLink> links, IDictionary<string, object> metadata)
    : ResponseBody(result, notifications, links, metadata)
{
    public IEnumerable<TokenHolder> Tokens { get; } = tokens;

    public bool ShouldSerializeTokens() => Tokens.Any();
}