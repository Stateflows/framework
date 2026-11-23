using System.Linq;
using System.Collections.Generic;
using Stateflows.Common.Interfaces;

namespace Stateflows.Common.Locator
{
    internal class BehaviorClassesProvider : IBehaviorClassesProvider, IVersionedBehaviorProvider
    {
        private readonly IBehaviorProvider[] behaviorProviders;

        public BehaviorClassesProvider(IEnumerable<IBehaviorProvider> behaviorProviders)
        {
            this.behaviorProviders = behaviorProviders.ToArray();
            LocalBehaviorClasses = this.behaviorProviders.Where(bp => bp.IsLocal).SelectMany(bp => bp.BehaviorClasses);
            RemoteBehaviorClasses = this.behaviorProviders.Where(bp => !bp.IsLocal).SelectMany(bp => bp.BehaviorClasses);
            AllBehaviorClasses = this.behaviorProviders.SelectMany(bp => bp.BehaviorClasses).Distinct();
        }

        public IReadOnlyDictionary<BehaviorClass, int[]> BehaviorVersions
            => behaviorProviders.OfType<IVersionedBehaviorProvider>()
                .SelectMany(provider => provider.BehaviorVersions)
                .GroupBy(entry => entry.Key)
                .ToDictionary(group => group.Key, group => group.SelectMany(entry => entry.Value).Distinct().OrderBy(version => version).ToArray());

        public IEnumerable<BehaviorClass> LocalBehaviorClasses { get; set; }

        public IEnumerable<BehaviorClass> RemoteBehaviorClasses { get; set; }

        public IEnumerable<BehaviorClass> AllBehaviorClasses { get; set; }
    }
}
