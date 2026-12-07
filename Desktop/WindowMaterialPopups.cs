using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using static Avalonia.Controls.WindowTransparencyLevel;

namespace MeowChan.Desktop;

/// <summary>Applies material to native menu and flyout hosts while they are open.</summary>
internal sealed class WindowMaterialPopups : IDisposable
{
    private static readonly ConditionalWeakTable<Window, WindowMaterialPopups> Owners = new();
    private static bool _installed;
    private readonly Window _window;
    private readonly Action _changed;
    private readonly Dictionary<PopupRoot, PopupSurface> _open = [];

    internal WindowMaterialPopups(Window window, Action changed)
    {
        _window = window;
        _changed = changed;
        Owners.Add(window, this);
    }

    internal static void Install()
    {
        if (_installed) return;
        _installed = true;
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<PopupRoot>((root, _) => AttachToOwner(root));
        Control.LoadedEvent.AddClassHandler<PopupRoot>((root, _) => AttachToOwner(root));
    }

    private static void AttachToOwner(PopupRoot root)
    {
        TopLevel owner = root.ParentTopLevel;
        while (owner is PopupRoot parent) owner = parent.ParentTopLevel;
        if (owner is not Window window || !Owners.TryGetValue(window, out var popups)) return;
        if (root.Content is Control presenter && IsMaterialSurface(presenter, PopupEscape.OwningPopup(root)?.TemplatedParent))
            popups.Attach(root, presenter);
    }

    internal void AttachOpenPopups() => AttachOpenPopups(_window.OpenedPopups);

    private void AttachOpenPopups(IReadOnlyList<Popup> popups)
    {
        foreach (Popup popup in popups)
        {
            if (popup.Child is { } content && IsMaterialSurface(content, popup.TemplatedParent)
                && TopLevel.GetTopLevel(content) is PopupRoot root)
                Attach(root, content, notify: false);
            AttachOpenPopups(popup.OpenedPopups);
        }
    }

    // The Semi theme uses a border for selector drop-downs and submenu popups.
    // Other custom popup children can be media previews and keep their own background.
    internal static bool IsMaterialSurface(Control content, AvaloniaObject? templateOwner) =>
        content is FlyoutPresenter or MenuFlyoutPresenter or ContextMenu or ToolTip
        || content is Border && templateOwner is ComboBox or MenuItem;

    private void Attach(PopupRoot root, Control presenter, bool notify = true)
    {
        if (_open.ContainsKey(root)) return;
        _open.Add(root, new PopupSurface(root, presenter, _changed));
        root.Closed += OnClosed;
        if (notify) _changed();
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        if (sender is not PopupRoot root || !_open.Remove(root, out var popup)) return;
        root.Closed -= OnClosed;
        popup.Dispose();
        _changed();
    }

    internal bool HasOpenPopup => _open.Count != 0;

    internal WindowTransparencyLevel Refresh(IReadOnlyList<WindowTransparencyLevel> hints, IBrush? brush)
    {
        WindowTransparencyLevel level = None;
        foreach (PopupSurface popup in _open.Values)
        {
            WindowTransparencyLevel actual = popup.Refresh(hints, brush);
            if (actual != None) level = actual;
        }
        return level;
    }

    public void Dispose()
    {
        Owners.Remove(_window);
        foreach (var (root, popup) in _open)
        {
            root.Closed -= OnClosed;
            popup.Dispose();
        }
        _open.Clear();
    }

    private sealed class PopupSurface : IDisposable
    {
        private readonly PopupRoot _root;
        private readonly WindowMaterialSurface _surface;
        private readonly Action _changed;
        private IReadOnlyList<WindowTransparencyLevel>? _requested;
        private IDisposable? _hint;
        private IDisposable? _rootBackground;
        private IDisposable? _background;
        private IBrush? _brush;
        private bool _settingHint;

        internal PopupSurface(PopupRoot root, Control presenter, Action changed)
        {
            _root = root;
            _surface = new(WindowMaterialZones.Popups, presenter);
            _changed = changed;
            _root.PropertyChanged += OnPropertyChanged;
        }

        internal WindowTransparencyLevel Refresh(IReadOnlyList<WindowTransparencyLevel> hints, IBrush? brush)
        {
            if (_root.PlatformImpl == null) return None;
            if (brush == null)
            {
                RestoreBackground();
                SetHints(null);
                return None;
            }

            SetHints(hints);
            WindowTransparencyLevel level = WindowMaterialPolicy.EffectiveLevel(hints, _root.ActualTransparencyLevel);
            bool opaqueTint = ReferenceEquals(hints, WindowMaterialPolicy.Opaque);
            if (level == None && !opaqueTint) RestoreBackground();
            else if (!ReferenceEquals(_brush, brush))
            {
                RestoreBackground();
                _brush = brush;
                _background = _surface.Paint(brush);
                if (!opaqueTint)
                    _rootBackground = _root.SetValue(TemplatedControl.BackgroundProperty, Brushes.Transparent, BindingPriority.Animation);
            }
            return level;
        }

        private void SetHints(IReadOnlyList<WindowTransparencyLevel>? hints)
        {
            if (ReferenceEquals(_requested, hints)) return;
            _requested = hints;
            _settingHint = true;
            try
            {
                var old = _hint;
                _hint = hints == null ? null : _root.SetValue(TopLevel.TransparencyLevelHintProperty, hints, BindingPriority.Animation);
                old?.Dispose();
            }
            finally { _settingHint = false; }
        }

        private void RestoreBackground()
        {
            _background?.Dispose();
            _rootBackground?.Dispose();
            _background = null;
            _rootBackground = null;
            _brush = null;
        }

        private void OnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (!_settingHint && args.Property == TopLevel.ActualTransparencyLevelProperty)
                Dispatcher.UIThread.Post(_changed, DispatcherPriority.Send);
        }

        public void Dispose()
        {
            _root.PropertyChanged -= OnPropertyChanged;
            RestoreBackground();
            SetHints(null);
        }
    }
}
