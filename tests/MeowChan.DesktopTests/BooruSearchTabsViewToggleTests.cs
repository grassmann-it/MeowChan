using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Logging;
using Avalonia.VisualTree;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class BooruSearchTabsViewToggleTests
{
    [Fact]
    public void EmptyTabShowsRefreshAndViewChoicesOnlyAfterSearching() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 1);
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = 1280, Height = 750 };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            Button refresh = SidePanelDesignTests.ById<Button>(page, "BooruRefresh");
            Control pager = SidePanelDesignTests.ById<Control>(page, "BooruResultNavigation");
            Assert.False(refresh.IsEffectivelyVisible);
            Assert.False(refresh.IsEnabled);
            Assert.False(pager.IsEffectivelyVisible);
            Assert.False(page.View.ViewToggle.IsEffectivelyVisible);

            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));
            ContextGestures.Settle(window);
            Assert.True(refresh.IsEffectivelyVisible && refresh.IsEnabled);
            Assert.True(pager.IsEffectivelyVisible);
            Assert.True(page.View.ViewToggle.IsEffectivelyVisible);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(800, false, "de", 1.0, 1)]
    [InlineData(800, false, "de", 1.25, 30)]
    [InlineData(800, true, "de", 1.25, 10)]
    [InlineData(800, false, "en", 1.25, 10)]
    [InlineData(800, true, "en", 1.25, 10)]
    [InlineData(800, false, "ru", 1.25, 10)]
    [InlineData(800, true, "ru", 1.5, 10)]
    [InlineData(950, false, "de", 1.0, 1)]
    [InlineData(950, false, "en", 1.0, 10)]
    [InlineData(950, false, "ru", 1.25, 10)]
    [InlineData(1280, false, "de", 1.0, 1)]
    [InlineData(1280, true, "de", 1.5, 1)]
    [InlineData(1280, false, "en", 1.0, 1)]
    [InlineData(1280, true, "en", 1.0, 30)]
    [InlineData(1280, false, "ru", 1.25, 10)]
    [InlineData(1280, true, "ru", 1.0, 30)]
    [InlineData(1920, false, "de", 1.5, 10)]
    [InlineData(1920, true, "de", 1.5, 10)]
    [InlineData(1920, false, "en", 1.5, 1)]
    [InlineData(1920, true, "en", 1.5, 10)]
    [InlineData(1920, false, "ru", 1.0, 30)]
    [InlineData(1920, true, "ru", 1.25, 1)]
    public void BrowserRowsAndResultToolbarUseTheRealPageWidth(int width, bool compactDensity, string language, double scaling, int tabs) =>
        BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage(language);
        BooruUiHarness harness = new();
        FakeBooruSearchPort search = new() { ProviderName = "Danbooru · Very long source name for this instance" };
        search.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, number, false, BooruUiFixtures.Post("101", preview: false))));
        BooruWorkbenchServices primary = new(search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock);
        BooruWorkbenchServices alternate = new(new FakeBooruSearchPort { ProviderId = "konachan", ProviderName = "Konachan" },
            harness.Queue, harness.Watchers, harness.Previews, harness.Clock);
        using BooruPage page = new(primary, [primary, alternate]);
        page.View.SearchTabsLimit = () => tabs + 2;
        Window window = new() { Content = page, Width = width, Height = 680 };
        var settings = new Config { CompactDensity = compactDensity, BooruTabMinWidth = 144, BooruTabMaxWidth = 156 };
        page.View.ApplyListProfile(settings);
        var tokens = ThemeTokenResolver.Resolve(null, ThemeTokenTheme.Dark, settings.PersonalDesignTokens).Tokens!;
        DesignTokenRuntime.WriteResources(Assert.IsType<ResourceDictionary>(window.Resources), tokens);
        try
        {
            window.Show();
            window.SetRenderScaling(scaling);
            for (int i = 0; i < tabs; i++)
                Assert.True(page.View.TryShowQueryInNewTab("a_long_tab_name_" + i));
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            page.View.SetResultView(BooruResultView.Gallery, save: false);
            Settle();
            var view = page.View;
            double height = compactDensity ? 28 : 32;
            double tolerance = 1 / scaling + 0.0001;
            Thickness inset = tokens.Layout.PageInset;
            var input = Find<TextBox>(BooruWorkbenchView.InputName);
            var pages = Find<PageStepper>("BooruPageStepper");
            var itemsStepper = Find<ItemStepper>("BooruItemStepper");
            var number = Find<TextBox>("BooruPageNumber");
            var pageValue = Find<TextBlock>("BooruPageValue");
            var refresh = Find<Button>("BooruRefresh");
            var viewOptions = Find<Button>("BooruViewButton");
            var toggle = Find<ToggleButton>("BooruMediaToggle");
            var previous = Find<Button>(BooruWorkbenchView.PreviousName);
            var next = Find<Button>(BooruWorkbenchView.NextName);
            var counter = Find<TextBlock>("BooruItemStepperValue");
            var navigationSlot = Find<Control>("BooruNavigationSlot");
            var chipSlot = Find<Control>("BooruSelectionSlot");
            var viewSlot = Find<Control>("BooruViewSlot");
            var source = Find<ComboBox>("BooruSourcePicker");
            var resultTools = Find<Control>("BooruResultSlots");
            var searchToolbar = Find<Control>("BooruSearchToolbar");
            var tabRow = Find<Control>("BooruHeaderTabs");
            var actions = Find<Control>("BooruPageActions");
            var strip = Find<ScrollViewer>("BooruTabStrip");
            var left = Find<Button>("BooruScrollTabsLeft");
            var right = Find<Button>("BooruScrollTabsRight");
            var plus = Find<Button>(BooruWorkbenchView.NewSearchTabName);
            var mode = Find<ComboBox>(BooruWorkbenchView.ModeName);
            var filter = Find<Button>(BooruWorkbenchView.SearchOverflowName);
            var submit = Find<Button>(BooruWorkbenchView.SubmitName);
            var items = view.Tabs.Items.OfType<TabItem>().Where(tab => tab.Tag is int).ToArray();
            Assert.Equal(tabs, items.Length);
            Assert.Equal(tabs, strip.GetVisualDescendants().OfType<Button>().Count(button => button.Name == BooruWorkbenchView.CloseSearchTabName));
            Assert.All(items, tab => Assert.InRange(tab.Bounds.Width, settings.BooruTabMinWidth - tolerance, settings.BooruTabMaxWidth + tolerance));
            Assert.Same(items[^1], view.Tabs.SelectedItem);
            Near(4, Bounds(plus).Left - Bounds(items[^1]).Right);
            Assert.True(Bounds(plus).Right <= Bounds(strip).Right + tolerance);

            bool overflow = tabs == 30 || (tabs == 10 && width <= 1280);
            Assert.Equal(overflow, left.IsEffectivelyVisible && right.IsEffectivelyVisible);
            Assert.Equal(overflow, strip.Extent.Width > strip.Viewport.Width + tolerance);
            if (overflow)
            {
                double end = strip.Offset.X;
                Assert.True(end > 0 && left.IsEnabled && !right.IsEnabled);
                left.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Settle();
                Assert.True(strip.Offset.X < end && right.IsEnabled);
                right.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Settle();
                Near(end, strip.Offset.X);
                Assert.Same(items[^1], view.Tabs.SelectedItem);

                strip.Offset = new Vector(items[0].Bounds.Width - 10, 0);
                Settle();
                Assert.Equal(0d, items[0].Opacity);
                Assert.False(items[0].IsHitTestVisible);
                Assert.Equal(1d, items[1].Opacity);
                strip.Offset = new Vector(end, 0);
                Settle();
            }

            CheckGeometry();
            // booru-design-final 3.3: the gallery shares the Details panel of the list and the grid (inline from 728 DIP).
            Rect closed = Bounds(view.Gallery.Stage);
            Assert.False(toggle.IsChecked);
            Near(page.Bounds.Width - inset.Right, closed.Right);
            toggle.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Settle();
            var panel = Find<Control>("BooruMediaSidebar");
            Assert.True(toggle.IsChecked == true && panel.IsEffectivelyVisible);
            Rect stage = Bounds(view.Gallery.Stage);
            Rect column = Bounds(view.DetailsPaneFocusScope);
            Rect details = Bounds(panel);
            string edges = $"Closed stage: {closed}; open stage: {stage}; details column: {column}; sidebar: {details}";
            Assert.True(Math.Abs(closed.Right - column.Right) <= tolerance, edges);
            Assert.True(Math.Abs(column.Right - details.Right) <= tolerance, edges);
            Near(page.Bounds.Width - inset.Right, details.Right);
            var handle = Find<Control>("BooruMediaHandle");
            Assert.True(handle.IsEffectivelyVisible);
            Near(MediaPage.HandleWidth, handle.Bounds.Width);
            Near(stage.Right, Bounds(handle).Left);
            Near(Bounds(handle).Right, details.Left);
            Assert.True(stage.Width >= 480 - tolerance);
            Assert.True(Assert.IsType<BooruMediaSidebar>(panel).Actions.Children.OfType<Button>().Last().Focus());
            toggle.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Settle();
            Assert.False(panel.IsEffectivelyVisible);
            Assert.False(toggle.IsChecked);
            Assert.True(view.Gallery.Stage.IsFocused);
            Near(closed.Width, Bounds(view.Gallery.Stage).Width);
            Near(page.Bounds.Width - inset.Right, Bounds(view.Gallery.Stage).Right);

            Rect[] original = Snapshot();
            BooruReviewTestPlatform.Resize(window, width == 800 ? 1920 : 800);
            AssertLabels(width == 800);
            BooruReviewTestPlatform.Resize(window, width);
            CheckGeometry();
            Assert.Equal(original, Snapshot());
            Settle();
            Assert.Equal(original, Snapshot());
            Assert.Single(search.Searches);

            void CheckGeometry()
            {
                // The narrow normal-density toolbar wraps its result controls to keep both stepper icons.
                bool wraps = Bounds(refresh).Top >= Bounds(filter).Bottom;
                if (width >= 1280) Assert.False(wraps);
                double row = height + 8;
                Near(inset.Left, Bounds(Find<Control>("BooruPageToolbar")).Left);
                Near(page.Bounds.Width - inset.Right, Bounds(resultTools).Right);
                Near(inset.Left, Bounds(view.Gallery.Stage).Left);
                Near(inset.Top + height / 2, Bounds(tabRow).Center.Y);
                Near(Bounds(tabRow).Center.Y, Bounds(actions).Center.Y);
                Assert.True(Bounds(tabRow).Right < Bounds(actions).Left);
                Near(inset.Top + height + 8 + height / 2, Bounds(input).Center.Y);
                Near(inset.Top + (wraps ? 2 : 1) * row + height / 2, Bounds(pages).Center.Y);
                Near(Bounds(pages).Center.Y, Bounds(itemsStepper).Center.Y);
                Near(Bounds(pages).Center.Y, Bounds(refresh).Center.Y);
                Near(inset.Top + (wraps ? 3 : 2) * row, Bounds(view.Gallery.Stage).Top);
                Near(page.Bounds.Width - inset.Right, Bounds(toggle).Right);
                Assert.True(input.Bounds.Width >= (width < 1000 ? 160 : 320) - tolerance, $"Field width: {input.Bounds.Width} DIP");
                // View/details shrink to icons before the search mode moves into the filter menu;
                // wide pages keep the mode beside a capped long source name, narrow pages move it out.
                if (width >= 1920) Assert.True(mode.IsEffectivelyVisible);
                else if (width < 1000) Assert.False(mode.IsEffectivelyVisible);
                Near(8, Bounds(input).Left - (mode.IsEffectivelyVisible ? Bounds(mode) : Bounds(source)).Right);
                Near(8, Bounds(submit).Left - Bounds(input).Right);
                Near(8, Bounds(filter).Left - Bounds(submit).Right);
                Near(Bounds(searchToolbar).Right, Bounds(filter).Right);
                TrimTipTextBlock sourceLabel = Assert.Single(source.GetVisualDescendants().OfType<TrimTipTextBlock>(),
                    label => label.Text == search.ProviderName);
                if (width == 1920 && source.Bounds.Width > 180 + tolerance)
                {
                    Assert.False(sourceLabel.IsTrimmed, $"Source '{sourceLabel.Text}' is trimmed at {source.Bounds.Width} DIP");
                }
                else
                {
                    Assert.InRange(source.Bounds.Width, (width < 1000 ? 120 : 168) - tolerance, 180 + tolerance);
                    Assert.True(sourceLabel.IsTrimmed);
                }
                Assert.Equal(search.ProviderName, ToolTip.GetTip(source));
                Assert.True(Bounds(source).Right < Bounds(input).Left);
                Assert.True(Bounds(view.Tabs).Bottom < Bounds(searchToolbar).Top);
                Near(Bounds(view.Tabs).Left, Bounds(searchToolbar).Left);
                Assert.True(Bounds(previous).Right <= Bounds(number).Left + tolerance);
                Assert.True(Bounds(number).Right <= Bounds(next).Left + tolerance);
                Assert.True(refresh.IsEffectivelyVisible && refresh.IsEnabled);
                Near(height, refresh.Bounds.Width);
                Near(height, refresh.Bounds.Height);
                Near(itemsStepper.NaturalWidth(height), itemsStepper.Bounds.Width);
                Near(pages.NaturalWidth(height), pages.Bounds.Width);
                Near(itemsStepper.Bounds.Width, pages.Bounds.Width);
                Near(8, Bounds(pages).Left - Bounds(itemsStepper).Right);
                Near(itemsStepper.NaturalWidth(height) + 8 + pages.NaturalWidth(height), navigationSlot.Bounds.Width);
                Near(Bounds(navigationSlot).Right, Bounds(pages).Right);
                double groupGap = Bounds(navigationSlot).Left - Bounds(chipSlot).Right;
                Assert.True(Math.Abs(groupGap - 8) <= tolerance || Math.Abs(groupGap - 16) <= tolerance);
                if (wraps) Assert.True(Bounds(filter).Bottom < Bounds(refresh).Top);
                else Near(8, Bounds(refresh).Left - Bounds(filter).Right);
                Near(groupGap, Bounds(chipSlot).Left - Bounds(refresh).Right);
                Near(groupGap, Bounds(view.ViewToggle).Left - Bounds(navigationSlot).Right);
                Near(8, Bounds(viewOptions).Left - Bounds(view.ViewToggle).Right);
                Near(8, Bounds(toggle).Left - Bounds(viewOptions).Right);
                Assert.True(Bounds(refresh).Right < Bounds(itemsStepper.Previous).Left);
                Near(chipSlot.Bounds.Width + navigationSlot.Bounds.Width + viewSlot.Bounds.Width + 2 * groupGap,
                    resultTools.Bounds.Width);
                AssertStepper(pages, pageValue, "file-text");
                AssertStepper(itemsStepper, counter, "image");
                Near(Bounds(pageValue).Center.Y, Bounds(number).Center.Y);
                AssertLabels(width >= 1920);
            }

            void AssertLabels(bool visible)
            {
                foreach (ToggleButton segment in new[] { view.ViewToggle.First, view.ViewToggle.Second, view.ViewToggle.Third })
                {
                    TextBlock label = Assert.Single(Assert.IsAssignableFrom<Panel>(segment.Content).Children.OfType<TextBlock>());
                    Assert.Equal(visible ? 1d : 0d, label.Opacity);
                    Assert.Equal(label.Text, AutomationProperties.GetName(segment));
                }
            }

            void AssertStepper(NavStepper stepper, TextBlock value, string iconRole)
            {
                Assert.DoesNotContain(stepper.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.Classes.Contains("nav-stepper-label"));
                IconGlyph icon = Assert.Single(stepper.GetVisualDescendants().OfType<IconGlyph>(), glyph => glyph.Role == iconRole);
                Border iconHost = Assert.Single(stepper.GetVisualDescendants().OfType<Border>(),
                    border => border.Classes.Contains("nav-stepper-icon"));
                Near(height, stepper.Bounds.Height);
                Near(height, stepper.Previous.Bounds.Width);
                Near(height, stepper.Previous.Bounds.Height);
                Near(height, stepper.Next.Bounds.Width);
                Near(height, stepper.Next.Bounds.Height);
                if (width == 1920) Assert.True(stepper.ShowGroupIcon);
                Assert.Equal(stepper.ShowGroupIcon, icon.IsEffectivelyVisible);
                if (stepper.ShowGroupIcon)
                {
                    Assert.True(iconHost.IsEffectivelyVisible);
                    Near(height, iconHost.Bounds.Width);
                    Near(height, iconHost.Bounds.Height);
                    Near(Bounds(stepper.Previous).Left, Bounds(iconHost).Right);
                }
                else Near(Bounds(stepper.Previous).Left, Bounds(stepper).Left);
                Near((Bounds(stepper.Previous).Left + Bounds(stepper.Next).Right) / 2, Bounds(value).Center.X);
                Near(Bounds(stepper).Center.Y, Bounds(value).Center.Y);
                Assert.True(value.Bounds.Width + tolerance >= value.DesiredSize.Width);
                Assert.True(value.Bounds.Height + tolerance >= value.TextLayout.Height);
                Assert.True(Bounds(value).Bottom <= Bounds(stepper).Bottom + tolerance);
            }

            Rect[] Snapshot() => [Bounds(source), Bounds(input), Bounds(refresh), Bounds(itemsStepper), Bounds(pages),
                Bounds(chipSlot), Bounds(toggle), Bounds(view.Gallery.Stage)];
            Rect Bounds(Control control) => new(control.TranslatePoint(default, page)!.Value, control.Bounds.Size);
            T Find<T>(string name) where T : Control => page.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
            void Near(double expected, double actual) => Assert.InRange(Math.Abs(expected - actual), 0, tolerance);
            void Settle()
            {
                for (int pass = 0; pass < 3; pass++)
                {
                    BooruComponentDispatcher.DrainJobs();
                    window.UpdateLayout();
                }
            }
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });

    // d0cb80604 reclaimed empty trailing slots. Once results exist, marks, view changes and a resize round-trip keep their geometry.
    [Theory]
    [InlineData("en", 1920, false)]
    [InlineData("de", 1280, true)]
    [InlineData("ru", 800, false)]
    [InlineData("ru", 1280, false)]
    public void RowTwoKeepsTheSearchStillAcrossResultsMarksViewsAndWidths(string language, int width, bool compactDensity) =>
        BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage(language);
        BooruUiHarness harness = new();
        harness.Serve(pages: 2, perPage: 3);
        using BooruPage page = new(harness.Services);
        page.View.ApplyListProfile(new Config { CompactDensity = compactDensity });
        Window window = new() { Content = page, Width = width, Height = 720 };
        try
        {
            window.Show();
            Assert.True(page.View.TryShowQueryInNewTab("cat"));
            Settle();
            Rect[] before = Search();
            Control resultTools = Find<Control>("BooruResultSlots");
            Assert.True(resultTools.IsEffectivelyVisible);
            Assert.True(Find<Button>("BooruViewButton").IsEffectivelyVisible);
            Assert.False(Find<Control>("BooruResultNavigation").IsEffectivelyVisible);
            Assert.Empty(harness.Search.Searches);

            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            Settle();
            Rect[] withResults = Search();
            Assert.True(resultTools.IsEffectivelyVisible);
            Rect tools = Bounds(resultTools);
            if (tools.Top <= withResults[2].Top + 1)
            {
                Assert.True(before[2].Right >= withResults[2].Right - 1);
                Assert.True(withResults[2].Right <= tools.Left);
            }
            else Assert.True(tools.Top > withResults[2].Bottom);
            Control navigation = Find<Control>("BooruNavigationSlot");
            Rect slot = Bounds(navigation);

            ContextGestures.KeyStroke(Find<Border>("BooruResult:101"), Key.Space, PhysicalKey.Space);
            Settle();
            Assert.True(Find<Button>("BooruSelectionBar").IsEffectivelyVisible);
            Assert.Equal(withResults, Search());

            foreach (BooruResultView mode in new[] { BooruResultView.Grid, BooruResultView.Gallery, BooruResultView.List })
            {
                page.View.SetResultView(mode, save: false);
                Settle();
                Assert.Equal(slot, Bounds(navigation));
                Assert.Equal(withResults, Search());
            }

            Rect[] row = Row();
            foreach (int other in new[] { 1920, 1280, 800, width })
            {
                BooruReviewTestPlatform.Resize(window, other);
                Settle();
            }
            Assert.Equal(row, Row());
            Settle();
            Assert.Equal(row, Row());
            Assert.Single(harness.Search.Searches);
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }

        Rect[] Search() => [Bounds(Find<TextBox>(BooruWorkbenchView.InputName)), Bounds(Find<Button>(BooruWorkbenchView.SubmitName)),
            Bounds(Find<Button>(BooruWorkbenchView.SearchOverflowName))];
        Rect[] Row() => [.. Search(), Bounds(Find<ComboBox>("BooruSourcePicker")), Bounds(Find<Control>("BooruNavigationSlot")),
            Bounds(Find<Control>("BooruSelectionSlot")), Bounds(page.View.ViewToggle), Bounds(Find<ToggleButton>("BooruMediaToggle"))];
        Rect Bounds(Control control) => new(control.TranslatePoint(default, page)!.Value, control.Bounds.Size);
        T Find<T>(string name) where T : Control => page.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
        void Settle()
        {
            for (int pass = 0; pass < 3; pass++)
            {
                BooruComponentDispatcher.DrainJobs();
                window.UpdateLayout();
            }
        }
    });

    [Theory]
    [InlineData(1280)]
    [InlineData(1920)]
    public void NavigationSitsLeftOfTheViewToggleAndRefreshJoinsTheSearchGroup(int width) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage("en");
        BooruUiHarness harness = new();
        harness.Serve(pages: 3, perPage: 5);
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = width, Height = 720 };
        try
        {
            window.Show();
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            Settle();

            Button filter = Find<Button>(BooruWorkbenchView.SearchOverflowName);
            Button refresh = Find<Button>("BooruRefresh");
            PageStepper pages = Find<PageStepper>("BooruPageStepper");
            ToggleButton details = Find<ToggleButton>("BooruMediaToggle");

            Assert.Contains("bar-flat", refresh.Classes);
            Assert.DoesNotContain("icon-square", refresh.Classes);
            Assert.InRange(Math.Abs(Bounds(refresh).Left - Bounds(filter).Right - 8), 0, 1);
            Assert.InRange(Math.Abs(Bounds(page.View.ViewToggle).Left - Bounds(pages).Right - 16), 0, 1);
            Button viewOptions = Find<Button>("BooruViewButton");
            Assert.InRange(Math.Abs(Bounds(viewOptions).Left - Bounds(page.View.ViewToggle).Right - 8), 0, 1);
            Assert.InRange(Math.Abs(Bounds(details).Left - Bounds(viewOptions).Right - 8), 0, 1);

            Rect pageRect = Bounds(pages);
            foreach (BooruResultView mode in new[] { BooruResultView.Grid, BooruResultView.Gallery, BooruResultView.List })
            {
                page.View.SetResultView(mode, save: false);
                Settle();
                Assert.Equal(pageRect, Bounds(pages));
            }
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }

        Rect Bounds(Control control) => new(control.TranslatePoint(default, page)!.Value, control.Bounds.Size);
        T Find<T>(string name) where T : Control => page.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
        void Settle()
        {
            for (int pass = 0; pass < 3; pass++)
            {
                BooruComponentDispatcher.DrainJobs();
                window.UpdateLayout();
            }
        }
    });

    [Fact]
    public void ToolbarSweepFrom640To1920ProducesNoLayoutCycles() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage("ru");
        BooruUiHarness harness = new();
        harness.Serve(pages: 3, perPage: 5);
        BooruWorkbenchServices alternate = new(new FakeBooruSearchPort { ProviderId = "konachan", ProviderName = "Konachan" },
            harness.Queue, harness.Watchers, harness.Previews, harness.Clock);
        using BooruPage page = new(harness.Services, [harness.Services, alternate]);
        Window window = new() { Content = page, Width = 1920, Height = 720 };
        ILogSink? previousSink = Logger.Sink;
        LayoutCycleLog log = new(previousSink);
        Logger.Sink = log;
        try
        {
            window.Show();
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            page.View.SetResultView(BooruResultView.Gallery, save: false);
            ContextGestures.Settle(window);

            for (int width = 640; width <= 1920; width += 32)
            {
                BooruReviewTestPlatform.Resize(window, width);
                ContextGestures.Settle(window);
            }
            for (int width = 1920; width >= 640; width -= 32)
            {
                BooruReviewTestPlatform.Resize(window, width);
                ContextGestures.Settle(window);
            }
        }
        finally
        {
            Logger.Sink = previousSink;
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }
        Assert.True(log.Cycles.IsEmpty, string.Join("\n", log.Cycles));
    });

    private sealed class LayoutCycleLog(ILogSink? previous) : ILogSink
    {
        internal ConcurrentQueue<string> Cycles { get; } = new();

        public bool IsEnabled(LogEventLevel level, string area) =>
            (area == "Layout" && level >= LogEventLevel.Warning) || previous?.IsEnabled(level, area) == true;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) =>
            Log(level, area, source, messageTemplate, []);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            if (area == "Layout" && level >= LogEventLevel.Warning
                && (messageTemplate.Contains("cycle", StringComparison.OrdinalIgnoreCase)
                    || messageTemplate.Contains("loop", StringComparison.OrdinalIgnoreCase)))
                Cycles.Enqueue(messageTemplate + " " + string.Join(", ", propertyValues));
            if (previous?.IsEnabled(level, area) == true)
                previous.Log(level, area, source, messageTemplate, propertyValues);
        }
    }
}
