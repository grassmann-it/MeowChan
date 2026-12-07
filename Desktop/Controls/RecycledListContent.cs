using System;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace MeowChan.Desktop.Controls;

/// <summary>Retains the view alongside the generated ListBoxItem when a virtualizing panel detaches it.</summary>
internal static class RecycledListContent
{
    internal static void Install(ListBox list, Action<Control>? prepare = null)
    {
        ConditionalWeakTable<ListBoxItem, View> views = new();
        list.PreparingContainer += (_, e) =>
        {
            if (e.Container is not ListBoxItem item || (uint)e.Index >= (uint)list.ItemsView.Count) return;
            object? row = list.ItemsView[e.Index];
            if (row is Control || list.ItemTemplate is not { } template || !template.Match(row)) return;

            if (!views.TryGetValue(item, out View? view) || !ReferenceEquals(template, view.Template))
            {
                using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.Template);
                if (template.Build(row) is not { } content) return;
                views.Remove(item);
                view = new(template, content);
                views.Add(item, view);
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
            if (e.Container is not ListBoxItem item || !views.TryGetValue(item, out View? view)) return;
            view.Content.DataContext = null;
            item.DataContext = null;
        };
    }

    private sealed record View(IDataTemplate Template, Control Content);
}
