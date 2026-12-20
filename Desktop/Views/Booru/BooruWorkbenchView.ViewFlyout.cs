using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    private const string DetailsViewId = "booru.sidebar.toggle";
    private const string ViewResetId = "booru.view.reset";
    private readonly Button _viewOptionsButton = new() { Name = "BooruViewButton", Classes = { "bar-flat", "view-trigger" } };
    private readonly TextBlock _viewOptionsLabel = new();
    private ViewFlyout _booruView = null!;

    private void InitializeBooruView()
    {
        _booruView = new("BooruViewFlyout", ReadBooruView, ApplyBooruView, "view.allSettings",
            () => MediaSidebarSettings?.ShowAllSettings?.Invoke(nameof(Config.BooruGalleryDockOpen)));
        ViewFlyout.SetTrigger(_viewOptionsButton, _viewOptionsLabel);
        ViewFlyout.LocalizeTrigger(_viewOptionsButton, _viewOptionsLabel, "booru.view", "booru");
        _booruView.BindTrigger(_viewOptionsButton);
        _sidebarViewMenu = new ContextMenuHost(_viewToggle, ComposeViewOptions, resolveOrigin: () => _viewToggle);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled || ShortcutServiceCapturing() || CommandRouter.IsNativeInput(e.Source, e.Key)
                || !CommandRouter.IsRoutingContextActive(this, e.Source) || !IsCurrentSearchSurface()
                || !ShortcutService.Current.Matches(e, "booru.view", "booru")) return;
            e.Handled = true;
            if (_booruView.IsOpen) _booruView.Hide();
            else _booruView.Show(_viewOptionsButton);
        }, RoutingStrategies.Bubble);
    }

    private ViewFlyoutModel ReadBooruView()
    {
        bool gallery = _resultView == BooruResultView.Gallery;
        bool tiles = _resultView == BooruResultView.Grid || gallery && _galleryHitsDock.View == BooruGalleryDockView.Tiles;
        var size = gallery ? _galleryHitsDock.TileSize : _tileSize;
        var fit = gallery ? _galleryHitsDock.TileFit : _tileFit;
        var info = gallery ? _galleryHitsDock.TileInfo : _tileInfo;
        LayoutMenuModel dock = _sidebarDock!.Menu();
        string details = Texts.T("action.details");
        LayoutMenuRow Choice(string id, string label, bool active, string? hint = null) =>
            new(LayoutMenuRowKind.Choice, id, Texts.T(label)) { Checked = active, Hint = hint,
                AccessibleName = label.StartsWith("view.size.", StringComparison.Ordinal) ? hint : null };

        List<ViewGroup> groups =
        [
            new("view.show",
            [
                ViewRow.Switch(new(LayoutMenuRowKind.Toggle, DetailsViewId, details) { Checked = _mediaSidebarOpen })
            ]),
            new("view.arrange", [ViewFlyout.Placement(details, dock),
                ViewRow.Switch(MediaPageLayout.AutomaticWidthRow(ReadAutomaticMediaSidebarWidth?.Invoke() == true,
                    RestoreAutomaticMediaSidebarWidth != null && !_mediaSidebarLayoutLocked)),
                ViewRow.Switch(dock.Find(MediaLayoutMenu.LockId)!)])
        ];
        if (tiles)
        {
            groups.Add(new("view.tiles",
            [
                new(Texts.T("view.size"), ViewRowKind.Segment,
                [
                    Choice("booru.tiles.small", "view.size.small", size == MediaTileSize.Small, Texts.T("media.layout.size.small")),
                    Choice("booru.tiles.medium", "view.size.medium", size == MediaTileSize.Medium, Texts.T("media.layout.size.medium")),
                    Choice("booru.tiles.large", "view.size.large", size == MediaTileSize.Large, Texts.T("media.layout.size.large"))
                ]),
                new(Texts.T("booru.tiles.fit"), ViewRowKind.Segment,
                [
                    Choice("booru.tiles.fit.letterbox", "gallery.fit", fit == BooruTileFit.Letterbox, Texts.T("booru.tiles.fit.letterbox")),
                    Choice("booru.tiles.fit.crop", "view.crop", fit == BooruTileFit.Crop, Texts.T("booru.tiles.fit.crop"))
                ]),
                new(Texts.T("booru.tiles.info"), ViewRowKind.Segment,
                [
                    Choice("booru.tiles.info.always", "booru.tiles.info.always", info == BooruTileInfo.Always),
                    Choice("booru.tiles.info.hover", "view.hover", info == BooruTileInfo.Hover, Texts.T("booru.tiles.info.hover")),
                    Choice("booru.tiles.info.off", "booru.tiles.info.off", info == BooruTileInfo.Off)
                ])
            ]));
        }
        return new(groups, MediaLayoutMenu.ResetRow(_mediaSidebarLayoutLocked) with { Id = ViewResetId });
    }

    private ContextMenuBuilder? ComposeViewOptions()
    {
        if (!IsCurrentSearchSurface()) return null;
        SearchMenuTarget target = CaptureSearchMenuTarget();
        ViewFlyoutModel model = ReadBooruView();
        List<LayoutMenuRow> rows = [];
        foreach (ViewGroup group in model.Groups)
        {
            foreach (ViewRow row in group.Rows)
            {
                if (row.Kind == ViewRowKind.Segment)
                    rows.Add(new(LayoutMenuRowKind.Note, row.Options[0].Id + ".heading", row.Label));
                rows.AddRange(row.Options.Select(option => option with
                {
                    Group = row.Options[0].Id,
                    Label = option.Hint ?? option.Label
                }));
            }
            rows.Add(new(LayoutMenuRowKind.Separator, group.TitleKey, string.Empty));
        }
        rows.Add(ViewFlyout.MoreRow());
        return LayoutMenuBuilder.ToContextMenu(new(string.Empty, rows), row =>
        {
            if (!IsCurrentSearchMenuTarget(target)) return;
            if (row.Id == ViewFlyout.MoreId)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => _booruView.Show(_viewOptionsButton));
            else if (ReadBooruView().Find(row.Id) is { Enabled: true } current)
                ApplyBooruView(current);
        }, Texts.T("view.name"));
    }

    private void ApplyBooruView(LayoutMenuRow row)
    {
        if (!IsCurrentSearchSurface()) return;
        if (_resultView == BooruResultView.Gallery && row.Id.StartsWith("booru.tiles.", StringComparison.Ordinal))
        {
            if (_galleryHitsDock.View == BooruGalleryDockView.Tiles) ApplyGalleryTileOption(row.Id);
            return;
        }
        switch (row.Id)
        {
            case MediaPageLayout.AutoWidthKey:
                RestoreAutomaticMediaSidebarWidth?.Invoke();
                ApplyMediaSidebarSideColumns(_mediaSidebar.IsVisible);
                break;
            case DetailsViewId: SetMediaSidebarOpen(!_mediaSidebarOpen, returnFocus: false); break;
            case "booru.tiles.small": ChooseTileSize(MediaTileSize.Small); break;
            case "booru.tiles.medium": ChooseTileSize(MediaTileSize.Medium); break;
            case "booru.tiles.large": ChooseTileSize(MediaTileSize.Large); break;
            case "booru.tiles.fit.crop": ChooseTileFit(BooruTileFit.Crop); break;
            case "booru.tiles.fit.letterbox": ChooseTileFit(BooruTileFit.Letterbox); break;
            case "booru.tiles.info.always": ChooseTileInfo(BooruTileInfo.Always); break;
            case "booru.tiles.info.hover": ChooseTileInfo(BooruTileInfo.Hover); break;
            case "booru.tiles.info.off": ChooseTileInfo(BooruTileInfo.Off); break;
            case ViewResetId:
                SaveSidebarSection(info: null, expanded: false);
                SetMediaSidebarOpen(true, returnFocus: false);
                ApplyMediaSidebarPlacement(MediaSidebarPlacement.Auto);
                ApplyMediaSidebarDockHeight(Config.BooruMediaSidebarDockHeightDefault, manual: false);
                if (_resultView == BooruResultView.Gallery) ApplyGalleryTileOption(null);
                else
                {
                    ChooseTileSize(MediaTileSize.Medium);
                    ChooseTileFit(BooruTileFit.Crop);
                    ChooseTileInfo(BooruTileInfo.Hover);
                }
                break;
            default: _sidebarDock?.Apply(row); break;
        }
    }

    private void ApplyGalleryTileOption(string? option)
    {
        var size = option switch
        {
            "booru.tiles.small" => MediaTileSize.Small,
            "booru.tiles.medium" or null => MediaTileSize.Medium,
            "booru.tiles.large" => MediaTileSize.Large,
            _ => _galleryHitsDock.TileSize
        };
        var fit = option switch
        {
            "booru.tiles.fit.crop" or null => BooruTileFit.Crop,
            "booru.tiles.fit.letterbox" => BooruTileFit.Letterbox,
            _ => _galleryHitsDock.TileFit
        };
        var info = option switch
        {
            "booru.tiles.info.always" => BooruTileInfo.Always,
            "booru.tiles.info.hover" or null => BooruTileInfo.Hover,
            "booru.tiles.info.off" => BooruTileInfo.Off,
            _ => _galleryHitsDock.TileInfo
        };
        _galleryHitsDock.ConfigureTiles(size, fit, info);
        SaveGalleryDock(config =>
        {
            config.BooruGalleryTileSize = size.ToString();
            config.BooruGalleryTileFit = fit.ToString();
            config.BooruGalleryTileInfo = info.ToString();
        });
    }
}
