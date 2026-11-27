using System;
using System.Threading;

namespace Stateflows.Common;

internal sealed class BehaviorCall
{
    public const string HeaderName = "x-stateflows-behavior-call";
    public BehaviorId CallerId { get; set; }
    public Guid CallId { get; set; }
    public int Sequence { get; set; }
    [Newtonsoft.Json.JsonIgnore]
    public SemaphoreSlim DeliveryGate { get; } = new(1, 1);
}
