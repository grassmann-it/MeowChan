using System;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.WorkViews;
using MeowChan.Interfaces;

namespace MeowChan;

public partial class MainWindow
{
    private bool _workspaceInitialized;
    private bool _updatingWorkspacePreferences;
    private bool _updatingWorkspaceLayout;
    private bool _workspaceInspectorVisible;
    private bool _normalWorkspaceInspectorVisible;
    private bool _workspaceNarrowInspectorVisible;
    private bool _normalWorkspaceNarrowInspectorVisible;
    private bool _workspaceNarrowLayout;
    private bool _workspaceInspectorOverlayStyle;
    private CoalescedUiUpdate? _workspaceRefresh;
    private string? _appliedWorkspaceMode;
    private double _workspaceInspectorWidth;
    private readonly BarebonesWindowGeometry _barebonesGeometry = new();

    private void InitializeWorkspace()
    {
        if (_workspaceInitialized) return;
        _workspaceInspectorWidth = _config.DownloadsInspectorDockWidth;
        _workspaceInitialized = true;
        _workspaceRefresh = new CoalescedUiUpdate(RefreshWorkspaceForSessionProgress);
