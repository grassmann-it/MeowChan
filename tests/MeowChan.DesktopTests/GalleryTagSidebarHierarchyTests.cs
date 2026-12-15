using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class GalleryTagSidebarHierarchyTests
{
    [Theory]
    [InlineData("en", false)]
    [InlineData("en", true)]
    [InlineData("de", false)]
    [InlineData("de", true)]
    public void DockAndMediaHaveIndependentViewportsAndKeepTheirAxes(string locale, bool dark) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            PrivateTagStore store = new(profile.Path, lease);
            IGalleryTagPanelOwner owner = GalleryRatingKeyTests.LayoutOwner(store);
            GalleryEntry entry = owner.Entries[0];
            MediaTagSubject subject = owner.SubjectOf(entry, out _)!;
            Texts.Initialize();
            string language = Texts.Language;
            Texts.SetLanguage(locale);
            GalleryViewer viewer = new();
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
                Width = 520, Height = 410, Content = frame, Classes = { "motion-off" },
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light
            };
            try
            {
                window.Show();
                viewer.ShowTagPanel(owner, focusField: false);
                // This fixture hosts the panel directly, outside the viewer's overlay and its theme.
                frame.ClearValue(Border.BackgroundProperty);
                Settle(window);
                QuickTagSurface surface = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
                Assert.Empty(surface.AssignedButtons);
                Assert.False(ByName<TextBlock>(surface, "GalleryTagPanelAssignedEmpty").IsEffectivelyVisible);
                Assert.Contains(surface.GetVisualDescendants().OfType<TextBlock>(), block =>
                    block.IsEffectivelyVisible && block.Text == Texts.T("tags.quick.layer.escapePicture"));
                Assert.DoesNotContain(surface.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.IsEffectivelyVisible && block.Text == Texts.T("tags.quick.assigned", 0));
                Assert.Contains("bar-flat", panel.CloseButton.Classes);
                Assert.Contains("bar-flat", viewer.DecisionRow!.FavoriteButton.Classes);

                for (int index = 0; index < 40; ++index)
                    store.DefineAndSetMediaSubjects($"fixture-tag-{index:00}", [subject]);
                TagId threadTag = store.Define("thread-only").Tag;
                store.SetThread(threadTag, entry.Key.Thread, true);
                viewer.ReloadTagPanel();
                Assert.Equal(40, surface.AssignedButtons.Count);

                GalleryThreadDock dock = ByName<GalleryThreadDock>(surface, "GalleryThreadDock");
                ScrollViewer flow = ByName<ScrollViewer>(surface, "GalleryTagPanelScroll");
                ScrollViewer dockFlow = ByName<ScrollViewer>(dock, "GalleryThreadDockScroll");
                Border footer = ByName<Border>(surface, "GalleryTagPanelPinnedActions");
                TextBlock summary = ByName<TextBlock>(dock, "GalleryThreadDockSummary");
                Assert.Same(flow.GetVisualParent(), dock.GetVisualParent());
                Assert.DoesNotContain(flow.GetVisualDescendants().OfType<Button>(), button => button.Name?.StartsWith("GalleryStamp", StringComparison.Ordinal) == true);
                Assert.False(dock.IsExpanded);
                Assert.True(dock.Header.Focusable && dock.Header.IsTabStop);
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(summary));
                Assert.Equal(Texts.Count("tags.quick.dock.tags", 1) + " · " + Texts.Count("tags.quick.dock.media", 3), summary.Text);
                Click(dock.Header);
                Assert.True(dock.IsExpanded);
                Assert.Single(Assert.IsType<StackPanel>(surface.ExtraContent).Children.OfType<GalleryThreadTagSection>());

                foreach (int width in new[] { 240, 280, 360, 480 })
                {
                    frame.Width = width;
                    dock.Header.Focus();
                    Settle(window);
                    flow.Offset = default;
                    Settle(window);
                    Rect header = In(dock.Header, frame);
                    Rect input = In(surface.Input, frame);
                    ScrollBar bar = VerticalBar(flow);
                    Rect scrollTrack = In(bar, frame);
                    Button suggestionHelp = ByName<HelpButton>(surface, "GalleryTagPanelSuggestionsHelp");
                    Assert.True(input.Bottom <= In(surface.AssignedButtons[0].Chip, frame).Top);
                    Assert.True(In(surface.AssignedButtons[^1].Chip, frame).Bottom <= In(suggestionHelp, frame).Top);
                    Assert.Equal(input.Left, header.Left, 0.5);
                    Assert.Equal(input.Right + WorkspaceMetrics.PanelScrollGutter, scrollTrack.Left, 0.5);
                    Assert.Equal(frame.Bounds.Width - WorkspaceMetrics.SectionInset, header.Right, 0.5);
                    Assert.Equal(32, header.Height, 0.5);
                    Assert.Equal(header.Right - 8, In(ByName<Control>(dock, "PART_Chevron"), frame).Right, 0.5);
                    Assert.Equal(new Thickness(1), ByName<ContentPresenter>(dock.Header, "PART_ContentPresenter").BorderThickness);
                    Assert.Equal(TextTrimming.CharacterEllipsis, summary.TextTrimming);
                    Assert.True(In(dock, surface).Bottom <= surface.Bounds.Height + 0.5);
                    Assert.True(dock.Bounds.Height <= surface.Bounds.Height / 2 + 0.5);
                    Assert.True(flow.Bounds.Height >= 160);
                    Assert.True(dockFlow.Extent.Height > dockFlow.Viewport.Height);
                    Assert.True(scrollTrack.Right <= frame.Bounds.Width - 4 + 0.5);

                    Button[] actions = new[] { "GalleryStampTagAll", "GalleryStampStampAll", "GalleryMarkAll", "GalleryStampApply" }
                        .Select(name => ByName<Button>(dock, name)).ToArray();
                    Rect[] rows = actions.Select(button => In(button, frame)).ToArray();
                    for (int index = 0; index < rows.Length; ++index)
                    {
                        Assert.Equal(header.Left, rows[index].Left, 0.5);
                        Assert.Equal(input.Right, rows[index].Right, 0.5);
                        Button action = actions[index];
                        TextBlock label = Assert.Single(action.GetVisualDescendants().OfType<TextBlock>(),
                            text => text.Classes.Contains("panel-action-label"));
                        Assert.Equal(2, label.MaxLines);
                        double maximum = Math.Max(MediaStampBar.RowHeight,
                            label.LineHeight * label.MaxLines + action.Padding.Top + action.Padding.Bottom
                            + action.BorderThickness.Top + action.BorderThickness.Bottom);
                        Assert.InRange(rows[index].Height, MediaStampBar.RowHeight - 0.5, maximum + 0.5);
                        Assert.IsType<string>(action.Content);
                        Assert.True(ToolTip.GetShowOnDisabled(actions[index]));
                        if (index > 0) Assert.Equal(MediaStampBar.RowGap, rows[index].Top - rows[index - 1].Bottom, 0.5);
                    }

                    flow.Offset = new Vector(0, 100);
                    Settle(window);
                    Assert.Equal(header, In(dock.Header, frame));
                    Assert.True(flow.Offset.Y > 0);
                    Capture(frame, $"hierarchy-{locale}-{(dark ? "dark" : "light")}-{width}.png");
                }

                frame.Width = 280;
                frame.Height = 210;
                Settle(window);
                // A short gallery keeps its configured minimum in the scroll flow, without growing the panel.
                surface.Suggestions = new DelegateQuickTagSuggestions(request => Enumerable.Range(1, request.Limit).Select(index =>
                {
                    Assert.True(PrivateTagName.TryCreate($"suggestion-{index}", out PrivateTagName? name, out _));
                    return new QuickTagSuggestion(name!, null, 100 - index, QuickTagReason.Frequent, 1);
                }).ToArray());
                Settle(window);
                surface.RefitStrip();
                Settle(window);
                Assert.Equal(surface.StripMinimum, surface.Shown.Count);
                Assert.Equal(210, frame.Bounds.Height);
                Rect pinned = In(footer, frame);
                Assert.True(flow.Extent.Height > flow.Viewport.Height);
                Assert.True(In(flow, frame).Bottom <= pinned.Top + 0.5);
                foreach (Button button in new[] { surface.UndoButton, surface.StampButton })
                {
                    Rect bounds = In(button, frame);
                    Assert.True(button.IsEffectivelyVisible && bounds.Height >= 31.5);
                    Assert.True(bounds.Top >= pinned.Top - 0.5 && bounds.Bottom <= pinned.Bottom + 0.5);
                    Assert.True(bounds.Bottom <= frame.Bounds.Height - WorkspaceMetrics.SectionInset + 0.5);
                }
                flow.Offset = new Vector(0, 100);
                Settle(window);
                Assert.Equal(pinned, In(footer, frame));
                flow.ScrollToEnd();
                Settle(window);
                Assert.Equal(pinned, In(footer, frame));
                Button lastSuggestion = surface.SuggestionButtons[^1];
                lastSuggestion.BringIntoView();
                Settle(window);
                Rect chip = In(lastSuggestion, frame);
                Assert.True(chip.Height > 0 && chip.Top >= In(flow, frame).Top - 0.5 && chip.Bottom <= pinned.Top + 0.5,
                    $"Last suggestion {chip} must fit inside {In(flow, frame)} above the footer {pinned}.");
                Capture(frame, $"suggestions-{locale}-{(dark ? "dark" : "light")}-210.png");
                frame.Height = 410;
                Settle(window);

                viewer.RetargetTagPanel(owner.Entries[1]);
                Assert.True(dock.IsExpanded);
                Assert.StartsWith(Texts.Count("tags.quick.dock.tags", 0), summary.Text, StringComparison.Ordinal);
                Click(panel.PostButton);
                frame.Height = 210;
                Settle(window);
                Assert.DoesNotContain(panel.GetVisualDescendants().OfType<GalleryThreadDock>(), d => d.IsEffectivelyVisible);
                ScrollViewer postFlow = ByName<ScrollViewer>(panel, "GalleryPanelPostScroll");
                Assert.True(postFlow.Extent.Height > postFlow.Viewport.Height);
                Assert.Equal(default, postFlow.Padding);
                Assert.Contains("bar-flat", viewer.PostDecisionRow!.FavoriteButton.Classes);
                Assert.True(In(VerticalBar(postFlow), frame).Left >= In(panel.CloseButton, frame).Right - 0.5);
                frame.Height = 380;
                Settle(window);
                viewer.ShowTagPanel(owner);
                Settle(window);
                QuickTagSurface restored = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
                Assert.True(restored.Bounds.Height >= 300, $"Tags viewport before restoring dock: {restored.Bounds.Height} DIP.");
                Assert.True(ByName<GalleryThreadDock>(restored, "GalleryThreadDock").IsExpanded);
            }
            finally
            {
                viewer.CloseTagPanel();
                window.Close();
                Texts.SetLanguage(language);
            }
        });

    [Fact]
    public void DockPreferenceRoundTripsAndDefaultsToCollapsed()
    {
        using TempDirectory profile = new();
        Config config = new();
        config.SaveConfig(profile.Path);
        Assert.False(Config.LoadConfig(profile.Path).GalleryThreadDockExpanded);
        config.GalleryThreadDockExpanded = true;
        config.Clone().SaveConfig(profile.Path);
        Assert.True(Config.LoadConfig(profile.Path).GalleryThreadDockExpanded);
    }

    [Fact]
    public void DisclosureAndActionStylesKeepTheBaseFavoriteContract()
    {
        XElement root = XDocument.Load(StylesPath()).Root!;
        XNamespace ns = root.Name.Namespace;
        XElement Style(string selector) => Assert.Single(root.Elements(ns + "Style"), element => (string?)element.Attribute("Selector") == selector);
        string? Value(XElement style, string property) => (string?)Assert.Single(style.Elements(ns + "Setter"),
            setter => (string?)setter.Attribute("Property") == property).Attribute("Value");
        Assert.Equal("SemiBold", Value(Style("ToggleButton.disclosure TextBlock"), "FontWeight"));
        Assert.Equal("1", Value(Style("ToggleButton.disclosure.popup-open /template/ ContentPresenter#PART_ContentPresenter"), "BorderThickness"));
        Assert.Equal("True", Value(Style("Button.bar-flat.panel-row"), "ToolTip.ShowOnDisabled"));
        Assert.Equal("{DynamicResource Workspace.Raised}", Value(Style("ToggleButton.rating-favorite:checked, ToggleButton.rating-favorite:indeterminate"), "Background"));
    }

    private static string StylesPath([CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../../Desktop/WorkspaceStyles.axaml"));

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static T ByName<T>(Visual parent, string name) where T : Control =>
        Assert.Single(parent.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static Rect In(Control child, Control parent) =>
        new(child.TranslatePoint(default, parent)!.Value, child.Bounds.Size);

    private static ScrollBar VerticalBar(ScrollViewer flow) => Assert.Single(flow.GetVisualDescendants().OfType<ScrollBar>(),
        bar => bar.Orientation == Orientation.Vertical && bar.IsEffectivelyVisible);

    private static void Capture(Control frame, string name)
    {
        string? output = Environment.GetEnvironmentVariable("MEOWCHAN_CAPTURE_PANEL_DESIGN");
        if (string.IsNullOrEmpty(output)) return;
        using RenderTargetBitmap bitmap = new(PixelSize.FromSize(frame.Bounds.Size, 1));
        bitmap.Render(frame);
        bitmap.Save(Path.Combine(output, name), PngBitmapEncoderOptions.Default);
    }
}
