namespace Stateflows.Common;

/// <summary>Canonical names for Stateflows event headers.</summary>
public static class EventHeaderNames
{
    public const string OpenTelemetryActivity = "x-stateflows-opentelemetry-activity";
    public const string ActivitySessionExecution = "x-stateflows-activity-session-execution";
    public const string BehaviorEmbedding = "x-stateflows-behavior-embedding";
    /// <summary>Selects or asserts the behavior instance's definition version.</summary>
    public const string BehaviorVersion = "x-stateflows-behavior-version";
    /// <summary>Constrains a streamed input to the definition versions exposing its endpoint.</summary>
    public const string EndpointDefinitionVersions = "x-stateflows-endpoint-definition-versions";
    public const string Checkpoint = "x-stateflows-checkpoint";
    public const string DeferralGuardDelegation = "x-stateflows-deferral-guard-delegation";
    public const string DeferralGuardRequest = "x-stateflows-deferral-guard-request";
    public const string DeferralGuardResponse = "x-stateflows-deferral-guard-response";
    /// <summary>Identifies one dispatch to one recipient, independently of the event ID.</summary>
    public const string DeliveryId = "x-stateflows-delivery-id";
    public const string EventId = "x-stateflows-event-id";
    public const string ForcedReset = "x-stateflows-forced-reset";
    /// <summary>Opts a published notification into delivery and retention for open subscriptions.</summary>
    public const string GlobalPublish = "x-global-publish";
    public const string HttpContext = "x-stateflows-http-context";
    public const string NoBubbling = "x-stateflows-no-bubbling";
    public const string NoDeduplication = "x-stateflows-no-deduplication";
    public const string NoForwarding = "x-stateflows-no-forwarding";
    public const string NoImplicitInitialization = "x-stateflows-no-implicit-initialization";
    public const string NoTracing = "x-stateflows-no-tracing";
    public const string NotificationWatch = "x-stateflows-notification-watch";
    public const string OriginalExecutionTrigger = "x-stateflows-original-execution-trigger";
    public const string Retain = "x-stateflows-retain";
    /// <summary>Identifies the behavior that sent an event or notification.</summary>
    public const string SenderId = "x-stateflows-sender-id";
    /// <summary>Records when an event or notification was sent.</summary>
    public const string SentAt = "x-stateflows-sent-at";
    public const string Stream = "x-stateflows-stream";
    public const string StreamedActivityExecution = "x-stateflows-streamed-activity-execution";
    public const string TimeToLive = "x-stateflows-time-to-live";
    /// <summary>Specifies the topic of a published notification.</summary>
    public const string Topic = "x-stateflows-topic";
    public const string TransitionGuardDelegation = "x-stateflows-transition-guard-delegation";
    public const string TransitionGuardRequest = "x-stateflows-transition-guard-request";
    public const string TransitionGuardResponse = "x-stateflows-transition-guard-response";
    public const string TransitionGuardInquiryAcceptance = "x-stateflows-transition-guard-inquiry-acceptance";
    public const string Volatile = "x-stateflows-volatile";
}
