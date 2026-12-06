using System;

namespace MeowChan.Tags;

/// <summary>A named media query evaluated against the current index each time it is opened.</summary>
internal sealed record SavedFilter(Guid Id, string Name, string QueryText, long CreatedAt, bool AnyTags = false, bool UsesSourceKinds = false);
