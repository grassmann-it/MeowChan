using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Effects;

namespace MeowChan.Desktop;

internal sealed partial class ReaderMediaSidebar
{
    private bool _dockStage, _dockStageHeader;
    private DockPictureChrome? _stageInfo, _stageFocus;
    private bool _keyboardPictureFocus;
    private DockViewerBackdrop? _stageBackdrop;
    internal bool StageBackdropWatchesEnvironment => _stageBackdrop?.IsWatchingEnvironment == true;
    private (string? Medium, double Aspect)? _dockPosterAspect;

    internal double? DockPosterAspect => _dockPosterAspect is { } poster && poster.Medium == _mediumKey
        ? poster.Aspect : null;

    internal void UseDockStage()
    {
        if (_dockStage) return;
        _dockStage = true;
        // The card inset is a dynamic resource binding that a plain value does not end: the theme put the 8 DIP inset back once the
        // stage was attached (the Media stage then began at 56 instead of directly under its 48 DIP header). A new local binding
        // replaces it for good.
        this[!PaddingProperty] = new Avalonia.Data.Binding { Source = new Thickness() };
        Padding = BorderThickness = default;
        _card.Margin = _frame.Margin = default;
        if (_videoFrame != null) _videoFrame.Margin = default;
        _edge.IsVisible = false;
        _placeholder.Background = null;
        _card[!Panel.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E0");
        _frame.Background = Brushes.Transparent;
        FocusAdorner = _frame.FocusAdorner = null;
        _stageFocus = new DockPictureChrome(PictureOverlayAspect, fillPicture: true)
        {
            IsVisible = false, IsHitTestVisible = false, ZIndex = 5,
            Child = new Border
            {
                BorderThickness = new Thickness(WorkspaceMetrics.Space2),
                [!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.FocusRing"),
                [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control")
            }
        };
        _frame.Children.Add(_stageFocus);
        GotFocus += (_, e) =>
        {
            _keyboardPictureFocus = (ReferenceEquals(e.Source, this) || ReferenceEquals(e.Source, _frame))
                && e.NavigationMethod != NavigationMethod.Pointer;
            RefreshStageFocus();
        };
        LostFocus += (_, _) => { _keyboardPictureFocus = false; RefreshStageFocus(); };
        _card.Children.Remove(_videoRow);
        Grid.SetRow(_videoRow, 0);
        _videoRow.VerticalAlignment = VerticalAlignment.Bottom;
        _videoRow.Margin = new Thickness(WorkspaceMetrics.Space8);
        _videoRow.ZIndex = 3;
        _frame.Children.Add(_videoRow);
        if (!_frameOnly || _stageFacts)
        {
            _header.RemoveInfoAction(InfoToggle);
            InfoToggle.Classes.Remove("media-header-action");
            DockStageMetrics.SizeAction(InfoToggle, DockStageMetrics.CompactControl);
            InfoToggle.Classes.Add("dock-stage-info");
            _stageInfo = new DockPictureChrome(PictureOverlayAspect) { Child = InfoToggle, ZIndex = 4 };
            _frame.Children.Add(_stageInfo);
        }
        UpdateCardRows();
    }

    private double? PictureOverlayAspect() => _videoFrame?.Aspect != null || _bitmap == null
        ? null : _bitmap.Size.Width / _bitmap.Size.Height;

    private void RefreshStageFocus()
    {
        if (_stageFocus == null) return;
        _stageFocus.IsVisible = _keyboardPictureFocus && _bitmap != null && !PictureIsStale;
        _stageFocus.InvalidateArrange();
    }

    internal bool InStageChrome(object? source) => _dockStage && source is Visual visual
        && (InBar(InfoToggle, visual) || InBar(_videoRow, visual));

    internal void ConfigureStageBackdrop(ViewerBackdropSettings settings, System.Func<bool>? providerPrivacy = null)
    {
        if (!_dockStage || _stageBackdrop == null && !ViewerBackdropPolicy.IsConfiguredEnabled(settings)) return;
        _stageBackdrop ??= new DockViewerBackdrop(_card, () => LocalPreviewPolicy.Get(this)?.IsActive == true
            || providerPrivacy?.Invoke() == true
            || _booruPicturePresentation?.Treatment is BooruPreviewTreatment.Blur or BooruPreviewTreatment.Hide);
        _stageBackdrop.Configure(settings);
        RefreshStageBackdrop();
    }

    private void RefreshStageBackdrop()
    {
        if (_stageBackdrop == null) return;
        string? identity = _localPictureBinding?.Identity.Version is { Sha256.Length: > 0 } version
            ? version.Sha256.ToLowerInvariant() + ":" + version.Length : null;
        _stageBackdrop.Present(_mediumKey, _image.IsVisible && !PictureIsStale ? _bitmap : null, identity);
    }

}
