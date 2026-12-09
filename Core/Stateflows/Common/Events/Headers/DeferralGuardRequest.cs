namespace Stateflows.Common;

internal sealed class DeferralGuardRequest
{
    public string GuardIdentifier { get; set; }
    public string StateName { get; set; }
}

internal sealed class DeferralGuardResponse
{
    public string GuardIdentifier { get; set; }
}