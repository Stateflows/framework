namespace Stateflows.Entities;

/// <summary>Appends an element to an entity list field.</summary>
public class AppendField<TElement>
{
    /// <summary>Gets or sets the collection field name or path.</summary>
    public string Name { get; set; }

    /// <summary>Gets or sets the element to append.</summary>
    public TElement Value { get; set; }
}
