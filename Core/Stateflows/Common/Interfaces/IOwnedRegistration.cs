namespace Stateflows.Common.Interfaces;

/// <summary>Records the parent and owner definitions of an embedded behavior registration.</summary>
internal interface IOwnedRegistration
{
    /// <summary>Gets or sets the owning behavior definition, or null when the registration has no owner.</summary>
    BehaviorClass? OwnerClass { get; set; }
    /// <summary>Gets or sets the immediately containing behavior definition, or null for a root registration.</summary>
    BehaviorClass? ParentClass { get; set; }
}
