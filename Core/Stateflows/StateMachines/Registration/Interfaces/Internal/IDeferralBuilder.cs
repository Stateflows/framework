using System;
using Stateflows.Common.Models;
using Stateflows.StateMachines.Interfaces;
using Stateflows.StateMachines.Models;

namespace Stateflows.StateMachines.Registration.Interfaces.Internal;

/// <summary>Exposes an event deferral's vertex, predicates, and operation-registration metadata.</summary>
internal interface IDeferralBuilder
{
    /// <summary>Gets the CLR event type matched by the deferral.</summary>
    Type EventType { get; }
    /// <summary>Gets the vertex on which the current registration is defined.</summary>
    Vertex Vertex { get; }
    /// <summary>Gets the ordered predicates used to decide whether to defer the event.</summary>
    Logic<StateMachinePredicateAsync> Guards { get; }
    /// <summary>Gets the stable registration address of the current guard expression.</summary>
    string RegistrationAddress { get; }
    /// <summary>Records the guard operation and its position in the deferral's registration metadata.</summary>
    /// <param name="registration">Operation metadata to append to the current deferral guard expression.</param>
    void RecordGuard(OperationRegistration registration);
}