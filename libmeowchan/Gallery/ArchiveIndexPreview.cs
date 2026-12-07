namespace MeowChan.Gallery;

/// <summary>Checked cache rows available while the rest of the persisted index is still loading.</summary>
internal sealed record ArchiveIndexPreview(MediaLibrarySnapshot Snapshot, int ThreadCount)
{
    internal const int ThreadLimit = 50;
    internal const int EntryLimit = 64;
}
