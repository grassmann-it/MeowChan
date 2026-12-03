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
    public void TheFullLocalizedRowNeedsNoMoreAndResizingPreservesItsKeyboardAction() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        ActionToolBar bar = new();
        Button pin = new() { Content = "1", Width = 48 };
        Button columns = new();
        WorkViewElement.SetId(columns, "downloads.toolbar.columns");
        ActionToolBar.SetGroup(columns, 1);
        ToolBar.SetOverflowMode(pin, OverflowMode.Never);
        bar.Items.Add(pin);
        bar.Items.Add(columns);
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
            Assert.Same(bar.More, window.FocusManager!.GetFocusedElement());
            Layout(german);
            Assert.Empty(bar.OverflowHost.Children);
            Assert.False(bar.More.IsVisible);
            Assert.Same(columns, window.FocusManager.GetFocusedElement());

            Layout(german - 1);
            bar.More.IsChecked = true;
            Layout(german - 1);
            Assert.Same(columns, window.FocusManager.GetFocusedElement());
            Localize("en");
            Layout(german - 1);
            Assert.Empty(bar.OverflowHost.Children);
            Assert.False(bar.More.IsVisible);
            Assert.NotEqual(true, bar.More.IsChecked);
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
            return pin.DesiredSize.Width + ActionToolBarPanel.GroupGap + columns.DesiredSize.Width;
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
            Assert.Same(fixedAction, Assert.Single(bar.OverflowHost!.Children));
            Assert.True(bar.More!.IsVisible);
            Assert.Same(omitted, Assert.Single(bar.OmittedHost.Children));

            WorkViewPresenter.ApplyToolBar(bar, WorkView.Barebones, menuOnly: true);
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
        foreach (string id in new[] { "archive.header.transfer-preview", "archive.header.transfer-export", "archive.header.cleanup" })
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
            Assert.False(bar.More.IsVisible);
            Assert.Empty(bar.OverflowHost.Children);
            Assert.Same(first, window.FocusManager.GetFocusedElement());
        }
        finally { window.Close(); }
    });
}
