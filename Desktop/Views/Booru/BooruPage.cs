using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

/// <summary>
/// Main-page host of the complete workbench, without window chrome or a way back/close.
/// One page belongs to exactly one service bundle. The shell must dispose and replace it when
/// the session/profile composition changes, even if the replacement has the same provider id.
/// Temporary navigation/detachment is not the end of its lifetime.
/// </summary>
internal sealed class BooruPage : UserControl, IDisposable
{
    private readonly BooruWorkbenchView _view;
    private BooruTabPersistence? _tabPersistence;
    private bool _disposed;
    private Task? _pendingActivation;

    internal BooruPage(BooruWorkbenchServices services, IReadOnlyList<BooruWorkbenchServices>? sources = null,
        IReadOnlyList<SourceDescription>? switchedSources = null,
        IReadOnlyList<BooruDisabledSourceInfo>? installedSources = null,
        Func<BooruWorkbenchServices, BooruWatcherListModel>? watcherList = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        Name = "BooruPage";
        BooruWorkbenchModel model = new(services, sources, switchedSources, installedSources, watcherList);
        try
        {
            // Keep the view itself in the tree: focus, clipboard, clock and future media hooks
            // belong to it, not to three controls reparented out of the view.
            _view = new BooruWorkbenchView(model, ownsModel: true, buildLayout: BuildPageLayout, workspaceHeader: true);
        }
        catch
        {
            model.Dispose();
            throw;
        }
        Content = _view;
        KeyDown += OnKeyDown;
    }

    /// <summary>Reference identity, not provider equality, is the shell's reuse criterion.</summary>
    internal BooruWorkbenchServices Services => _view.Model.Services;
    /// <summary>The actual hosted view, for the existing gallery/media callback wiring.</summary>
    internal BooruWorkbenchView View => _view;
    internal BooruWorkbenchModel Model => _view.Model;
    internal bool HasSources(IReadOnlyList<BooruWorkbenchServices> sources) => Model.Sources.SequenceEqual(sources);

    internal Task SearchTabsReady { get; private set; } = Task.CompletedTask;

    internal Task RestoreSearchTabs(BooruSearchTabStore store, Config config)
    {
        _view.ApplyListProfile(config);
        _tabPersistence = new BooruTabPersistence(_view, store, config);
        return SearchTabsReady = _tabPersistence.RestoreAsync();
    }

    internal void FlushSearchTabs() => _tabPersistence?.Dispose();

    /// <summary>
    /// Explicit first-show hook. Delegates the view's once-only local watcher-list initialization;
    /// neither constructing nor showing this page submits a search or starts a watcher check.
    /// </summary>
    internal Task ActivateAsync()
    {
        if (!SearchTabsReady.IsCompleted) return _pendingActivation ??= ActivateAfterRestoreAsync();
        return _disposed ? Task.CompletedTask : _view.ActivateAsync();
    }

    private async Task ActivateAfterRestoreAsync()
    {
        await SearchTabsReady;
        if (!_disposed && IsEffectivelyVisible) await _view.ActivateAsync();
    }

    /// <summary>Shows an unsent query on the search tab; the user still has to press Search.</summary>
    internal void ShowQuery(string query)
    {
        if (!_disposed) _view.ShowQuery(query);
    }

    /// <summary>Applies the owning shell's work-view contract without replacing the workbench tree.</summary>
    internal void ApplyWorkView(WorkView view, bool viewChanged)
    {
        if (!_disposed) _view.ApplyWorkView(view, viewChanged);
    }

    internal void AddTagToSearch(string tag)
    {
        if (!_disposed) _view.AddTagToSearch(tag);
    }

    internal void FocusSearchInput()
    {
        if (!_disposed) _view.FocusSearchInput();
    }

    internal void ReleaseHiddenBitmaps()
    {
        if (!_disposed) _view.ReleaseHiddenBitmaps();
    }

    internal void RestoreVisibleBitmaps()
    {
        if (!_disposed) _view.RestoreVisibleBitmaps();
    }

    internal bool TryClearQuery() => !_disposed && _view.TryClearQuery();

    /// <summary>Drops derived local tag suggestion and hover caches while hidden in the tray.</summary>
    internal void ReleaseHiddenState()
    {
        if (!_disposed) _view.ReleaseHiddenState();
    }

    private static Control BuildPageLayout(Control header, Control body, Control footer)
    {
        Grid layout = new()
        {
            Name = "BooruPageLayout", RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            // The content ends 12 DIP above the page's edge (booru-design-final 3); the chrome rows start 4 DIP under its top.
            Margin = new Thickness(WorkspaceTokens.Space(12), WorkspaceTokens.Space(4), WorkspaceTokens.Space(12), WorkspaceTokens.Space(12))
        };
        Border heading = new()
        {
            Name = "BooruPageHeader", Child = header,
            Margin = new Thickness(0, 0, 0, WorkspaceTokens.Space(8))
        };
        ScrollViewer scroll = new()
        {
            Name = "BooruPageScroll", Content = body,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Border surface = new()
        {
            Name = "BooruPageBody", Child = scroll,
            Classes = { "workspace-section-flush" }
        };
        footer.Margin = new Thickness(0, WorkspaceTokens.Space(8), 0, 0);
        Border notes = new() { Name = "BooruPageNotes", Child = footer };
        layout.Children.Add(heading);
        Grid.SetRow(surface, 1); layout.Children.Add(surface);
        Grid.SetRow(notes, 2); layout.Children.Add(notes);
        return layout;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_disposed || !SearchTabsReady.IsCompleted || e.Handled || ShortcutService.IsCapturing || e.Key != Key.Escape
            || e.KeyModifiers != KeyModifiers.None || _view.IsModeDropDownOpen) return;
        // SearchBox normally consumes the first Escape. Do not clear a draft from elsewhere
        // on the page, and do not turn an empty query into navigation or a window close.
        if (SearchBox.OwnsEscape(e.Source) && TryClearQuery()) { e.Handled = true; return; }
        if (_view.TryCancelRemoval()) e.Handled = true;
    }

    internal void EndLifetime() => Dispose();

    /// <summary>Final shell teardown only; the owning view disposes its model and UI resources once.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        KeyDown -= OnKeyDown;
        _tabPersistence?.Dispose();
        _view.Dispose();
    }
}
