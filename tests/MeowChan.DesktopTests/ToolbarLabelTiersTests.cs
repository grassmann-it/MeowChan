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
        Assert.Equal("⌃⌘F / F11 (Fn)", mac.Display("window.fullscreen"));
        Assert.Equal("⌃⌘F / F11 (Fn) / F", CommandCatalog.ShortcutTooltipDisplay("window.fullscreen", macOS: true, "reader", mac));
        Assert.Equal("⇧⌘M", CommandCatalog.ShortcutTooltipDisplay("reader.sidebar.toggle", macOS: true, "reader", mac));
        Assert.Equal("⎋", new ShortcutGesture("Escape", []).Display(ShortcutPlatform.MacOS));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void TheReaderKeepsItsCoreLabelsAheadOfOptionalActionsAndFitsOncePerWidth(string language) =>
        BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage(language);
        ActionToolBar bar = new() { PrioritizedOverflow = true };
        Button reader = Tool("reader.expand", "read"), gallery = Tool("gallery.open", "gallery");
        Button display = Tool("reader.quick-settings", "settings"), find = Tool("reader.find", "find");
        Button thread = Tool("reader.thread-menu", "thread"), full = Tool("window.fullscreen", "fullscreen");
        thread.Content = Texts.T("reader.thread.menu");
        CommandBindings.ShowIconBeforeText(thread, "file-text", opensMenu: true);
        full.Classes.Add("bar-flat");
        full.Classes.Add("icon-square");
        // The Reader toolbar styles its right slot with the same input size on both axes.
        full[!Control.HeightProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Size.Input");
        full[!Control.MinWidthProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Size.Input");
        ActionToolBar.SetPanelSlot(full, ToolBarPanelSlot.Right);

        foreach (Control item in new Control[] { reader, gallery, find, thread, display, full }) bar.Items.Add(item);
        bar.UseLabelPlan(WorkViewPolicy.ReaderToolbarLabels);
        Window window = new() { Width = 1650, Height = 160, Content = bar };
        try
        {
            window.Show();
            ArrangeAt(1600);
            Assert.Equal(bar.Steps.Count, bar.SpaceStep);
            AssertThreadChevron(hasLabel: true);
            Assert.Equal(Texts.T("command.reader.expand.compact"), Assert.IsType<IconLabel>(reader.Content).Label.Text);
            double[] needs = bar.StepNeeds.ToArray();
            int galleryLabel = bar.Steps.ToList().IndexOf(new(Array.IndexOf(bar.GeneratedItems, gallery), ToolbarSpaceOperation.Label)) + 1;
            int displayShow = bar.Steps.ToList().IndexOf(new(Array.IndexOf(bar.GeneratedItems, display), ToolbarSpaceOperation.Show)) + 1;
            Assert.True(galleryLabel > 0 && galleryLabel < displayShow);
            ArrangeAt(Math.Ceiling(needs[galleryLabel] + bar.LabelDecisionWidth - bar.LabelBudget));
            Assert.Equal(galleryLabel, bar.SpaceStep);
            Assert.True(Assert.IsType<IconLabel>(gallery.Content).Label.IsEffectivelyVisible);
            Assert.Contains(reader, bar.DirectHost!.Children);
            Assert.Contains(display, bar.OverflowHost!.Children);
            Assert.Contains(thread, bar.OverflowHost.Children);
            Assert.True(bar.More!.IsVisible);
            bar.More.IsChecked = true;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(Assert.IsType<IconLabel>(display.Content).Label.IsEffectivelyVisible);
            bar.More.IsChecked = false;

            double fullWidth = full.Bounds.Width;
            foreach (IEnumerable<int> sweep in new[] { Enumerable.Range(300, 1301), Enumerable.Range(300, 1301).Reverse() })
            {
                ArrangeAt(sweep.First());
                int previous = bar.SpaceStep;
                bool growing = sweep.First() == 300;
                foreach (int width in sweep)
                {
                    int passes = bar.DirectHost!.MeasurePassCount;
                    ArrangeAt(width);
                    Assert.InRange(bar.DirectHost.MeasurePassCount - passes, 0, 2);
                    var state = State();
                    passes = bar.DirectHost.MeasurePassCount;
                    int fits = bar.DirectHost.FitPassCount;
                    bar.DirectHost.InvalidateMeasure();
                    window.UpdateLayout();
                    Assert.Equal(state, State());
                    Assert.Equal(fits, bar.DirectHost.FitPassCount);
                    Assert.InRange(bar.DirectHost.MeasurePassCount - passes, 1, 2);
                    Assert.True(growing ? bar.SpaceStep >= previous : bar.SpaceStep <= previous);
                    Assert.All(new[] { gallery, reader, full }, button => Assert.Contains(button, bar.DirectHost.Children));
                    Assert.IsType<Border>(full.Content);
                    Assert.Equal(fullWidth, full.Bounds.Width, precision: 1);
                    Assert.Equal(full.Bounds.Height, full.Bounds.Width, precision: 1);
                    Assert.Equal(bar.Bounds.Width, full.TranslatePoint(new Point(full.Bounds.Width, 0), bar)!.Value.X, precision: 1);
                    previous = bar.SpaceStep;
                }
            }
            Assert.Equal(needs, bar.StepNeeds);
            Assert.True(bar.SetLabelLayout(ToolbarLayout.Default with { Labels = ToolbarLabels.Icons }));
            ArrangeAt(1600);
            Assert.DoesNotContain(bar.Steps, step => step.Operation == ToolbarSpaceOperation.Label);
            AssertThreadChevron(hasLabel: false);

            var forceGallery = new ToolbarItemChoice("reader.toolbar.gallery", ToolbarPlacement.Default, false, ToolbarItemLabel.Text);
            var hideDisplay = new ToolbarItemChoice("reader.toolbar.settings", ToolbarPlacement.Default, false, ToolbarItemLabel.Icon);
            Assert.True(bar.SetLabelLayout(new ToolbarLayout(ToolbarLabels.Icons, [], [forceGallery, hideDisplay])));
            ArrangeAt(1600);
            Assert.Same(gallery, Assert.Single(new[] { gallery, reader, find, thread, display }.Where(HasLabel)));
            Assert.True(bar.SetLabelLayout(new ToolbarLayout(ToolbarLabels.Text, [], [hideDisplay])));
            ArrangeAt(1600);
            Assert.All(new[] { gallery, reader, find, thread }, item => Assert.True(HasLabel(item), item.Name));
            Assert.False(HasLabel(display));
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }

        static Button Tool(string command, string policyTool)
        {
            string id = "reader.toolbar." + policyTool;
            Button button = new() { Name = command.Replace('.', '_') };
            if (command != "window.fullscreen") button.MinWidth = 40;
            CommandBindings.Apply(button, command, iconOnly: command == "window.fullscreen", iconWithLabel: command != "window.fullscreen");
            WorkViewElement.SetId(button, id);
            ToolBar.SetOverflowMode(button, WorkViewPresenter.ToolBarMode(WorkViewPolicy.Get(id).Advanced));
            ActionToolBar.SetOverflowPriority(button, WorkViewPolicy.Get(id).OverflowOrder);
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

        static bool HasLabel(Button button) => button.GetVisualDescendants().OfType<IconLabel>()
            .Any(content => content.Label.IsEffectivelyVisible);

        (int Step, bool More, string Overflow) State() => (bar.SpaceStep, bar.More!.IsVisible,
            string.Join(",", bar.OverflowHost!.Children.Select(item => item.Name)));
    });

    [Fact]
    public void TheMeasuredSlotReusesItsFitWhenAMetricInvalidationKeepsTheSameWidths() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ActionToolBar bar = new() { Width = 950, FillAvailableWidth = true, FitToMeasuredSlot = true };
            Button action = new() { Width = 40, Content = WorkspaceIcons.Create("info") };
            ToolBar.SetOverflowMode(action, OverflowMode.Never);
            bar.Items.Add(action);
            bar.UseLabelPlan(WorkViewPolicy.DownloadsListLabels);
            Window window = new() { Width = 1000, Height = 160, Content = bar };
            try
            {
                window.Show();
                ContextGestures.Settle(window);
                var host = Assert.IsType<ActionToolBarPanel>(bar.DirectHost);
                Assert.Contains(action, host.Children);
                double occupied = bar.ProjectedActionWidth;
                int fits = host.FitPassCount;
                long revision = bar.LayoutRevision;
                long inputs = bar.ActionInputsRevision;

                bar.InvalidateActionMetrics();
                ContextGestures.Settle(window);
                Assert.True(bar.LayoutRevision > revision);
                Assert.Equal(inputs, bar.ActionInputsRevision);
                Assert.True(host.FitPassCount == fits,
                    $"Metric-only invalidation at {bar.LabelDecisionWidth:F2} DIP, revision {revision} → {bar.LayoutRevision}, "
                    + $"inputs {inputs}: {host.FitPassCount - fits} extra fits.");
                Assert.Contains(action, host.Children);
                Assert.Equal(occupied, bar.ProjectedActionWidth);

                action.Width = 72;
                ContextGestures.Settle(window);
                Assert.True(host.FitPassCount > fits);
                Assert.Contains(action, host.Children);
                Assert.Equal(72, action.Bounds.Width, precision: 1);
            }
            finally { window.Close(); }
        });
}
