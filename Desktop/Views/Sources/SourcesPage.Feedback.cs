using Avalonia.Controls;
using Avalonia.Threading;

namespace MeowChan;

public partial class SourcesPage
{
    private int _actionErrorGeneration;

    private void SetActionError(string? text)
    {
        if (_ended) return;
        int generation = ++_actionErrorGeneration;
        this.FindControl<TextBlock>("SourcesActionError")!.Text = text;
        MeowChan.Desktop.Controls.WorkspaceBanner banner = this.FindControl<MeowChan.Desktop.Controls.WorkspaceBanner>("SourcesActionErrorBanner")!;
        bool visible = !string.IsNullOrEmpty(text);
        banner.IsVisible = visible;
        if (!visible) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_ended || generation != _actionErrorGeneration || !IsEffectivelyVisible || TopLevel.GetTopLevel(this) == null) return;
            if (banner.IsEffectivelyVisible) banner.BringIntoView();
        }, DispatcherPriority.Loaded);
    }
    private void RenderOperationFeedback() => SourcePluginManagement.SetSourceOperationBusy(_busy);
}
