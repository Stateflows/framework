using Stateflows.Common;

namespace Stateflows.Extensions.MinimalAPIs;

internal interface IBehaviorClassVisitor
{
    HateoasLinksRegistry HateoasLinks { get; }
    EmbeddedEndpointRegistry? EmbeddedEndpoints => null;
}