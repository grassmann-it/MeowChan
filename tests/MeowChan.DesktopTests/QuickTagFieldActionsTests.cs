using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Archive;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

// r92 (Tom, Dogfood R50): the tag field of the tagging page and the ★ flyout. "More…" sits in the suggestions heading row, at most two
// rows of chips, Undo at the end of the status row only while there is a step, the stamp under the chips only while it holds tags (with
// its tags in the label and a check once all are set), no footer of grey boxes, nothing beyond the right edge at 320/400/560/900.
[Collection("Localization")]
public sealed class QuickTagFieldActionsTests : IDisposable
{
    private static readonly string[] Offered =
        ["sky", "forest", "river_bank", "mountain", "cat", "street_at_night", "snow", "beach", "portrait", "city", "flower_field",
         "sunset", "clouds", "lake", "bridge", "rain", "desert", "harbour"];

    public QuickTagFieldActionsTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    [Theory]
    [InlineData(Key.None, "mount")]
    [InlineData(Key.Tab, "mountain")]
    [InlineData(Key.Right, "mountain")]
    public void EnterCommitsTheDraftAndTabOrRightCompletesTheOnlySuggestion(Key completion, string expected) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Rig rig = new("inline", 500);
        rig.Surface.FocusField();
        rig.Surface.Input.Text = "mount";
        BooruComponentDispatcher.Wait(rig.Surface.Input.PopulateAsync());
        Assert.True(rig.Surface.Input.IsPreselected);
        if (completion != Key.None)
        {
            rig.Surface.Input.Editor()!.CaretIndex = "mount".Length;
            KeyPress(completion);
        }
        KeyPress(Key.Enter);
        BooruComponentDispatcher.WaitUntil(() => rig.Assigned().Count > 0, "the typed tag assignment");
        Assert.Equal(new[] { expected }, rig.Assigned());

        void KeyPress(Key key)
        {
            rig.Surface.Input.Editor()!.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
            rig.Settle();
        }
    });

    private sealed class Rig : IDisposable
    {
        private readonly TempDirectory _temp = new();
        private readonly ProfileLease _lease;
        internal PrivateTagStore Store { get; }
        internal QuickTagStamp Stamp { get; } = new();
        internal QuickTagSession Session { get; }
        internal QuickTagSurface Surface { get; }
        internal QuickTagPopover? Popover { get; }
        internal Window Window { get; }
        internal MediaLibraryEntry Entry { get; } = QuickTagSurfaceTests.Entry("a", 'a');
        internal Dictionary<string, TagId> Tags { get; } = new(StringComparer.Ordinal);

        internal Rig(string host, double width, bool editTags = true, bool editPerformers = false, bool docked = false)
        {
            _lease = ProfileLease.Acquire(_temp.Path);
            Store = new PrivateTagStore(_temp.Path, _lease);
            foreach (string name in Offered) Tags[name] = Store.Define(name).Tag;
            Session = new QuickTagSession(QuickTagTarget.For(QuickTagSurfaceTests.Single(Store, Entry)), stamp: Stamp);
            QuickTagOptions options = new() { SuggestionCount = 9, PanelSuggestionLimit = 18 };
            DelegateQuickTagSuggestions suggestions = new(request => Offered.Select(name => Tags[name])
                .Where(id => !request.Excluded.Contains(id)).Take(request.Limit)
                .Select(id => new QuickTagSuggestion(request.Snapshot.Find(id)!.Name, id, 9, QuickTagReason.Frequent, 4)).ToArray());
            Control content;
            if (host == "flyout")
            {
                Popover = QuickTagPopover.Create(new Button(), Session, "a.png", new QuickTagPopoverOptions
                {
                    Quick = options, Suggestions = suggestions, Name = "Flyout",
                    AdvancedAvailable = editTags, PerformersAvailable = editPerformers, DockArea = docked ? new Border() : null
                });
                Surface = Popover.Surface;
                Popover.Frame.Width = width;
                content = Popover.Frame;
            }
            else
            {
                Surface = new QuickTagSurface(Session, options, "Field", inline: true) { Suggestions = suggestions };
                content = new Border { Width = width, Child = Surface };
            }
            Surface.FocusOnAttach = false;
            Window = new Window { Width = width + 40, Height = 900, Content = new StackPanel { Children = { content } } };
            Window.Show();
            Settle();
        }

        internal void Settle()
        {
            for (int pass = 0; pass < 4; pass++)
            {
                Dispatcher.UIThread.RunJobs();
                Surface.RefitStrip();
                Window.UpdateLayout();
            }
        }

        internal IReadOnlyList<string> Assigned() =>
            Store.ReadSnapshot().TagsOf(MediaLibraryFilterEngine.TagTarget(Entry)!).Select(tag => tag.Name.Display).Order(StringComparer.Ordinal).ToArray();

        internal KeyEventArgs Press(Key key, KeyModifiers modifiers = KeyModifiers.None)
        {
            KeyEventArgs press = new() { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers };
            Surface.RaiseEvent(press);
            Settle();
            return press;
        }

        internal void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
        }

        internal int SuggestionRows() => Surface.SuggestionButtons
            .Select(button => Math.Round(button.TranslatePoint(default, Surface)!.Value.Y)).Distinct().Count();

        public void Dispose()
        {
            Window.Close();
            Popover?.Close();
            Surface.Dispose();
            Session.Dispose();
            _lease.Dispose();
            _temp.Dispose();
        }
    }

    private static void Run(string host, double width, Action<Rig> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Rig rig = new(host, width);
        test(rig);
    });

    [Theory]
    [InlineData("field", 560)]
    [InlineData("flyout", 320)]
    public void AtRestOnlyTheFieldTheChipsAndTheHeadingRowShow(string host, double width) => Run(host, width, rig =>
    {
        QuickTagSurface surface = rig.Surface;
        // The More button belongs to the heading row beside the key legend and help.
        Grid heading = Assert.IsType<Grid>(surface.MoreButton.Parent);
        Assert.Same(heading, surface.SuggestionsHeading.Parent);
        Assert.Equal(2, Grid.GetColumn(surface.MoreButton));
        Assert.True(surface.MoreButton.IsEffectivelyVisible);
        Assert.Equal(WorkspaceIcons.More, Assert.IsType<IconGlyph>(surface.MoreButton.Content).Role);
        Assert.Equal(default, surface.MoreButton.BorderThickness);
        Assert.Equal(Texts.T("tags.quick.moreActions"), AutomationProperties.GetName(surface.MoreButton));
        // Nothing to undo, an empty stamp: neither takes room, neither is a grey box.
        Assert.False(surface.UndoButton.IsVisible);
        Assert.False(surface.StampButton.IsVisible);
        Assert.DoesNotContain(surface.Footer.GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible
            && (ReferenceEquals(button, surface.UndoButton) || ReferenceEquals(button, surface.StampButton)));
        Assert.Same(surface.StatusRow, surface.UndoButton.Parent);
        Assert.Equal(WorkspaceMetrics.InputHeight, surface.StatusRow.MinHeight);
        if (host == "field") Assert.False(surface.Footer.IsEffectivelyVisible);
        Assert.InRange(rig.SuggestionRows(), 1, QuickTagSurface.FlowSuggestionRows);
    });

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void EditActionsFillTheFlyoutFooter(bool editTags, bool editPerformers, bool docked) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Rig rig = new("flyout", 320, editTags, editPerformers, docked);
        Grid footer = rig.Surface.Footer;
        Button[] actions = footer.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).ToArray();
        Assert.Equal(editTags && editPerformers ? 2 : 1, actions.Length);
        Rect[] bounds = actions.Select(button => new Rect(button.TranslatePoint(default, footer)!.Value, button.Bounds.Size)).ToArray();
        Assert.Equal(0, bounds[0].Left, 0.5);
        Assert.Equal(footer.Bounds.Width, bounds[^1].Right, 0.5);
        if (bounds.Length == 2)
        {
            Assert.Equal(bounds[0].Top, bounds[1].Top, 0.5);
            Assert.Equal(bounds[0].Width, bounds[1].Width, 0.5);
            Assert.Equal(WorkspaceMetrics.Space8, bounds[1].Left - bounds[0].Right, 0.5);
        }
    });

    [Theory]
    [InlineData("field", 320)]
    [InlineData("field", 400)]
    [InlineData("field", 560)]
    [InlineData("field", 900)]
    [InlineData("flyout", 320)]
    [InlineData("flyout", 400)]
    [InlineData("flyout", 560)]
    public void EveryWidthKeepsTwoRowsFillsTheWidthAndNothingRunsOut(string host, double width) => Run(host, width, rig =>
    {
        QuickTagSurface surface = rig.Surface;
        rig.Session.AddToStamp(rig.Tags["sky"]);
        rig.Session.AddToStamp(rig.Tags["forest"]);
        rig.Surface.ToggleSuggestionAsync(2).GetAwaiter().GetResult();
        rig.Settle();
        Assert.True(surface.UndoButton.IsEffectivelyVisible);
        Assert.True(surface.StampButton.IsEffectivelyVisible);
        Assert.InRange(rig.SuggestionRows(), 1, QuickTagSurface.FlowSuggestionRows);
        double right = surface.Bounds.Width + 0.5;
        foreach (Control control in surface.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible
            && control.Bounds.Width > 0 && control is Button or TextBox or TextBlock or WrapPanel))
        {
            Point origin = control.TranslatePoint(default, surface)!.Value;
            Assert.True(origin.X >= -0.5 && origin.X + control.Bounds.Width <= right,
                $"{control.GetType().Name} {control.Name} at {origin.X}+{control.Bounds.Width} leaves the {surface.Bounds.Width} wide field at {width}.");
        }
        // The stamp stands alone in its row and fills it (rule 1); the field and the heading row fill the width too.
        Control field = rig.Surface.Input;
        Assert.Equal(field.Bounds.Width, surface.StampButton.Bounds.Width, 1);
        Assert.Equal(field.Bounds.Width, ((Control)surface.MoreButton.Parent!).Bounds.Width, 1);
        // Undo sits at the right end of the status row, on the line of the status.
        Point undo = surface.UndoButton.TranslatePoint(new Point(surface.UndoButton.Bounds.Width, 0), surface.StatusRow)!.Value;
        Assert.Equal(surface.StatusRow.Bounds.Width, undo.X, 1);
    });

    [Fact]
    public void SettingATagOrUndoingItMovesNothingAboveTheStatusRow() => Run("field", 400, rig =>
    {
        QuickTagSurface surface = rig.Surface;
        Grid area = Assert.IsType<Grid>(surface.StampButton.Parent);
        double Top(Control control) => control.TranslatePoint(default, surface)!.Value.Y;
        // The first tag fills the reserved assigned row; accepting chips leaves the strip at its reserved two rows.
        double fieldTop = Top(surface.Input), areaTop = Top(area), statusTop = Top(surface.StatusRow), stripHeight = surface.SuggestionButtons.Count > 0
            ? ((Control)((Control)surface.SuggestionButtons[0].Parent!).Parent!).Bounds.Height : 0;
        surface.ToggleSuggestionAsync(0).GetAwaiter().GetResult();
        rig.Settle();
        Assert.Equal(fieldTop, Top(surface.Input), 1);
        Assert.Equal(areaTop, Top(area), 1);
        Assert.Equal(statusTop, Top(surface.StatusRow), 1);
        Assert.Equal(stripHeight, ((Control)((Control)surface.SuggestionButtons[0].Parent!).Parent!).Bounds.Height, 1);
        surface.UndoAsync().GetAwaiter().GetResult();
        rig.Settle();
        Assert.Equal(statusTop, Top(surface.StatusRow), 1);
    });

    [Theory]
    [InlineData("field")]
    [InlineData("flyout")]
    public void UndoShowsWhileThereIsAStepAndWorksByClickAndByKey(string host) => Run(host, 400, rig =>
    {
        QuickTagSurface surface = rig.Surface;
        string first = surface.Shown[0].Name.Display;
        surface.ToggleSuggestionAsync(0).GetAwaiter().GetResult();
        rig.Settle();
        Assert.Equal([first], rig.Assigned());
        Assert.True(surface.UndoButton.IsEffectivelyVisible);
        bool mac = OperatingSystem.IsMacOS();
        Assert.Contains(mac ? "⌘Z" : "Ctrl+Z", ToolTip.GetTip(surface.UndoButton)?.ToString(), StringComparison.Ordinal);
        Assert.Equal(Texts.T("tags.quick.undoName", 1), AutomationProperties.GetName(surface.UndoButton));

        rig.Click(surface.UndoButton);
        Assert.Empty(rig.Assigned());
        Assert.False(surface.UndoButton.IsVisible);

        surface.ToggleSuggestionAsync(0).GetAwaiter().GetResult();
        rig.Settle();
        Assert.True(surface.UndoButton.IsVisible);
        Assert.True(rig.Press(Key.Z, mac ? KeyModifiers.Meta : KeyModifiers.Control).Handled);
        Assert.Empty(rig.Assigned());
        Assert.False(surface.UndoButton.IsVisible);
    });

    [Theory]
    [InlineData("field")]
    [InlineData("flyout")]
    public void TheStampNamesItsTagsAndShowsWhenItIsSetByClickAndByKey(string host) => Run(host, 400, rig =>
    {
        QuickTagSurface surface = rig.Surface;
        Assert.False(surface.StampButton.IsVisible);
        rig.Session.AddToStamp(rig.Tags["sky"]);
        rig.Session.AddToStamp(rig.Tags["cat"]);
        rig.Settle();
        Assert.True(surface.StampButton.IsEffectivelyVisible);
        Assert.False(surface.StampShownComplete);
        Assert.Equal(("check-square", "Apply stamp: sky, cat"), surface.FooterLabelOf(surface.StampButton));
        string tip = ToolTip.GetTip(surface.StampButton)?.ToString() ?? "";
        Assert.Contains("Right-click a tag", tip, StringComparison.Ordinal);
        bool mac = OperatingSystem.IsMacOS();
        string stamp = mac ? "⇧⌘↩" : "Ctrl+Shift+Enter";
        Assert.Contains(stamp, tip, StringComparison.Ordinal);
        Assert.Equal(stamp, AutomationProperties.GetAcceleratorKey(surface.StampButton));

        rig.Click(surface.StampButton);
        Assert.Equal(["cat", "sky"], rig.Assigned());
        Assert.True(surface.StampShownComplete);
        Assert.Equal(("check", "Stamp set: sky, cat"), surface.FooterLabelOf(surface.StampButton));
        Assert.True(surface.UndoButton.IsVisible);

        rig.Click(surface.UndoButton);
        Assert.True(rig.Assigned().Count < 2);
        Assert.False(surface.StampShownComplete);
        Assert.True(rig.Press(Key.Enter, (mac ? KeyModifiers.Meta : KeyModifiers.Control) | KeyModifiers.Shift).Handled);
        Assert.Equal(["cat", "sky"], rig.Assigned());
        Assert.True(surface.StampShownComplete);

        rig.Session.RemoveFromStamp(rig.Tags["sky"]);
        rig.Session.RemoveFromStamp(rig.Tags["cat"]);
        rig.Settle();
        Assert.False(surface.StampButton.IsVisible);
    });

    // Pictures for the report (only with MEOW_R92_CAPTURE set): the field as it stands on the tagging page right (400) and below the picture (900),
    // and the ★ flyout at 320, each at rest, right after a change and with an active stamp. Dark theme, neutral tag names, no media.
    [Theory]
    [InlineData("field", 400, "tagging-rechts")]
    [InlineData("field", 900, "tagging-unten")]
    [InlineData("flyout", 320, "flyout-320")]
    public void CapturesTheThreeStatesForTheReport(string host, double width, string name)
    {
        if (Environment.GetEnvironmentVariable("MEOW_R92_CAPTURE") is not { Length: > 0 } directory) return;
        Run(host, width, rig =>
        {
            Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            rig.Window.Bind(TemplatedControl.BackgroundProperty, rig.Window.GetResourceObservable("Workspace.Panel"));
            rig.Window.SizeToContent = SizeToContent.Height;
            rig.Settle();
            Directory.CreateDirectory(directory);
            void Save(string state)
            {
                rig.Settle();
                using var frame = Assert.IsType<Avalonia.Media.Imaging.WriteableBitmap>(rig.Window.CaptureRenderedFrame());
                frame.Save(Path.Combine(directory, name + "-" + state + ".png"));
            }
            Save("ruhe");
            rig.Surface.ToggleSuggestionAsync(1).GetAwaiter().GetResult();
            Save("geaendert");
            rig.Session.AddToStamp(rig.Tags["sky"]);
            rig.Session.AddToStamp(rig.Tags["portrait"]);
            Save("stempel");
            rig.Click(rig.Surface.StampButton);
            Save("stempel-gesetzt");
        });
    }

    [Theory]
    [InlineData(320)]
    [InlineData(900)]
    public void AltNumbersNameOnlyTheChipsOnScreenAndToggleThem(double width) => Run("field", width, rig =>
    {
        QuickTagSurface surface = rig.Surface;
        int shown = surface.Shown.Count;
        Assert.InRange(shown, 1, Offered.Length);
        int numbered = Math.Min(shown, QuickTagOptions.NumberedSuggestions);
        // Option+digit can enter text on macOS. The writing layer uses Control there.
        bool mac = OperatingSystem.IsMacOS();
        KeyModifiers choose = mac ? KeyModifiers.Control : KeyModifiers.Alt;
        string first = mac ? "⌃1" : "Alt+1";
        Assert.Equal(numbered == 1 ? first : first + "–" + numbered, surface.SuggestionLegend.Text);
        if (width >= 900) Assert.Equal(QuickTagOptions.NumberedSuggestions, numbered);

        string third = surface.Shown[Math.Min(2, shown - 1)].Name.Display;
        Assert.True(rig.Press(Key.D1 + Math.Min(2, shown - 1), choose).Handled);
        Assert.Contains(third, rig.Assigned());
        if (numbered < QuickTagOptions.NumberedSuggestions)
        {
            int before = rig.Assigned().Count;
            rig.Press(Key.D9, choose);
            Assert.Equal(before, rig.Assigned().Count);
        }
    });
}
