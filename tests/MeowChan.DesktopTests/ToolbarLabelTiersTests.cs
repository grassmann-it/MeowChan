using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ToolbarLabelTiersTests
{
    [Fact]
    public void TheWiderTierNeedsSixteenDipOfClearanceAndTheNarrowerTierFitsImmediately()
    {
        double[] needs = [800, 700, 600, 500];
        for (int tier = 0; tier < needs.Length; tier++)
        {
            double need = needs[tier];
            Assert.Equal(tier, ToolbarLabelTiers.Resolve(need, tier, needs));
            Assert.Equal(tier + 1, ToolbarLabelTiers.Resolve(need - 1, tier, needs));
            Assert.Equal(tier + 1, ToolbarLabelTiers.Resolve(need + 15, tier + 1, needs));
            Assert.Equal(tier, ToolbarLabelTiers.Resolve(need + 16, tier + 1, needs));
        }
        Assert.Equal(3, ToolbarLabelTiers.Resolve(1600, 0, needs, minimum: 3));
        Assert.Equal(4, ToolbarLabelTiers.Resolve(400, 3, needs, minimum: 3));
    }

    [Fact]
    public void EveryWidthHasAnIdempotentResolutionAndEachSweepIsMonotonic()
    {
        double[] needs = [802, 731, 667, 583];
        int growing = 4, shrinking = 0;
        for (int width = 400; width <= 1600; width++)
        {
            for (int current = 0; current <= needs.Length; current++)
            {
                int tier = ToolbarLabelTiers.Resolve(width, current, needs);
                Assert.Equal(tier, ToolbarLabelTiers.Resolve(width, tier, needs));
            }
            int nextGrowing = ToolbarLabelTiers.Resolve(width, growing, needs);
            int nextShrinking = ToolbarLabelTiers.Resolve(2000 - width, shrinking, needs);
            Assert.True(nextGrowing <= growing);
            Assert.True(nextShrinking >= shrinking);
            growing = nextGrowing;
            shrinking = nextShrinking;
        }
        Assert.Equal(0, growing);
        Assert.Equal(4, shrinking);
    }

    [Fact]
    public void TheReaderLabelsAndContinuationTooltipExistInEveryPackAndKeepTheirMacShortcuts()
    {
        string[] keys = ["command.reader.expand.compact", "archive.reader.continue", "archive.threadList.compact",
            "reader.sidebar.compact", "reader.sidebar.collapsed", "reader.sidebar.discover", "command.window.fullscreen",
            "reader.thread.menu", "readerFind.closeSearch", "tags.closeBar", "reader.reference.unpin", "bottomDock.rail", "bottomDock.close"];
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        try
        {
            foreach (var language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                Assert.Equal(language.Code, Texts.Language);
                foreach (string key in keys)
                    Assert.False(string.IsNullOrWhiteSpace(Texts.Own(key)), $"{language.Code}: {key}");
            }
        }
        finally { Texts.SetLanguage(previousLanguage); }

        var mac = EffectiveShortcutBindings.Build(null, ShortcutPlatform.MacOS);
        Assert.Equal("⌥⌘↩", CommandCatalog.ShortcutTooltipDisplay("reader.expand", macOS: true, "reader", mac));
        Assert.Equal("⌃⌘F / F11 (Fn)", CommandCatalog.ShortcutTooltipDisplay("window.fullscreen", macOS: true, "reader", mac));
        Assert.Equal("⇧⌘M", CommandCatalog.ShortcutTooltipDisplay("reader.sidebar.toggle", macOS: true, "reader", mac));
        Assert.Equal("⎋", new ShortcutGesture("Escape", []).Display(ShortcutPlatform.MacOS));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void LocalizedLayoutStaysStableAcrossEveryDipAndReturnsOverflowWithEightDipClearance(string language) =>
        BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage(language);
        ActionToolBar bar = new() { PrioritizedOverflow = true };
        Button reader = Tool("reader.expand", "read"), gallery = Tool("gallery.open", "gallery"), display = Tool("reader.quick-settings", "settings");
        Button find = Tool("reader.find"), thread = Tool("reader.thread-menu"), full = Tool("window.fullscreen");
        thread.Content = Texts.T("reader.thread.menu");
        CommandBindings.ShowIconBeforeText(thread, "file-text", opensMenu: true);
        Button historyBack = Tool("reader.history-back", "history-back"), historyForward = Tool("reader.history-forward", "history-forward");
        full.Classes.Add("bar-flat");
        full.Classes.Add("icon-square");
        SidebarToggleGroup sidebars = new();
        foreach (string key in new[] { "archive.threadList.compact", "reader.sidebar.compact" })
        {
            ToggleButton toggle = new() { Content = Texts.T(key), MinWidth = 56 };
            CommandBindings.ShowIconBeforeText(toggle, "panel-right");
            sidebars.Children.Add(toggle);
        }
        ToolBar.SetOverflowMode(sidebars, OverflowMode.Never);
        foreach (Control item in new Control[] { reader, gallery, find, thread, display, historyBack, historyForward, full, sidebars })
            bar.Items.Add(item);
        bar.UseLabelTiers((reader, 1), (gallery, 1), (display, 1), (sidebars, 2), (find, 3), (thread, 3));
        Window window = new() { Width = 1650, Height = 160, Content = bar };
        try
        {
            window.Show();
            ArrangeAt(1600);
            Assert.Equal(0, bar.LabelTier);
            AssertThreadChevron(hasLabel: true);
            var needs = bar.LabelNeeds.ToArray();
            Assert.All(needs.Zip(needs.Skip(1)), pair => Assert.True(pair.First > pair.Second));
            Assert.Equal(Texts.T("command.reader.expand.compact"), Assert.IsType<IconLabel>(reader.Content).Label.Text);

            ArrangeAt(needs[3] - 1);
            Assert.Equal(4, bar.LabelTier);
            Assert.Same(historyForward, Assert.Single(bar.OverflowHost!.Children));
            ArrangeAt(needs[3] + 7);
            Assert.Same(historyForward, Assert.Single(bar.OverflowHost.Children));
            ArrangeAt(needs[3] + 8);
            Assert.Empty(bar.OverflowHost.Children);
            Assert.Equal(4, bar.LabelTier);

            Button[] overflowOrder = [historyForward, historyBack, display, reader, gallery];
            foreach (IEnumerable<int> sweep in new[] { Enumerable.Range(400, 1201), Enumerable.Range(400, 1201).Reverse() })
            {
                ArrangeAt(sweep.First());
                int previous = bar.LabelTier;
                bool growing = sweep.First() == 400;
                foreach (int width in sweep)
                {
                    int passes = bar.DirectHost!.MeasurePassCount;
                    ArrangeAt(width);
                    Assert.InRange(bar.DirectHost.MeasurePassCount - passes, 0, 2);
                    var state = State();
                    passes = bar.DirectHost.MeasurePassCount;
                    int fitPasses = bar.DirectHost.FitPassCount;
                    bar.DirectHost.InvalidateMeasure();
                    window.UpdateLayout();
                    Assert.Equal(state, State());
                    Assert.Equal(fitPasses, bar.DirectHost.FitPassCount);
                    Assert.InRange(bar.DirectHost.MeasurePassCount - passes, 1, 2);
                    Assert.True(growing ? bar.LabelTier <= previous : bar.LabelTier >= previous);
                    Assert.Equal(bar.LabelTier < 2, sidebars.ShowLabels);
                    var overflow = bar.OverflowHost.Children;
                    if (bar.LabelTier < 4) Assert.Empty(overflow);
                    Assert.Equal(overflowOrder.Take(overflow.Count), overflowOrder.Where(overflow.Contains));
                    foreach (Button button in new[] { find, thread, full })
                        Assert.Contains(button, bar.DirectHost.Children);
                    Assert.Contains(sidebars, bar.DirectHost.Children);
                    Assert.IsType<Border>(full.Content);
                    Assert.Equal(full.Bounds.Height, full.Bounds.Width, precision: 1);
                    previous = bar.LabelTier;
                }
            }
            Assert.Equal(needs, bar.LabelNeeds);
            Assert.True(bar.SetLabelMinimum(ToolbarLabels.Icons));
            ArrangeAt(1600);
            Assert.Equal(3, bar.LabelTier);
            Assert.False(sidebars.ShowLabels);
            AssertThreadChevron(hasLabel: false);
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }

        static Button Tool(string command, string? policyTool = null)
        {
            double minimum = command switch
            {
                "reader.history-back" or "reader.history-forward" => 110,
                "window.fullscreen" => 0,
                _ => 40
            };
            Button button = new() { Name = command.Replace('.', '_'), MinWidth = minimum };
            CommandBindings.Apply(button, command, iconOnly: command == "window.fullscreen", iconWithLabel: command != "window.fullscreen");
            ToolBar.SetOverflowMode(button, policyTool != null ? OverflowMode.AsNeeded : OverflowMode.Never);
            if (policyTool != null)
                ActionToolBar.SetOverflowPriority(button, WorkViewPolicy.Get("reader.toolbar." + policyTool).OverflowOrder);
            return button;
        }

        void ArrangeAt(double width)
        {
            bar.Width = width;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        void AssertThreadChevron(bool hasLabel)
        {
            var chevron = Assert.Single(thread.GetVisualDescendants().OfType<IconGlyph>(),
                icon => icon.Role == WorkspaceIcons.ChevronDown && icon.IsEffectivelyVisible);
            double slot = hasLabel ? WorkspaceMetrics.ChevronNormal : WorkspaceMetrics.ChevronCompact;
            Assert.Equal(new Size(slot, slot), chevron.Bounds.Size);
            var label = Assert.Single(thread.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == Texts.T("reader.thread.menu"));
            Assert.Equal(hasLabel, label.IsEffectivelyVisible);
            if (hasLabel)
                Assert.Equal(WorkspaceMetrics.IconTextGap, chevron.TranslatePoint(default, thread)!.Value.X
                    - label.TranslatePoint(new Point(label.Bounds.Width, 0), thread)!.Value.X, 0.5);
        }

        (int Tier, bool More, string Overflow) State() => (bar.LabelTier, bar.More!.IsVisible,
            string.Join(",", bar.OverflowHost!.Children.Select(item => item.Name)));
    });
}
