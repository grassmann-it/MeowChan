using Avalonia;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;

namespace MeowChan;

public sealed partial class MediaPage
{
    private void AlignPanel(ReaderMediaSidebar panel, bool panelRight, double edge)
    {
        var layout = DesignTokenRuntime.Current(ActualThemeVariant).Layout;
        panel.Margin = panelRight ? new Thickness(0, layout.SpacePageInset, edge, layout.PageInset.Bottom)
            : new Thickness(edge, layout.SpacePageInset, 0, layout.PageInset.Bottom);
    }
}
