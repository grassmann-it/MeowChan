using System;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop.WorkViews;

internal sealed record ToolbarLabelPlan(string Key, string[] Core, string[] Secondary, string[] Never,
    string[]? Always = null, (string Show, string Label)[]? ShowAfterLabel = null, string[]? CoreIcons = null,
    bool CompactRequiredLabels = false, bool AllowBackfill = true)
{
    internal (ToolbarLabelClass Class, int Rank) RankOf(string? id)
    {
        if (id == null) return (ToolbarLabelClass.Symbol, 0);
        int always = Always == null ? -1 : Array.IndexOf(Always, id);
        if (always >= 0) return (ToolbarLabelClass.Always, always);
        int core = Array.IndexOf(Core, id);
        if (core >= 0) return (ToolbarLabelClass.Core, core);
        int secondary = Array.IndexOf(Secondary, id);
        if (secondary >= 0) return (ToolbarLabelClass.Secondary, secondary);
        return (Array.IndexOf(Never, id) >= 0 ? ToolbarLabelClass.Never : ToolbarLabelClass.Symbol, 0);
    }
}
