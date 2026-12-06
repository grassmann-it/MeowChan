using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal sealed class GalleryBottomDockPosts : Grid
{
    private readonly ListBox _list = new()
    {
        Name = "GalleryBottomDockPostList",
        ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
        ItemTemplate = new FuncDataTemplate<CapturedPost>((post, _) => post == null ? null : PresentRow(post))
    };
    private readonly TextBlock _status = new()
    {
        Margin = new Thickness(WorkspaceMetrics.Space8),
        Classes = { "workspace-meta" },
        TextWrapping = TextWrapping.Wrap
    };
    private string? _statusKey;

    internal GalleryBottomDockPosts()
    {
        Name = "GalleryBottomDockPosts";
        Children.Add(_list);
        Children.Add(_status);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _list.AddHandler(TappedEvent, OnPostTapped, RoutingStrategies.Bubble, handledEventsToo: true);
        _list.AddHandler(KeyDownEvent, OnPostKeyDown, RoutingStrategies.Tunnel);
        Localize();
    }

    internal event Action<CapturedPost>? PostRequested;

    // Fail closed on the reserved provider namespace, including malformed provider post keys.
    // Provider posts never stand in for archived threads or trigger a provider/preview fetch here.
    internal static bool CanReadThread(ResourceId? thread) =>
        thread is { Thread.Length: > 0, Source.Length: > 0, Board.Length: > 0 }
        && !BooruMediaIdentity.IsReservedThread(thread);

    internal void ShowStatus(string? key)
    {
        _list.ItemsSource = null;
        _list.IsVisible = false;
        _status.IsVisible = key != null;
        _statusKey = key;
        Localize();
    }

    internal void ShowPosts(IReadOnlyList<CapturedPost> posts)
    {
        if (posts.Count == 0) { ShowStatus("bottomDock.gallery.posts.empty"); return; }
        _statusKey = null;
        _status.IsVisible = false;
        _list.ItemsSource = posts;
        _list.IsVisible = true;
    }

    internal void Localize()
    {
        AutomationProperties.SetName(_list, Texts.T("bottomDock.gallery.posts"));
        _status.Text = _statusKey == null ? string.Empty : Texts.T(_statusKey);
        if (_list.ItemsSource != null)
        {
            // Recreate only the realized rows, keeping the same list and data source.
            _list.ItemTemplate = new FuncDataTemplate<CapturedPost>((post, _) => post == null ? null : PresentRow(post));
        }
    }

    private static Control PresentRow(CapturedPost post)
    {
        (string header, string excerpt) = ArchivePresentation.PostExcerpt(post, maxLines: 1, maxCharacters: 160);
        string subject = ArchivePage.ShortenText(ArchivePresentation.PlainText(post.Subject), 1, 80);
        string text = string.Join(" · ", new[] { header, subject, excerpt }.Where(value => value.Length > 0));
        return new TextBlock
        {
            MinHeight = WorkspaceMetrics.InputHeight,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0, WorkspaceMetrics.Space4),
            Text = text,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
    }

    private void OnPostTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source
            && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { DataContext: CapturedPost post })
            PostRequested?.Invoke(post);
    }

    private void OnPostKeyDown(object? sender, KeyEventArgs e)
    {
        if (!e.Handled && e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && _list.SelectedItem is CapturedPost post)
        {
            e.Handled = true;
            PostRequested?.Invoke(post);
        }
    }
}
