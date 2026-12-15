using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using Ursa.Controls;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ActionToolBarFitTests(ITestOutputHelper output)
{
    [Fact]
    public void ClosingMoreLetsEndActionsFollowSmallResizesAndRechecksSelectionWidths() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ActionToolBar bar = new() { FillAvailableWidth = true };
        bar.UseLabelPlan(WorkViewPolicy.ReaderMediaToolLabels);
        ComboBox sort = new() { ItemsSource = new[] { "Name", "Attachment or capture date" }, SelectedIndex = 0 };
        Button end = new() { Content = "End", Width = 48 };
        Button menu = new() { Content = "Menu", Width = 48 };
        ToolBar.SetOverflowMode(sort, OverflowMode.Never);
        ToolBar.SetOverflowMode(end, OverflowMode.Never);
        ToolBar.SetOverflowMode(menu, OverflowMode.Always);
        menu.SetValue(ActionToolBar.KeepInOverflowProperty, true);
        ActionToolBar.SetEnd(end, true);
        foreach (Control item in new Control[] { sort, end, menu }) bar.Items.Add(item);
        Window window = new() { Width = 600, Height = 220, Content = bar };
        try
        {
            bar.Width = 360;
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Layout(360);
            ActionToolBarPanel inline = bar.DirectHost!;
            var more = bar.More!;
            AssertEndAligned();
            more.IsChecked = true;
            Layout(364);
            Assert.True(bar.HoldsActionProjection);
            more.IsChecked = false;
            Layout(364);
            Assert.False(bar.HoldsActionProjection);
            AssertEndAligned();
            int fits = inline.FitPassCount;
            Layout(356);
            AssertEndAligned();
            Assert.True(inline.FitPassCount > fits);

            more.IsChecked = true;
            Layout(356);
            Assert.True(bar.HoldsActionProjection);
            long inputs = bar.ActionInputsRevision;
            sort.SelectedIndex = 1;
            Assert.True(bar.ActionInputsRevision > inputs);
            fits = inline.FitPassCount;
            more.IsChecked = false;
            Layout(356);
            Assert.True(inline.FitPassCount > fits);
            AssertEndAligned();

            void AssertEndAligned() => Assert.InRange(end.Bounds.Right - inline.Bounds.Width, -0.5, 0.5);
        }
        finally { window.Close(); }

        void Layout(double width)
        {
            bar.Width = width;
            window.UpdateLayout();
            BooruComponentDispatcher.DrainJobs();
            window.UpdateLayout();
        }
    });

    [Fact]
    public void TheFullLocalizedRowNeedsNoMoreAndResizingPreservesItsKeyboardAction() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        ActionToolBar bar = new();
        Button pin = new() { Content = "1", Width = 48 };
        Button columns = new();
        Button peer = new() { Content = "2", Width = 20 };
        ActionToolBar.SetGroup(peer, 1);
        WorkViewElement.SetId(columns, "downloads.toolbar.columns");
        ActionToolBar.SetGroup(columns, 1);
        ToolBar.SetOverflowMode(pin, OverflowMode.Never);
        bar.Items.Add(pin);
        bar.Items.Add(columns);
        bar.Items.Add(peer);
        WorkViewPresenter.ApplyToolBar(bar, WorkView.Barebones);
        Window window = new() { Width = 700, Height = 220, Content = bar };
        try
        {
            Localize("en");
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Layout(600);
            double english = FullWidth();
            Localize("de");
            Layout(600);
            double german = FullWidth();
            Assert.True(german > english);
            output.WriteLine($"Measured full row with the installed template: EN {english} DIP, DE {german} DIP.");

            Layout(german);
            Assert.False(bar.More!.IsVisible);
            Assert.True(columns.Focus(NavigationMethod.Tab));
            Layout(german - 1);
            Assert.Same(columns, Assert.Single(bar.OverflowHost!.Children));
            Assert.Equal(new Control[] { pin, peer }, bar.DirectHost!.Children);
            Assert.Same(bar.More, window.FocusManager!.GetFocusedElement());
            Layout(german);
            Assert.Empty(bar.OverflowHost.Children);
            Assert.False(bar.More.IsVisible);
            Assert.Same(columns, window.FocusManager.GetFocusedElement());

            Layout(german - 1);
            bar.More.IsChecked = true;
            Layout(german - 1);
            PopupContentAssertions.Opened<Control>(window, bar.More);
            Assert.Same(columns, window.FocusManager.GetFocusedElement());
            Localize("en");
            double wider = german + ToolbarLabelTiers.LabelReturnRoom;
            Layout(wider);
            Assert.True(bar.More.IsChecked);
            Assert.Same(columns, Assert.Single(bar.OverflowHost.Children));
            Assert.Equal(new Control[] { pin, peer }, bar.DirectHost.Children);
            Assert.Same(columns, window.FocusManager.GetFocusedElement());

            ContextGestures.KeyStroke(columns, Key.Escape, PhysicalKey.Escape);
            Layout(wider);
            Assert.Empty(bar.OverflowHost.Children);
            Assert.False(bar.More.IsVisible);
            Assert.NotEqual(true, bar.More.IsChecked);
            Assert.Same(columns, window.FocusManager.GetFocusedElement());

            Layout(german - 1);
            Assert.Empty(bar.OverflowHost.Children);
            Assert.False(bar.More.IsVisible);
            Assert.Same(columns, window.FocusManager.GetFocusedElement());
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }

        void Localize(string language)
        {
            Texts.SetLanguage(language);
            columns.Content = Texts.T("command.table.choose-columns");
        }

        double FullWidth()
        {
            Assert.Empty(bar.OverflowHost!.Children);
            Assert.False(bar.More!.IsVisible);
            Assert.Contains(columns, bar.DirectHost!.Children);
            return pin.DesiredSize.Width + ActionToolBarPanel.GroupGap + columns.DesiredSize.Width + ActionToolBarPanel.ItemGap + peer.DesiredSize.Width;
        }

        void Layout(double width)
        {
            bar.Width = width;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    });

    [Fact]
    public void APrimaryAsNeededActionKeepsTheSlotTheHeaderMeasured() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ActionToolBar bar = new() { Width = 150 };
        Button first = new() { Content = "First", Width = 90 };
        Button second = new() { Content = "Second", Width = 90 };
        Button refresh = new() { Content = "Refresh", Width = 70, Classes = { "primary" } };
        foreach (Button item in new[] { first, second, refresh })
        {
            ToolBar.SetOverflowMode(item, OverflowMode.AsNeeded);
            bar.Items.Add(item);
        }
        Window window = new() { Width = 500, Height = 200, Content = bar };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Layout();
            Assert.True(bar.More!.IsVisible);
            Assert.Contains(refresh, bar.DirectHost!.Children);
            Assert.DoesNotContain(refresh, bar.OverflowHost!.Children);
            Assert.Equal(new Control[] { first, second }, bar.OverflowHost.Children);

            // A reduced work view is explicit and still stronger than the primary styling.
            ToolBar.SetOverflowMode(refresh, OverflowMode.Always);
            Layout();
            Assert.Contains(refresh, bar.OverflowHost.Children);
        }
        finally { window.Close(); }

        void Layout()
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    });

    [Fact]
    public void ReaderInfoReturnsAsSoonAsItFitsBesideTheRemainingMenu() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ActionToolBar bar = new() { PrioritizedOverflow = true };
        Button pinned = new() { Content = "Pinned", Width = 48 };
        ToolBar.SetOverflowMode(pinned, OverflowMode.Never);
        Button date = new() { Content = "Zum Datum…", Width = 140 };
        WorkViewElement.SetId(date, "reader.toolbar.thread-day");
        Button info = new() { Content = "Thread-Info", Width = 140 };
        WorkViewElement.SetId(info, "reader.toolbar.thread-info");
        Button fixedAction = new() { Content = "Menu", Width = 90 };
        Button fixedPeer = new() { Content = "Other", Width = 60 };
        ToolBar.SetOverflowMode(fixedAction, OverflowMode.Always);
        ToolBar.SetOverflowMode(fixedPeer, OverflowMode.Always);
        foreach (Button tool in new[] { date, info, fixedAction, fixedPeer }) ActionToolBar.SetGroup(tool, 1);
        info.Classes.Add(ActionToolBarPanel.SegmentClass);
        fixedAction.Classes.Add(ActionToolBarPanel.SegmentClass);
        foreach (Button tool in new[] { pinned, date, info, fixedAction, fixedPeer }) bar.Items.Add(tool);
        WorkViewPresenter.ApplyToolBar(bar, WorkView.Advanced);
        Window window = new() { Width = 700, Height = 220, Content = bar };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Layout(600);
            Assert.Equal(new Control[] { fixedAction, fixedPeer }, bar.OverflowHost!.Children);
            double partialWidth = pinned.DesiredSize.Width + ActionToolBarPanel.GroupGap + info.DesiredSize.Width + bar.MoreWidth();
            Layout(partialWidth - 1);
            Assert.Equal(new Control[] { date, info, fixedAction, fixedPeer }, bar.OverflowHost.Children);
            bar.More!.IsChecked = true;
            Layout(partialWidth - 1);
            Assert.True(info.Focus(NavigationMethod.Tab));
            Assert.True(bar.More.IsChecked);
            Assert.Same(info, window.FocusManager!.GetFocusedElement());

            double wider = partialWidth + ToolbarLabelTiers.LabelReturnRoom;
            Layout(wider);
            Assert.True(bar.More.IsChecked);
            Assert.Equal(new Control[] { date, info, fixedAction, fixedPeer }, bar.OverflowHost.Children);
            Assert.Same(info, window.FocusManager.GetFocusedElement());

            ContextGestures.KeyStroke(info, Key.Escape, PhysicalKey.Escape);
            Layout(wider);
            Assert.Contains(info, bar.DirectHost!.Children);
            Assert.Equal(new Control[] { date, fixedAction, fixedPeer }, bar.OverflowHost.Children);
            Assert.True(bar.More.IsVisible);
            Assert.Same(bar.More, window.FocusManager.GetFocusedElement());

            Layout(partialWidth);
            Assert.Contains(info, bar.DirectHost.Children);
            Assert.Equal(new Control[] { date, fixedAction, fixedPeer }, bar.OverflowHost.Children);
            Assert.Same(bar.More, window.FocusManager.GetFocusedElement());

            fixedAction.IsVisible = false;
            fixedPeer.IsVisible = false;
            Layout(600);
            Assert.Contains(date, bar.DirectHost.Children);
            Assert.Contains(info, bar.DirectHost.Children);
            Assert.Empty(bar.OverflowHost.Children);
            Assert.False(bar.More.IsVisible);
        }
        finally { window.Close(); }

        void Layout(double width)
        {
            bar.Width = width;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    });

    [Fact]
    public void ExplicitMenuActionsAndOmissionsKeepTheirPlacementWhenThePreferredToolsFit() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ActionToolBar bar = new() { Width = 400 };
        Button columns = new() { Content = "Columns", Width = 90 };
        WorkViewElement.SetId(columns, "downloads.toolbar.columns");
        Button fixedAction = new() { Content = "Menu", Width = 90 };
        ToolBar.SetOverflowMode(fixedAction, OverflowMode.Always);
        Button omitted = new() { Width = 900 };
        ActionToolBar.SetOmitted(omitted, true);
        bar.Items.Add(columns);
        bar.Items.Add(fixedAction);
        bar.Items.Add(omitted);
        WorkViewPresenter.ApplyToolBar(bar, WorkView.Barebones);
        Window window = new() { Width = 650, Height = 200, Content = bar };
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.Contains(columns, bar.DirectHost!.Children);
            Assert.Contains(fixedAction, bar.DirectHost.Children);
            Assert.Empty(bar.OverflowHost!.Children);
            Assert.False(bar.More!.IsVisible);
            Assert.Same(omitted, Assert.Single(bar.OmittedHost.Children));

            ToolBar.SetOverflowMode(columns, OverflowMode.Always);
            columns.SetValue(ActionToolBar.PreferOverflowProperty, false);
            window.UpdateLayout();
            Assert.Equal(new Control[] { columns, fixedAction }, bar.OverflowHost.Children);

            fixedAction.IsVisible = false;
            WorkViewPresenter.ApplyToolBar(bar, WorkView.Barebones);
            window.UpdateLayout();
            Assert.Contains(columns, bar.DirectHost.Children);
            Assert.Empty(bar.OverflowHost.Children);
            Assert.False(bar.More.IsVisible);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TheArchiveHeadersNaturalSizeProbeKeepsAnOpenMenuUntilTheRealSlotGrows() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        PageHeader header = new();
        ActionToolBar bar = new();
        PageHeader.SetRole(bar, PageHeaderRole.Actions);
        header.Children.Add(new TextBlock { Text = "Archive", Width = 120 });
        header.Children.Add(bar);
        foreach (string id in new[] { "archive.header.post-link", "archive.header.transfer-preview", "archive.header.transfer-export", "archive.header.cleanup" })
        {
            Button tool = new() { Content = id, Width = 140 };
            WorkViewElement.SetId(tool, id);
            bar.Items.Add(tool);
        }
        WorkViewPresenter.ApplyToolBar(bar, WorkView.Barebones);
        Window window = new() { Width = 310, Height = 200, Content = header };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            window.UpdateLayout();
            Assert.True(header.IsStacked);
            Assert.True(bar.Bounds.Width > 0 && bar.More!.IsVisible);
            Assert.True(bar.More!.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Control first = bar.OverflowHost!.Children.First();
            Assert.Same(first, window.FocusManager!.GetFocusedElement());

            header.InvalidateMeasure();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(bar.More.IsChecked);
            Assert.Same(first, window.FocusManager.GetFocusedElement());

            BooruReviewTestPlatform.Resize(window, 780);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.False(header.IsStacked);
            Assert.True(bar.HeaderActionWidth > 600);
            Assert.True(bar.More.IsChecked);
            Assert.Contains(first, bar.OverflowHost.Children);
            Assert.Same(first, window.FocusManager.GetFocusedElement());

            ContextGestures.KeyStroke(first, Key.Escape, PhysicalKey.Escape);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.False(bar.More.IsVisible);
            Assert.Empty(bar.OverflowHost.Children);
            Assert.Equal(bar.Items.OfType<Button>(), bar.DirectHost!.Children.OfType<Button>());
            Assert.Same(first, window.FocusManager.GetFocusedElement());
        }
        finally { window.Close(); }
    });
}
