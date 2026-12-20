using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

// r98 (Tom, Dogfood R52, second addendum): the tag field of the bottom Tagging dock has ONE top row. The field fills the left, ♡ · rating ·
// label stand right-aligned on the field's centre line; under a field narrower than 280 DIP they take their own row above it. Below: the set
// tags, then the suggestions, which may use more than two rows when the dock is tall.
[Collection("Localization")]
public sealed class TaggingBottomRowTests : IDisposable
{
    private static readonly string[] Offered =
        ["sky", "forest", "river_bank", "mountain", "cat", "street_at_night", "snow", "beach", "portrait", "city", "flower_field",
         "sunset", "clouds", "lake", "bridge", "rain", "desert", "harbour", "dune", "meadow", "cliff", "pier", "valley", "glacier"];

    public TaggingBottomRowTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private sealed class Rig : IDisposable
    {
        private readonly TempDirectory _temp = new();
        private readonly ProfileLease _lease;
        internal QuickTagSession Session { get; }
        internal QuickTagSurface Surface { get; }
        internal Window Window { get; }
        internal Border Trailing { get; } = new() { Width = 300, Height = 32 };

        internal Rig(double width)
        {
            _lease = ProfileLease.Acquire(_temp.Path);
            PrivateTagStore store = new(_temp.Path, _lease);
            Dictionary<string, TagId> tags = new(StringComparer.Ordinal);
            foreach (string name in Offered) tags[name] = store.Define(name).Tag;
            MediaLibraryEntry entry = QuickTagSurfaceTests.Entry("a", 'a');
            Session = new QuickTagSession(QuickTagTarget.For(QuickTagSurfaceTests.Single(store, entry)));
            QuickTagOptions options = new() { SuggestionCount = 9, PanelSuggestionLimit = 24 };
            DelegateQuickTagSuggestions suggestions = new(request => Offered.Select(name => tags[name])
                .Where(id => !request.Excluded.Contains(id)).Take(request.Limit)
                .Select(id => new QuickTagSuggestion(request.Snapshot.Find(id)!.Name, id, 9, QuickTagReason.Frequent, 4)).ToArray());
            Surface = new QuickTagSurface(Session, options, "Field", ShortcutPlatform.Linux, inline: true) { Suggestions = suggestions, FocusOnAttach = false };
            Window = new Window { Width = width + 40, Height = 900, Content = new StackPanel { Children = { new Border { Width = width, Child = Surface } } } };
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

        internal Rect BoundsOf(Control control) => new(control.TranslatePoint(default, Surface)!.Value, control.Bounds.Size);

        internal int SuggestionRows() => Surface.SuggestionButtons
            .Select(button => Math.Round(button.TranslatePoint(default, Surface)!.Value.Y)).Distinct().Count();

        public void Dispose()
        {
            Window.Close();
            Surface.Dispose();
            Session.Dispose();
            _lease.Dispose();
            _temp.Dispose();
        }
    }

    private static void Run(double width, Action<Rig> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Rig rig = new(width);
        test(rig);
    });

    [Fact]
    public void TheHorizontalEditorFillsSpareWholeRowsWithoutCountingTheCurrentStripTwice() => Run(400, rig =>
    {
        QuickTagSurface editor = rig.Surface;
        editor.InlineSuggestionRows = 1;
        rig.Settle();
        double extra = 2 * QuickTagSurface.SuggestionRowHeight;
        double room = editor.Bounds.Height + extra;
        Assert.Equal(2, editor.FitInlineSuggestionRows(room - 1, 4, 1));
        Assert.Equal(3, editor.FitInlineSuggestionRows(room, 4, 1));
        editor.InlineSuggestionRows = 3;
        rig.Settle();
        Assert.Equal(3, rig.SuggestionRows());
        Assert.Equal(3, editor.FitInlineSuggestionRows(room, 4, 1));
        Assert.Equal(4, editor.FitInlineSuggestionRows(room + extra, 4, 1));
        Assert.Equal(2, editor.FitInlineSuggestionRows(room + extra, 2, 6));
        editor.InlineSuggestionRows = 0;
        rig.Settle();
        Assert.Equal(1, editor.FitInlineSuggestionRows(room + extra, 1, 6));
    });

    [Theory]
    [InlineData(900)]
    [InlineData(1200)]
    [InlineData(1650)]
    public void WideFieldSharesItsRowWithTheDecisionsAtTheRightEnd(double width) => Run(width, rig =>
    {
        rig.Surface.SetFieldTrailing(rig.Trailing);
        rig.Settle();
        var row = (QuickTagFieldRow)rig.Surface.FieldRow!;
        Rect input = rig.BoundsOf(rig.Surface.Input), trailing = rig.BoundsOf(rig.Trailing), field = rig.BoundsOf(row);

        Assert.False(row.Stacked);
        Assert.Equal(field.Right, trailing.Right, 1);
        Assert.True(input.Right <= trailing.X - 8, $"field {input} runs into the decisions {trailing}");
        Assert.True(input.Width >= QuickTagFieldRow.MinimumFieldWidth);
        // One centre line: the decisions sit on the input box's middle, not under it.
        Assert.Equal(rig.BoundsOf(rig.Surface.Input.Editor()!).Center.Y, trailing.Center.Y, 1);
        // The field row comes first; set tags and suggestions follow under it.
        Assert.True(rig.Surface.SuggestionButtons.All(button => rig.BoundsOf(button).Y > input.Bottom));
    });

    [Theory]
    [InlineData(400)]
    [InlineData(560)]
    public void NarrowFieldPutsTheDecisionsAboveAFullWidthField(double width) => Run(width, rig =>
    {
        rig.Surface.SetFieldTrailing(rig.Trailing);
        rig.Settle();
        var row = (QuickTagFieldRow)rig.Surface.FieldRow!;
        Rect input = rig.BoundsOf(rig.Surface.Input), trailing = rig.BoundsOf(rig.Trailing);

        Assert.True(row.Stacked);
        Assert.True(trailing.Bottom <= input.Y, $"decisions {trailing} must stand above the field {input}");
        Assert.Equal(rig.BoundsOf(row).Width, input.Width, 1);
    });

    [Fact]
    public void TakingTheDecisionsBackLeavesTheFieldAlone() => Run(900, rig =>
    {
        rig.Surface.SetFieldTrailing(rig.Trailing);
        rig.Settle();
        rig.Surface.SetFieldTrailing(null);
        rig.Settle();

        Assert.Null(rig.Trailing.Parent);
        Assert.Equal(rig.BoundsOf(rig.Surface.FieldRow!).Width, rig.Surface.Input.Bounds.Width, 1);
    });

    [Fact]
    public void ATallDockShowsMoreThanTwoRowsOfSuggestions() => Run(560, rig =>
    {
        Assert.Equal(QuickTagSurface.FlowSuggestionRows, rig.Surface.MaximumSuggestionRows);
        int before = rig.SuggestionRows();
        Assert.True(before <= QuickTagSurface.FlowSuggestionRows);

        rig.Surface.InlineSuggestionRows = 4;
        rig.Settle();

        Assert.Equal(4, rig.Surface.MaximumSuggestionRows);
        Assert.True(rig.SuggestionRows() > before, $"rows {rig.SuggestionRows()} after allowing four, {before} before");
        Assert.True(rig.SuggestionRows() <= 4);
    });
}
