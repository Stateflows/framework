using Stateflows.Common;

namespace Stateflows.Extensions.MinimalAPIs;

internal sealed class HateoasLinksRegistry(string apiRoutePrefix)
    : Dictionary<string, List<(HateoasLink, BehaviorStatus[])>>
{
    public void AddLink(string behaviorName, HateoasLink link, BehaviorStatus[] supportedStatuses,
        string scope = "", string scopeKind = "")
    {
        link.Href = $"{apiRoutePrefix}{link.Href}";
        HateoasLinksExtensions.AddLink(this, behaviorName, link, supportedStatuses, scope, scopeKind);
    }
}
