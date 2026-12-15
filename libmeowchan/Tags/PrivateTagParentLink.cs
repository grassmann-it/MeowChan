namespace MeowChan.Tags;

/// <summary>A directed child-to-parent link between private tag IDs.</summary>
internal sealed record PrivateTagParentLink(TagId Child, TagId Parent);
