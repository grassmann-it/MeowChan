using System;
using System.Collections.Generic;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls.Docking;

/// <summary>Header grip and placement menu for an adaptive media sidebar.</summary>
internal sealed class AdaptivePanelDock
{
    private readonly PanelDockDrag _drag;
    private readonly Control _header;
    private readonly Control _handle = CommandBindings.IconFromKey("columns", deferMask: true);
    private readonly Control _lockIndicator;
    private readonly Func<MediaPanelPlacementRoom> _room;
    private readonly Func<(MediaSidebarPlacement Placement, MediaPanelSide Side)> _read;
    private readonly Action<MediaSidebarPlacement, MediaPanelSide> _place;
    private readonly Func<bool> _locked;
    private readonly Action<bool> _setLocked;
    private readonly bool _includeLeft;
    private Cursor? _cursor;
    private bool? _wasLocked;

    internal AdaptivePanelDock(Control panel, Control header, Func<Panel?> overlayHost, Func<bool> ready,
        Func<MediaPanelPlacementRoom> room, Func<(MediaSidebarPlacement, MediaPanelSide)> read,
        Action<MediaSidebarPlacement, MediaPanelSide> place, Func<bool> locked, Action<bool> setLocked,
        Func<string> title, bool includeLeft, string namePrefix)
    {
        _header = header;
        _room = room;
        _read = read;
        _place = place;
        _locked = locked;
        _setLocked = setLocked;
        _includeLeft = includeLeft;
        _lockIndicator = PanelDockDrag.CreateLockIndicator(namePrefix + "Lock");
        _handle.IsHitTestVisible = false;
        _handle[!TextElement.ForegroundProperty] = new DynamicResourceExtension("Workspace.Muted");
        Grip = new Border
        {
            Name = namePrefix + "Grip", Background = Brushes.Transparent,
            Width = WorkspaceMetrics.Space24, Height = WorkspaceMetrics.Space24,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new Panel { Children = { _handle, _lockIndicator } }
        };
        AutomationProperties.SetAutomationId(Grip, Grip.Name);
        _drag = new PanelDockDrag(header, panel, overlayHost, () => ready() && !locked(), room,
            id => Apply(MediaLayoutMenu.RowIdForCommand(id)!), includeLeft, namePrefix,
            () => ready() && locked(), title);
        Grip.AttachedToVisualTree += (_, _) =>
        {
            Texts.Changed += OnLanguageChanged;
            RefreshGrip();
        };
        Grip.DetachedFromVisualTree += (_, _) => Texts.Changed -= OnLanguageChanged;
        RefreshGrip();
    }

    internal Border Grip { get; }

    internal bool TryCancel() => _drag.TryCancel();
    internal void ReleaseOverlay() => _drag.ReleaseOverlay();

    internal void RefreshGrip()
    {
        bool locked = _locked();
        if (_wasLocked != locked) _drag.Cancel();
        _wasLocked = locked;
        _lockIndicator.IsVisible = locked;
        _handle.IsVisible = !locked;
        _header.Cursor = !locked && _header.IsAttachedToVisualTree() ? _cursor ??= new Cursor(StandardCursorType.Hand) : null;
        string hint = Texts.T(locked ? "media.layout.lockedDrag" : "media.layout.panelDrag.hint");
        ToolTip.SetTip(Grip, hint);
        AutomationProperties.SetName(Grip, hint);
        PanelDockDrag.LocalizeLockIndicator(_lockIndicator);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) RefreshGrip();
        else Dispatcher.UIThread.Post(RefreshGrip);
    }

    internal LayoutMenuModel Menu()
    {
        var (placement, side) = _read();
        var room = _room();
        bool locked = _locked();
        List<LayoutMenuRow> rows = [];
        foreach (LayoutMenuRow row in MediaLayoutMenu.PlacementRows(placement, side,
            id => DisabledReason(id, room, locked), _includeLeft))
            rows.Add(row with { CommandId = null });
        rows.Add(new(LayoutMenuRowKind.Separator, "media.layout.dock.separator", string.Empty));
        rows.Add(MediaLayoutMenu.LockRow(locked));
        return new(string.Empty, rows);
    }

    internal void Apply(LayoutMenuRow row) => Apply(row.Id);

    private void Apply(string rowId)
    {
        bool locked = _locked();
        if (rowId == MediaLayoutMenu.LockId)
        {
            _setLocked(!locked);
            return;
        }
        if (DisabledReason(rowId, _room(), locked) != null) return;

        var (_, side) = _read();
        switch (rowId)
        {
            case MediaLayoutMenu.PanelSideLeftId when _includeLeft:
                _place(MediaSidebarPlacement.Right, MediaPanelSide.Left);
                break;
            case MediaLayoutMenu.PanelSideRightId:
                _place(MediaSidebarPlacement.Right, MediaPanelSide.Right);
                break;
            case MediaLayoutMenu.PanelPlacementBottomId:
                _place(MediaSidebarPlacement.Bottom, side);
                break;
            case MediaLayoutMenu.PanelPlacementAutoId:
                _place(MediaSidebarPlacement.Auto, side);
                break;
        }
    }

    private static string? DisabledReason(string rowId, MediaPanelPlacementRoom room, bool locked) =>
        locked ? Texts.T("media.layout.lockedReason") : MediaLayoutMenu.PlacementRoomDisabledReason(rowId, room);
}
