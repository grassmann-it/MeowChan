using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Styling;

namespace MeowChan.Desktop;

/// <summary>Uses the compositor backdrop, with one tint wash on the shell root, not an app-rendered blur.</summary>
internal sealed class WindowMaterialPresentation : IDisposable
{
    private readonly Window _window;
    private readonly Panel _root;
    private readonly Border[] _chrome;
    private readonly Action _levelChanged;
    private readonly SolidColorBrush _tint = new();
    private readonly SolidColorBrush _opaqueFallback = new();
    private WindowMaterialPreferences _settings;
    private IReadOnlyList<WindowTransparencyLevel>? _hints;
    private List<IDisposable>? _overrides;
    private IDisposable? _platformFallback;

    internal WindowMaterialPresentation(Window window, Panel root, Action levelChanged, params Border[] chrome)
    {
        _window = window;
        _root = root;
        _chrome = chrome;
        _levelChanged = levelChanged;
    }

    internal void Update(WindowMaterialPreferences settings, bool hasVideo = false)
    {
        if (_window.PlatformImpl == null) return;
        if (settings.Mode == WindowMaterialMode.Off || hasVideo)
        {
            if (_hints == null) return;
            Stop();
            return;
        }

        bool first = _hints == null;
        var hints = WindowMaterialPolicy.Hints(settings.Mode, WindowMaterialPolicy.Platform, hasVideo: false);
        bool changeHint = !ReferenceEquals(_hints, hints);
        if (!first && !changeHint && settings == _settings) return;
        _settings = settings;
        _hints = hints;
        RefreshPalette();
        if (first)
        {
            _platformFallback = _window.SetValue(TopLevel.TransparencyBackgroundFallbackProperty, _opaqueFallback, BindingPriority.Animation);
            _window.PropertyChanged += OnWindowPropertyChanged;
            _window.ResourcesChanged += OnResourcesChanged;
        }
        if (changeHint) _window.TransparencyLevelHint = hints;
        RefreshSurfaces();
    }

    private void Stop()
    {
        _window.PropertyChanged -= OnWindowPropertyChanged;
        _window.ResourcesChanged -= OnResourcesChanged;
        _hints = null;
        RestoreOpaqueSurfaces();
        if (_window.PlatformImpl != null)
            _window.TransparencyLevelHint = WindowMaterialPolicy.Hints(WindowMaterialMode.Off, WindowMaterialPolicy.Platform, hasVideo: false);
        _platformFallback?.Dispose();
        _platformFallback = null;
    }

    public void Dispose() { if (_hints != null) Stop(); }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == TopLevel.ActualTransparencyLevelProperty)
        {
            RefreshSurfaces();
            _levelChanged();
        }
        else if (change.Property == TopLevel.ActualThemeVariantProperty) RefreshPalette();
    }

    private void OnResourcesChanged(object? sender, ResourcesChangedEventArgs e) => RefreshPalette();

    private void RefreshPalette()
    {
        Color background = ResolveColor("Workspace.Background", _window.ActualThemeVariant == ThemeVariant.Dark ? Colors.Black : Colors.White);
        _opaqueFallback.Color = background;
        _tint.Color = WindowMaterialPolicy.ShellTint(background, ResolveColor("Workspace.Accent", background), _settings);
    }

    private Color ResolveColor(string key, Color fallback) =>
        _window.TryFindResource(key, _window.ActualThemeVariant, out object? value) && value is ISolidColorBrush brush
            ? brush.Color : fallback;

    private void RefreshSurfaces()
    {
        if (!WindowMaterialPolicy.IsTranslucent(_window.ActualTransparencyLevel))
        {
            RestoreOpaqueSurfaces();
            return;
        }
        if (_overrides != null) return;
        // Disposable overrides preserve the original dynamic resource bindings. The chrome is
        // clear over the same root wash, so alpha isn't applied twice. Content cards stay opaque.
        List<IDisposable> overrides = _overrides = [];
        Keep(_window.SetValue(Window.BackgroundProperty, Brushes.Transparent, BindingPriority.Animation));
        Keep(_root.SetValue(Panel.BackgroundProperty, _tint, BindingPriority.Animation));
        foreach (Border border in _chrome)
            Keep(border.SetValue(Border.BackgroundProperty, Brushes.Transparent, BindingPriority.Animation));

        void Keep(IDisposable? value) { if (value != null) overrides.Add(value); }
    }

    private void RestoreOpaqueSurfaces()
    {
        if (_overrides == null) return;
        foreach (IDisposable value in _overrides) value.Dispose();
        _overrides = null;
    }
}
