using System.ComponentModel.DataAnnotations;
using Stateflows.Common;
using Stateflows.Entities;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Enums;
using Stateflows.Extensions.MinimalAPIs.Attributes;
using Stateflows.Payloads;

namespace Stateflows.Examples.MinimalAPIs;

public record CloseWorkflow;
public record ReopenWorkflow;
public record DescribeWorkflow(string Prefix) : IRequest<WorkflowDescription>;
public record WorkflowDescription(string State, string Prefix);
public record SetLabel(string Label);
public record Sample(int Value);
public record Reading(int Value);
public record LogMessage(string Text);
public record RenameProfile(string Name);
public record GetGreeting(bool UpperCase) : IQuery<string>;
public record ProfileSummary(string Name, string City, int TagCount);

public interface IContact
{
    [Field(FieldAccess.Get | FieldAccess.Set | FieldAccess.Delete), NoApiMapping]
    string? City { get; set; }
    
//     [Required, Field(FieldAccess.Get)]
//     string Street { get; set; }
}

public interface IProfile
{
    [Field(FieldAccess.Get | FieldAccess.Set)]
    string Name { get; set; }

    [Field(FieldAccess.Get | FieldAccess.Set | FieldAccess.Delete)]
    string? Nickname { get; set; }

    [StructuredField(FieldAccess.Get | FieldAccess.Set)]
    IContact Contact { get; set; }

    [StructuredField(FieldAccess.Get | FieldAccess.Set | FieldAccess.Delete), NoApiMapping]
    IContact? SecondaryContact { get; set; }

    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update | CollectionFieldAccess.Delete)]
    IList<string> Tags { get; }

    [CollectionField(CollectionFieldAccess.Get | CollectionFieldAccess.Insert | CollectionFieldAccess.Update | CollectionFieldAccess.Delete)]
    IDictionary<string, IContact> Contacts { get; }

    [DefaultInitializer]
    void Initialize()
    {
        Name = "Ada";
        Contact.City = "London";
    }

    [Mutation]
    void Rename(RenameProfile mutation) => Name = mutation.Name;

    [Mutation("notice")]
    void ApplyNotice(Payload mutation) => Name = mutation.Get<string>("message");

    [Projection(PublishScope.Self)]
    ProfileSummary Summary => new(Name, Contact.City ?? "", Tags.Count);

    [Query]
    string Greeting(GetGreeting query) => query.UpperCase ? Name.ToUpperInvariant() : Name;
}
