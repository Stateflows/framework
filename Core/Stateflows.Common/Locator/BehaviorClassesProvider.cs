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
            LocalBehaviorClasses = this.behaviorProviders.Where(bp => bp.IsLocal).SelectMany(bp => bp.BehaviorClasses).Where(c => c.Type != BehaviorType.System);
            RemoteBehaviorClasses = this.behaviorProviders.Where(bp => !bp.IsLocal).SelectMany(bp => bp.BehaviorClasses).Where(c => c.Type != BehaviorType.System);
            AllBehaviorClasses = this.behaviorProviders.SelectMany(bp => bp.BehaviorClasses).Where(c => c.Type != BehaviorType.System).Distinct();
        }

        public IReadOnlyDictionary<BehaviorClass, int[]> BehaviorVersions
            => behaviorProviders.OfType<IVersionedBehaviorProvider>()
                .SelectMany(provider => provider.BehaviorVersions)
                .Where(entry => entry.Key.Type != BehaviorType.System)
                .GroupBy(entry => entry.Key)
                .ToDictionary(group => group.Key, group => group.SelectMany(entry => entry.Value).Distinct().OrderBy(version => version).ToArray());

        public IEnumerable<BehaviorClass> LocalBehaviorClasses { get; set; }

        public IEnumerable<BehaviorClass> RemoteBehaviorClasses { get; set; }

        public IEnumerable<BehaviorClass> AllBehaviorClasses { get; set; }
    }
}
