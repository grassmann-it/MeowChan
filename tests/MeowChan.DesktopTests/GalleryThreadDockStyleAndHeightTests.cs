using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class GalleryThreadDockStyleAndHeightTests : IDisposable
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";

    public GalleryThreadDockStyleAndHeightTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Fact]
    public void DockHeightSettingHasDefaultMinMaxAndEveryConfigPathCarriesIt()
    {
        Assert.Equal((280, 140, 520), (Config.GalleryThreadDockHeightDefault, Config.GalleryThreadDockHeightMinimum, Config.GalleryThreadDockHeightMaximum));
        Config defaults = new();
        Assert.Equal(280, defaults.GalleryThreadDockHeight);
        defaults.Validate();

        foreach (int valid in new[] { 140, 220, 360, 520 })
        {
            Config candidate = defaults.Clone();
            candidate.GalleryThreadDockHeight = valid;
            candidate.Validate();
            Assert.Equal(valid, candidate.Clone().GalleryThreadDockHeight);
            Config target = new();
            target.CopySettingsFieldsFrom(candidate);
            Assert.Equal(valid, target.GalleryThreadDockHeight);
            Config copy = new();
            copy.CopyFrom(candidate);
            Assert.Equal(valid, copy.GalleryThreadDockHeight);
            Assert.Equal(valid, SettingsTransfer.CreatePortableSnapshot(candidate).GalleryThreadDockHeight);
            Assert.Equal(valid, SettingsTransfer.Export(candidate, "1.2.0")[nameof(Config.GalleryThreadDockHeight)]!.GetValue<int>());
        }

        foreach (int invalid in new[] { 139, 521, 0, -10, int.MinValue, int.MaxValue })
        {
            Config candidate = defaults.Clone();
            candidate.GalleryThreadDockHeight = invalid;
            Assert.Throws<ArgumentOutOfRangeException>(() => candidate.Validate());
        }
    }

    [Theory]
    [InlineData("340", 340)]
    [InlineData("50", 140)]
    [InlineData("10000", 520)]
    [InlineData("200.5", 280)]
    [InlineData("\"tall\"", 280)]
    [InlineData("null", 280)]
    [InlineData("{}", 280)]
    public void LoadingRepairsOnlyTheDockHeightPreference(string raw, int expected)
    {
        using TempDirectory directory = new();
        new Config { DownloadPath = Path.Combine(directory.Path, "media"), MaxParallelDownloads = 7 }.SaveConfig(directory.Path);
        string path = Path.Combine(directory.Path, "settings.json");
        JsonObject document = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        document[nameof(Config.GalleryThreadDockHeight)] = JsonNode.Parse(raw);
        File.WriteAllText(path, document.ToJsonString());

        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(expected, loaded.GalleryThreadDockHeight);
        Assert.Equal(7, loaded.MaxParallelDownloads);

        loaded.SaveConfig(directory.Path);
        using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(expected, saved.RootElement.GetProperty(nameof(Config.GalleryThreadDockHeight)).GetInt32());

        document.Remove(nameof(Config.GalleryThreadDockHeight));
        File.WriteAllText(path, document.ToJsonString());
        Assert.Equal(Config.GalleryThreadDockHeightDefault, Config.LoadConfig(directory.Path).GalleryThreadDockHeight);
    }

    [Theory]
    [InlineData(348, 280, 124)] // Short panel: half-panel cap (174) beats default 280; 174 - 50 chrome = 124.
    [InlineData(750, 280, 230)] // Desktop panel: configured default 280 beats half-panel cap (375); 280 - 50 = 230.
    [InlineData(750, 140, 90)]  // Minimum configured height 140 - 50 = 90.
    [InlineData(750, 520, 325)] // Desktop panel protects upper media tags at half height (375 - 50 = 325).
    [InlineData(1200, 520, 470)] // Tall panel honors maximum configured height 520 - 50 = 470.
    [InlineData(200, 280, 0)]   // Very short panel preserves 160 dip media viewport (200 - 160 = 40 < 50 -> 0).
    [InlineData(0, 280, 0)]
    [InlineData(double.PositiveInfinity, 300, 250)]
    public void ComputeBodyMaxHeightRespectsConfiguredLimitAndViewportGuards(double available, int configured, double expected)
    {
        Assert.Equal(expected, GalleryThreadDock.ComputeBodyMaxHeight(available, configured), 0.5);
    }

    [Fact]
    public void DockStylesUseThemeSurfaceBorderAndZeroBlurShadow()
    {
        XElement root = XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!;
        XElement Style(string selector) => Assert.Single(root.Elements(A + "Style"), element => (string?)element.Attribute("Selector") == selector);
        string? Value(XElement style, string property) => (string?)Assert.Single(style.Elements(A + "Setter"),
            setter => (string?)setter.Attribute("Property") == property).Attribute("Value");

        XElement dock = Style("Border.thread-dock");
        Assert.Equal("{DynamicResource Workspace.Raised}", Value(dock, "Background"));
        Assert.Equal("{DynamicResource Workspace.CardEdge}", Value(dock, "BorderBrush"));
        Assert.Equal("0,1,0,0", Value(dock, "BorderThickness"));
        Assert.Equal("{DynamicResource Workspace.Shape.Radius.ControlBottom}", Value(dock, "CornerRadius"));
        Assert.DoesNotContain(dock.Elements(A + "Setter"), setter => (string?)setter.Attribute("Property") == "BoxShadow");

        XElement shadow = Style("Border.thread-dock-shadow");
        Assert.Equal("{StaticResource Workspace.Space.8}", Value(shadow, "Height"));
        Assert.Equal("False", Value(shadow, "IsHitTestVisible"));
        Assert.Equal("{DynamicResource Workspace.Scrim}", Value(shadow, "Background"));
        Assert.NotNull(Assert.Single(shadow.Elements(A + "Setter"), setter => (string?)setter.Attribute("Property") == "OpacityMask"));
        Assert.NotEqual(Value(shadow, "Opacity"), Value(Style("Border.thread-dock-shadow.thread-dock-dark"), "Opacity"));
        Assert.Equal("{DynamicResource Workspace.Border}", Value(Style("Border.thread-dock-rule"), "Background"));
        Assert.Equal("{DynamicResource Workspace.Panel}", Value(Style("Border.thread-dock-header"), "Background"));
    }

    [Fact]
    public void SettingsAndViewerWireTheDockHeightPreference()
    {
        string axaml = File.ReadAllText(Root("Desktop/Views/Settings/SettingsEditor.axaml"));
        int row = axaml.IndexOf("x:Name=\"GalleryThreadDockHeightInput\"", StringComparison.Ordinal);
        Assert.True(row > 0);
        Assert.Contains("Minimum=\"140\" Maximum=\"520\"", axaml.Substring(row, 220));

        string editor = File.ReadAllText(Root("Desktop/Views/Settings/SettingsEditor.Viewer.cs"));
        Assert.Contains("candidate.GalleryThreadDockHeight = GetInteger(GalleryThreadDockHeight, GalleryThreadDockHeightLabel, Config.GalleryThreadDockHeightMinimum, Config.GalleryThreadDockHeightMaximum);", editor);
        Assert.Contains("ResetNumber(GalleryThreadDockHeightInput, config.GalleryThreadDockHeight);", editor);
        Assert.Contains("yield return (GalleryThreadDockHeightInput, GalleryThreadDockHeight, GalleryThreadDockHeightLabel", editor);
        Assert.Contains("GalleryThreadDockHeightInput", File.ReadAllText(Root("Desktop/Views/Settings/SettingsEditor.RowMenu.cs")));
        Assert.Contains("_gallery.ThreadDockHeight = _config.GalleryThreadDockHeight;", File.ReadAllText(Root("Desktop/Shell/MainWindow.GalleryPreferences.cs")));
    }

    [Fact]
    public void NewDockAndSettingTextsExistInEnglishGermanAndEveryBundledPack()
    {
        string[] keys =
        [
            "tags.quick.dock.expand",
            "tags.quick.dock.collapse",
            "tags.quick.dock.expanded",
            "tags.quick.dock.collapsed",
            "settings.galleryThreadDockHeight",
            "settings.galleryThreadDockHeightHint",
        ];
        string[] packs = Directory.GetFiles(Root("Desktop/Localization/Packs"), "*.json");
        Assert.Equal(10, packs.Length);

        foreach (string key in keys)
        {
            Texts.SetLanguage("en");
            string english = Texts.T(key);
            Assert.NotEqual(key, english);
            Texts.SetLanguage("de");
            Assert.NotEqual(key, Texts.T(key));
            foreach (string pack in packs)
            {
                using JsonDocument document = JsonDocument.Parse(File.ReadAllText(pack));
                JsonElement strings = document.RootElement.GetProperty("strings");
                Assert.True(strings.TryGetProperty(key, out JsonElement text), pack + " missing " + key);
                string value = text.GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(value), pack + " empty " + key);
                Assert.NotEqual(english, value);
                if (key == "settings.galleryThreadDockHeightHint")
                {
                    Assert.Contains("{0}", value);
                    Assert.Contains("{1}", value);
                    Assert.Contains("{2}", value);
                }
            }
        }
    }

    [Fact]
    public void RussianDockTextsUseConsistentThreadTerminology()
    {
        Texts.SetLanguage("ru");
        foreach (string key in new[] { "tags.quick.dock.name", "tags.quick.dock.expand", "tags.quick.dock.collapse", "tags.quick.dock.threadEmpty" })
        {
            string text = Texts.T(key);
            Assert.Contains("треда", text, StringComparison.Ordinal);
            Assert.DoesNotContain("темы", text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThreadDockSeparatesVisuallyTogglesHeaderRuleAndHonorsHeightSetting(bool dark) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        PrivateTagStore store = new(profile.Path, lease);
        IGalleryTagPanelOwner owner = GalleryRatingKeyTests.LayoutOwner(store);
        GalleryEntry entry = owner.Entries[0];
        for (int index = 0; index < 10; ++index)
            store.SetThread(store.Define($"thread-tag-{index:00}").Tag, entry.Key.Thread, true);
        GalleryViewer viewer = new() { ThreadDockHeight = 200 };
        typeof(GalleryViewer).GetField("_entry", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(viewer, entry);
        viewer.SetInteractionAvailable(true);
        viewer.SetFavorite(true);
        viewer.SetRating(3, null);
        viewer.SetMediaTags([]);
        viewer.Configure(true, false, false, true, 0);
        GallerySidePanel panel = viewer.SidePanel;
        Border frame = Assert.IsType<Border>(panel.Parent);
        GalleryControlTransfer.Cancel(frame);
        frame.Margin = default;
        Window window = new()
        {
            Width = 360, Height = 800, Content = frame, Classes = { "motion-off" },
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light
        };
        try
        {
            window.Show();
            viewer.ShowTagPanel(owner);
            frame.Margin = default;
            frame.ClearValue(Border.BackgroundProperty);
            Settle(window);
            QuickTagSurface surface = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
            GalleryThreadDock dock = ByName<GalleryThreadDock>(surface, "GalleryThreadDock");
            Border shadow = ByName<Border>(surface, "GalleryThreadDockShadow");
            Border headerRule = ByName<Border>(dock, "GalleryThreadDockHeaderRule");
            TextBlock title = ByName<TextBlock>(dock, "GalleryThreadDockTitle");
            TextBlock summary = ByName<TextBlock>(dock, "GalleryThreadDockSummary");
            Border headerSurface = ByName<Border>(dock, "GalleryThreadDockHeader");
            Assert.Same(dock.Header, headerSurface.Child);
            Assert.Equal(Texts.T("gallery.thread"), AutomationProperties.GetName(dock.Header));

            Assert.Contains("thread-dock", dock.Classes);
            Assert.Equal(dark, shadow.Classes.Contains("thread-dock-dark"));
            Assert.True(shadow.IsVisible);
            Assert.False(headerRule.IsVisible);
            Assert.Equal(Texts.T("gallery.thread"), title.Text);
            Assert.Equal(FontWeight.SemiBold, title.FontWeight);
            Assert.Contains("muted", summary.Classes);
            Assert.Contains("tnum", summary.Classes);
            Assert.Contains(Texts.T("tags.quick.dock.expand"), ToolTip.GetTip(dock.Header)?.ToString());
            Assert.Equal(new Thickness(WorkspaceMetrics.SectionInset, WorkspaceMetrics.Space8), dock.Header.Margin);
            Assert.Equal(WorkspaceMetrics.SectionInset, frame.Padding.Bottom);
            Assert.Equal(frame.Bounds.Height - frame.BorderThickness.Bottom - frame.Padding.Bottom, In(dock, frame).Bottom, 0.5);

            dock.Header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.True(dock.IsExpanded);
            Assert.Contains("expanded", dock.Classes);
            Assert.True(headerRule.IsVisible);
            Assert.Contains(Texts.T("tags.quick.dock.collapse"), ToolTip.GetTip(dock.Header)?.ToString());
            Assert.Equal(200, dock.Bounds.Height, 0.5);
            GalleryThreadTagSection section = Assert.Single(dock.GetVisualDescendants().OfType<GalleryThreadTagSection>());
            WrapPanel chips = ByName<WrapPanel>(section, section.Name + "Chips");
            Assert.Equal(WorkspaceMetrics.Space8, section.Spacing);
            Assert.Equal(WorkspaceMetrics.Space8, chips.ItemSpacing);
            Assert.Equal(WorkspaceMetrics.Space8, chips.LineSpacing);

            viewer.ThreadDockHeight = 320;
            Settle(window);
            Assert.Equal(320, dock.Bounds.Height, 0.5);

            window.RequestedThemeVariant = dark ? ThemeVariant.Light : ThemeVariant.Dark;
            Settle(window);
            Assert.Equal(!dark, shadow.Classes.Contains("thread-dock-dark"));
        }
        finally
        {
            viewer.CloseTagPanel();
            window.Close();
        }
    });

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static T ByName<T>(Visual parent, string name) where T : Control =>
        Assert.Single(parent.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static Rect In(Control child, Control parent) =>
        new(child.TranslatePoint(default, parent)!.Value, child.Bounds.Size);

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
