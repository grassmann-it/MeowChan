using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginSdk;
using Serilog;

namespace MeowChan.Desktop.Booru;

/// <summary>
/// Pure local presentation helpers for the Booru new-tab source grid (N1).
/// Never performs network I/O or touches profile files directly.
/// </summary>
internal static class BooruNewTabPresentation
{
    /// <summary>Short 1–2 character local monogram for a source tile; never loads remote favicons.</summary>
    internal static string SourceMonogram(string sourceId, string? providerName)
    {
        switch (sourceId)
        {
            case DanbooruPostReference.ProviderId: return "DB";
            case AIBooruSource.Id: return "AI";
            case "e621": return "e6";
            case "e926": return "e9";
            case "konachan": return "KO";
            case "yandere": return "YR";
            case "safebooruorg": return "SB";
            case "gelbooru": return "GB";
            case DerpibooruRules.SourceId: return "DP";
        }

        string label = string.IsNullOrWhiteSpace(providerName) ? sourceId : providerName.Trim();
        if (string.IsNullOrWhiteSpace(label)) return "?";
        string[] words = label.Split([' ', '-', '_', '.', '/', '(', ')'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 2)
        {
            string first = FirstElements(words[0], 1);
            string second = FirstElements(words[1], 1);
            return (first + second).ToUpper(CultureInfo.InvariantCulture);
        }
        return FirstElements(label, 2).ToUpper(CultureInfo.InvariantCulture);
    }

    private static string FirstElements(string text, int maximum)
    {
        StringInfo info = new(text);
        int take = Math.Min(maximum, info.LengthInTextElements);
        return take <= 0 ? string.Empty : info.SubstringByTextElements(0, take);
    }

    /// <summary>
    /// Orders enabled sources with pinned-tag scopes first while keeping the host's relative order within each group.
    /// </summary>
    internal static IReadOnlyList<BooruWorkbenchServices> OrderEnabledSources(
        IReadOnlyList<BooruWorkbenchServices> sources,
        IReadOnlySet<BooruSearchMemoryScope>? pinnedScopes)
    {
        if (sources.Count <= 1 || pinnedScopes is null || pinnedScopes.Count == 0)
            return sources;

        List<BooruWorkbenchServices> pinned = new(sources.Count);
        List<BooruWorkbenchServices> rest = new(sources.Count);
        foreach (BooruWorkbenchServices source in sources)
        {
            BooruSearchMemoryScope scope = new(source.Search.ProviderId, source.Search.InstanceId);
            if (pinnedScopes.Contains(scope)) pinned.Add(source);
            else rest.Add(source);
        }
        if (pinned.Count == 0 || rest.Count == 0) return sources;
        pinned.AddRange(rest);
        return pinned;
    }

    /// <summary>
    /// Arrow/Home/End navigation inside a responsive tile grid: Left/Right step across row edges without wrapping,
    /// Up/Down move to the closest column in the adjacent row, and Home/End jump to the first/last tile.
    /// </summary>
    internal static int GridNavigationTarget(IReadOnlyList<Control> items, int index, Key key, bool rightToLeft)
    {
        int count = items.Count;
        if (count <= 0 || index < 0 || index >= count) return -1;
        return key switch
        {
            Key.Left => Math.Clamp(index + (rightToLeft ? 1 : -1), 0, count - 1),
            Key.Right => Math.Clamp(index + (rightToLeft ? -1 : 1), 0, count - 1),
            Key.Up => BooruHitKeys.TargetRow(items, index, down: false),
            Key.Down => BooruHitKeys.TargetRow(items, index, down: true),
            Key.Home => 0,
            Key.End => count - 1,
            _ => -1
        };
    }
}

/// <summary>
/// Responsive equal-width tile grid for the new-tab source picker. Tiles in each row share the tallest row height
/// so multi-line translations wrap cleanly at every window width without horizontal overflow.
/// </summary>
internal sealed class BooruSourceTileGrid : Panel
{
    private const double MinTileWidth = 180;
    private const double MaxTileWidth = 240;
    private double[] _rowHeights = [];
    private int _measuredColumns = 1;

    private static double TileSpacing => WorkspaceMetrics.Space8;

    internal int MeasuredColumns => _measuredColumns;

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = Children.Count;
        if (count == 0)
        {
            _measuredColumns = 1;
            _rowHeights = [];
            return default;
        }

        double spacing = TileSpacing;
        double available = double.IsFinite(availableSize.Width) ? Math.Max(0, availableSize.Width) : count * MaxTileWidth + (count - 1) * spacing;
        int columns = Math.Max(1, Math.Min(count, (int)Math.Floor((available + spacing) / (MinTileWidth + spacing))));
        double tileWidth = Math.Min(MaxTileWidth, Math.Max(0, (available - (columns - 1) * spacing) / columns));
        int rows = (count - 1) / columns + 1;
        double[] rowHeights = new double[rows];

        for (int index = 0; index < count; index++)
        {
            Control child = Children[index];
            child.Measure(new Size(tileWidth, double.PositiveInfinity));
            int row = index / columns;
            if (child.DesiredSize.Height > rowHeights[row])
                rowHeights[row] = child.DesiredSize.Height;
        }

        _measuredColumns = columns;
        _rowHeights = rowHeights;

        double totalWidth = Math.Min(available, columns * tileWidth + (columns - 1) * spacing);
        double totalHeight = (rows - 1) * spacing;
        foreach (double height in rowHeights) totalHeight += height;
        return new Size(totalWidth, Math.Max(0, totalHeight));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int count = Children.Count;
        if (count == 0) return finalSize;

        double spacing = TileSpacing;
        double available = Math.Max(0, finalSize.Width);
        int columns = Math.Max(1, Math.Min(count, (int)Math.Floor((available + spacing) / (MinTileWidth + spacing))));
        double tileWidth = Math.Min(MaxTileWidth, Math.Max(0, (available - (columns - 1) * spacing) / columns));
        int rows = (count - 1) / columns + 1;
        double totalGridWidth = columns * tileWidth + (columns - 1) * spacing;
        double startX = Math.Max(0, (available - totalGridWidth) / 2);

        double[] heights = _measuredColumns == columns && _rowHeights.Length == rows ? _rowHeights : ComputeRowHeights(count, columns, rows);
        double top = 0;
        for (int row = 0; row < rows; row++)
        {
            double rowHeight = heights[row];
            for (int column = 0; column < columns; column++)
            {
                int index = row * columns + column;
                if (index >= count) break;
                double left = startX + column * (tileWidth + spacing);
                Children[index].Arrange(new Rect(left, top, tileWidth, rowHeight));
            }
            top += rowHeight + spacing;
        }

        return finalSize;
    }

    private double[] ComputeRowHeights(int count, int columns, int rows)
    {
        double[] heights = new double[rows];
        for (int index = 0; index < count; index++)
        {
            int row = index / columns;
            double desired = Children[index].DesiredSize.Height;
            if (desired > heights[row]) heights[row] = desired;
        }
        return heights;
    }
}

internal sealed partial class BooruWorkbenchView
{
    internal const string NewTabSourcesSectionName = "BooruNewTabSourcesSection";
    internal const string NewTabSourcesGridName = "BooruNewTabSourcesGrid";
    internal const string NewTabSourcePrefix = "BooruNewTabSource:";
    internal const string NewTabStartingSourcePrefix = "BooruNewTabStartingSource:";
    internal const string NewTabMemorySectionName = "BooruNewTabMemorySection";
    internal const string NewTabDisabledSectionName = "BooruNewTabDisabledSection";
    internal const string NewTabDisabledGridName = "BooruNewTabDisabledGrid";
    internal const string NewTabDisabledSourcePrefix = "BooruNewTabDisabledSource:";
    internal const string NewTabEnableSourcePrefix = "BooruNewTabEnableSource:";

    private readonly StackPanel _newTabContent = new()
    {
        Name = "BooruNewTabContent",
        Spacing = WorkspaceTokens.Space(16),
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly StackPanel _newTabSourcesSection = new()
    {
        Name = NewTabSourcesSectionName,
        Spacing = WorkspaceTokens.Space(8),
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly TextBlock _newTabSourcesHeading = new()
    {
        Classes = { "workspace-meta" },
        FontWeight = FontWeight.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap
    };
    private readonly BooruSourceTileGrid _newTabSourcesGrid = new()
    {
        Name = NewTabSourcesGridName,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly StackPanel _newTabMemorySection = new()
    {
        Name = NewTabMemorySectionName,
        Spacing = WorkspaceTokens.Space(8),
        HorizontalAlignment = HorizontalAlignment.Center,
        IsVisible = false
    };
    private readonly TextBlock _newTabMemoryHeading = new()
    {
        Classes = { "workspace-meta" },
        FontWeight = FontWeight.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap
    };
    private readonly StackPanel _newTabDisabledSection = new()
    {
        Name = NewTabDisabledSectionName,
        Spacing = WorkspaceTokens.Space(8),
        HorizontalAlignment = HorizontalAlignment.Stretch,
        IsVisible = false
    };
    private readonly TextBlock _newTabDisabledHeading = new()
    {
        Classes = { "workspace-meta" },
        FontWeight = FontWeight.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap
    };
    private readonly BooruSourceTileGrid _newTabDisabledGrid = new()
    {
        Name = NewTabDisabledGridName,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };

    private readonly List<(Button Button, BooruWorkbenchServices Source)> _newTabSourceButtons = new();
    private readonly List<(Border Card, BooruDisabledSourceInfo Info)> _newTabStartingCards = new();
    private readonly List<(Border Card, Button Enable, BooruDisabledSourceInfo Info)> _newTabDisabledCards = new();
    private readonly HashSet<BooruSearchMemoryScope> _newTabPinnedScopes = new();
    private BooruSearchMemoryStore? _newTabPinnedStore;
    private long _newTabPinnedRevision;
    private bool _newTabPinnedLoaded;
    private string? _newTabSourcesBuildKey;

    private Func<string?, SourceDescription?, SourceWordingMaturity?>? _resolveSourceMaturity;

    /// <summary>Optional host callback returning audited maturity wording (Beta/Experimental/Stable) without I/O.</summary>
    internal Func<string?, SourceDescription?, SourceWordingMaturity?>? ResolveSourceMaturity
    {
        get => _resolveSourceMaturity;
        set
        {
            _resolveSourceMaturity = value;
            _newTabSourcesBuildKey = null;
            if (!_closed && _newTabState.IsVisible) RenderNewTabSources(_model.Search.View);
        }
    }

    internal IReadOnlyList<string> NewTabEnabledSourceIdsForTests =>
        _newTabSourceButtons.Select(item => item.Source.Search.ProviderId).ToArray();

    internal IReadOnlyList<string> NewTabStartingSourceIdsForTests =>
        _newTabStartingCards.Select(item => item.Info.Source.SourceId).ToArray();

    internal IReadOnlyList<string> NewTabDisabledSourceIdsForTests =>
        _newTabDisabledCards.Select(item => item.Info.Source.SourceId).ToArray();

    private Control BuildNewTabContent()
    {
        InstallNewTabStyles();
        AutomationProperties.SetAutomationId(_newTabSourcesSection, NewTabSourcesSectionName);
        AutomationProperties.SetAutomationId(_newTabSourcesGrid, NewTabSourcesGridName);
        AutomationProperties.SetAutomationId(_newTabMemorySection, NewTabMemorySectionName);
        AutomationProperties.SetAutomationId(_newTabDisabledSection, NewTabDisabledSectionName);
        AutomationProperties.SetAutomationId(_newTabDisabledGrid, NewTabDisabledGridName);
        AutomationProperties.SetHeadingLevel(_newTabSourcesHeading, 2);
        AutomationProperties.SetHeadingLevel(_newTabMemoryHeading, 2);
        AutomationProperties.SetHeadingLevel(_newTabDisabledHeading, 2);

        _newTabSourcesSection.Children.AddRange([_newTabSourcesHeading, _newTabSourcesGrid]);
        _newTabMemorySection.Children.AddRange([_newTabMemoryHeading, _newTabChips]);
        _newTabDisabledSection.Children.AddRange([_newTabDisabledHeading, _newTabDisabledGrid]);
        _newTabContent.Children.AddRange([_newTabSourcesSection, _newTabMemorySection, _newTabDisabledSection]);
        return _newTabContent;
    }

    private void InstallNewTabStyles()
    {
        _newTabContent.Styles.Add(new Style(selector => selector.OfType<Button>().Class("booru-source-tile"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, new DynamicResourceExtension("Workspace.Card")),
                new Setter(TemplatedControl.BorderBrushProperty, new DynamicResourceExtension("Workspace.CardEdge")),
                new Setter(TemplatedControl.CornerRadiusProperty, new DynamicResourceExtension("Workspace.Shape.Radius.Card")),
                new Setter(TemplatedControl.PaddingProperty, new DynamicResourceExtension("Workspace.Inset.Card")),
                new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Top),
                new Setter(Control.FocusAdornerProperty, new DynamicResourceExtension("Workspace.FocusAdorner"))
            }
        });
        _newTabContent.Styles.Add(new Style(selector => selector.OfType<Button>().Class("booru-source-tile").Class("selected"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, new DynamicResourceExtension("Workspace.AccentSurface")),
                new Setter(TemplatedControl.BorderBrushProperty, new DynamicResourceExtension("Workspace.Accent"))
            }
        });
        _newTabContent.Styles.Add(new Style(selector =>
            selector.OfType<Button>().Class("booru-source-tile").Class("selected")
                .Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, new DynamicResourceExtension("Workspace.AccentSurface")),
                new Setter(ContentPresenter.BorderBrushProperty, new DynamicResourceExtension("Workspace.Accent"))
            }
        });
        _newTabContent.Styles.Add(new Style(selector =>
            selector.OfType<Button>().Class("booru-source-tile").Class("selected").Class(":pointerover")
                .Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, new DynamicResourceExtension("Workspace.AccentSurface")),
                new Setter(ContentPresenter.BorderBrushProperty, new DynamicResourceExtension("Workspace.Accent"))
            }
        });
        _newTabContent.Styles.Add(new Style(selector => selector.OfType<Border>().Class("booru-source-monogram"))
        {
            Setters =
            {
                new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Workspace.Raised")),
                new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("Workspace.CardEdge")),
                new Setter(Border.CornerRadiusProperty, new DynamicResourceExtension("Workspace.Shape.Radius.Control"))
            }
        });
        _newTabContent.Styles.Add(new Style(selector =>
            selector.OfType<Button>().Class("booru-source-tile").Class("selected")
                .Descendant().OfType<Border>().Class("booru-source-monogram"))
        {
            Setters =
            {
                new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Workspace.Accent")),
                new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("Workspace.Accent"))
            }
        });
        _newTabContent.Styles.Add(new Style(selector =>
            selector.OfType<Button>().Class("booru-source-tile").Class("selected")
                .Descendant().OfType<Border>().Class("booru-source-monogram")
                .Descendant().OfType<TextBlock>())
        {
            Setters =
            {
                new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("Workspace.OnAccent"))
            }
        });
    }

    private void InvalidateNewTabSearchMemory(bool refreshPinnedSources = false)
    {
        _newTabChipScope = null;
        if (refreshPinnedSources) _newTabPinnedLoaded = false;
    }

    private void RefreshNewTabPinnedSources()
    {
        if (_searchMemory is not { } store || _model.Sources.Count <= 1)
        {
            if (_newTabPinnedScopes.Count > 0)
            {
                _newTabPinnedScopes.Clear();
                _newTabSourcesBuildKey = null;
            }
            _newTabPinnedStore = _searchMemory;
            _newTabPinnedLoaded = true;
            return;
        }
        if (_newTabPinnedLoaded && ReferenceEquals(_newTabPinnedStore, store)) return;
        _newTabPinnedStore = store;
        _newTabPinnedLoaded = true;
        long revision = ++_newTabPinnedRevision;
        BooruSearchMemoryScope[] scopes = _model.Sources
            .Select(source => new BooruSearchMemoryScope(source.Search.ProviderId, source.Search.InstanceId))
            .Distinct()
            .ToArray();
        OpenActions.Start(async () =>
        {
            HashSet<BooruSearchMemoryScope> pinned = new();
            try
            {
                foreach (BooruSearchMemoryScope scope in scopes)
                {
                    string[] entries = await store.ReadAsync(scope, pins: true);
                    if (entries.Length > 0) pinned.Add(scope);
                }
            }
            catch (Exception error) when (BooruSearchMemoryStore.IsStoreError(error))
            {
                Log.Warning("Could not read pinned Booru source scopes for the new tab");
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (_closed || revision != _newTabPinnedRevision) return;
                if (_newTabPinnedScopes.SetEquals(pinned)) return;
                _newTabPinnedScopes.Clear();
                foreach (BooruSearchMemoryScope scope in pinned) _newTabPinnedScopes.Add(scope);
                _newTabSourcesBuildKey = null;
                if (_newTabState.IsVisible) RenderNewTabSources(_model.Search.View);
            });
        }, "booru.newTab.pinnedSources");
    }

    private void RenderNewTabSources(BooruSearchView view)
    {
        RefreshNewTabPinnedSources();

        IReadOnlyList<BooruWorkbenchServices> enabled = BooruNewTabPresentation.OrderEnabledSources(_model.Sources, _newTabPinnedScopes);
        IReadOnlyList<BooruDisabledSourceInfo> starting = _model.StartingSources;
        IReadOnlyList<BooruDisabledSourceInfo> disabled = _model.DisabledSources;

        string sourcesHeading = Texts.T("booru.empty.newTab.sources");
        _newTabSourcesHeading.Text = sourcesHeading;
        AutomationProperties.SetName(_newTabSourcesGrid, sourcesHeading);
        _newTabSourcesSection.IsVisible = enabled.Count > 0 || starting.Count > 0;

        string memoryHeading = Texts.T(SearchMemoryIsPrivate ? "booru.searchMemory.pins" : "booru.empty.newTab.recentAndSaved");
        _newTabMemoryHeading.Text = memoryHeading;
        AutomationProperties.SetName(_newTabChips, memoryHeading);

        string disabledHeading = Texts.T("booru.empty.newTab.disabledSources");
        _newTabDisabledHeading.Text = disabledHeading;
        AutomationProperties.SetName(_newTabDisabledGrid, disabledHeading);
        _newTabDisabledSection.IsVisible = disabled.Count > 0;

        string buildKey = string.Join('\n',
            Texts.Language,
            string.Join('|', enabled.Select(item => item.Search.ProviderId + "\0" + item.Search.InstanceId + "\0" + item.Search.ProviderName
                + "\0" + ResolveEffectiveMaturity(item.PluginId, item.Source))),
            string.Join('|', starting.Select(item => item.Source.SourceId + "\0" + item.Source.Name + "\0" + item.RequiresAccount
                + "\0" + ResolveEffectiveMaturity(item.PluginId, item.Source))),
            string.Join('|', disabled.Select(item => item.Source.SourceId + "\0" + item.Source.Name + "\0" + item.RequiresAccount
                + "\0" + ResolveEffectiveMaturity(item.PluginId, item.Source))));

        if (!string.Equals(_newTabSourcesBuildKey, buildKey, StringComparison.Ordinal))
        {
            _newTabSourcesBuildKey = buildKey;
            RebuildNewTabSourceGrids(enabled, starting, disabled);
        }

        UpdateNewTabSourceStates(view);
    }

    private void RebuildNewTabSourceGrids(IReadOnlyList<BooruWorkbenchServices> enabled,
        IReadOnlyList<BooruDisabledSourceInfo> starting, IReadOnlyList<BooruDisabledSourceInfo> disabled)
    {
        _newTabSourcesGrid.Children.Clear();
        _newTabSourceButtons.Clear();
        _newTabStartingCards.Clear();
        int totalSources = enabled.Count + starting.Count;
        for (int index = 0; index < enabled.Count; index++)
        {
            BooruWorkbenchServices source = enabled[index];
            Button tile = BuildEnabledSourceTile(source);
            AutomationProperties.SetPositionInSet(tile, index + 1);
            AutomationProperties.SetSizeOfSet(tile, totalSources);
            _newTabSourcesGrid.Children.Add(tile);
            _newTabSourceButtons.Add((tile, source));
        }
        for (int index = 0; index < starting.Count; index++)
        {
            BooruDisabledSourceInfo info = starting[index];
            Border card = BuildStartingSourceTile(info);
            AutomationProperties.SetPositionInSet(card, enabled.Count + index + 1);
            AutomationProperties.SetSizeOfSet(card, totalSources);
            _newTabSourcesGrid.Children.Add(card);
            _newTabStartingCards.Add((card, info));
        }

        _newTabDisabledGrid.Children.Clear();
        _newTabDisabledCards.Clear();
        for (int index = 0; index < disabled.Count; index++)
        {
            BooruDisabledSourceInfo info = disabled[index];
            (Border card, Button enable) = BuildDisabledSourceTile(info);
            AutomationProperties.SetPositionInSet(card, index + 1);
            AutomationProperties.SetSizeOfSet(card, disabled.Count);
            _newTabDisabledGrid.Children.Add(card);
            _newTabDisabledCards.Add((card, enable, info));
        }
    }

    private void UpdateNewTabSourceStates(BooruSearchView view)
    {
        string selectedNote = Texts.T("booru.empty.newTab.sourceSelected");
        foreach ((Button button, BooruWorkbenchServices source) in _newTabSourceButtons)
        {
            bool active = source.Search.ProviderId == view.ProviderId && source.Search.InstanceId == view.InstanceId;
            button.Classes.Set("selected", active);
            string accessibleName = BuildEnabledSourceAccessibleName(source, active ? selectedNote : null);
            AutomationProperties.SetName(button, accessibleName);
        }

        string enableLabel = Texts.T(_enablingDisabledSource ? "booru.disabledSource.enabling" : "booru.disabledSource.enable");
        bool canEnable = !_enablingDisabledSource && EnableDisabledSource is not null;
        foreach ((_, Button enable, BooruDisabledSourceInfo info) in _newTabDisabledCards)
        {
            enable.Content = enableLabel;
            enable.IsEnabled = canEnable;
            AutomationProperties.SetName(enable, Texts.T("booru.disabledSource.enableNamed", info.Source.Name));
            ToolTip.SetTip(enable, Texts.T("booru.disabledSource.enableTip", info.Source.Name));
        }
    }

    private Button BuildEnabledSourceTile(BooruWorkbenchServices source)
    {
        string name = EnabledSourceTileName(source);
        string shortInfo = EnabledSourceShortInfo(source);
        WrapPanel badges = BuildSourceBadges(source.PluginId, source.Source, requiresAccount: false);

        Border monogram = BuildSourceMonogram(source.Search.ProviderId, source.Search.ProviderName);
        StackPanel copy = new()
        {
            Spacing = WorkspaceMetrics.Space2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = source.Search.ProviderName,
                    Classes = { "card-title" },
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis
                },
                new TextBlock
                {
                    Text = shortInfo,
                    Classes = { "workspace-meta" },
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };
        if (badges.Children.Count > 0) copy.Children.Add(badges);

        Grid layout = new()
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = WorkspaceTokens.Space(12),
            Children = { monogram, copy }
        };
        Grid.SetColumn(copy, 1);

        Button tile = new()
        {
            Name = name,
            Classes = { "booru-source-tile" },
            Content = layout
        };
        AutomationProperties.SetAutomationId(tile, name);
        string hint = Texts.T("booru.empty.newTab.sourceHint", source.Search.ProviderName);
        AutomationProperties.SetHelpText(tile, hint);
        ToolTip.SetTip(tile, BuildEnabledSourceTooltip(source, shortInfo, hint));
        tile.Click += (_, _) => SelectEnabledSourceFromNewTab(source);
        tile.KeyDown += (_, e) => OnSourceGridKeyDown(_newTabSourcesGrid, tile, e);
        return tile;
    }

    private Grid BuildInactiveSourceHeader(BooruDisabledSourceInfo info, string stateText)
    {
        WrapPanel badges = BuildSourceBadges(info.PluginId, info.Source, info.RequiresAccount);
        Border monogram = BuildSourceMonogram(info.Source.SourceId, info.Source.Name);
        StackPanel copy = new()
        {
            Spacing = WorkspaceMetrics.Space2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = info.Source.Name,
                    Classes = { "card-title" },
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis
                },
                new TextBlock
                {
                    Text = stateText,
                    Classes = { "workspace-meta" },
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };
        if (badges.Children.Count > 0) copy.Children.Add(badges);

        Grid header = new()
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = WorkspaceTokens.Space(12),
            Children = { monogram, copy }
        };
        Grid.SetColumn(copy, 1);
        return header;
    }

    private Border BuildStartingSourceTile(BooruDisabledSourceInfo info)
    {
        string cardName = NewTabStartingSourcePrefix + info.Source.SourceId;
        string state = Texts.T("booru.startingSource.state");
        string tip = Texts.T("booru.startingSource.banner", info.Source.Name);
        Border card = new()
        {
            Name = cardName, Opacity = 0.75, Focusable = true, IsTabStop = true,
            Classes = { "workspace-card", "workspace-card-focusable", "booru-source-tile-starting" },
            Child = BuildInactiveSourceHeader(info, state)
        };
        AutomationProperties.SetAutomationId(card, cardName);
        AutomationProperties.SetControlTypeOverride(card, AutomationControlType.ListItem);
        AutomationProperties.SetName(card, BuildInactiveSourceAccessibleName(info, state));
        AutomationProperties.SetHelpText(card, tip);
        ToolTip.SetTip(card, tip);
        card.KeyDown += (_, e) =>
        {
            if (!_closed && !e.Handled && !ShortcutServiceCapturing() && e.KeyModifiers == KeyModifiers.None && ReferenceEquals(e.Source, card))
                OnSourceGridKeyDown(_newTabSourcesGrid, card, e);
        };
        return card;
    }

    private (Border Card, Button Enable) BuildDisabledSourceTile(BooruDisabledSourceInfo info)
    {
        string cardName = NewTabDisabledSourcePrefix + info.Source.SourceId;
        string enableName = NewTabEnableSourcePrefix + info.Source.SourceId;
        Grid header = BuildInactiveSourceHeader(info, Texts.T("plugins.state.disabled"));

        Button enable = new()
        {
            Name = enableName,
            Classes = { "subtle" },
            HorizontalAlignment = HorizontalAlignment.Left
        };
        AutomationProperties.SetAutomationId(enable, enableName);
        CommandBindings.EnsureIconBeforeText(enable, "check");
        enable.Click += (_, e) =>
        {
            e.Handled = true;
            EnableDisabledSourceFromNewTab(info);
        };

        StackPanel body = new()
        {
            Spacing = WorkspaceTokens.Space(8),
            Children = { header, enable }
        };

        Border card = new()
        {
            Name = cardName,
            Classes = { "workspace-card", "workspace-card-focusable", "booru-source-tile-disabled" },
            Focusable = true,
            IsTabStop = true,
            Child = body
        };
        AutomationProperties.SetAutomationId(card, cardName);
        AutomationProperties.SetControlTypeOverride(card, AutomationControlType.ListItem);
        string cardLabel = BuildDisabledSourceAccessibleName(info);
        AutomationProperties.SetName(card, cardLabel);
        string help = info.RequiresAccount
            ? Texts.T("booru.disabledSource.enableTip", info.Source.Name) + " " + Texts.T("booru.disabledSource.accountSeparate")
            : Texts.T("booru.disabledSource.enableTip", info.Source.Name);
        AutomationProperties.SetHelpText(card, help);
        ToolTip.SetTip(card, help);
        card.KeyDown += (_, e) =>
        {
            if (_closed || e.Handled || ShortcutServiceCapturing()) return;
            if (ItemActivation.IsPrimaryKey(e) && !ItemActivation.IsOwnedByInteractivePart(e.Source, card))
            {
                e.Handled = true;
                EnableDisabledSourceFromNewTab(info);
                return;
            }
            if (ReferenceEquals(e.Source, card)) OnSourceGridKeyDown(_newTabDisabledGrid, card, e);
        };
        return (card, enable);
    }

    private static Border BuildSourceMonogram(string sourceId, string providerName)
    {
        TextBlock initials = new()
        {
            Text = BooruNewTabPresentation.SourceMonogram(sourceId, providerName),
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAccessibilityView(initials, AccessibilityView.Raw);
        Border badge = new()
        {
            Classes = { "booru-source-monogram" },
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left,
            [!WidthProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl),
            [!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl),
            Child = initials
        };
        AutomationProperties.SetAccessibilityView(badge, AccessibilityView.Raw);
        return badge;
    }

    private WrapPanel BuildSourceBadges(string? pluginId, SourceDescription? source, bool requiresAccount)
    {
        WrapPanel badges = new()
        {
            ItemSpacing = WorkspaceMetrics.Space4,
            LineSpacing = WorkspaceMetrics.Space4,
            Margin = new Thickness(0, WorkspaceMetrics.Space4, 0, 0)
        };

        SourceWordingMaturity maturity = ResolveEffectiveMaturity(pluginId, source);
        if (maturity is SourceWordingMaturity.Beta or SourceWordingMaturity.Experimental)
        {
            Border chip = WorkspaceChips.CreateBadge("BooruSourceMaturityBadge", SourceWording.MaturityText(maturity), compact: true);
            WorkspaceChips.SetTone(chip, ChipTone.Experimental);
            badges.Children.Add(chip);
        }

        BooruAccountAccess accountAccess = requiresAccount
            ? BooruAccountAccess.Required
            : source?.Account?.Access ?? BooruAccountAccess.None;
        if (accountAccess is BooruAccountAccess.Required or BooruAccountAccess.Optional)
        {
            string accountText = Texts.T(accountAccess == BooruAccountAccess.Required
                ? "booru.empty.newTab.accountRequired"
                : "booru.empty.newTab.accountOptional");
            Border chip = WorkspaceChips.CreateBadge("BooruSourceAccountBadge", accountText, compact: true);
            WorkspaceChips.SetTone(chip, ChipTone.Neutral);
            badges.Children.Add(chip);
        }

        return badges;
    }

    private SourceWordingMaturity ResolveEffectiveMaturity(string? pluginId, SourceDescription? source)
    {
        if (ResolveSourceMaturity?.Invoke(pluginId, source) is { } resolved) return resolved;
        return source?.Maturity == SourceMaturity.Experimental
            ? SourceWordingMaturity.Experimental
            : SourceWordingMaturity.Unclassified;
    }

    private static string EnabledSourceTileName(BooruWorkbenchServices source) =>
        source.Search.InstanceId == BooruPostKey.DefaultInstance
            ? NewTabSourcePrefix + source.Search.ProviderId
            : NewTabSourcePrefix + source.Search.ProviderId + ":" + source.Search.InstanceId;

    private static string EnabledSourceShortInfo(BooruWorkbenchServices source)
    {
        string action = Texts.T("booru.empty.newTab.searchTags");
        return source.Search.InstanceId == BooruPostKey.DefaultInstance
            ? action
            : action + " · " + source.Search.InstanceId;
    }

    private string BuildEnabledSourceAccessibleName(BooruWorkbenchServices source, string? selectedNote)
    {
        List<string> parts = [source.Search.ProviderName, EnabledSourceShortInfo(source)];
        SourceWordingMaturity maturity = ResolveEffectiveMaturity(source.PluginId, source.Source);
        if (maturity is SourceWordingMaturity.Beta or SourceWordingMaturity.Experimental)
            parts.Add(SourceWording.MaturityText(maturity));
        if (source.Source?.Account?.Access == BooruAccountAccess.Required)
            parts.Add(Texts.T("booru.empty.newTab.accountRequired"));
        else if (source.Source?.Account?.Access == BooruAccountAccess.Optional)
            parts.Add(Texts.T("booru.empty.newTab.accountOptional"));
        if (!string.IsNullOrEmpty(selectedNote))
            parts.Add(selectedNote);
        return string.Join(" · ", parts);
    }

    private string BuildEnabledSourceTooltip(BooruWorkbenchServices source, string shortInfo, string hint)
    {
        List<string> lines = [source.Search.ProviderName + " · " + shortInfo, hint];
        if (source.Source?.Account?.Access == BooruAccountAccess.Required)
            lines.Add(Texts.T("booru.empty.newTab.accountRequired"));
        else if (source.Source?.Account?.Access == BooruAccountAccess.Optional)
            lines.Add(Texts.T("booru.empty.newTab.accountOptional"));
        return string.Join(Environment.NewLine, lines);
    }

    private string BuildDisabledSourceAccessibleName(BooruDisabledSourceInfo info) =>
        BuildInactiveSourceAccessibleName(info, Texts.T("plugins.state.disabled"));

    private string BuildInactiveSourceAccessibleName(BooruDisabledSourceInfo info, string stateText)
    {
        List<string> parts = [info.Source.Name, stateText];
        SourceWordingMaturity maturity = ResolveEffectiveMaturity(info.PluginId, info.Source);
        if (maturity is SourceWordingMaturity.Beta or SourceWordingMaturity.Experimental)
            parts.Add(SourceWording.MaturityText(maturity));
        BooruAccountAccess access = info.RequiresAccount
            ? BooruAccountAccess.Required
            : info.Source.Account?.Access ?? BooruAccountAccess.None;
        if (access == BooruAccountAccess.Required)
            parts.Add(Texts.T("booru.empty.newTab.accountRequired"));
        else if (access == BooruAccountAccess.Optional)
            parts.Add(Texts.T("booru.empty.newTab.accountOptional"));
        return string.Join(" · ", parts);
    }

    private void SelectEnabledSourceFromNewTab(BooruWorkbenchServices source)
    {
        if (_closed || !IsCurrentSearchSurface()) return;
        DismissSearchPopups();
        DismissResultViewer();
        ReleaseGallery();
        _cursorPostId = null;
        _selectedResults.Clear();
        _autoSubmitOnEnableTabId = null;
        SearchTabs.SelectSource(source.Search.ProviderId, source.Search.InstanceId);
        FocusSearchInput();
        QueueSearchInputFocus(SearchTabs.ActiveId);
    }

    private void EnableDisabledSourceFromNewTab(BooruDisabledSourceInfo disabled)
    {
        if (_closed || _enablingDisabledSource || !IsCurrentSearchSurface()) return;
        DismissSearchPopups();
        DismissResultViewer();
        ReleaseGallery();
        _cursorPostId = null;
        _selectedResults.Clear();
        _autoSubmitOnEnableTabId = null;
        SearchTabs.SelectDisabledSource(disabled.Source);
        if (EnableDisabledSource is not null)
            OpenActions.Start(() => EnableDisabledSourceInTabAsync(disabled), "booru.disabled-source.enable");
    }

    private void OnSourceGridKeyDown(Panel grid, Control current, KeyEventArgs e)
    {
        if (_closed || e.Handled || ShortcutServiceCapturing() || e.KeyModifiers != KeyModifiers.None) return;
        int index = grid.Children.IndexOf(current);
        int target = BooruNewTabPresentation.GridNavigationTarget(grid.Children, index, e.Key,
            grid.FlowDirection == FlowDirection.RightToLeft);
        if (target < 0) return;
        e.Handled = true;
        if (target == index) return;
        Control next = grid.Children[target];
        next.BringIntoView();
        next.Focus(NavigationMethod.Directional);
    }

    private void UpdateNewTabMemoryVisibility()
    {
        bool hasChips = _newTabChips.Children.Count > 0;
        _newTabChips.IsVisible = hasChips;
        _newTabMemorySection.IsVisible = hasChips;
    }
}
