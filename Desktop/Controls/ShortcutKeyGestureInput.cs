using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using MeowChan.Desktop.Commands;
using Ursa.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// Ursa 2.3.1 <see cref="KeyGestureInput"/> adapted to MeowChan's keycap rendering and platform formatting:
/// keeps Ursa's live modifier accumulation, clear button and placeholder states while projecting
/// <see cref="KeyGestureInput.Keys"/> through <see cref="ShortcutGesture.DisplayParts(KeyGesture, ShortcutPlatform)"/>
/// (Apple order and glyphs on macOS; localized key names elsewhere).
/// </summary>
internal sealed class ShortcutKeyGestureInput : KeyGestureInput
{
    private Button? _clearButton;
    private ShortcutPlatform _platform = EffectiveShortcutBindings.CurrentPlatform;
    private string? _clearButtonLabel;
    private bool _syncingKeys;

    protected override Type StyleKeyOverride => typeof(KeyGestureInput);

    internal ShortcutKeyGestureInput()
    {
        Classes.Add("workspace-shortcut-input");
        PropertyChanged += OnSelfPropertyChanged;
    }

    internal ShortcutPlatform Platform
    {
        get => _platform;
        set
        {
            if (_platform == value) return;
            _platform = value;
            RefreshKeys();
        }
    }

    internal string? ClearButtonLabel
    {
        get => _clearButtonLabel;
        set
        {
            _clearButtonLabel = value;
            ApplyClearButtonLabel();
        }
    }

    internal void RefreshKeys()
    {
        if (_syncingKeys) return;
        IReadOnlyList<string> expected = Gesture is { } gesture
            ? ShortcutGesture.DisplayParts(gesture, _platform)
            : Array.Empty<string>();
        if (Keys.SequenceEqual(expected, StringComparer.Ordinal)) return;
        _syncingKeys = true;
        try
        {
            SetValue(KeysProperty, expected);
        }
        finally
        {
            _syncingKeys = false;
        }
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (_clearButton != null) _clearButton.Click -= OnClearButtonClick;
        _clearButton = e.NameScope.Find<Button>("PART_ClearButton");
        if (_clearButton != null)
        {
            _clearButton.Click += OnClearButtonClick;
            ApplyClearButtonLabel();
        }
        RefreshKeys();
    }

    private void OnSelfPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == GestureProperty || e.Property == KeysProperty) RefreshKeys();
    }

    private void OnClearButtonClick(object? sender, RoutedEventArgs e) => Clear();

    private void ApplyClearButtonLabel()
    {
        if (_clearButton == null) return;
        AutomationProperties.SetName(_clearButton, _clearButtonLabel);
        ToolTip.SetTip(_clearButton, _clearButtonLabel);
    }
}
