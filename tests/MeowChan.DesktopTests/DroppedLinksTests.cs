using System.Text;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class DroppedLinksTests
{
    [Fact]
    public void FileDropChecksTheWholeOfferBeforeReadingNativeItems()
    {
        using var first = new FixtureFolder(new Uri(Path.Combine(Path.GetTempPath(), "first-drop")));
        using var second = new FixtureFolder(new Uri(Path.Combine(Path.GetTempPath(), "second-drop")));
        int reads = 0;
        using DataTransfer transfer = Transfer(DataTransferItem.Create(DataFormat.File, () => { reads++; return first; }),
            DataTransferItem.Create(DataFormat.File, () => { reads++; return second; }));

        Assert.Equal(DroppedContentKind.FileLimit, DroppedLinks.Read(transfer, maximumFileRoots: 1).Kind);
        Assert.Equal(0, reads);
        Assert.True(DroppedLinks.Read(transfer, maximumFileRoots: 2).HasCompleteFilePaths);
    }

    [Fact]
    public void FileDropDoesNotAcceptOnlyPartOfANativeOffer()
    {
        using var folder = new FixtureFolder(new Uri(Path.Combine(Path.GetTempPath(), "first-drop")));
        using DataTransfer transfer = Transfer(DataTransferItem.CreateFile(folder), DataTransferItem.Create(DataFormat.File, () => (IStorageItem?)null));
        DroppedContent result = DroppedLinks.Read(transfer, maximumFileRoots: 2);

        Assert.Equal(DroppedContentKind.Files, result.Kind);
        Assert.False(result.HasCompleteFilePaths);
    }

    [Fact]
    public void NativeFileOfferWithoutReadableItemsIsNotReportedAsALinkDrop()
    {
        using DataTransfer transfer = Transfer(DataTransferItem.Create(DataFormat.File, () => (IStorageItem?)null));
        DroppedContent result = DroppedLinks.Read(transfer, maximumFileRoots: 2);
        Assert.Equal(DroppedContentKind.Files, result.Kind);
        Assert.False(result.HasCompleteFilePaths);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void TextFileAliasMustCoverTheWholeUnreadableNativeOffer(int aliasCount, bool complete)
    {
        using TempDirectory folder = new();
        string[] paths = Enumerable.Range(0, aliasCount).Select(index => Path.Combine(folder.Path, $"drop-{index}.png")).ToArray();
        string alias = string.Join("\n", paths.Select(path => new Uri(path).AbsoluteUri));
        using DataTransfer transfer = Transfer(
            DataTransferItem.Create(DataFormat.File, () => (IStorageItem?)null),
            DataTransferItem.Create(DataFormat.File, () => (IStorageItem?)null),
            DataTransferItem.CreateText(alias));

        DroppedContent result = DroppedLinks.Read(transfer, maximumFileRoots: 3);

        Assert.Equal(DroppedContentKind.Files, result.Kind);
        Assert.Equal(2, result.FileCount);
        Assert.Equal(complete, result.HasCompleteFilePaths);
        Assert.Equal(complete ? paths : Array.Empty<string>(), result.Paths);
    }

    [Fact]
    public void FileUriTextCannotBypassTheLimitButOrdinaryLinksAreUnaffected()
    {
        using DataTransfer files = Transfer(DataTransferItem.CreateText("file:///first.png\nfile:///second.png"));
        Assert.Equal(DroppedContentKind.FileLimit, DroppedLinks.Read(files, maximumFileRoots: 1).Kind);
        using DataTransfer links = Transfer(DataTransferItem.CreateText("https://example.invalid/one\nhttps://example.invalid/two"));
        Assert.Equal(DroppedContentKind.Links, DroppedLinks.Read(links, maximumFileRoots: 1).Kind);
    }

    [Fact]
    public async Task DroppedTextIsForwardedUnchangedAndAdmittedLikeTypedText()
    {
        const string text = " https://boards.4chan.org/g/thread/1\r\nnot a URL, https://8kun.top/test/ \n";
        using DataTransfer transfer = Transfer(DataTransferItem.CreateText(text));
        DroppedContent content = DroppedLinks.Read(transfer);

        Assert.Equal(DroppedContentKind.Links, content.Kind);
        Assert.Equal(text, content.Text);
        // The same splitter as the Add line; explicit text never falls back to the clipboard.
        var admitted = new List<string>();
        await AddInput.SubmitAsync(content.Text, () => throw new InvalidOperationException("clipboard read"),
            entry => { admitted.Add(entry); return Task.CompletedTask; });
        Assert.Equal(new[] { "https://boards.4chan.org/g/thread/1", "not a URL", "https://8kun.top/test/" }, admitted);
    }

    [Fact]
    public void UnsupportedTextIsStillForwardedSoAdmissionReportsIt()
    {
        DroppedContent content = DroppedLinks.Classify("hello world", []);
        Assert.Equal(DroppedContentKind.Links, content.Kind);
        Assert.Equal("hello world", content.Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \r\n\t ")]
    public void WhitespaceIsEmptyAndNeverBecomesAnEmptyAddThatReadsTheClipboard(string? text)
    {
        Assert.Same(DroppedContent.Empty, DroppedLinks.Classify(text, []));
        using var transfer = new DataTransfer();
        Assert.Same(DroppedContent.Empty, DroppedLinks.Read(transfer));
    }

    [Fact]
    public void FilesAndFoldersAreRefusedEvenWhenTheirPathsComeAsText()
    {
        string folder = Path.Combine(Path.GetTempPath(), "dropped folder " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string file = Path.Combine(folder, "image.png");
            File.WriteAllText(file, "x");
            using var folderItem = new FixtureFolder(new Uri(folder));
            using var fileItem = new FixtureFolder(new Uri(file));
            using DataTransfer transfer = Transfer(DataTransferItem.CreateFile(folderItem),
                DataTransferItem.CreateFile(fileItem), DataTransferItem.CreateText(file));

            DroppedContent content = DroppedLinks.Read(transfer);

            Assert.Equal(DroppedContentKind.Files, content.Kind);
            Assert.Equal(2, content.FileCount);
            Assert.Null(content.Text);
            // A file: URI and an existing absolute path are files when they arrive as text.
            Assert.Equal(DroppedContentKind.Files, DroppedLinks.Classify(new Uri(file).AbsoluteUri + "\n" + file, []).Kind);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Theory]
    [InlineData("/g/")]
    [InlineData("/rpt/")]
    [InlineData("/g/, /rpt/")]
    [InlineData("/definitely/not/here/a.png")]
    public void BoardShortTextAndUnknownPathsAreLinksNotFiles(string text)
    {
        // .NET on Unix would read these as implicit file:// URIs; they must reach the normal Add path.
        DroppedContent content = DroppedLinks.Classify(text, []);
        Assert.Equal(DroppedContentKind.Links, content.Kind);
        Assert.Equal(text, content.Text);
    }

    [Fact]
    public void UnixUriParsingReallyTreatsBoardShortTextAsAFileUri()
    {
        // Documents the .NET behaviour the classification above must not rely on.
        if (OperatingSystem.IsWindows()) return;
        Assert.True(Uri.TryCreate("/g/", UriKind.Absolute, out Uri? uri) && uri.IsFile);
    }

    [Fact]
    public void AnExistingAbsolutePathAsTextIsAFile()
    {
        string file = Path.Combine(Path.GetTempPath(), "dropped-" + Guid.NewGuid().ToString("N") + ".png");
        // A Windows drive path is recognized from its syntax even if the source disappears before
        // the drop handler runs. POSIX absolute text is classified as a file only once it exists.
        if (!OperatingSystem.IsWindows())
            Assert.Equal(DroppedContentKind.Links, DroppedLinks.Classify(file, []).Kind);
        File.WriteAllText(file, "x");
        try
        {
            DroppedContent content = DroppedLinks.Classify(file, []);
            Assert.Equal(DroppedContentKind.Files, content.Kind);
            Assert.Equal(1, content.FileCount);
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExistingPathAndFileUriWithCommaArePassedIntactForImport(bool includeFolder)
    {
        using TempDirectory folder = new();
        string file = Path.Combine(folder.Path, "cat, red.png");
        File.WriteAllText(file, "x");
        string literalUri = new Uri(file).AbsoluteUri.Replace("%2C", ",", StringComparison.OrdinalIgnoreCase);
        string escapedUri = literalUri.Replace(",", "%2C", StringComparison.Ordinal);
        string[] expectedPaths = includeFolder ? [file, folder.Path] : [file];
        foreach (string entry in new[] { file, literalUri, escapedUri })
        {
            string text = includeFolder ? $"{entry}\r\n{folder.Path}" : entry;
            using DataTransfer transfer = Transfer(DataTransferItem.CreateText(text));

            DroppedContent content = DroppedLinks.Read(transfer);

            Assert.Equal(DroppedContentKind.Files, content.Kind);
            Assert.Equal(expectedPaths.Length, content.FileCount);
            Assert.Equal(expectedPaths, content.Paths);
            Assert.Null(content.Text);
        }
    }

    [Theory]
    [InlineData("file://server.invalid/share/cat, red.png")]
    [InlineData("file://server.invalid/share/cat%2C%20red.png")]
    [InlineData(@"\\server.invalid\share\cat, red.png")]
    public void UncTargetWithCommaStaysIntactWithoutProbingTheShare(string text)
    {
        DroppedContent content = DroppedLinks.Classify(text, [], NoPathProbe);

        Assert.Equal(DroppedContentKind.Files, content.Kind);
        Assert.Equal(1, content.FileCount);
        Assert.Null(content.Text);
        if (OperatingSystem.IsWindows())
            Assert.Equal(new[] { @"\\server.invalid\share\cat, red.png" }, content.Paths);
    }

    [Theory]
    [InlineData(", ")]
    [InlineData("\r\n")]
    public void UncUrisWithCommasStillAllowMultipleEntries(string separator)
    {
        string text = "file://server.invalid/share/cat, red.png" + separator + "file://server.invalid/share/dog, blue.png";

        DroppedContent content = DroppedLinks.Classify(text, [], NoPathProbe);

        Assert.Equal(DroppedContentKind.Files, content.Kind);
        Assert.Equal(2, content.FileCount);
        if (OperatingSystem.IsWindows())
            Assert.Equal(new[] { @"\\server.invalid\share\cat, red.png", @"\\server.invalid\share\dog, blue.png" }, content.Paths);
    }

    [Theory]
    [InlineData(@"\\server.invalid\share\")]
    [InlineData("file://server.invalid/share/")]
    public void LongUncListsDoNotAllocateCopiesOfTheRemainingLine(string prefix)
    {
        const int count = 512;
        string Entry(int index) => $"{prefix}image-{index}, red.png";
        string text = string.Join(" ,\t", Enumerable.Range(0, count).Select(Entry));
        _ = DroppedLinks.Classify($"{Entry(0)}, {Entry(1)}", [], NoPathProbe);

        long before = GC.GetAllocatedBytesForCurrentThread();
        DroppedContent content = DroppedLinks.Classify(text, [], NoPathProbe);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(DroppedContentKind.Files, content.Kind);
        Assert.Equal(count, content.FileCount);
        if (OperatingSystem.IsWindows())
            Assert.Equal(Enumerable.Range(0, count).Select(index => $@"\\server.invalid\share\image-{index}, red.png"),
                content.Paths);
        // The old outer loop alone copies more than 10 MiB of suffixes for these inputs.
        Assert.True(allocated < 2 * 1024 * 1024, $"Classifying the UNC list allocated {allocated:N0} bytes.");
    }

    [Fact]
    public void AUrlAfterACommaInAUncUriStillGoesToAdmission()
    {
        const string text = "file://server.invalid/share/cat, red.png, https://boards.4chan.org/g/thread/1";

        DroppedContent content = DroppedLinks.Classify(text, [], NoPathProbe);

        Assert.Equal(DroppedContentKind.Links, content.Kind);
        Assert.Equal(text, content.Text);
    }

    [Theory]
    [InlineData("file:///home/x/a.png", 1)]
    [InlineData("FILE:///home/x/a.png\nfile:///home/x/b.png", 2)]
    [InlineData("file:///home/x/a.png, file:///home/x/b.png", 2)]
    [InlineData(@"C:\Users\x\a.png", 1)]
    [InlineData("C:/Users/x/a.png", 1)]
    [InlineData(@"\\server\share\a.png", 1)]
    public void FileUrisAndWindowsPathsAreFilesOnEveryPlatform(string text, int count)
    {
        DroppedContent content = DroppedLinks.Classify(text, []);
        Assert.Equal(DroppedContentKind.Files, content.Kind);
        Assert.Equal(count, content.FileCount);
    }

    [Fact]
    public void TextWithOnlySomeFileEntriesGoesToAdmissionLikeTypedText()
    {
        string text = "https://boards.4chan.org/g/thread/1\n" + new Uri(Path.Combine(Path.GetTempPath(), "a.png")).AbsoluteUri;
        DroppedContent content = DroppedLinks.Classify(text, []);
        Assert.Equal(DroppedContentKind.Links, content.Kind);
        Assert.Equal(text, content.Text);
    }

    [Fact]
    public void UriListIsReadWhenNoPlainTextIsOffered()
    {
        DataFormat<string> uriList = DataFormat.CreateStringPlatformFormat("text/uri-list");
        using DataTransfer transfer = Transfer(DataTransferItem.Create(uriList,
            "# dragged from a browser\r\nhttps://boards.4chan.org/g/thread/1\r\nhttps://boards.4chan.org/g/thread/2\r\n"));

        DroppedContent content = DroppedLinks.Read(transfer);

        Assert.Equal(DroppedContentKind.Links, content.Kind);
        Assert.Equal("https://boards.4chan.org/g/thread/1\nhttps://boards.4chan.org/g/thread/2", content.Text);
    }

    [Fact]
    public void PlainTextWinsOverRawUrlFormatsSoOneLinkIsNotAdmittedTwice()
    {
        DataFormat<byte[]> url = DataFormat.CreateBytesPlatformFormat("UniformResourceLocatorW");
        var item = new DataTransferItem();
        item.SetText("https://boards.4chan.org/g/thread/1");
        item.Set(url, Encoding.Unicode.GetBytes("https://other.invalid/\0"));

        using DataTransfer combined = Transfer(item);
        using DataTransfer urlOnly = Transfer(DataTransferItem.Create(url, Encoding.Unicode.GetBytes("https://other.invalid/\0")));
        Assert.Equal("https://boards.4chan.org/g/thread/1", DroppedLinks.Read(combined).Text);
        Assert.Equal("https://other.invalid/", DroppedLinks.Read(urlOnly).Text);
    }

    [Fact]
    public void RemoteStorageItemsAreLinksNotFiles()
    {
        using var item = new FixtureFolder(new Uri("https://boards.4chan.org/g/thread/1"));
        using DataTransfer transfer = Transfer(DataTransferItem.CreateFile(item));
        DroppedContent content = DroppedLinks.Read(transfer);
        Assert.Equal(DroppedContentKind.Links, content.Kind);
        Assert.Equal("https://boards.4chan.org/g/thread/1", content.Text);
    }

    [Fact]
    public void UnrelatedFormatsAreEmpty()
    {
        DataFormat<string> html = DataFormat.CreateStringPlatformFormat("text/html");
        using DataTransfer transfer = Transfer(DataTransferItem.Create(html, "<a href=\"https://boards.4chan.org/g/thread/1\">x</a>"));
        Assert.Same(DroppedContent.Empty, DroppedLinks.Read(transfer));
    }

    [Theory]
    [InlineData(DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link, DragDropEffects.Copy)]
    [InlineData(DragDropEffects.Link, DragDropEffects.Link)]
    [InlineData(DragDropEffects.Move, DragDropEffects.Copy)]
    [InlineData(DragDropEffects.Move | DragDropEffects.Link, DragDropEffects.Link)]
    public void DropsCopyOrLinkButNeverMove(DragDropEffects requested, DragDropEffects expected)
        => Assert.Equal(expected, DroppedLinks.AcceptedEffect(requested));

    private static bool NoPathProbe(string _) => throw new InvalidOperationException("UNC classification must not probe the file system.");

    private static DataTransfer Transfer(params DataTransferItem[] items)
    {
        var transfer = new DataTransfer();
        foreach (DataTransferItem item in items) transfer.Add(item);
        return transfer;
    }

    private sealed class FixtureFolder(Uri path) : IStorageFolder
    {
        public string Name => "Fixture";
        public Uri Path { get; } = path;
        public bool CanBookmark => false;
        public void Dispose() { }
        public Task<StorageItemProperties> GetBasicPropertiesAsync() => throw new NotSupportedException();
        public Task<string?> SaveBookmarkAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetParentAsync() => throw new NotSupportedException();
        public Task DeleteAsync() => throw new NotSupportedException();
        public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
        public IAsyncEnumerable<IStorageItem> GetItemsAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetFolderAsync(string name) => throw new NotSupportedException();
        public Task<IStorageFile?> GetFileAsync(string name) => throw new NotSupportedException();
        public Task<IStorageFile?> CreateFileAsync(string name) => throw new NotSupportedException();
        public Task<IStorageFolder?> CreateFolderAsync(string name) => throw new NotSupportedException();
    }
}
