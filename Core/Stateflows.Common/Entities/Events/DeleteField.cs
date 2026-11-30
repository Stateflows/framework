namespace Stateflows.Entities;

/// <summary>Clears a nullable entity field or removes a collection element.</summary>
public class DeleteField
{
    /// <summary>Gets or sets the field name or path.</summary>
    public string Name { get; set; }
}
