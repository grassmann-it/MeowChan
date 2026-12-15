using System.Text;
using MeowChan.PluginSdk;

namespace MeowChan.PluginSdk.Tests;

public sealed class AttachmentThumbnailValidationTests
{
    [Fact]
    public void ThumbnailUrlRoundTripsAndAcceptsPreviewOrOriginalMediaHosts()
    {
        SourceDescription source = TestContracts.Source() with
        {
            Capabilities = TestContracts.Source().Capabilities | SourceCapabilities.Previews,
            HttpHosts =
            [
                new HttpHostDeclaration("source.test", HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia),
                new HttpHostDeclaration("thumbs.test", HttpHostPurpose.PreviewMedia)
            ]
        };

        SourceAttachment onPreviewHost = new(0, "123-0", Url: new Uri("https://source.test/src/1.jpg"))
        {
            ThumbnailUrl = new Uri("https://thumbs.test/thumb/1s.jpg")
        };
        SourceAttachment onOriginalHost = new(1, "123-1", Url: new Uri("https://source.test/src/2.mp4"))
        {
            ThumbnailUrl = new Uri("https://source.test/thumb/2s.jpg")
        };
        SourceAttachment withoutThumbnail = new(2, "123-2", Url: new Uri("https://source.test/src/3.png"));

        SourceAttachment copy = SdkJson.Deserialize<SourceAttachment>(SdkJson.Serialize(onPreviewHost));
        Assert.Equal(onPreviewHost, copy);
        Assert.DoesNotContain("thumbnailUrl", Encoding.UTF8.GetString(SdkJson.Serialize(withoutThumbnail)), StringComparison.Ordinal);

        ThreadReadResult snapshot = new ThreadSnapshot(TestContracts.Snapshot(
            new SourcePost("123", 0, SourceFieldPresence.Attachments, Attachments: [copy, onOriginalHost, withoutThumbnail])));
        Assert.Empty(SdkValidation.ValidateThreadResult(new ThreadReadRequest(TestContracts.Thread), snapshot, source));
    }

    [Fact]
    public void ThumbnailUrlRejectsUndeclaredMetadataOnlyAndNonWebUris()
    {
        SourceDescription source = TestContracts.Source() with
        {
            HttpHosts =
            [
                new HttpHostDeclaration("source.test", HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia),
                new HttpHostDeclaration("meta.test", HttpHostPurpose.Metadata)
            ]
        };

        IReadOnlyList<ValidationIssue> Validate(Uri thumbnailUrl) => SdkValidation.ValidateThreadResult(
            new ThreadReadRequest(TestContracts.Thread),
            new ThreadSnapshot(TestContracts.Snapshot(new SourcePost("123", 0, SourceFieldPresence.Attachments,
                Attachments: [new SourceAttachment(0, "123-0", Url: new Uri("https://source.test/src/1.jpg")) { ThumbnailUrl = thumbnailUrl }]))),
            source);

        Assert.Contains(Validate(new Uri("https://evil.test/thumb/1s.jpg")),
            issue => issue.Code == "host_not_allowed" && issue.Path.EndsWith(".thumbnailUrl", StringComparison.Ordinal));
        Assert.Contains(Validate(new Uri("https://meta.test/thumb/1s.jpg")),
            issue => issue.Code == "host_not_allowed" && issue.Path.EndsWith(".thumbnailUrl", StringComparison.Ordinal));
        Assert.Contains(Validate(new Uri("file:///tmp/1s.jpg")),
            issue => issue.Code == "invalid_url" && issue.Path.EndsWith(".thumbnailUrl", StringComparison.Ordinal));
        Assert.Contains(Validate(new Uri("/thumb/1s.jpg", UriKind.Relative)),
            issue => issue.Code == "invalid_url" && issue.Path.EndsWith(".thumbnailUrl", StringComparison.Ordinal));
    }
}
