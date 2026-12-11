using Avalonia;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;

namespace MeowChan;

// UX-LEDGER-27 / protocol 1.9e: the panel is a full-height sidebar, not a card aligned
// to the neighbouring grid. Its title/actions stay inside its own top line. No lifted
// header, negative margin, or reservation on the summary/selection line is needed.
public sealed partial class MediaPage
{
    private void AlignPanel(ReaderMediaSidebar panel, bool panelRight, double edge)
    {
        double bottom = DesignTokenRuntime.Current(ActualThemeVariant).Layout.SpaceControlGap;
        panel.Margin = panelRight ? new Thickness(0, 0, edge, bottom) : new Thickness(edge, 0, 0, bottom);
    }
}
