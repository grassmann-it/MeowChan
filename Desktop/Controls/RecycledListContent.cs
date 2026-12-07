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
        list.ContainerPrepared += (_, e) =>
        {
            if (e.Container is not ListBoxItem item || item.Content is Control
                || list.ItemTemplate is not { } template || !template.Match(item.Content)) return;

            if (!views.TryGetValue(item, out View? view) || !ReferenceEquals(template, view.Template))
            {
                using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.Template);
                if (template.Build(item.Content) is not { } content) return;
                views.Remove(item);
                view = new(template, content);
                views.Add(item, view);
            }
            // A presenter resets its recycling template on logical reattach. Control
            // content bypasses that rebuild. Bind the row before reattaching so
            // the recycled visuals never inherit the old presenter's context.
            using var bind = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.Bind);
            prepare?.Invoke(view.Content);
            view.Content.DataContext = item.DataContext;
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
