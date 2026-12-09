namespace Stateflows.Extensions.MinimalAPIs;

/// <summary>A batch of payloads for a typed Activity input pin.</summary>
/// <typeparam name="TToken">The pin's declared token type.</typeparam>
public sealed class ActivityInputBody<TToken> : RequestBody
{
    /// <summary>Payloads to inject together into the Activity network.</summary>
    public required TToken[] Tokens { get; set; }

    /// <summary>Exact Stateflows names of output tokens to include in the response.</summary>
    public string[]? RequestedTokens { get; set; } = [];
}
