using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    private const string PreviewPrivacyCommand = "booru.preview-privacy";
    private readonly BooruPreviewRevealScope _previewReveals = new();
    private readonly ToggleButton _previewPrivacyButton = new() { Classes = { "bar-flat", "toolbar-toggle", "booru-preview-privacy" } };
    private readonly TextBlock _previewPrivacyHint = new()
    {
        Name = "BooruPreviewPrivacyHint", Classes = { "workspace-help" }, TextWrapping = TextWrapping.Wrap, IsVisible = false
    };
    private BooruWorkspaceContent? _previewContent;
    private string _privacyFullLabel = string.Empty;
    internal System.Action<bool>? SavePreviewPrivacy { get; set; }

    private void InitializePreviewPrivacy()
    {
        _gallery.Presentation.RevealScope = _previewReveals;
        _previewContent = _model.Services.Content;
        if (_previewContent is { } content)
        {
            _model.Search.SearchMemoryIsPrivate = () => content.PreviewPrivacyEnabled;
            content.PreviewPresentationChanged += OnPreviewPrivacyChanged;
        }
        AutomationProperties.SetAutomationId(_previewPrivacyButton, "BooruPreviewPrivacy");
        _previewPrivacyButton.GettingFocus += (_, e) =>
        {
            if (e.NavigationMethod == NavigationMethod.Pointer && _results.IsKeyboardFocusWithin) e.TryCancel();
        };
        _previewPrivacyButton.Click += (_, _) => TogglePreviewPrivacy();
        KeyDown += OnPreviewPrivacyKey;
        _mediaSidebar.Treatment = PreviewTreatment;
    }

    private void DisposePreviewPrivacy()
    {
        if (_previewContent is not null) _previewContent.PreviewPresentationChanged -= OnPreviewPrivacyChanged;
    }

    private void OnPreviewPrivacyKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || !_previewPrivacyButton.IsEffectivelyVisible || !_previewPrivacyButton.IsEffectivelyEnabled
            || ShortcutServiceCapturing()
            || CommandRouter.IsNativeInput(e.Source, e.Key) || !CommandRouter.IsRoutingContextActive(this, e.Source)
            || !ShortcutService.Current.Matches(e, PreviewPrivacyCommand, "booru")) return;
        e.Handled = true;
        TogglePreviewPrivacy();
    }

    private void TogglePreviewPrivacy()
    {
        if (_previewContent is not { } content) return;
        bool enabled = !content.PreviewPrivacyEnabled;
        content.SetPreviewPrivacy(enabled);
        SavePreviewPrivacy?.Invoke(enabled);
    }

    private void RenderPreviewPrivacyButton()
    {
        bool enabled = _previewContent?.PreviewPrivacyEnabled == true;
        _previewPrivacyButton.IsVisible = _previewContent is not null;
        _previewPrivacyButton.IsChecked = enabled;
        string icon = enabled ? "eye-off" : CommandCatalog.Get(PreviewPrivacyCommand).Icon;
        if (IconButtons.KeyOf(_previewPrivacyButton) != icon)
        {
            _privacyLabel.SetIcon(icon);
            IconButtons.Record(_previewPrivacyButton, icon);
        }
        string label = Texts.T("booru.previewPrivacy.toggle");
        if (_privacyFullLabel != label)
        {
            _privacyFullLabel = label;
            _previewPrivacyButton.InvalidateMeasure();
        }
        AutomationProperties.SetName(_previewPrivacyButton, label);
        string tip = CommandBindings.Tooltip(PreviewPrivacyCommand, visibleLabel: label, keyContext: "booru");
        ToolTip.SetTip(_previewPrivacyButton, tip);
        AutomationProperties.SetHelpText(_previewPrivacyButton, tip);
        string context = _resultView == BooruResultView.Gallery ? CommandCatalog.BooruInlineGallery : "booru";
        _previewPrivacyHint.Text = enabled
            ? CommandCatalog.ShortcutTooltipDisplay(CommandCatalog.BooruRevealPreview, context) is { } keys
                ? Texts.T("booru.previewPrivacy.activeHint", keys)
                : Texts.T("booru.previewPrivacy.activePointerHint")
            : null;
        _previewPrivacyHint.IsVisible = enabled;
    }

    private void OnPreviewPrivacyChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnPreviewPrivacyChanged, DispatcherPriority.Send);
            return;
        }
        if (_closed) return;
        Control? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        NavigationMethod focusMethod = WorkspaceFocusInput.ForTransfer(focused);
        Control? focusOwner = null;
        if (focused is not null && _results.IsKeyboardFocusWithin)
            focusOwner = _gallery.Stage.IsKeyboardFocusWithin ? _gallery.Stage
                : ResultCards.FirstOrDefault(card => card.IsVisualAncestorOf(focused));
        if (focusOwner is null && _mediaSidebar.IsKeyboardFocusWithin)
            focusOwner = _mediaSidebar.OpenGallery.IsEffectivelyVisible && _mediaSidebar.OpenGallery.IsEffectivelyEnabled
                ? _mediaSidebar.OpenGallery : _mediaSidebar.Close;
        DismissActionMenus();
        DismissTileHoverPreview();
        RenderPreviewPrivacyButton();
        BooruSearchView view = _model.Search.View;
        RenderSearchMemoryActions(view);
        BooruGallerySampleLimits limits = ReadGallerySampleSettings();
        var rows = view.VisibleRows;
        bool sameResults = _renderedResultRevision == view.ResultRevision;
        if (sameResults)
        {
            foreach (BooruResultRowView row in rows)
                if (_resultPreviews.TryGetValue(row.Post.Identity, out ResultPreview? preview))
                    UpdatePreview(row, preview, limits, resetReveal: true);
        }
        foreach (ResultPreview preview in _resultPreviews.Values)
        {
            if (preview.Row is not { } row || (sameResults && rows.Contains(row))
                || PreviewTreatment(row.Post) != BooruPreviewTreatment.Hide) continue;
            preview.SetTreatment(BooruPreviewTreatment.Hide, resetReveal: true);
            WithdrawResultPreview(preview);
        }
        _galleryHitsDock.ResetPreviewReveal();
        _gallery.RefreshPreviewTreatment();
        _mediaSidebar.RefreshPreviewTreatment();
        _galleryPreviewTarget = _sidebarPreviewTarget = null;
        _sidebarContent = null;
        if (sameResults && !_bitmapsHidden)
        {
            RequestGalleryPreview();
            RenderMediaSidebar(view);
        }
        // The masked picture is focusable only while blurred. The card or stage survives the treatment change.
        if (focusOwner is { Focusable: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true } && focusOwner.IsAttachedToVisualTree()
            && (focused is not { Focusable: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true }
                || !focused.IsAttachedToVisualTree()))
            focusOwner.Focus(focusMethod);
    }

    private BooruPreviewTreatment PreviewTreatment(BooruPostView post) => _model.Search.PreviewTreatment(post);

    /// <summary>The reason the stage's chip names: the rating (questionable and explicit in the warning tone) or preview privacy.</summary>
    private (string Text, bool Warning)? PreviewBlurReason(BooruPostView post) => _model.Search.PreviewReason(post) switch
    {
        BooruPreviewReason.Rating => (BooruText.Rating(post.Rating),
            post.Rating is MeowChan.PluginSdk.BooruRating.Questionable or MeowChan.PluginSdk.BooruRating.Explicit),
        BooruPreviewReason.Privacy => (Texts.T("booru.previewPrivacy.toggle"), false),
        _ => null
    };
}
