using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class FirstRunQuickWinTests : IDisposable
{
    public FirstRunQuickWinTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose() => Texts.SetLanguage("en");

    [Fact]
    public void MarkupUsesDialogTokensQuietSourcesSectionSubtleActionsTabularNumbersAndFooterHairline()
    {
        XDocument markup = XDocument.Load(Source("Desktop/Views/Settings/FirstRunSetupWindow.axaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement Named(string name) => markup.Descendants().Single(node => (string?)node.Attribute(x + "Name") == name);

        XElement footer = Named("DialogFrameFooter");
        Assert.Equal("workspace-dialog-footer", (string?)footer.Attribute("Classes"));
        Assert.Null(footer.Attribute("BorderThickness"));

        Assert.Equal("{DynamicResource Workspace.Inset.DialogHeader}", (string?)Named("DialogFrameHeader").Attribute("Padding"));
        Assert.Equal("{DynamicResource Workspace.Inset.DialogError}", (string?)Named("DialogFrameErrorStrip").Attribute("Padding"));

        XElement bandwidth = Named("SetupBandwidthInput");
        XElement parallel = Named("SetupParallelInput");
        Assert.Equal("tnum", (string?)bandwidth.Attribute("FontFeatures"));
        Assert.Equal("tnum", (string?)parallel.Attribute("FontFeatures"));
        XElement limitsGrid = parallel.Parent!;
        Assert.Equal("Grid", limitsGrid.Name.LocalName);
        Assert.Equal("{StaticResource Workspace.Space.16}", (string?)limitsGrid.Attribute("ColumnSpacing"));

        XElement sourcesSection = Named("SetupSourcesSection");
        Assert.Equal("workspace-section", (string?)sourcesSection.Attribute("Classes"));

        Assert.Equal("subtle", (string?)Named("SetupSourcesSettingsLink").Attribute("Classes"));
        Assert.Equal("subtle", (string?)Named("SetupEmptyAction").Attribute("Classes"));
        Assert.Equal("primary", (string?)Named("SetupAcceptButton").Attribute("Classes"));
    }

    [Fact]
    public void LiveWindowResolvesFooterHairlineSectionSurfaceSubtleSecondaryActionsAndTabularInputs() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory folder = new();
            BundledSourceInfo[] sources =
            [
                new("meowchan.official.4chan", "4chan", "4chan", BundledSourceKind.Chan, true, false),
                new("meowchan.official.danbooru", "danbooru", "Danbooru", BundledSourceKind.Booru, true, false)
            ];
            FirstRunSetupWindow window = new(
                new Config { DownloadPath = folder.Path },
                _ => Task.FromResult(new FirstRunSetupCommitResult(false)),
                bundledSources: sources,
                openContentSettings: _ => Task.CompletedTask)
            {
                Classes = { MotionPolicy.OffClass }
            };
            try
            {
                window.Show();
                window.UpdateLayout();

                Border footer = window.FindControl<Border>("DialogFrameFooter")!;
                Assert.Contains("workspace-dialog-footer", footer.Classes);
                Assert.Equal(new Thickness(0, 1, 0, 0), footer.BorderThickness);

                Border sourcesSection = window.FindControl<Border>("SetupSourcesSection")!;
                Assert.Contains("workspace-section", sourcesSection.Classes);
                Assert.DoesNotContain("workspace-card", sourcesSection.Classes);
                Assert.Equal(new Thickness(0), sourcesSection.BorderThickness);

                Button settingsLink = window.FindControl<Button>("SetupSourcesSettingsLink")!;
                Button emptyAction = window.FindControl<Button>("SetupEmptyAction")!;
                Button acceptButton = window.FindControl<Button>("SetupAcceptButton")!;
                Assert.Contains("subtle", settingsLink.Classes);
                Assert.Contains("subtle", emptyAction.Classes);
                Assert.DoesNotContain("primary", settingsLink.Classes);
                Assert.DoesNotContain("primary", emptyAction.Classes);

                Button primary = Assert.Single(window.GetVisualDescendants().OfType<Button>(),
                    button => button.Classes.Contains("primary"));
                Assert.Same(acceptButton, primary);

                TextBox bandwidthInput = window.FindControl<TextBox>("SetupBandwidthInput")!;
                TextBox parallelInput = window.FindControl<TextBox>("SetupParallelInput")!;
                foreach (TextBox input in new[] { bandwidthInput, parallelInput })
                {
                    Assert.NotNull(input.FontFeatures);
                    Assert.Contains(input.FontFeatures!, feature => feature.Tag == "tnum");
                }

                Assert.True(window.FindControl<WorkspaceEmptyState>("SetupEmptyState")!.IsCompact);
                Assert.Equal(2, window.FindControl<UniformGrid>("SetupSourcesGroups")!.Columns);
            }
            finally { window.Close(); }
        });

    private static string Source(string path, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", path));
}
