using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ArchiveMetadataDetailsTests
{
    private static readonly string[] DetailKeys =
    [
        "archive.details.group.storage",
        "archive.details.group.checksums",
        "archive.details.path",
        "archive.details.sourceUrl",
        "archive.details.sha1",
        "archive.details.sourceMd5",
        "archive.details.sourceSha1",
        "archive.details.sourceSha256"
    ];

    [Fact]
    public void ArchiveMetadataRendersGroupedTwoColumnSelectableFactsAndClosesOnEscape() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("de");
        try
        {
            ResourceId threadId = new("4chan", "g", "123456");
            ArchiveThreadSummary summary = new(
                threadId,
                "https://boards.4chan.org/g/thread/123456",
                "Hardware thread",
                "/srv/archive/4chan/g/123456",
                ThreadSourceState.Active,
                CaptureEnabled: true,
                FirstSeenAt: new DateTimeOffset(2026, 12, 10, 20, 0, 0, TimeSpan.Zero),
                LastCapturedAt: new DateTimeOffset(2026, 12, 10, 21, 30, 0, TimeSpan.Zero),
                PostCount: 42,
                Revision: 3);
            IReadOnlyList<DialogSections.FactGroup> groups = ArchivePage.ThreadDetailsGroups(new ArchiveThreadRow(summary));
            Assert.Equal(3, groups.Count);

            Window dialog = DialogWindow.Create(Texts.T("archive.command.detailsTitle"), DialogSize.S, modal: true, heightToContent: true);
            DialogWindow.Frame(dialog, DialogFrame.Build(header: null, DialogFrame.Body(ArchivePage.DetailsCard(groups)), footer: null), modal: true);
            DialogEscape.Attach(dialog);
            try
            {
                dialog.Show();
                dialog.PlatformImpl!.Activated?.Invoke();
                dialog.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();

                StackPanel groupsHost = dialog.GetVisualDescendants().OfType<StackPanel>()
                    .Single(panel => panel.Name == DialogSections.FactGroupsName);
                Assert.True(Grid.GetIsSharedSizeScope(groupsHost));

                List<Border> cards = dialog.GetVisualDescendants().OfType<Border>()
                    .Where(border => border.Classes.Contains("dialog-section-card")).ToList();
                Assert.Equal(3, cards.Count);

                List<Grid> lists = dialog.GetVisualDescendants().OfType<Grid>()
                    .Where(grid => grid.Name == DialogSections.FactListName).ToList();
                Assert.Equal(3, lists.Count);

                double? expectedValueLeft = null;
                foreach (Grid list in lists)
                {
                    Assert.Equal(2, list.ColumnDefinitions.Count);
                    Assert.Equal("DialogFactLabel", list.ColumnDefinitions[0].SharedSizeGroup);
                    Assert.Equal(WorkspaceMetrics.Space16, list.ColumnSpacing);
                    Assert.Equal(WorkspaceMetrics.Space8, list.RowSpacing);
                    Assert.True(list.RowDefinitions.Count >= 2);

                    for (int row = 0; row < list.RowDefinitions.Count; row++)
                    {
                        TextBlock label = Assert.Single(list.Children.OfType<TextBlock>(),
                            child => Grid.GetRow(child) == row && Grid.GetColumn(child) == 0);
                        SelectableTextBlock value = Assert.Single(list.Children.OfType<SelectableTextBlock>(),
                            child => Grid.GetRow(child) == row && Grid.GetColumn(child) == 1);
                        Assert.Contains("workspace-meta", label.Classes);
                        Assert.Contains("tnum", value.Classes);
                        Assert.True(value.Focusable);
                        Assert.Same(label, AutomationProperties.GetLabeledBy(value));

                        Point labelPos = label.TranslatePoint(default, dialog)!.Value;
                        Point valuePos = value.TranslatePoint(default, dialog)!.Value;
                        Assert.True(valuePos.X > labelPos.X + label.Bounds.Width);
                        expectedValueLeft ??= valuePos.X;
                        Assert.Equal(expectedValueLeft.Value, valuePos.X, 1);
                    }
                }

                // Escape closes the read-only details dialog cleanly.
                dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                dialog.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Dispatcher.UIThread.RunJobs();
                Assert.False(dialog.IsVisible);
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }
        finally { Texts.SetLanguage("en"); }
    });

    [Fact]
    public void MediaDetailsGroupsSeparateFileChecksumsAndThreadAndAllLabelsExistInAllTwelveLanguages()
    {
        Texts.Initialize();
        string previous = Texts.Language;
        try
        {
            Assert.Equal(12, Texts.Languages.Count);
            foreach (LanguageInfo language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                foreach (string key in DetailKeys)
                {
                    string value = Texts.Own(key);
                    Assert.False(string.IsNullOrWhiteSpace(value), $"{language.Code}: missing {key}");
                    Assert.NotEqual(key, value);
                }
            }

            Texts.SetLanguage("en");
            ResourceId threadId = new("4chan", "g", "987");
            MediaAssetReference asset = new("a1", "m1", "original", "photo.png", "/tmp/archive/photo.png", 8192,
                "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF",
                "https://i.4cdn.org/g/photo.png", "original-name.png", true);
            MediaProviderMetadata provider = new("m1", "original", "https://i.4cdn.org/g/photo.png", "original-name.png",
                ExpectedSize: 8192, ExpectedMd5: "1B2M2Y8AsgTpgAmY7PhCfg==", ExpectedSha256: asset.Sha256)
            {
                ExpectedSha1 = "2jmj7l5rSw0yVb/vlWAYkK/YBwk="
            };
            MediaActualIntegrity actual = new(8192, "1B2M2Y8AsgTpgAmY7PhCfg==", asset.Sha256) { Sha1 = "2jmj7l5rSw0yVb/vlWAYkK/YBwk=" };
            MediaAttachmentBinding binding = new(
                new AttachmentRevisionReference(threadId, "999", 0, "rev1"),
                "acq1",
                "a1",
                provider,
                actual,
                new MediaAcceptanceRecord(MediaAcceptanceKind.Strict, false, false, DateTimeOffset.UnixEpoch));

            IReadOnlyList<DialogSections.FactGroup> groups = ArchivePage.MediaDetailsGroups(
                threadId, asset, binding, postId: "999", includePath: true);

            Assert.Equal(3, groups.Count);
            Assert.Equal(Texts.T("media.fact.file"), groups[0].Title);
            Assert.Contains(groups[0].Facts, fact => fact.Label == Texts.T("archive.details.path") && fact.Value == asset.Path);
            Assert.Equal(Texts.T("archive.details.group.checksums"), groups[1].Title);
            Assert.Contains(groups[1].Facts, fact => fact.Label == Texts.T("media.fact.sha256") && fact.Value == asset.Sha256);
            Assert.Contains(groups[1].Facts, fact => fact.Label == Texts.T("archive.details.sourceMd5") && fact.Value == provider.ExpectedMd5);
            Assert.Equal(Texts.T("gallery.thread"), groups[2].Title);
            Assert.Contains(groups[2].Facts, fact => fact.Label == Texts.T("archive.details.sourceUrl") && fact.Value == provider.Url);
        }
        finally { Texts.SetLanguage(previous); }
    }
}
