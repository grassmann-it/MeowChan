using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using Ursa.Controls;

namespace MeowChan.Desktop;

/// <summary>Width-aware button layout for the Archive search results pager.</summary>
internal sealed class ArchivePagerPanel : Panel
{
    internal enum ButtonKind { Previous, Page, BackwardGap, ForwardGap, Next }
    internal readonly record struct PageButton(ButtonKind Kind, int Target);

    private const int MinimumPageButtons = 5;
    private const int MaximumPageButtons = 19;
    internal const double MaximumButtonWidth = 48;

    public static readonly StyledProperty<int?> CurrentPageProperty =
        AvaloniaProperty.Register<ArchivePagerPanel, int?>(nameof(CurrentPage));
    public static readonly StyledProperty<int> PageCountProperty =
        AvaloniaProperty.Register<ArchivePagerPanel, int>(nameof(PageCount));

    static ArchivePagerPanel() => AffectsMeasure<ArchivePagerPanel>(CurrentPageProperty, PageCountProperty);

    private readonly ArchivePagerButton _previous;
    private readonly ArchivePagerButton _next;
    private readonly ArchivePagerButton[] _pages = new ArchivePagerButton[MaximumPageButtons];
    private int _measuredPage;
    private int _measuredPageCount;
    private int _slots;
    private int _layoutRevision;

    public ArchivePagerPanel()
    {
        _previous = CreateButton(Pagination.PART_PreviousButton, "chevron-left");
        Children.Add(_previous);
        for (int i = 0; i < _pages.Length; i++)
        {
            _pages[i] = CreateButton();
            Children.Add(_pages[i]);
        }
        _next = CreateButton(Pagination.PART_NextButton, "chevron-right");
        Children.Add(_next);
    }

    public int? CurrentPage { get => GetValue(CurrentPageProperty); set => SetValue(CurrentPageProperty, value); }
    public int PageCount { get => GetValue(PageCountProperty); set => SetValue(PageCountProperty, value); }

    internal static int PageSlots(double width, int pageCount)
    {
        double minimumWidth = 28 + Math.Max(0, pageCount.ToString(CultureInfo.InvariantCulture).Length - 2) * 7;
        return (int)Math.Clamp(Math.Floor(width / minimumWidth) - 2, MinimumPageButtons, MaximumPageButtons);
    }

    internal static IReadOnlyList<PageButton> PageButtons(int current, int count, int slots)
    {
        List<PageButton> buttons = new(Math.Min(count, slots));
        if (count <= slots)
        {
            AddPages(1, count);
            return buttons;
        }

        int interior = slots - 4;
        int start = Math.Clamp(current - interior / 2, 3, count - interior - 1);
        int end = start + interior - 1;
        if (start == 3)
        {
            AddPages(1, slots - 2);
            AddGap(ButtonKind.ForwardGap, slots - 1, count - 1);
            AddPages(count, count);
        }
        else if (end == count - 2)
        {
            AddPages(1, 1);
            AddGap(ButtonKind.BackwardGap, 2, count - slots + 2);
            AddPages(count - slots + 3, count);
        }
        else
        {
            AddPages(1, 1);
            AddGap(ButtonKind.BackwardGap, 2, start - 1);
            AddPages(start, end);
            AddGap(ButtonKind.ForwardGap, end + 1, count - 1);
            AddPages(count, count);
        }
        return buttons;

        void AddPages(int first, int last)
        {
            for (int page = first; page <= last; page++) buttons.Add(new(ButtonKind.Page, page));
        }
        void AddGap(ButtonKind kind, int first, int last) =>
            buttons.Add(new(kind, Math.Clamp(current + (kind == ButtonKind.BackwardGap ? -5 : 5), first, last)));
    }

    private ArchivePagerButton CreateButton(string? name = null, string? icon = null)
    {
        // Page numbers are digits: the tnum class keeps every slot width honest for multi-digit counts.
        ArchivePagerButton button = new()
        {
            Name = name, Padding = new Thickness(WorkspaceMetrics.Space2), MinWidth = 0, IsVisible = false, Classes = { "tnum" }
        };
        if (icon is not null) button.Content = WorkspaceIcons.CreateChevron(icon, compact: true);
        button.Click += OnPageClick;
        return button;
    }

    private void OnPageClick(object? sender, RoutedEventArgs e)
    {
        if (sender is ArchivePagerButton { Slot.Target: > 0 } button && TemplatedParent is Pagination pagination)
            pagination.SetCurrentValue(Pagination.CurrentPageProperty, button.Slot.Target);
    }

    internal void RefreshButtonNames()
    {
        foreach (ArchivePagerButton button in Children.OfType<ArchivePagerButton>())
        {
            if (!button.IsVisible) continue;
            string label = button.Slot.Kind switch
            {
                ButtonKind.Previous => Texts.T("archive.previous"),
                ButtonKind.Next => Texts.T("archive.next"),
                ButtonKind.BackwardGap => Texts.T("archive.jumpBackward"),
                ButtonKind.ForwardGap => Texts.T("archive.jumpForward"),
                _ => Texts.T("archive.pageAction", button.Page, PageCount)
                    + (button.Page == CurrentPage ? " · " + Texts.T("archive.currentPage") : string.Empty)
            };
            AutomationProperties.SetName(button, label);
            ToolTip.SetTip(button, label);
        }
    }

    private void SetButtons(double width)
    {
        int current = CurrentPage ?? 1;
        int count = PageCount;
        int slots = PageSlots(width, count);
        if (current == _measuredPage && count == _measuredPageCount && slots == _slots) return;

        // The same physical slot may represent another page after resizing the pane.
        ArchivePagerButton? focused = current == _measuredPage && count == _measuredPageCount
            ? _pages.FirstOrDefault(button => button.IsFocused) : null;
        PageButton? focusSlot = focused?.Slot;
        _measuredPage = current;
        _measuredPageCount = count;
        _slots = slots;
        int revision = ++_layoutRevision;
        IReadOnlyList<PageButton> buttons = PageButtons(current, count, slots);
        _previous.Configure(new(ButtonKind.Previous, current - 1), current, visible: count > 1, enabled: current > 1);
        _next.Configure(new(ButtonKind.Next, current + 1), current, visible: count > 1, enabled: current < count);
        for (int i = 0; i < _pages.Length; i++)
            _pages[i].Configure(i < buttons.Count ? buttons[i] : default, current, visible: count > 1 && i < buttons.Count);
        RefreshButtonNames();
        if (focusSlot == null || focused?.Slot == focusSlot) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != _layoutRevision || !IsEffectivelyVisible || !IsEffectivelyEnabled
                || TopLevel.GetTopLevel(this) is not { } owner || owner is Window { IsActive: false }) return;
            IInputElement? now = owner.FocusManager?.GetFocusedElement();
            if (now != null && !ReferenceEquals(now, focused)) return;
            ArchivePagerButton? target = _pages.FirstOrDefault(button => button.IsVisible && button.Slot == focusSlot)
                ?? _pages.FirstOrDefault(button => button.IsVisible && button.Page == current);
            target?.Focus(NavigationMethod.Directional);
        }, DispatcherPriority.Loaded);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        SetButtons(availableSize.Width);
        var buttons = Children.Where(button => button.IsVisible).ToArray();
        if (buttons.Length == 0) return default;
        double width = Math.Min(MaximumButtonWidth, availableSize.Width / buttons.Length);
        double height = 0;
        foreach (Control button in buttons)
        {
            button.Measure(new Size(width, availableSize.Height));
            height = Math.Max(height, button.DesiredSize.Height);
        }
        return new Size(width * buttons.Length, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var buttons = Children.Where(button => button.IsVisible).ToArray();
        if (buttons.Length == 0) return finalSize;
        double width = Math.Min(MaximumButtonWidth, finalSize.Width / buttons.Length);
        double step = (finalSize.Width - width) / Math.Max(1, buttons.Length - 1);
        for (int i = 0; i < buttons.Length; i++)
            buttons[i].Arrange(new Rect(i * step, 0, width, finalSize.Height));
        return finalSize;
    }

    internal sealed class ArchivePagerButton : PaginationButton
    {
        protected override Type StyleKeyOverride => typeof(PaginationButton);
        internal PageButton Slot { get; private set; }
        private bool _enabled = true;

        public ArchivePagerButton()
        {
            MeowChan.Desktop.Theming.ThemeRuntime.FollowApplied(this, ApplyOpacity);
            AttachedToVisualTree += (_, _) => ApplyOpacity();
        }

        internal void Configure(PageButton slot, int current, bool visible, bool enabled = true)
        {
            Slot = slot;
            IsVisible = visible;
            IsEnabled = enabled;
            _enabled = enabled;
            ApplyOpacity();
            Page = slot.Kind == ButtonKind.Page ? slot.Target : 0;
            PseudoClasses.Set(PC_Left, slot.Kind == ButtonKind.BackwardGap);
            PseudoClasses.Set(PC_Right, slot.Kind == ButtonKind.ForwardGap);
            PseudoClasses.Set(PC_Selected, Page > 0 && Page == current);
        }

        private void ApplyOpacity()
        {
            // Keep disabled arrows readable (>= 3:1 icon contrast in Light/Dark, full contrast in High Contrast).
            bool highContrast = TopLevel.GetTopLevel(this)?.Classes.Contains("high-contrast") == true
                || MeowChan.Desktop.Effects.EffectsEnvironment.ReadHighContrast();
            Opacity = _enabled || highContrast ? 1 : 0.75;
        }
    }
}
