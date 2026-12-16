using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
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
    private bool _presentationHidden;
    private long _ordinaryBudget = Config.ToastPopupMiBDefault * 1048576L;

    internal const int OrdinaryNoticeLimit = 32;
    internal const int OverflowPageSize = 12;
    private int _overflowPage;
    internal event Action? StackVisibilityChanged;
    internal Func<Action, TimeSpan, IDisposable> ScheduleExpiry { get; set; } =
        (action, delay) => DispatcherTimer.RunOnce(action, delay);

    private sealed class Notice(string title, string message, SessionFeedback? entry, NotificationType type,
        Func<FeedbackToastContent> create, bool essential, bool persistent, Func<bool>? isStillValid,
        Func<(string Title, string Message)>? getText, Action<FeedbackToastContent?>? onClose)
    {
        internal string Title => Content?.Title ?? _getText?.Invoke().Title ?? title;
        internal string Message => Content?.Message ?? _getText?.Invoke().Message ?? message;
        private readonly Func<(string Title, string Message)>? _getText = getText;
        internal readonly SessionFeedback? Entry = entry;
        internal readonly NotificationType Type = type;
        internal readonly Func<FeedbackToastContent> Create = create;
        internal readonly bool Essential = essential;
        internal readonly bool Persistent = persistent;
        internal readonly Func<bool>? IsStillValid = isStillValid;
        internal readonly Action<FeedbackToastContent?>? OnClose = onClose;
        internal bool SuspendedForGallery;
        internal NotificationCard? Card;
        internal FeedbackToastContent? Content;
        internal bool RetainContent;
        internal IDisposable? Expiry;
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
        MenuFlyoutContent.PopulateOnOpening(_overflowMenu, PopulateOverflow);
        _overflowMenu.Closed += (_, _) => { _overflowPage = 0; _overflowMenu.Items.Clear(); };
        AttachedToVisualTree += (_, _) => Texts.Changed += OnLanguageChanged;
        DetachedFromVisualTree += (_, _) => { Texts.Changed -= OnLanguageChanged; CloseAll(); };
    }

    internal bool HasNotices => _active.Count != 0;

    internal void Configure(Config config)
    {
        long budget = config.ToastPopupMiB * 1048576L;
        if ((_position, _limit, _minimumWidth, _maximumWidth, _ordinaryBudget) ==
            (config.ToastPosition, config.ToastVisibleCount, config.ToastMinimumWidth, config.ToastMaximumWidth, budget)) return;
        _position = config.ToastPosition;
        _limit = config.ToastVisibleCount;
        _minimumWidth = config.ToastMinimumWidth;
        _maximumWidth = config.ToastMaximumWidth;
        _ordinaryBudget = budget;
        TrimOrdinary();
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

    // A caller-owned transient can close its offer by identity even while it is in overflow.
    internal void Show(FeedbackToastContent content, NotificationType type, TimeSpan? duration, Action? onClose = null,
        bool essential = false, bool persistent = false, Func<bool>? isStillValid = null)
        => Show(new(content.Title, content.Message, content.Entry, type, () => content, essential, persistent, isStillValid,
            null, _ => onClose?.Invoke()) { Content = content, RetainContent = true }, duration);

    internal void Show(string title, string message, SessionFeedback? entry, NotificationType type, TimeSpan? duration,
        Func<FeedbackToastContent> create, Action<FeedbackToastContent?>? onClose = null, bool essential = false,
        bool persistent = false, Func<bool>? isStillValid = null, Func<(string Title, string Message)>? getText = null) =>
        Show(new(title, message, entry, type, create, essential, persistent, isStillValid, getText, onClose), duration);

    private void Show(Notice notice, TimeSpan? duration)
    {
        if (notice.Entry is { } entry && _active.Any(other => other.Entry is { } shown
            && SessionFeedbackStore.SameOccurrence(shown, entry))) return;

        _active.Add(notice);
        if (duration is { } lifetime && lifetime > TimeSpan.Zero)
            notice.Expiry = ScheduleExpiry(() => Remove(notice), lifetime);
        if (!notice.Essential && !notice.Persistent) TrimOrdinary();
        RefreshStack();
        if (_position != ToastPosition.TopRight)
            Dispatcher.UIThread.Post(() => { if (_position != ToastPosition.TopRight) _scroll.ScrollToEnd(); }, DispatcherPriority.Loaded);
    }

    internal static long EstimatedBytes(string title, string message) => 1024L + (title.Length + (long)message.Length) * 2;

    private void TrimOrdinary()
    {
        int count = 0;
        long bytes = 0;
        foreach (Notice notice in _active)
        {
            if (notice.Essential || notice.Persistent) continue;
            count++;
            bytes += EstimatedBytes(notice.Title, notice.Message);
        }
        // Diagnostics retains the occurrence. Keep focused content and an invoked action alive.
        while (count > OrdinaryNoticeLimit || bytes > _ordinaryBudget)
        {
            Notice? oldest = _active.Find(other => !other.Essential && !other.Persistent && !ReferenceEquals(other, _selected)
                && other.Card?.IsKeyboardFocusWithin != true && other.Content?.ActionInProgress != true);
            if (oldest == null) break;
            bytes -= EstimatedBytes(oldest.Title, oldest.Message);
            count--;
            Remove(oldest, refresh: false);
        }
    }

    internal void SuspendForGallery()
    {
        _overflowMenu.Hide();
        foreach (Notice notice in _active.ToArray())
        {
            if (notice.Essential || notice.Persistent)
            {
                notice.SuspendedForGallery = true;
                if (ReferenceEquals(_selected, notice)) _selected = null;
                DetachCard(notice);
            }
            else Remove(notice, refresh: false);
        }
        RefreshStack();
    }

    internal void ResumeAfterGallery()
    {
        bool changed = false;
        foreach (Notice notice in _active.ToArray())
        {
            if (!notice.SuspendedForGallery) continue;
            if (notice.IsStillValid != null && !notice.IsStillValid())
            {
                Remove(notice, refresh: false);
                changed = true;
            }
            else
            {
                notice.SuspendedForGallery = false;
                changed = true;
            }
        }
        if (changed) RefreshStack();
    }

    internal void SetPresentationHidden(bool hidden)
    {
        if (_presentationHidden == hidden) return;
        _presentationHidden = hidden;
        if (hidden) _overflowMenu.Hide();
        RefreshStack();
    }

    internal void Close(FeedbackToastContent content)
    {
        if (_active.Find(notice => ReferenceEquals(notice.Content, content)) is { } notice) Remove(notice);
    }

    internal void CloseOccurrence(SessionFeedback entry) =>
        CloseMatching(notice => notice.Entry is { } shown && SessionFeedbackStore.SameOccurrence(shown, entry));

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
        notice.OnClose?.Invoke(notice.Content);
        notice.Content?.Retire();
        DetachCard(notice);
        if (refresh) RefreshStack();
    }

    private NotificationCard MaterializeCard(Notice notice)
    {
        if (notice.Card is { } existing) return existing;
        var card = new NotificationCard
        {
            Content = notice.Content ??= notice.Create(), NotificationType = notice.Type, Margin = default, MinWidth = 0,
            [!ThemeProperty] = new DynamicResourceExtension("Workspace.ToastCard")
        };
        card.PropertyChanged += (_, args) =>
        {
            if (args.Property == NotificationCard.IsClosingProperty && card.IsClosing && ReferenceEquals(notice.Card, card))
                Remove(notice);
        };
        return notice.Card = card;
    }

    private void DetachCard(Notice notice)
    {
        if (notice.Card is not { } card) return;
        notice.Card = null;
        _cards.Children.Remove(card);
        card.Content = null;
        if (notice.RetainContent || notice.Content?.ActionInProgress == true) return;
        notice.Content?.Retire();
        notice.Content = null;
    }

    private void RefreshStack()
    {
        Notice[] eligible = _presentationHidden ? [] : _active.Where(notice => !notice.SuspendedForGallery).ToArray();
        Notice[] visible = eligible.AsEnumerable().Reverse()
            .OrderByDescending(notice => ReferenceEquals(notice, _selected))
            .ThenByDescending(notice => notice.Card?.IsKeyboardFocusWithin == true)
            .ThenByDescending(notice => notice.Essential)
            .ThenByDescending(notice => notice.Persistent)
            .Take(_limit).ToArray();
        if (_position != ToastPosition.TopRight) Array.Reverse(visible);
        foreach (Notice notice in _active)
            if (notice.Card != null && !visible.Contains(notice)) DetachCard(notice);
        for (int i = 0; i < visible.Length; i++)
        {
            NotificationCard card = MaterializeCard(visible[i]);
            int current = _cards.Children.IndexOf(card);
            if (current < 0) _cards.Children.Insert(i, card);
            else if (current != i) _cards.Children.Move(current, i);
        }
        int hiddenCount = eligible.Length - _cards.Children.Count;
        _overflow.IsVisible = !_presentationHidden && hiddenCount > 0;
        if (!_overflow.IsVisible) _overflowMenu.Hide();
        RefreshOverflowLabel(hiddenCount);
        bool show = !_presentationHidden && eligible.Length > 0;
        if (IsVisible == show) return;
        IsVisible = show;
        StackVisibilityChanged?.Invoke();
    }

    private void PopulateOverflow()
    {
        _overflowMenu.Items.Clear();
        var hidden = _active.AsEnumerable().Reverse().Where(notice => !notice.SuspendedForGallery && notice.Card == null)
            .OrderByDescending(notice => notice.Essential)
            .ThenByDescending(notice => notice.Persistent);
        int hiddenCount = _active.Count(notice => !notice.SuspendedForGallery) - _cards.Children.Count;
        _overflowPage = Math.Clamp(_overflowPage, 0, Math.Max(0, hiddenCount - 1) / OverflowPageSize);
        if (_overflowPage > 0) AddOverflowPageLink(-1, "command.pagination.previous");
        foreach (Notice notice in hidden.Skip(_overflowPage * OverflowPageSize).Take(OverflowPageSize))
        {
            string label = FeedbackToastContent.AccessibleName(notice.Title, notice.Message);
            MenuItem item = new()
            {
                Header = new TextBlock { Text = label, MaxWidth = _maximumWidth, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis },
                Icon = Commands.CommandBindings.NamedIcon("message-square"),
                Command = new Commands.DelegateCommand(() =>
                {
                    if (!_active.Contains(notice)) return;
                    _selected = notice;
                    RefreshStack();
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (notice.Card != null) notice.Content?.DismissButton.Focus();
                    }, DispatcherPriority.Loaded);
                })
            };
            AutomationProperties.SetName(item, label);
            _overflowMenu.Items.Add(item);
        }
        if ((_overflowPage + 1) * OverflowPageSize < hiddenCount) AddOverflowPageLink(1, "command.pagination.next");
    }

    private void AddOverflowPageLink(int direction, string label)
    {
        _overflowMenu.Items.Add(new MenuItem
        {
            Header = Texts.T(label),
            Icon = Commands.CommandBindings.NamedIcon(direction < 0 ? "chevron-left" : "chevron-right"),
            Command = new Commands.DelegateCommand(() =>
            {
                int next = _overflowPage + direction;
                _overflowMenu.Hide();
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_overflow.IsEffectivelyVisible) return;
                    _overflowPage = next;
                    _overflowMenu.ShowAt(_overflow);
                }, DispatcherPriority.Loaded);
            })
        });
    }

    private void RefreshOverflowLabel(int? hiddenCount = null) =>
        _overflow.Content = Texts.T("toast.overflow", hiddenCount ?? (_active.Count(notice => !notice.SuspendedForGallery) - _cards.Children.Count));

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) RefreshLanguage();
        else Dispatcher.UIThread.Post(RefreshLanguage);
    }

    private void RefreshLanguage()
    {
        int count = _active.Count;
        foreach (Notice notice in _active) notice.Content?.RefreshText();
        TrimOrdinary();
        if (_active.Count != count) RefreshStack();
        else RefreshOverflowLabel();
        if (_overflowMenu.IsOpen) PopulateOverflow();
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
