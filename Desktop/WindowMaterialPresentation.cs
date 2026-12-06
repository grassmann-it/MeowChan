using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using static Avalonia.Controls.WindowTransparencyLevel;

namespace MeowChan.Desktop;

internal readonly record struct WindowMaterialState(WindowTransparencyLevel Level, WindowMaterialUnavailable Unavailable = default,
    WindowMaterialPause Pause = default, bool Fallback = false)
{
    internal static readonly WindowMaterialState Opaque = new(None);
}

/// <summary>Changes only the window backing and static shell surfaces, not the media viewport or its native overlay.</summary>
internal sealed class WindowMaterialPresentation(Window window, Grid root, Action levelChanged, params Border[] chrome) : IDisposable
{
    private WindowMaterialPreferences _settings;
    private WindowMaterialCapabilities _capabilities;
    private IReadOnlyList<WindowTransparencyLevel> _hints = WindowMaterialPolicy.Opaque;
    private DispatcherTimer? _timer;
    private bool _observing;
    private IPlatformSettings? _platformSettings;
    private SolidColorBrush? _tint;
    private List<IDisposable>? _surfaceOverrides;
    private List<Border>? _grain;
    private bool _tintWorkspace;
    private IDisposable? _workspaceMatte;
    private bool _settingHint;

    internal WindowMaterialState State { get; private set; } = WindowMaterialState.Opaque;
    internal Grid? Workspace { private get; init; }

    internal void Update(WindowMaterialPreferences settings, bool tintWorkspace = true)
    {
        if (window.PlatformImpl == null || (settings == _settings && tintWorkspace == _tintWorkspace)) return;
        if (tintWorkspace != _tintWorkspace) RemoveGrain();
        _tintWorkspace = tintWorkspace;
        if (settings.WantsBackdrop && (!_settings.WantsBackdrop || settings.Mode != _settings.Mode))
            _capabilities = WindowMaterialSystem.Capabilities();
        _settings = settings;
        WindowMaterialUnavailable unavailable = settings.WantsBackdrop ? _capabilities.Unavailable(settings.Mode) : default;
        if (!settings.WantsBackdrop || unavailable != WindowMaterialUnavailable.None)
        {
            Stop();
            Publish(new(None, unavailable));
            return;
        }

        if (!_observing)
        {
            _observing = true;
            window.PropertyChanged += OnWindowPropertyChanged;
            window.ResourcesChanged += OnResourcesChanged;
            _platformSettings = Application.Current?.PlatformSettings;
            if (_platformSettings != null) _platformSettings.ColorValuesChanged += OnColorValuesChanged;
            if (OperatingSystem.IsWindows()) WindowMaterialSystem.WindowsMonitor.Subscribe(RefreshVisibleEnvironment);
            else
            {
                _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
                _timer.Tick += OnTimerTick;
                if (window.IsVisible) _timer.Start();
            }
        }
        RefreshEnvironment();
        // The slider and grain can change while the compositor level remains the same.
        RefreshPalette();
    }

    private void RefreshEnvironment()
    {
        if (!_observing || window.PlatformImpl == null) return;
        WindowMaterialPause pause = window.WindowState == WindowState.FullScreen ? WindowMaterialPause.Fullscreen
            : WindowMaterialSystem.ReadEnvironment(_settings.DisableOnBatteryOrRdp).Pause(_settings, fullscreen: false);
        if (pause != WindowMaterialPause.None)
        {
            RestoreOpaqueSurfaces();
            SetHints(WindowMaterialPolicy.Opaque);
            Publish(new(None, Pause: pause));
            return;
        }
        SetHints(WindowMaterialPolicy.Hints(_settings.Mode, _capabilities));
        RefreshActual();
    }

    private void SetHints(IReadOnlyList<WindowTransparencyLevel> hints)
    {
        if (ReferenceEquals(hints, _hints)) return;
        _hints = hints;
        if (window.PlatformImpl == null) return;
        _settingHint = true;
        try { window.TransparencyLevelHint = hints; }
        finally { _settingHint = false; }
    }

    private void RefreshActual()
    {
        if (ReferenceEquals(_hints, WindowMaterialPolicy.Opaque)) return;
        var actual = WindowMaterialPolicy.EffectiveLevel(_hints, window.ActualTransparencyLevel);
        if (actual == None) RestoreOpaqueSurfaces();
        else if (_surfaceOverrides == null) RefreshPalette();
        Publish(new(actual, Fallback: actual != _hints[0]));
    }

    private void Publish(WindowMaterialState state)
    {
        if (State == state) return;
        State = state;
        levelChanged();
    }

    private void Stop()
    {
        if (!_observing) return;
        _observing = false;
        if (OperatingSystem.IsWindows()) WindowMaterialSystem.WindowsMonitor.Unsubscribe(RefreshVisibleEnvironment);
        if (_timer != null)
        {
            _timer.Stop();
            _timer.Tick -= OnTimerTick;
            _timer = null;
        }
        if (_platformSettings != null) _platformSettings.ColorValuesChanged -= OnColorValuesChanged;
        _platformSettings = null;
        window.PropertyChanged -= OnWindowPropertyChanged;
        window.ResourcesChanged -= OnResourcesChanged;
        RestoreOpaqueSurfaces();
        SetHints(WindowMaterialPolicy.Opaque);
    }

    public void Dispose() => Stop();

    private void OnTimerTick(object? sender, EventArgs e) => RefreshEnvironment();

    private void RefreshVisibleEnvironment()
    {
        if (window.IsVisible) RefreshEnvironment();
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == TopLevel.ActualTransparencyLevelProperty && !_settingHint) RefreshActual();
        else if (change.Property == Window.WindowStateProperty) RefreshEnvironment();
        else if (change.Property == TopLevel.ActualThemeVariantProperty) RefreshPalette();
        else if (change.Property == Visual.IsVisibleProperty)
        {
            if (window.IsVisible) { _timer?.Start(); RefreshEnvironment(); }
            else _timer?.Stop();
        }
    }

    private void OnColorValuesChanged(object? sender, PlatformColorValues e)
    {
        if (Dispatcher.UIThread.CheckAccess()) RefreshEnvironment();
        else Dispatcher.UIThread.Post(RefreshEnvironment);
    }

    private void OnResourcesChanged(object? sender, ResourcesChangedEventArgs e) => RefreshPalette();

    private void RefreshPalette()
    {
        if (WindowMaterialPolicy.EffectiveLevel(_hints, window.ActualTransparencyLevel) == None) return;
        bool dark = window.ActualThemeVariant == ThemeVariant.Dark;
        Color background = ResolveColor("Workspace.Background", dark ? Colors.Black : Colors.White);
        Color text = ResolveColor("Workspace.Text", dark ? Colors.White : Colors.Black);
        byte alpha = WindowMaterialPolicy.ContrastSafeAlpha(background, _settings, text,
            ResolveColor("Workspace.Muted", text), ResolveColor("Workspace.Accent", text));
        if (alpha == byte.MaxValue)
        {
            RestoreOpaqueSurfaces();
            return;
        }

        _tint ??= new SolidColorBrush();
        _tint.Color = Color.FromArgb(alpha, background.R, background.G, background.B);
        if (_surfaceOverrides == null)
        {
            // Disposable overrides restore the original dynamic resources, including
            // the different caption/nav brushes, not just an opaque version of the tint.
            List<IDisposable> overrides = _surfaceOverrides = [];
            Keep(window.SetValue(Window.BackgroundProperty, Brushes.Transparent, BindingPriority.Animation));
            Keep(root.SetValue(Panel.BackgroundProperty, _tint, BindingPriority.Animation));
            foreach (Border border in chrome)
                Keep(border.SetValue(Border.BackgroundProperty, Brushes.Transparent, BindingPriority.Animation));

            void Keep(IDisposable? value) { if (value != null) overrides.Add(value); }
        }
        if (_settings.Grain && _grain == null)
        {
            _grain = [];
            if (Workspace != null && !_tintWorkspace)
            {
                // Keep the tile out of the scrolling work area altogether.
                foreach (Border border in chrome)
                    AddGrain(Grid.GetRow(border), Grid.GetRowSpan(border), Grid.GetColumn(border), Grid.GetColumnSpan(border));
            }
            else AddGrain(0, Math.Max(1, root.RowDefinitions.Count), 0, Math.Max(1, root.ColumnDefinitions.Count));
        }
        else if (!_settings.Grain) RemoveGrain();

        if (Workspace != null && !_tintWorkspace)
        {
            _matte.Color = Color.FromRgb(background.R, background.G, background.B);
            _workspaceMatte ??= Workspace.SetValue(Panel.BackgroundProperty, _matte, BindingPriority.Animation);
        }
        else RemoveWorkspaceMatte();
    }

    private readonly SolidColorBrush _matte = new();

    private void AddGrain(int row, int rowSpan, int column, int columnSpan)
    {
        var tile = new Border { Background = GrainTile.Brush, IsHitTestVisible = false, ZIndex = -1 };
        Grid.SetRow(tile, row);
        Grid.SetRowSpan(tile, rowSpan);
        Grid.SetColumn(tile, column);
        Grid.SetColumnSpan(tile, columnSpan);
        _grain!.Add(tile);
        root.Children.Add(tile);
    }

    private Color ResolveColor(string key, Color fallback) =>
        window.TryFindResource(key, window.ActualThemeVariant, out object? value) && value is ISolidColorBrush brush
            ? brush.Color : fallback;

    private void RestoreOpaqueSurfaces()
    {
        RemoveGrain();
        RemoveWorkspaceMatte();
        if (_surfaceOverrides == null) return;
        foreach (IDisposable value in _surfaceOverrides) value.Dispose();
        _surfaceOverrides = null;
    }

    private void RemoveGrain()
    {
        if (_grain == null) return;
        foreach (Border tile in _grain) root.Children.Remove(tile);
        _grain = null;
    }

    private void RemoveWorkspaceMatte()
    {
        _workspaceMatte?.Dispose();
        _workspaceMatte = null;
    }

    private static class GrainTile
    {
        private const int Size = 128;
        // One immutable tile per process, allocated only on first use. No frame work.
        internal static readonly IBrush Brush = new ImageBrush(Create())
        {
            TileMode = TileMode.Tile, Stretch = Stretch.None, Opacity = WindowMaterialPolicy.GrainOpacity,
            DestinationRect = new RelativeRect(0, 0, Size, Size, RelativeUnit.Absolute),
        };

        private static WriteableBitmap Create()
        {
            var bitmap = new WriteableBitmap(new PixelSize(Size, Size), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            var pixels = new int[Size];
            var random = new Random(317);
            using var buffer = bitmap.Lock();
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++) pixels[x] = random.Next(2) == 0 ? unchecked((int)0xff000000) : -1;
                Marshal.Copy(pixels, 0, buffer.Address + y * buffer.RowBytes, Size);
            }
            return bitmap;
        }
    }
}
