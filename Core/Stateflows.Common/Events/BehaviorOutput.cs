using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Stateflows.Common;

internal sealed class BehaviorOutput : SystemEvent
{
    public Guid CallId { get; set; }
    public int Sequence { get; set; }
    [JsonProperty(TypeNameHandling = TypeNameHandling.None)]
    public List<TokenHolder> Tokens { get; set; } = [];
    public bool Completed { get; set; }
    public string Error { get; set; }
}
