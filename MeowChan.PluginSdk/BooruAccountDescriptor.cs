namespace MeowChan.PluginSdk;

/// <summary>Whether a source can be read without an account.</summary>
public enum BooruAccountAccess { None, Optional, Required }

public enum BooruAccountFieldKind { ApiKey, UserId, LoginName }

public enum BooruAccountScheme { None, Basic, Query }

[Flags]
public enum BooruAccountOperations { None = 0, Search = 1, ReadPost = 2, Watcher = 4 }

/// <summary>Metadata for one host-owned field. QueryParameter is only used with the Query scheme.</summary>
public sealed record BooruAccountField(string Id, BooruAccountFieldKind Kind, string Label, bool Required,
    string? QueryParameter = null, IReadOnlyDictionary<string, string>? Translations = null);

/// <summary>Describes account support on this source's canonical HTTPS metadata origin. Contains no values or grants.</summary>
public sealed record BooruAccountDescriptor(BooruAccountAccess Access, BooruAccountScheme Scheme,
    IReadOnlyList<BooruAccountField> Fields, BooruAccountOperations Operations, Uri? HelpUri = null);
