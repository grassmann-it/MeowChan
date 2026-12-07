using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;

namespace MeowChan.Desktop;

internal sealed partial class ReaderMediaSidebar
{
    private readonly MediaDetailsRead _metadataRead = new();
    private MediaDetailsState _metadataState = MediaDetailsState.Loaded;
    private bool _readingMetadata => _metadataState == MediaDetailsState.Loading;
    private bool _ratingReadFailed;
    internal Func<int>? MetadataDelaySource { get; set; }
    internal Task MetadataTask { get; private set; } = Task.CompletedTask;

    internal void BeginMetadataLoad()
    {
        _metadataRead.Cancel();
        if (_readingMetadata) return;
        _metadataState = MediaDetailsState.Loading;
        _details.MinHeight = _details.Bounds.Height;
        ShowMetadataControls(false);
        RefreshDecisions();
    }

    internal void CancelMetadataLoad() => _metadataRead.Cancel();

    internal void LoadMetadata<T>(Func<CancellationToken, Task<T>> read, Func<T, bool> available,
        Func<bool> current, Action<T?> present, CancellationToken lifetime = default) where T : class
    {
        if (_metadataState == MediaDetailsState.Unavailable) BeginMetadataLoad();
        MetadataTask = _metadataRead.RunAsync(read, available, result =>
        {
            if (!current()) return;
            _metadataState = result != null && available(result) ? MediaDetailsState.Loaded : MediaDetailsState.Unavailable;
            _details.MinHeight = 0;
            present(result);
            ShowMetadataControls(true);
            RefreshTags();
            RefreshDecisions();
        }, MetadataDelaySource?.Invoke() ?? Config.MediaUnavailableDelayMsDefault, lifetime);
    }

    private void ShowMetadataControls(bool show)
    {
        foreach (var control in new Control[] { _infoBar, _factArea, _expandedRows, _headerFavorite })
        {
            control.Opacity = show ? 1 : 0;
            control.IsEnabled = show;
            AutomationProperties.SetAccessibilityView(control, show ? AccessibilityView.Content : AccessibilityView.Raw);
        }
    }

    private void ClearMetadataLoad()
    {
        _metadataRead.Cancel();
        _metadataState = MediaDetailsState.Loaded;
        _ratingReadFailed = false;
        _details.MinHeight = 0;
        ShowMetadataControls(true);
    }
}
