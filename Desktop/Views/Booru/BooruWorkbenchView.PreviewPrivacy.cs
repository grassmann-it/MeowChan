using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    private const string PreviewPrivacyCommand = "booru.preview-privacy";
    private readonly ToggleButton _previewPrivacyButton = new() { Classes = { "bar-flat", "toolbar-toggle" } };
    private BooruWorkspaceContent? _previewContent;

    private void InitializePreviewPrivacy()
    {
        _previewContent = _model.Services.Content;
        if (_previewContent is { } content)
        {
            _model.Search.SearchMemoryIsPrivate = () => content.PreviewPrivacyEnabled;
            content.PreviewPresentationChanged += OnPreviewPrivacyChanged;
        }
        AutomationProperties.SetAutomationId(_previewPrivacyButton, "BooruPreviewPrivacy");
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
        if (_previewContent is { } content) content.SetPreviewPrivacy(!content.PreviewPrivacyEnabled);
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
        _privacyLabel.Text = label;
        AutomationProperties.SetName(_previewPrivacyButton, label);
        string tip = CommandBindings.Tooltip(PreviewPrivacyCommand, visibleLabel: label, keyContext: "booru");
        ToolTip.SetTip(_previewPrivacyButton, tip);
        AutomationProperties.SetHelpText(_previewPrivacyButton, tip);
    }

    private void OnPreviewPrivacyChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnPreviewPrivacyChanged, DispatcherPriority.Send);
            return;
        }
        if (_closed) return;
        DismissActionMenus();
        DismissTileHoverPreview();
        RenderPreviewPrivacyButton();
        RenderSearchMemoryActions(_model.Search.View);
        foreach (ResultPreview preview in _resultPreviews.Values)
            if (preview.Row is { } row) preview.Presentation.SetTreatment(PreviewTreatment(row.Post), resetReveal: true);
        _gallery.RefreshPreviewTreatment();
        _mediaSidebar.RefreshPreviewTreatment();
    }

    private BooruPreviewTreatment PreviewTreatment(BooruPostView post) => _model.Search.PreviewTreatment(post);
}
