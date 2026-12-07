using MeowChan.Archive;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

public sealed class ArchiveCollectionExportPresentationTests
{
    [Fact]
    public void FrozenSelectionRetainsOrderAndSourceIdentityWhenCallerChangesSelection()
    {
        ResourceId first = new("4chan", "g", "123");
        ResourceId otherSource = new("8kun", "g", "123");
        List<ResourceId> selection = new() { first, otherSource, first };
        ResourceId[] frozen = ArchivePage.FreezeExportMembers(selection);
        selection.Clear();
        Assert.Equal(new[] { first, otherSource }, frozen);
        Assert.Throws<ArgumentException>(() => ArchivePage.FreezeExportMembers(Array.Empty<ResourceId>()));
    }

    [Fact]
    public void CollectionFolderSuggestionAvoidsBothExistingDirectoriesAndFiles()
    {
        using TempDirectory directory = new();
        string first = ArchivePage.FreshCollectionExportDestination(directory.Path, 2);
        Directory.CreateDirectory(first);
        string second = ArchivePage.FreshCollectionExportDestination(directory.Path, 2);
        File.WriteAllText(second, "unrelated");
        string third = ArchivePage.FreshCollectionExportDestination(directory.Path, 2);
        Assert.NotEqual(first, third);
        Assert.NotEqual(second, third);
        Assert.Equal(directory.Path, Path.GetDirectoryName(third));
    }

    [Fact]
    public void ResultContainsEveryMemberOmissionsWarningsAndPreservedPath()
    {
        ResourceId first = new("4chan", "g", "123");
        ResourceId second = new("8kun", "g", "123");
        ArchiveCollectionHtmlExportResult result = new("/published", "/published/index.html", 2, 3, 1,
            new[] { new ArchiveCollectionExportOmission(second, "123", "media", ArchiveExportOmissionReason.VerificationFailed) })
        {
            Metadata = new ArchiveCollectionExportMetadata(1, Guid.NewGuid(), 2,
                new[] { new ArchiveCollectionMember(first, "https://first.test", "threads/a.html", null, 1, 2),
                    new ArchiveCollectionMember(second, "https://second.test", "threads/b.html", null, 2, 1) },
                DateTimeOffset.UtcNow, new ArchiveHtmlExportOptions(), Array.Empty<ArchiveExportFile>()),
            BackupDirectory = "/preserved",
            Warnings = new[] { "Fixture warning" }
        };
        string text = ArchivePage.CollectionExportResultText(result);
        Assert.Contains("4chan /g/ 123", text);
        Assert.Contains("8kun /g/ 123", text);
        Assert.Contains("/published", text);
        Assert.Contains("/preserved", text);
        Assert.Contains("Fixture warning", text);
        Assert.Contains(Texts.T("export.omission.VerificationFailed"), text);
        Assert.DoesNotContain("export.collection", text);
    }

    [Fact]
    public void ResultEnumeratesOmissionsOnceAndKeepsCountsAndGroupOrder()
    {
        ResourceId a = new("4chan", "g", "1");
        ResourceId b = new("4chan", "g", "2");
        ResourceId c = new("4chan", "g", "3");
        CountingList<ArchiveCollectionExportOmission> omissions = new(new[]
        {
            new ArchiveCollectionExportOmission(b, "1", "m1", ArchiveExportOmissionReason.VerificationFailed),
            new ArchiveCollectionExportOmission(c, "2", "m2", ArchiveExportOmissionReason.VerificationFailed),
            new ArchiveCollectionExportOmission(b, "3", "m3", ArchiveExportOmissionReason.Unavailable),
            new ArchiveCollectionExportOmission(b, "4", "m4", ArchiveExportOmissionReason.VerificationFailed)
        });
        ArchiveCollectionHtmlExportResult result = new("/published", "/published/index.html", 3, 6, 1, omissions)
        {
            Metadata = new ArchiveCollectionExportMetadata(1, Guid.NewGuid(), 3,
                new[] { new ArchiveCollectionMember(a, "https://a.test", "threads/a.html", null, CaptureRevision: 11, PostCount: 1),
                    new ArchiveCollectionMember(b, "https://b.test", "threads/b.html", null, CaptureRevision: 12, PostCount: 2),
                    new ArchiveCollectionMember(c, "https://c.test", "threads/c.html", null, CaptureRevision: 13, PostCount: 3) },
                DateTimeOffset.UtcNow, new ArchiveHtmlExportOptions(), Array.Empty<ArchiveExportFile>())
        };
        string[] lines = ArchivePage.CollectionExportResultText(result).Split('\n');
        Assert.Equal(1, omissions.EnumerationCount);
        Assert.Equal(2 + 3 + 3, lines.Length);
        Assert.Equal(Texts.T("export.collectionMemberDone", "4chan /g/ 1", 1, 0), lines[2]);
        Assert.Equal(Texts.T("export.collectionMemberDone", "4chan /g/ 2", 2, 3), lines[3]);
        Assert.Equal(Texts.T("export.collectionMemberDone", "4chan /g/ 3", 3, 1), lines[4]);
        Assert.Equal("4chan /g/ 2: " + Texts.T("export.omission.VerificationFailed") + " × 2", lines[5]);
        Assert.Equal("4chan /g/ 3: " + Texts.T("export.omission.VerificationFailed") + " × 1", lines[6]);
        Assert.Equal("4chan /g/ 2: " + Texts.T("export.omission.Unavailable") + " × 1", lines[7]);
    }

    private sealed class CountingList<T> : IReadOnlyList<T>
    {
        private readonly IReadOnlyList<T> _items;
        public CountingList(IReadOnlyList<T> items) => _items = items;
        public int EnumerationCount { get; private set; }
        public int Count => _items.Count;
        public T this[int index] => _items[index];
        public IEnumerator<T> GetEnumerator() { EnumerationCount++; return _items.GetEnumerator(); }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
