using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    private enum SpreadMode { Single, LeftToRight, RightToLeft }

    private sealed class SpreadChoiceButton : RadioButton
    {
        protected override Type StyleKeyOverride => typeof(ToggleButton);
    }

    private sealed class SpreadToggleButton : CheckBox
    {
        protected override Type StyleKeyOverride => typeof(ToggleButton);
    }

    private const double MinimumSpreadWidth = 600;
    private readonly Grid _spreadStage = new()
    {
        Name = "GallerySpread",
        ColumnDefinitions = new("*,*"),
        ColumnSpacing = WorkspaceMetrics.Space4,
        FlowDirection = FlowDirection.LeftToRight,
        IsHitTestVisible = false,
        IsVisible = false
    };
    private readonly Image _spreadCurrent = new() { Name = "GallerySpreadCurrent", Stretch = Stretch.Uniform };
    private readonly Image _spreadNeighbor = new() { Name = "GallerySpreadNeighbor", Stretch = Stretch.Uniform };
    private readonly LayoutTransformControl _spreadNeighborSlot = new();
    private readonly TextBlock _spreadMissing = new()
    {
        Name = "GallerySpreadMissing", TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        // Workspace.Overlay is white in Light theme, so keep readable theme foreground instead of white Media.PlaceholderText.
        [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.Text"),
        HorizontalAlignment = HorizontalAlignment.Center
    };
    private readonly Border _spreadMissingPlate = new()
    {
        Name = "GallerySpreadMissingPlate",
        Classes = { "workspace-overlay" },
        [!Border.PaddingProperty] = new DynamicResourceExtension("Workspace.Inset.Overlay"),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        MaxWidth = 320,
        Margin = new Thickness(WorkspaceMetrics.SectionInset),
        IsHitTestVisible = false,
        IsVisible = false
    };
    private readonly RadioButton _spreadSingle = new SpreadChoiceButton();
    private readonly RadioButton _spreadLtr = new SpreadChoiceButton();
    private readonly RadioButton _spreadRtl = new SpreadChoiceButton();
    private readonly CheckBox _spreadCover = new SpreadToggleButton();

    private SpreadMode _spreadMode;
    private bool _singleSpreadCover = true;
    private GalleryEntry? _spreadNeighborEntry;
    // The async load owns the source until the decoder has exited. The viewer can only cancel it.
    private Action? _cancelSpreadDecode;
    private Bitmap? _spreadBitmap;
    private bool _spreadNeighborUnavailable;
    private bool _galleryPreviousAvailable, _galleryNextAvailable, _galleryHasContinuation;
    private ThreadGalleryPositions? _spreadThreadPositions;
    private Func<int, int?>? SpreadSourcePosition =>
        _spreadThreadPositions is { Unavailable: > 0 } positions ? positions.NumberAt : null;

    private bool CanChooseSpread => !IsTagMode && _entry?.Kind == SavedMediaKind.Image && _filmstrip.CurrentIndex >= 0;
    private bool IsRtlReading => CanChooseSpread && _spreadMode == SpreadMode.RightToLeft;
    private bool ReverseDefaultReadingKeys => IsRtlReading
        && !HasAssignedReadingKey("gallery.previous") && !HasAssignedReadingKey("gallery.next");
    private bool CanPairPages => CanChooseSpread && _spreadMode != SpreadMode.Single && _viewport.Bounds.Width >= MinimumSpreadWidth
        && EffectiveFitMode == GalleryFitMode.Fit && !_manualZoom && _rotation == 0 && !_flipped && _gif == null && !_mediaFailed;

    private void InitializeSpreadMenu()
    {
        // The menu rows can be detached. Their selection must still belong to this viewer alone.
        string group = $"GalleryPageLayout-{Guid.NewGuid():N}";
        _spreadSingle.GroupName = _spreadLtr.GroupName = _spreadRtl.GroupName = group;
        AddSpreadChoice(_spreadSingle, "gallery.spread.single", SpreadMode.Single);
        AddSpreadChoice(_spreadLtr, "gallery.spread.ltr", SpreadMode.LeftToRight);
        AddSpreadChoice(_spreadRtl, "gallery.spread.rtl", SpreadMode.RightToLeft);
        AddOverflowItem(_spreadCover, "gallery.spread.cover", check: true, keepOpen: true, label: () => Texts.T("gallery.spread.cover"));
        _spreadCover.Click += (_, _) =>
        {
            _singleSpreadCover = _spreadCover.IsChecked == true;
            RefreshSpread();
        };
        RefreshSpreadMenu();
    }

    private void AddSpreadChoice(RadioButton button, string id, SpreadMode mode)
    {
        AddOverflowItem(button, id, keepOpen: true, label: () => Texts.T(id));
        button.Click += (_, _) =>
        {
            _spreadMode = mode;
            RefreshSpread();
        };
    }

    private void InitializeSpreadStage()
    {
        Control missingIcon = CommandBindings.TintedIcon("image", 24, "Workspace.EmptyStateIcon");
        missingIcon.HorizontalAlignment = HorizontalAlignment.Center;
        _spreadMissingPlate.Child = new StackPanel
        {
            Spacing = WorkspaceMetrics.Space8,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { missingIcon, _spreadMissing }
        };
        _spreadStage.Children.Add(_spreadCurrent);
        _spreadNeighborSlot.Child = _spreadNeighbor;
        _spreadStage.Children.Add(_spreadNeighborSlot);
        _spreadStage.Children.Add(_spreadMissingPlate);
        _viewport.Children.Add(_spreadStage);
    }

    private void RefreshSpreadMenu()
    {
        _spreadSingle.IsVisible = _spreadLtr.IsVisible = _spreadRtl.IsVisible = CanChooseSpread;
        _spreadSingle.IsChecked = _spreadMode == SpreadMode.Single;
        _spreadLtr.IsChecked = _spreadMode == SpreadMode.LeftToRight;
        _spreadRtl.IsChecked = _spreadMode == SpreadMode.RightToLeft;
        _spreadCover.IsVisible = CanChooseSpread && _spreadMode != SpreadMode.Single;
        _spreadCover.IsChecked = _singleSpreadCover;
        _spreadMissing.Text = Texts.T("gallery.spread.unavailable");
        PresentReadingDirection(_previous, "gallery.previous", "gallery.next");
        PresentReadingDirection(_next, "gallery.next", "gallery.previous");
    }

    private void RefreshSpread()
    {
        RefreshSpreadMenu();
        UpdateSpreadStage();
        UpdateSpreadNavigation();
        UpdateSlideshowAvailability();
    }

    private void UpdateSpreadNavigation()
    {
        _previous.IsEnabled = _galleryPreviousAvailable && SpreadTurnDelta(-1) != 0;
        _next.IsEnabled = _galleryNextAvailable && SpreadTurnDelta(1) != 0;
    }

    internal void UpdateSpreadStage()
    {
        if (_terminalRetirement || _viewerInteractionStopped || _sessionCancellation.IsCancellationRequested
            || !CanPairPages || _image.Source == null || _entry is not { } primary || AllowsMedia?.Invoke(primary) == false)
        {
            ClearSpread();
            return;
        }
        int current = _filmstrip.CurrentIndex;
        int? partner = GallerySpreadPlan.PartnerIndex(_slideshowEntries, current, _singleSpreadCover, SpreadSourcePosition);
        if (partner is not int index || _filmstrip.EntryAt(index) is not { } entry || AllowsMedia?.Invoke(entry) == false)
        {
            ClearSpread();
            return;
        }

        int currentColumn = (current < index) == IsRtlReading ? 1 : 0;
        Grid.SetColumn(_spreadCurrent, currentColumn);
        Grid.SetColumn(_spreadNeighborSlot, 1 - currentColumn);
        Grid.SetColumn(_spreadMissingPlate, 1 - currentColumn);
        _spreadCurrent.HorizontalAlignment = currentColumn == 0 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        _spreadNeighborSlot.HorizontalAlignment = currentColumn == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right;

        if (_spreadNeighborEntry != entry)
        {
            ClearSpread();
            _spreadNeighborEntry = entry;
            OpenActions.Start(() => LoadSpreadNeighborAsync(primary, entry), "gallery.spread");
        }
        PresentSpreadStage();
    }

    private async Task LoadSpreadNeighborAsync(GalleryEntry primary, GalleryEntry entry)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_sessionCancellation);
        Action cancel = request.Cancel;
        _cancelSpreadDecode = cancel;
        bool IsCurrent() => ReferenceEquals(_cancelSpreadDecode, cancel) && !request.IsCancellationRequested
            && AllowsMedia?.Invoke(primary) != false && AllowsMedia?.Invoke(entry) != false;
        try
        {
            int rotation = 0;
            if (FileMetadata is { } store && store.CanUse(entry))
            {
                try { rotation = await store.ReadRotationAsync(entry, request.Token); }
                catch (Exception error) when (IsSavedRotationStorageError(error)) { }
            }
            request.Token.ThrowIfCancellationRequested();
            Size available = GetFitViewport();
            double width = available.Width * DisplayScale / 2, height = available.Height * DisplayScale;
            GalleryDecodeRequest.Fit target = GalleryRotation.IsQuarterTurn(rotation) ? new(height, width) : new(width, height);
            (Bitmap bitmap, _) = await DecodeImageAsync(entry, target, request.Token);
            if (!IsCurrent())
            {
                GalleryImageCache.Shared.Release(bitmap);
                return;
            }
            _spreadNeighborSlot.LayoutTransform = rotation == 0 ? null : new RotateTransform(rotation);
            PreviewPixelBudget.Shared.TryShow(bitmap, PreviewOwner.GalleryMain, primary: true, direct: !GalleryImageCache.Shared.Owns(bitmap));
            _spreadBitmap = bitmap;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (IsCurrent())
            {
                _spreadNeighborUnavailable = true;
                Serilog.Log.Debug(error, "Could not decode gallery spread page {AssetId}", entry.Asset.AssetId);
            }
        }
        finally
        {
            if (ReferenceEquals(_cancelSpreadDecode, cancel))
            {
                _cancelSpreadDecode = null;
                PresentSpreadStage();
            }
        }
    }

    private void PresentSpreadStage()
    {
        bool show = _spreadBitmap != null || _spreadNeighborUnavailable;
        _spreadStage.IsVisible = show;
        if (show) Motion.CompositionMotion.ClearImageSwitch(_image, preserveOpacity: true);
        _image.Opacity = show ? 0 : 1;
        _spreadCurrent.Source = show ? _image.Source : null;
        _spreadNeighbor.Source = _spreadBitmap;
        _spreadMissingPlate.IsVisible = _spreadNeighborUnavailable;
    }

    private void ClearSpread()
    {
        Action? cancel = _cancelSpreadDecode;
        _cancelSpreadDecode = null;
        cancel?.Invoke();
        _spreadNeighborEntry = null;
        Bitmap? bitmap = _spreadBitmap;
        _spreadBitmap = null;
        _spreadNeighborUnavailable = false;
        PresentSpreadStage();
        if (bitmap != null)
        {
            PreviewPixelBudget.Shared.Withdraw(bitmap, PreviewOwner.GalleryMain, primary: true);
            GalleryImageCache.Shared.Release(bitmap);
        }
    }

    private int SpreadTurnDelta(int steps, bool allowContinuation = true)
    {
        if (!CanPairPages || steps == 0) return steps;
        int start = _filmstrip.CurrentIndex;
        int target = start;
        int direction = Math.Sign(steps);
        int end = _slideshowEntries.Count;
        var sourcePosition = SpreadSourcePosition;
        for (int step = steps; step != 0; step -= direction)
        {
            int move = GallerySpreadPlan.TurnDelta(_slideshowEntries, target, _singleSpreadCover, direction, sourcePosition);
            if (move == 0 || target + move == end && (!allowContinuation || !_galleryHasContinuation)) break;
            target += move;
            if (target == end) break;
        }
        return target - start;
    }

    private void PresentReadingDirection(Button button, string id, string oppositeId)
    {
        if (button.Content is Control icon)
            icon.RenderTransform = IsRtlReading ? new ScaleTransform(-1, 1) : null;

        string shortcutId = ReverseDefaultReadingKeys ? oppositeId : id;
        string tip = CommandBindings.Tooltip(shortcutId, visibleLabel: CommandCatalog.Label(id));
        ToolTip.SetTip(button, tip);
        Avalonia.Automation.AutomationProperties.SetHelpText(button, tip);
        Avalonia.Automation.AutomationProperties.SetAcceleratorKey(button, CommandCatalog.ShortcutDisplay(shortcutId) ?? string.Empty);
    }

    private static bool HasAssignedReadingKey(string id) =>
        ShortcutService.CurrentSection is { IsEditable: true } bindings && bindings.HasOverride(id);

    private int ReadingKeyDirection(KeyEventArgs e, int direction)
    {
        if (!ReverseDefaultReadingKeys || e.KeyModifiers != KeyModifiers.None ||
            e.Key != (direction < 0 ? Key.Left : Key.Right))
            return direction;
        return -direction;
    }
}
