using System;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace MeowChan.Desktop.Controls;

/// <summary>Reuses the view of a generated ListBoxItem across row bindings.</summary>
internal static class RecycledListContent
{
    private static readonly ConditionalWeakTable<ListBoxItem, View> Views = new();

    internal static bool IsRetained(ListBoxItem item, Control content) =>
        Views.TryGetValue(item, out View? view) && ReferenceEquals(view.Content, content);

    internal static void Unbind(Control container)
    {
        if (container is not ListBoxItem item || !Views.TryGetValue(item, out View? view)) return;
        view.Content.DataContext = null;
        item.DataContext = null;
    }

    internal static bool RebindInPlace(Control container, object? row)
    {
        if (container is not ListBoxItem item || !Views.TryGetValue(item, out View? view)) return false;
        if (!ReferenceEquals(view.Content.DataContext, row)) view.Content.DataContext = row;
        if (!ReferenceEquals(item.DataContext, row)) item.DataContext = row;
        return true;
    }

    internal static void Install(ListBox list, Action<Control>? prepare = null, Func<bool>? enabled = null)
    {
        list.PreparingContainer += (_, e) =>
        {
            if (enabled?.Invoke() == false || e.Container is not ListBoxItem item || (uint)e.Index >= (uint)list.ItemsView.Count) return;
            object? row = list.ItemsView[e.Index];
            if (row is Control || list.ItemTemplate is not { } template || !template.Match(row)) return;

            if (!Views.TryGetValue(item, out View? view) || !ReferenceEquals(template, view.Template))
            {
                using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.Template);
                if (template.Build(row) is not { } content) return;
                Views.Remove(item);
                view = new(template, content);
                Views.Add(item, view);
            }
            // A presenter resets its recycling template on logical reattach. Control
            // content bypasses that rebuild. Bind the row before reattaching so
            // the recycled visuals never inherit the old presenter's context.
            using var bind = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.Bind);
            prepare?.Invoke(view.Content);
            view.Content.DataContext = row;
            item.ContentTemplate = null;
            item.Content = view.Content;
        };
        list.ContainerClearing += (_, e) =>
        {
            if (list is MountedListBox mounted && ReferenceEquals(mounted.RebindingContainer, e.Container)) return;
            Unbind(e.Container);
        };
    }

    private sealed record View(IDataTemplate Template, Control Content);
}
