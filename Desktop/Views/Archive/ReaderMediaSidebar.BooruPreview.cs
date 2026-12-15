using System;
using Avalonia;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop;

internal sealed partial class ReaderMediaSidebar
{
    private BooruPreviewPresentation? _booruPicturePresentation;
    private Func<bool>? _canRevealBooruPicture;

    private LocalPreviewBinding? _localPictureBinding;
    private LocalPreviewPresentation? _localPicture;
    private ReaderInlineVideoSlot? _localVideo;
    private bool _localPicturePublished;

    internal bool IsLocalPictureExposed => _localPicture?.IsPictureExposed != false;
    private bool IsPictureVisiblyExposed => (_localPicture?.IsPictureExposed ?? !ShouldMaskLocalPicture())
        && _booruPicturePresentation?.IsPictureExposed != false;
    internal Action? LocalPictureExposureChanged { get; set; }

    /// <summary>Called before a picture or player is offered for a new medium. The source loader still decides whether it may publish.</summary>
    internal void BindLocalPicture(LocalPreviewBinding? binding, ReaderInlineVideoSlot? video = null)
    {
        _localPictureBinding = binding;
        _localPicturePublished = false;
        bool masked = ShouldMaskLocalPicture();
        if (masked) video?.SetLocalPreviewExposure(false);
        if (!ReferenceEquals(_localVideo, video)) _localVideo?.SetLocalPreviewExposure(!masked);
        _localVideo = video;
        RefreshLocalPicture();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LocalPreviewPolicy.ActiveProperty)
        {
            if (_localPictureBinding.HasValue) RefreshLocalPicture();
            WatchSectionPrivacy();
        }
    }

    private bool ShouldMaskLocalPicture() => _localPictureBinding is { } binding
        && _booruPicturePresentation?.Treatment is not (BooruPreviewTreatment.Blur or BooruPreviewTreatment.Hide)
        && LocalPreviewPolicy.Get(this)?.Protects(binding.BaseDecision) == true;

    private void RefreshLocalPicture()
    {
        LocalPreviewBinding? binding = null;
        if (ShouldMaskLocalPicture() && _localPictureBinding is { } target)
        {
            if (_booruPicturePresentation is { } old)
            {
                old.PictureExposureChanged -= OnBooruPictureExposureChanged;
                LocalPreviewPresentation.Unwrap(_frame, old, _image);
                _booruPicturePresentation = null;
            }
            binding = target with
            {
                MayReveal = () => _localPicturePublished && CanUseMediaActions && !PictureIsStale && target.MayReveal?.Invoke() == true
            };
        }

        if (_localPicture is null && binding is null) return;
        bool wasExposed = IsLocalPictureExposed;
        if (_localPicture is not null) _localPicture.PictureExposureChanged -= OnLocalPictureExposureChanged;
        _localPicture = LocalPreviewPresentation.Bind(_localPicture, LocalPreviewPolicy.Get(this), binding,
            _frame, _image, _frame, _frameOnly ? this : _frame, mediaName: string.IsNullOrEmpty(_fileName) ? null : _fileName);
        if (_localPicture is not null) _localPicture.PictureExposureChanged += OnLocalPictureExposureChanged;
        SyncLocalPictureExposure();
        if (wasExposed != IsLocalPictureExposed)
        {
            RefreshDecisions();
            LocalPictureExposureChanged?.Invoke();
        }
    }

    private void SyncLocalPictureExposure()
    {
        _gif.Refresh();
        _localVideo?.SetLocalPreviewExposure(IsLocalPictureExposed &&
            _booruPicturePresentation?.Treatment is not (BooruPreviewTreatment.Blur or BooruPreviewTreatment.Hide));
    }

    private void OnLocalPictureExposureChanged()
    {
        SyncLocalPictureExposure();
        RefreshStageSections();
        RefreshDecisions();
        LocalPictureExposureChanged?.Invoke();
    }

    private void OnBooruPictureExposureChanged()
    {
        _gif.Refresh();
        RefreshStageSections();
    }

    internal void SetBooruPictureTreatment(BooruPreviewTreatment treatment, bool resetReveal = false, Func<bool>? canReveal = null)
    {
        _canRevealBooruPicture = canReveal;
        bool removedLocal = false;
        if (treatment != BooruPreviewTreatment.Show && _localPicture is not null)
        {
            _localPicture.PictureExposureChanged -= OnLocalPictureExposureChanged;
            _localPicture.Dispose();
            _localPicture = null;
            removedLocal = true;
        }
        if (_booruPicturePresentation is null && treatment != BooruPreviewTreatment.Show)
        {
            int index = _frame.Children.IndexOf(_image);
            _frame.Children.RemoveAt(index);
            _booruPicturePresentation = new(_image, () => _canRevealBooruPicture?.Invoke() != false, shortcutContext: "reader");
            _booruPicturePresentation.SetTreatment(treatment, resetReveal);
            _booruPicturePresentation.PictureExposureChanged += OnBooruPictureExposureChanged;
            _frame.Children.Insert(index, _booruPicturePresentation);
        }
        else _booruPicturePresentation?.SetTreatment(treatment, resetReveal);
        if (removedLocal) SyncLocalPictureExposure();
        else if (_localPictureBinding.HasValue) RefreshLocalPicture();
        RefreshStageSections();
    }
}
