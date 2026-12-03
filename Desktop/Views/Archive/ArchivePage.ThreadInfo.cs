using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

public partial class ArchivePage
{
    private sealed record ThreadInfoItem(string Label, string PostId, string? Domain = null);
    private sealed record ThreadInfoSection(string Label, IReadOnlyList<ThreadInfoItem> Items);
    private Flyout? _readerThreadInfo;

    private void InitializeReaderThreadInfo()
    {
        VisibleThreadProjectionChanged += (_, _) => DismissReaderThreadInfo();
        ArchiveReaderPane.DetachedFromVisualTree += (_, _) => DismissReaderThreadInfo();
        ArchivePosts.PropertyChanged += (_, change) =>
        {
            if (change.Property == ItemsControl.ItemsSourceProperty) DismissReaderThreadInfo();
        };
    }

    private bool DismissReaderThreadInfo()
    {
        if (_readerThreadInfo is not { } flyout) return false;
        flyout.Hide();
        return true;
    }

    private HashSet<string> CaptureReaderRevealedSpoilers() => ArchivePosts.ItemsSource is ReaderPostRows rows
        ? rows.Materialized.Where(row => row.SpoilersRevealed).Select(row => row.Id).ToHashSet(StringComparer.Ordinal)
        : new(StringComparer.Ordinal);

    private async void OnReaderThreadInfoClick(object? sender, RoutedEventArgs e)
    {
        if (_ended || IsReaderDialogOpen || sender is not Button origin) return;
        if (DismissReaderThreadInfo()) return;
        if (VisibleThreadProjection is not { } projection)
        {
            Message(Texts.T(IsProjectionPending ? "readerThreadInfo.loading" : "readerThreadInfo.empty"));
            return;
        }

        bool datesOnly = ReferenceEquals(origin, ReaderThreadDayOpen);
        Control anchor = ToolbarPopupAnchor(origin, ReaderToolbar, ReaderToolbar);
        if (ReferenceEquals(anchor, ReaderToolbar.More)) ReaderToolbar.More!.IsChecked = false;
        var categories = new ComboBox { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, IsVisible = false };
        AutomationProperties.SetName(categories, Texts.T("readerThreadInfo.open"));
        var domains = new ComboBox { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, IsVisible = false };
        AutomationProperties.SetName(domains, Texts.T("readerThreadInfo.domains"));
        AutomationProperties.SetAutomationId(categories, "ReaderThreadInfoCategories");
        AutomationProperties.SetAutomationId(domains, "ReaderThreadInfoDomains");
        var status = new TextBlock { Text = Texts.T("readerThreadInfo.loading") };
        var results = new ListBox
        {
            MaxHeight = 280,
            ItemTemplate = new FuncDataTemplate<ThreadInfoItem>((item, _) =>
                new TextBlock { Text = item?.Label, TextWrapping = TextWrapping.Wrap }),
            IsVisible = false
        };
        AutomationProperties.SetAutomationId(results, "ReaderThreadInfoResults");
        AutomationProperties.SetName(results, Texts.T(datesOnly ? "readerThreadInfo.openDay" : "readerThreadInfo.open"));
        var jump = new Button { Content = Texts.T("readerThreadInfo.jump"), IsEnabled = false, IsVisible = false };
        AutomationProperties.SetAutomationId(jump, "ReaderThreadInfoJump");
        var close = new Button { Content = Texts.T("action.close") };
        AutomationProperties.SetAutomationId(close, "ReaderThreadInfoClose");
        var panel = new StackPanel
        {
            MinWidth = 210, MaxWidth = 360, Spacing = 8, Margin = new Thickness(8),
            Children = { categories, domains, status, results, jump, close }
        };
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft, Content = panel };
        close.Click += (_, _) => flyout.Hide();
        bool jumping = false;
        bool hideMedia = _readerView.HideMedia;
        ReaderSpoilerMode spoilerMode = ReaderSpoilerModePreference;
        HashSet<string> revealedSpoilers = CaptureReaderRevealedSpoilers();
        bool CurrentProjection() => ReferenceEquals(VisibleThreadProjection, projection)
            && hideMedia == _readerView.HideMedia && spoilerMode == ReaderSpoilerModePreference;
        async Task JumpAsync()
        {
            if (results.SelectedItem is not ThreadInfoItem item || !CurrentProjection()) return;
            jumping = true;
            flyout.Hide();
            await FocusPostAsync(item.PostId, interactionRevision: null, stillRequested: CurrentProjection);
        }
        jump.Click += async (_, _) => await JumpAsync();
        ListRowActions.OnActivate(results, () =>
        {
            if (jump.IsEnabled) jump.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        panel.AddHandler(KeyDownEvent, (_, key) =>
        {
            if (key.Key != Key.Escape || (categories.IsDropDownOpen || domains.IsDropDownOpen)) return;
            key.Handled = true;
            flyout.Hide();
        }, RoutingStrategies.Tunnel);
        results.SelectionChanged += (_, _) => jump.IsEnabled = results.SelectedItem != null;

        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        CancellationToken token = cancellation.Token;
        void CancelRead(object? sender, EventArgs args) => cancellation.Cancel();
        flyout.Closed += CancelRead;
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_readerThreadInfo, flyout)) _readerThreadInfo = null;
            if (!jumping) ReturnFocusFromToolbarPopup(anchor, ReaderToolbar, ArchiveReaderPane, FocusSelectedPostOrList);
        };
        bool opened = false;
        try
        {
            _readerThreadInfo = flyout;
            flyout.ShowAt(anchor);
            opened = flyout.IsOpen;
            if (!opened) return;

            ReaderThreadInfo info = await Task.Run(
                () => ReaderThreadInfo.Create(projection, hideMedia, spoilerMode, revealedSpoilers, token,
                    includeContent: !datesOnly), token);
            if (!ReferenceEquals(_readerThreadInfo, flyout) || !CurrentProjection()) return;

            ThreadInfoSection[] sections = BuildThreadInfoSections(info);
            categories.ItemsSource = sections.Select(section => section.Label).ToArray();
            string[] linkDomains = info.Links.Select(link => link.Address.IdnHost)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            domains.ItemsSource = new[] { Texts.T("readerThreadInfo.allDomains") }.Concat(linkDomains).ToArray();
            domains.SelectedIndex = 0;
            categories.SelectionChanged += (_, _) => PresentSection();
            domains.SelectionChanged += (_, _) => PresentSection();

            void PresentSection()
            {
                if (categories.SelectedIndex < 0) return;
                ThreadInfoSection section = sections[categories.SelectedIndex];
                domains.IsVisible = ReferenceEquals(section, sections[^1]) && linkDomains.Length > 1;
                IReadOnlyList<ThreadInfoItem> items = domains.IsVisible && domains.SelectedIndex > 0
                    ? section.Items.Where(item => string.Equals(item.Domain, linkDomains[domains.SelectedIndex - 1],
                        StringComparison.OrdinalIgnoreCase)).ToArray()
                    : section.Items;
                results.ItemsSource = items;
                results.IsVisible = jump.IsVisible = items.Count > 0;
                status.IsVisible = items.Count == 0;
            }
            status.Text = Texts.T("readerThreadInfo.empty");
            categories.IsVisible = !datesOnly;
            categories.SelectedIndex = datesOnly ? 0 : 1;
            if (datesOnly && !results.IsVisible) close.Focus();
            else if (datesOnly) results.Focus();
            else categories.Focus();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Serilog.Log.Warning(error, "Could not read thread info for {Thread}", projection.Thread.Summary.Id);
            if (opened && ReferenceEquals(_readerThreadInfo, flyout)) status.Text = Texts.T("readerThreadInfo.failed");
        }
        finally
        {
            // The read can finish before the user closes the popup.
            flyout.Closed -= CancelRead;
            if (!opened || !flyout.IsOpen)
            {
                if (ReferenceEquals(_readerThreadInfo, flyout)) _readerThreadInfo = null;
                if (flyout.IsOpen) flyout.Hide();
            }
        }
    }

    private static ThreadInfoSection[] BuildThreadInfoSections(ReaderThreadInfo info) =>
    [
        MakeSection("readerThreadInfo.days", info.Days.Select(day => new ThreadInfoItem(
            Texts.T(day.Count == 1 ? "readerThreadInfo.onePostDay" : "readerThreadInfo.day",
                day.Day?.ToString("D", Texts.Culture) ?? Texts.T("readerThreadInfo.undated"), day.Count), day.PostId))),
        MakeSection("readerThreadInfo.media", MediaItems(info.Media)),
        MakeSection("readerThreadInfo.images", MediaItems(info.Media.Where(media => media.Kind == SavedMediaKind.Image))),
        MakeSection("readerThreadInfo.videos", MediaItems(info.Media.Where(media => media.Kind == SavedMediaKind.Video))),
        MakeSection("readerThreadInfo.links", info.Links.SelectMany(link =>
        {
            (string prefix, string host, string tail) = ReaderExternalLink.Display(link.Address);
            return link.PostIds.Select(postId => OriginItem(prefix + host + tail, postId) with { Domain = host });
        }))
    ];

    private static ThreadInfoSection MakeSection(string key, IEnumerable<ThreadInfoItem> items)
    {
        ThreadInfoItem[] entries = items.ToArray();
        return new(Texts.T(key, entries.Length), entries);
    }

    private static IEnumerable<ThreadInfoItem> MediaItems(IEnumerable<ReaderThreadAttachment> media) =>
        media.Select(attachment => OriginItem(attachment.Name, attachment.PostId));

    private static ThreadInfoItem OriginItem(string label, string postId) =>
        new(Texts.T("readerThreadInfo.origin", label, postId), postId);
}
