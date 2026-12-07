using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Feedback;

/// <summary>One in-window stack. The workspace row supplies the footer boundary in every density.</summary>
internal sealed class ToastHost : Panel
{
    internal const string RightPaneClass = "toast-right-pane";
    internal const string TopBarClass = "toast-top-bar";
    internal const string BottomBarClass = "toast-bottom-bar";
    internal const string ContentViewportClass = "toast-content-viewport";
    private readonly StackPanel _cards = new() { Spacing = WorkspaceMetrics.Space8 };
    private readonly ScrollViewer _scroll;
    private readonly Button _overflow = new() { Name = "ToastOverflow", IsVisible = false };
    private readonly MenuFlyout _overflowMenu = new();
    private readonly List<Notice> _active = new();
    private ToastPosition _position;
    private int _limit = Config.ToastVisibleCountDefault;
    private double _minimumWidth = Config.ToastMinimumWidthDefault;
    private double _maximumWidth = Config.ToastMaximumWidthDefault;
    private double _rightInset;
    private double _headerBottom;
    private double _bottomInset;
    private Notice? _selected;

    private sealed record Notice(NotificationCard Card, FeedbackToastContent Content, bool Essential, Action? OnClose)
    {
        internal IDisposable? Expiry { get; set; }
    }

    public ToastHost()
    {
        Name = "ToastHost";
        IsVisible = false;
        ClipToBounds = true;
        _scroll = new ScrollViewer
        {
            Content = _cards, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid stackLayout = new() { RowDefinitions = new("*,Auto"), ClipToBounds = true };
        stackLayout.Children.Add(_scroll);
        Grid.SetRow(_overflow, 1);
        _overflow.HorizontalAlignment = HorizontalAlignment.Right;
        _overflow.Margin = new Thickness(0, WorkspaceMetrics.Space8, 0, 0);
        stackLayout.Children.Add(_overflow);
        Children.Add(stackLayout);
        _overflow.Flyout = _overflowMenu;
        _overflowMenu.Opening += (_, _) => PopulateOverflow();
        _overflowMenu.Closed += (_, _) => _overflowMenu.Items.Clear();
        AttachedToVisualTree += (_, _) => Texts.Changed += OnLanguageChanged;
        DetachedFromVisualTree += (_, _) => { Texts.Changed -= OnLanguageChanged; CloseAll(); };
    }

    internal bool HasNotices => _active.Count != 0;

    internal void Configure(Config config)
    {
        if ((_position, _limit, _minimumWidth, _maximumWidth) ==
            (config.ToastPosition, config.ToastVisibleCount, config.ToastMinimumWidth, config.ToastMaximumWidth)) return;
        _position = config.ToastPosition;
        _limit = config.ToastVisibleCount;
        _minimumWidth = config.ToastMinimumWidth;
        _maximumWidth = config.ToastMaximumWidth;
        RefreshStack();
        InvalidateMeasure();
    }

    internal void SetObstructions(double rightInset, double headerBottom, double bottomInset)
    {
        if ((_rightInset, _headerBottom, _bottomInset) == (rightInset, headerBottom, bottomInset)) return;
        _rightInset = rightInset;
        _headerBottom = headerBottom;
        _bottomInset = bottomInset;
        InvalidateMeasure();
    }

    internal void Show(FeedbackToastContent content, NotificationType type, TimeSpan? duration, Action? onClose = null, bool essential = false)
    {
        if (content.Entry is { } entry && _active.Any(notice => notice.Content.Entry is { } shown
            && SessionFeedbackStore.SameOccurrence(shown, entry))) return;

        NotificationCard card = new() { Content = content, NotificationType = type, Margin = default, MinWidth = 0 };
        Notice notice = new(card, content, essential, onClose);
        card.PropertyChanged += (_, args) =>
        {
            if (args.Property == NotificationCard.IsClosingProperty && card.IsClosing) Remove(notice);
        };
        _active.Add(notice);
        if (duration is { } lifetime && lifetime > TimeSpan.Zero)
            notice.Expiry = DispatcherTimer.RunOnce(() => Remove(notice), lifetime);
        RefreshStack();
        if (_position != ToastPosition.TopRight)
            Dispatcher.UIThread.Post(() => { if (_position != ToastPosition.TopRight) _scroll.ScrollToEnd(); }, DispatcherPriority.Loaded);
    }

    internal void Close(FeedbackToastContent content)
    {
        if (_active.Find(notice => ReferenceEquals(notice.Content, content)) is { } notice) Remove(notice);
    }

    internal void CloseOccurrence(SessionFeedback entry)
    {
        CloseMatching(notice => notice.Content.Entry is { } shown && SessionFeedbackStore.SameOccurrence(shown, entry));
    }

    internal void CloseAll(bool includeEssential = true) => CloseMatching(notice => includeEssential || !notice.Essential);

    private void CloseMatching(Predicate<Notice> predicate)
    {
        foreach (Notice notice in _active.ToArray())
            if (predicate(notice)) Remove(notice, refresh: false);
        RefreshStack();
    }

    private void Remove(Notice notice, bool refresh = true)
    {
        if (!_active.Remove(notice)) return;
        if (ReferenceEquals(_selected, notice)) _selected = null;
        notice.Expiry?.Dispose();
        notice.OnClose?.Invoke();
        notice.Content.Retire();
        _cards.Children.Remove(notice.Card);
        if (refresh) RefreshStack();
    }

    private void RefreshStack()
    {
        // Keep focused cards and Undo offers available through bursts. Overflow remains actionable until its original deadline.
        var visible = _active.AsEnumerable().Reverse()
            .OrderByDescending(notice => ReferenceEquals(notice, _selected))
            .ThenByDescending(notice => notice.Card.IsKeyboardFocusWithin)
            .ThenByDescending(notice => notice.Essential)
            .Take(_limit).ToArray();
        if (_position != ToastPosition.TopRight) Array.Reverse(visible);
        foreach (Control card in _cards.Children.ToArray())
            if (!visible.Any(notice => ReferenceEquals(notice.Card, card))) _cards.Children.Remove(card);
        for (int i = 0; i < visible.Length; i++)
        {
            NotificationCard card = visible[i].Card;
            int current = _cards.Children.IndexOf(card);
            if (current < 0) _cards.Children.Insert(i, card);
            else if (current != i) _cards.Children.Move(current, i);
        }
        _overflow.IsVisible = _active.Count > visible.Length;
        if (!_overflow.IsVisible) _overflowMenu.Hide();
        RefreshOverflowLabel();
        IsVisible = HasNotices;
    }

    private void PopulateOverflow()
    {
        _overflowMenu.Items.Clear();
        foreach (Notice notice in _active.AsEnumerable().Reverse().Where(notice => !_cards.Children.Contains(notice.Card)))
        {
            MenuItem item = new()
            {
                Header = new TextBlock { Text = FeedbackToastContent.AccessibleName(notice.Content.Title, notice.Content.Message),
                    MaxWidth = _maximumWidth, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis },
                Command = new Commands.DelegateCommand(() =>
                {
                    if (!_active.Contains(notice)) return;
                    _selected = notice;
                    RefreshStack();
                    Dispatcher.UIThread.Post(() => notice.Content.DismissButton.Focus(), DispatcherPriority.Loaded);
                })
            };
            AutomationProperties.SetName(item, FeedbackToastContent.AccessibleName(notice.Content.Title, notice.Content.Message));
            _overflowMenu.Items.Add(item);
        }
    }

    private void RefreshOverflowLabel() => _overflow.Content = Texts.T("toast.overflow", _active.Count - _cards.Children.Count);

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) RefreshOverflowLabel();
        else Dispatcher.UIThread.Post(RefreshOverflowLabel);
    }

    private Rect AvailableArea(Size size)
    {
        const double gap = WorkspaceMetrics.ToastInset;
        double top = Math.Clamp(_headerBottom + gap, 0, size.Height);
        return new Rect(gap, top, Math.Max(0, size.Width - _rightInset - 2 * gap), Math.Max(0, size.Height - _bottomInset - top - gap));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Rect area = AvailableArea(availableSize);
        var stack = Children[0];
        stack.MinWidth = Math.Min(area.Width, _minimumWidth);
        stack.MaxWidth = Math.Min(area.Width, _maximumWidth);
        stack.Measure(area.Size);
        return default; // The overlay never requests space from the workspace row.
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Rect area = AvailableArea(finalSize);
        var stack = Children[0];
        double width = Math.Min(area.Width, stack.DesiredSize.Width);
        double height = Math.Min(area.Height, stack.DesiredSize.Height);
        double x = _position == ToastPosition.BottomCenter ? area.X + (area.Width - width) / 2 : area.Right - width;
        double y = _position == ToastPosition.TopRight ? area.Y : area.Bottom - height;
        stack.Arrange(new Rect(x, y, width, height));
        return finalSize;
    }
}
