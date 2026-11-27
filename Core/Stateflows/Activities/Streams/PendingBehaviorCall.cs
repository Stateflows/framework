using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Stateflows.Common;

namespace Stateflows.Activities.Streams;

internal sealed class PendingBehaviorCall
{
    public Guid Id { get; set; }
    public string NodeIdentifier { get; set; }
    public Guid ThreadId { get; set; }
    public BehaviorId BehaviorId { get; set; }
    public int NextSequence { get; set; }
    public SortedDictionary<int, BehaviorOutput> Outputs { get; set; } = [];
    [JsonIgnore]
    public bool Processing { get; set; }
}
