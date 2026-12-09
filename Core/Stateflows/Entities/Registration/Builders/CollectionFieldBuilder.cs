using Stateflows.Entities.Attributes;

namespace Stateflows.Entities.Registration.Builders;

internal sealed class CollectionFieldBuilder : ICollectionFieldBuilder
{
    internal CollectionFieldAccess Access { get; private set; }

    public ICollectionFieldBuilder SetAccess(CollectionFieldAccess access)
    {
        Access = access;
        return this;
    }
}
