using Avalonia;
using Avalonia.Controls;
using System.Security.Cryptography;
using System.Text.Json;
using MeowChan;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ArchiveAttachmentMatchingTests
{
    private static readonly ResourceId Resource = new("fixture", "g", "42");

    [Fact]
    public async Task LegacyInlineAttachmentChecksDecodedHashSizeAndVariant()
    {
        using Fixture fixture = await Fixture.CreateAsync(bound: false, mismatch: false);
        ArchiveAssetRow matching = new(fixture.Snapshot, fixture.Asset);
        Assert.Same(matching, ArchivePage.FindMatchingAsset(Resource, "43", fixture.Attachment, [matching]));
        Assert.Null(ArchivePage.FindMatchingAsset(Resource, "43", fixture.Attachment with { ExpectedSize = fixture.Asset.Length + 1 }, [matching]));
        Assert.Null(ArchivePage.FindMatchingAsset(Resource, "43", fixture.Attachment with { Variant = "thumbnail" }, [matching]));
        Assert.Null(ArchivePage.FindMatchingAsset(Resource, "43", fixture.Attachment with { MediaId = null }, [matching]));
        string checksum = fixture.Asset.Md5;
        int letter = Array.FindIndex(checksum.ToCharArray(), char.IsAsciiLetter);
        string wrongCase = checksum[..letter] + (char.IsUpper(checksum[letter]) ? char.ToLowerInvariant(checksum[letter]) : char.ToUpperInvariant(checksum[letter])) + checksum[(letter + 1)..];
        Assert.False(Convert.FromBase64String(checksum).SequenceEqual(Convert.FromBase64String(wrongCase)));
        Assert.Null(ArchivePage.FindMatchingAsset(Resource, "43", fixture.Attachment with { ExpectedMd5 = wrongCase }, [matching]));
    }

    [Fact]
    public async Task InlineUsesExactAcceptedBindingAndNeverReusesItForAnotherPostOrRevision()
    {
        using Fixture fixture = await Fixture.CreateAsync();
        ArchiveAssetRow row = new(fixture.Snapshot, fixture.Asset);
        Assert.Same(row, ArchivePage.FindMatchingAsset(Resource, "43", fixture.Attachment, [row]));
        Assert.NotEqual(fixture.Attachment.ExpectedSize, fixture.Asset.Length);
        Assert.NotEqual(fixture.Attachment.ExpectedMd5, fixture.Asset.Md5);
        Assert.Null(ArchivePage.FindMatchingAsset(Resource, "44", fixture.Attachment, [row]));
        CapturedAttachment next = fixture.Attachment with { Url = "https://fixture.invalid/new.png" };
        MediaProviderMetadata provider = fixture.Binding!.Provider with { Url = next.Url! };
        next = next with { AttachmentRevisionKey = MediaRevisionKeys.CreateAttachmentKey(Resource, "43", next.Position, provider) };
        Assert.Null(ArchivePage.FindMatchingAsset(Resource, "43", next, [row]));
    }

    [Fact]
    public async Task ThumbnailReadRejectsChangedLocalBytesEvenWhenBindingStillResolves()
    {
        using Fixture fixture = await Fixture.CreateAsync();
        byte[] changed = await File.ReadAllBytesAsync(fixture.Asset.Path);
        changed[^1] ^= 1;
        await File.WriteAllBytesAsync(fixture.Asset.Path, changed);
        ArchiveAssetRow? row = ArchivePage.FindMatchingAsset(Resource, "43", fixture.Attachment, [new(fixture.Snapshot, fixture.Asset)]);
        Assert.NotNull(row);
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchivePage.DecodeThumbnailAsync(row!, CancellationToken.None));
    }

    [Fact]
    public async Task DisplayVersionUsesNewestCompleteFileAndBreaksTimestampTiesByLength()
    {
        using Fixture fixture = await Fixture.CreateAsync(bound: false);
        DateTime newest = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        MediaAssetReference older = Version('1', newest.AddDays(-1), 400);
        MediaAssetReference smaller = Version('2', newest, 100);
        MediaAssetReference largest = Version('3', newest, 200);
        MediaAssetReference partial = Version('4', newest.AddDays(1), 500);
        File.WriteAllBytes(partial.Path, [1]);
        MediaAssetSnapshot manifest = new(fixture.Directory, MediaManifestStatus.Available, 1, "fixture",
            [older, smaller, largest, partial]);
        MediaAttachmentResolver.SnapshotSet resolver = new([manifest], CancellationToken.None);
        ResolvedMediaAttachment resolved = Assert.IsType<ResolvedMediaAttachment>(resolver.ResolveForDisplay(Resource, "43", fixture.Attachment));
        Assert.True(resolved.IsDifferentSavedVersion);
        Assert.Equal(largest, resolved.Asset);
        Assert.Equal(new[] { largest, smaller, older }, resolved.SavedVersions!.Select(version => version.Asset));
        Assert.Null(resolver.Resolve(Resource, "43", fixture.Attachment));
        Assert.Null(resolver.ResolveForDisplay(BooruMediaIdentity.Thread("43"), "43", fixture.Attachment));
        Assert.Null(resolver.ResolveForDisplay(Resource, "43", fixture.Attachment with { IsDeleted = true }));

        MediaAssetReference Version(char id, DateTime written, int length)
        {
            string path = Path.Combine(fixture.Directory, id + ".png");
            byte[] bytes = new byte[length];
            File.WriteAllBytes(path, bytes);
            File.SetLastWriteTimeUtc(path, written);
            return fixture.Asset with
            {
                AssetId = new(id, 64), Path = path, Length = length,
                Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                Md5 = Convert.ToBase64String(MD5.HashData(bytes))
            };
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CleanupAcceptsOnlyTheExactCompletedAcquisitionAndItsReferences(bool extended)
    {
        using Fixture fixture = await Fixture.CreateAsync(extended: extended);
        MediaWork work = new()
        {
            ResourceUrl = "https://fixture.invalid/g/thread/42", Generation = 1, MediaIdentifier = "777",
            DestinationPath = fixture.Asset.Path, DownloadUrl = fixture.Attachment.Url!,
            ExpectedSize = fixture.Attachment.ExpectedSize, ExpectedMd5 = fixture.Attachment.ExpectedMd5,
            ExpectedSha1 = fixture.Attachment.ExpectedSha1, ProviderSizeHint = fixture.Attachment.ProviderSizeHint,
            OriginalFileName = fixture.Attachment.OriginalFileName, Status = MediaWorkStatus.Succeeded,
            AcquisitionRevisionKey = fixture.Binding!.AcquisitionRevisionKey, CommittedAssetId = fixture.Asset.AssetId,
            AttachmentReferences = [fixture.Binding.Reference]
        };
        Assert.True(DesktopSessionHost.HasMatchingCleanupMedia(Resource, work, [fixture.Snapshot]));
        Assert.False(DesktopSessionHost.HasMatchingCleanupMedia(Resource, work with { ExpectedSize = 99999 }, [fixture.Snapshot]));
        Assert.False(DesktopSessionHost.HasMatchingCleanupMedia(Resource, work with { AttachmentReferences = [] }, [fixture.Snapshot]));
        Assert.False(DesktopSessionHost.HasMatchingCleanupMedia(Resource, work with { CommittedAssetId = new string('0', 64) }, [fixture.Snapshot]));
    }

    [Theory]
    [InlineData("en", "source", "Source reported")]
    [InlineData("de", "Anbieter", "Anbieterangabe")]
    public async Task ProvenanceUsesTheConcreteBindingAndSeparatesReportedAndMeasuredValues(string language, string word, string detail)
    {
        using Fixture fixture = await Fixture.CreateAsync(extended: true);
        string previous = Texts.Language;
        try
        {
            Texts.SetLanguage(language);
            Assert.Contains(word, MediaProvenanceText.Summary(fixture.Binding));
            Assert.Contains(detail, MediaProvenanceText.Details(fixture.Binding));
            Assert.Contains(fixture.Attachment.ExpectedMd5!, MediaProvenanceText.Details(fixture.Binding));
            Assert.Contains(fixture.Attachment.ExpectedSha1!, MediaProvenanceText.Details(fixture.Binding));
            Assert.Contains("2.4e1 Кб", MediaProvenanceText.Context(fixture.Binding));
            Assert.Contains(language == "de" ? "keine exakte Bytezahl" : "not exact bytes", MediaProvenanceText.Context(fixture.Binding));
            Assert.Empty(MediaProvenanceText.Summary(null));
            Assert.Empty(MediaProvenanceText.Summary(fixture.Binding! with
                { Acceptance = new(MediaAcceptanceKind.Strict, false, false, DateTimeOffset.UtcNow) }));
            ArchiveAssetRow row = new(fixture.Snapshot, fixture.Asset);
            Assert.Equal(SizeText.Format(fixture.Asset.Length), row.Size);
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProviderMismatchUsesAFileLineBadgeWithoutAddingHeight(bool compact)
    {
        using Fixture fixture = await Fixture.CreateAsync();
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            var view = new ArchiveAttachmentView();
            var regular = new ArchiveAttachmentRow(fixture.Attachment) { Compact = compact, KnownAspect = 1 };
            Panel column = Assert.IsAssignableFrom<Panel>(view.Content);
            Grid fileLine = Assert.IsType<Grid>(column.Children[0]);
            Border badge = Assert.Single(fileLine.Children.OfType<Border>(), item => item.Name == "ArchiveAttachmentIntegrity");
            Window window = new() { Width = 200, Height = 760,
                Content = new StackPanel { Children = { view } } };
            try
            {
                window.Show();
                view.DataContext = regular;
                ContextGestures.Settle(window);
                double normalHeight = view.Bounds.Height;
                Assert.True(normalHeight > 0);
                Assert.False(badge.IsEffectivelyVisible);
                Assert.Null(ToolTip.GetTip(badge));

                view.DataContext = regular with { Binding = fixture.Binding };
                ContextGestures.Settle(window);
                string warning = Texts.T("media.provenance.providerMismatch");
                Assert.Equal(!compact, badge.IsEffectivelyVisible);
                if (!compact) Assert.Equal(warning, ToolTip.GetTip(badge));
                Assert.Contains(warning, Avalonia.Automation.AutomationProperties.GetName(view.PreviewButton));
                Assert.Equal(normalHeight, view.Bounds.Height, precision: 1);

                view.DataContext = regular;
                ContextGestures.Settle(window);
                Assert.False(badge.IsEffectivelyVisible);
                Assert.Null(ToolTip.GetTip(badge));
                Assert.DoesNotContain(warning, Avalonia.Automation.AutomationProperties.GetName(view.PreviewButton));
                Assert.Equal(normalHeight, view.Bounds.Height, precision: 1);
            }
            finally { window.Close(); }
        });
    }

    internal sealed record Fixture(string Directory, MediaAssetSnapshot Snapshot, MediaAssetReference Asset,
        CapturedAttachment Attachment, MediaAttachmentBinding? Binding) : IDisposable
    {
        internal static async Task<Fixture> CreateAsync(bool bound = true, bool mismatch = true, bool extended = false,
            byte[]? image = null, string fileName = "a.png", ResourceId? resource = null, string mediaId = "777")
        {
            string directory = Path.Combine(Path.GetTempPath(), "meowchan-consumer-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            byte[] bytes = image ?? Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAABEAAAALCAIAAAAWQvFQAAAAF0lEQVR4nGO8oxHAQCJgIlXDqJ5hqQcAEJEBagzqPS4AAAAASUVORK5CYII=");
            await File.WriteAllBytesAsync(Path.Combine(directory, fileName), bytes);
            string url = "https://fixture.invalid/" + fileName;
            object entry = new { MediaIdentifier = mediaId, Variant = "original", SourceUrl = url,
                FileName = fileName, Length = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                Md5 = Convert.ToBase64String(MD5.HashData(bytes)), Sha1 = extended ? Convert.ToBase64String(SHA1.HashData(bytes)) : null, OriginalFileName = fileName };
            string path = Path.Combine(directory, ".meowchan-manifest.json");
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { Version = 1, Entries = new Dictionary<string, object> { [fileName] = entry } }));
            MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(directory);
            MediaAssetReference asset = Assert.Single(snapshot.GetPage());
            MediaProviderMetadata provider = new(mediaId, "original", url, fileName,
                mismatch ? bytes.Length + 17 : bytes.Length,
                mismatch ? Convert.ToBase64String(MD5.HashData(new byte[] { 3, 1, 4 })) : asset.Md5, null)
                { ExpectedSha1 = extended ? asset.Sha1 : null, ProviderSizeHint = extended ? new("2.4e1", "Кб") : null };
            CapturedAttachment attachment = new(0, provider.MediaId, provider.Variant, provider.Url, provider.OriginalFileName,
                Path.Combine(directory, "wrong-planned-path.png"), provider.ExpectedSize, provider.ExpectedMd5)
                { ExpectedSha1 = provider.ExpectedSha1, ProviderSizeHint = provider.ProviderSizeHint };
            MediaAttachmentBinding? binding = null;
            if (bound)
            {
                ResourceId thread = resource ?? Resource;
                string key = MediaRevisionKeys.CreateAttachmentKey(thread, "43", 0, provider);
                binding = new(new(thread, "43", 0, key), MediaRevisionKeys.CreateAcquisitionKey(thread, provider), asset.AssetId,
                    provider, new(asset.Length, asset.Md5, asset.Sha256) { Sha1 = asset.Sha1 }, mismatch
                        ? new(MediaAcceptanceKind.ExplicitProviderMismatch, true, true, DateTimeOffset.UtcNow, "profile", "owner", Resource.Source, 1)
                        : new(MediaAcceptanceKind.Strict, false, false, DateTimeOffset.UtcNow));
                attachment = attachment with { AttachmentRevisionKey = key };
                await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { Version = extended ? 4 : 3,
                    Entries = new Dictionary<string, object> { [fileName] = entry },
                    Assets = new Dictionary<string, object> { [asset.AssetId] = new { RequestedFileName = fileName, Entry = entry } },
                    AttachmentBindings = new Dictionary<string, MediaAttachmentBinding> { [key] = binding } }));
                snapshot = await MediaAssetReader.OpenAsync(directory);
                asset = Assert.Single(snapshot.GetPage());
            }
            return new(directory, snapshot, asset, attachment, binding);
        }
        public void Dispose() => System.IO.Directory.Delete(Directory, true);
    }
}
