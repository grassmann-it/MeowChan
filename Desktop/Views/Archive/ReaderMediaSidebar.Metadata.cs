using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop;

internal sealed partial class ReaderMediaSidebar
{
    private readonly MediaDetailsRead _metadataRead = new();
    private readonly ScrollViewer _metadataSlot = new()
    {
        Name = "ReaderMediaSidebarMetadataSlot",
        ClipToBounds = true,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly TextBlock _tagsReadNotice = new()
    {
        Classes = { "workspace-meta" },
        Margin = new Avalonia.Thickness(WorkspaceMetrics.Space8, 0),
        MaxLines = 1,
        TextTrimming = TextTrimming.CharacterEllipsis,
        IsVisible = false
    };
    private bool _readingMetadata;
    internal bool IsReadingMetadata => _readingMetadata;
    private bool _presentingMetadata;
    private bool _ratingReadFailed;
    internal Func<int>? MetadataDelaySource { get; set; }
    internal Task MetadataTask { get; private set; } = Task.CompletedTask;

    internal void BeginMetadataLoad()
    {
        _metadataRead.Cancel();
        _readingMetadata = true;
        if (_fileName.Length == 0) _decision.Show(GalleryDecisionView.Empty);
        // Keep the previous layout while a switch is waiting on metadata.
        if (_details.IsEffectivelyVisible && _metadataSlot.Bounds.Height > 0)
        {
            _header.KeepLayout();
            if (!_horizontalContentApplied && double.IsNaN(_metadataSlot.Height)) _metadataSlot.Height = _metadataSlot.Bounds.Height;
        }
    }

    internal void CancelMetadataLoad() => _metadataRead.Cancel();

    internal void LoadMetadata<T>(Func<CancellationToken, Task<T>> read, Func<T, bool> available,
        Func<bool> current, Action<T?> present, CancellationToken lifetime = default) where T : class
    {
        if (!_readingMetadata) BeginMetadataLoad();
        MetadataTask = OpenActions.StartObserved(() => _metadataRead.RunAsync(read, available, result =>
        {
            if (current()) PresentMetadata(result, present);
        }, MetadataDelaySource?.Invoke() ?? Config.MediaUnavailableDelayMsDefault, lifetime, DispatcherPriority.Background),
            "media.sidebar.metadata");
    }

    internal void ApplyProjectedMetadata<T>(T? result, Func<bool> current, Action<T?> present, bool defer, CancellationToken lifetime)
        where T : class
    {
        if (defer)
        {
            // Let input run between rebinding the grid and rebuilding the selected medium's
            // facts. The projection is final, even if unavailable. No second read or notice delay.
            MetadataTask = OpenActions.StartObserved(() => _metadataRead.PublishAsync<T>(
                _ => Task.FromResult(result), _ => true, value =>
                {
                    if (current()) PresentMetadata(value, present);
                }, 0, lifetime, DispatcherPriority.Background), "media.sidebar.metadata");
            return;
        }
        _metadataRead.Cancel();
        if (current()) PresentMetadata(result, present);
        MetadataTask = Task.CompletedTask;
    }

    private void PresentMetadata<T>(T? result, Action<T?> present) where T : class
    {
        _readingMetadata = false;
        _presentingMetadata = true;
        try { present(result); }
        finally { _presentingMetadata = false; }

        _tagsReadNotice.Text = _tags == null ? _tagsBlocked : null;
        _tagsReadNotice.IsVisible = !UsesTagFlyout && !string.IsNullOrEmpty(_tagsReadNotice.Text);
        ToolTip.SetTip(_tagsReadNotice, _tagsReadNotice.Text);
        // The docked Auto row measures the new facts before assigning the remaining height to the picture.
        if (DockFoot) _metadataSlot.ClearValue(HeightProperty);
        SetThreadPosition(_threadPosition);
        RefreshFacts();
        RefreshTags();
        RefreshDecisions();
    }

    private void ClearMetadataLoad()
    {
        _metadataRead.Cancel();
        _readingMetadata = false;
        _ratingReadFailed = false;
        _header.ReleaseLayout();
        _metadataSlot.ClearValue(HeightProperty);
        _tagsReadNotice.Text = null;
        _tagsReadNotice.IsVisible = false;
    }
}
