using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

public sealed partial class TaggingPage
{
    private sealed record QueueDrag(TagQueueSnapshot Queue, TagQueueKey Key);

    private void InitializeQueueDrag(ListBox list)
    {
        bool Ready() => !_rendering && IsEffectivelyVisible && ReferenceEquals(list, ActiveList) && _queueWork.CanChange;
        ListBoxItem? RowAt(Visual hit) => WorkspaceDrag.Part<ListBoxItem>(hit, list);
        WorkspaceDrag.Source(list, (e, hit) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || !Ready() || WorkspaceDrag.Part<Button>(hit, list) != null
                || RowAt(hit) is not { DataContext: TaggingQueueRow row } || BooruMediaIdentity.IsProviderNamespace(row.Key.Thread)) return null;
            TagQueueSnapshot queue = Queue;
            var rows = list.ItemsSource;
            return new(new QueueDrag(queue, row.Key), () => Ready() && ReferenceEquals(queue, Queue) && ReferenceEquals(rows, list.ItemsSource));
        });
        WorkspaceDrag.Target(list, (value, hit) =>
        {
            if (!Ready() || value is not QueueDrag source || !ReferenceEquals(source.Queue, Queue)
                || RowAt(hit) is not { DataContext: TaggingQueueRow row } item || source.Key == row.Key
                || BooruMediaIdentity.IsProviderNamespace(row.Key.Thread)) return null;
            return new(item, () => OpenActions.Start(() => AfterAsync(_queueWork.MovePastAsync(source.Key, row.Key), select: source.Key),
                "tagging.queue.reorder"));
        });
    }
}
