namespace MeowChan.Booru;

/// <summary>The fixed public instance used by the bundled Danbooru v2 adapter.</summary>
internal static class AIBooruSource
{
    internal const string Id = "aibooru";
    internal const string Name = "AIBooru";
    internal const string MetadataHost = "aibooru.online";
    internal const string MediaHost = "cdn.aibooru.download";
    internal const string Origin = "https://" + MetadataHost + "/";
}
