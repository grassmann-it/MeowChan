using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    private readonly Button _rememberRotation = new() { Name = "GalleryRememberRotation" };
    private readonly Button _forgetRotation = new() { Name = "GalleryForgetRotation" };
    private readonly TextBlock _savedRotationStatus = new()
    {
        Classes = { "workspace-meta" },
        TextWrapping = TextWrapping.Wrap,
        IsVisible = false
    };
    private bool _canRememberRotation;
    private bool _rotationImageVerified;
    private int? _rotationToRestore;
    private int _savedRotation;
    private string? _savedRotationMessage;
    private Task _rotationWrite = Task.CompletedTask;
    private GalleryAssetKey? _rotationWriteAsset;

    private void InitializeSavedRotationMenu()
    {
        AddOverflowItem(_rememberRotation, "gallery.remember-rotation", keepOpen: true,
            label: () => Texts.T("viewer.view.rememberRotation"), iconKey: "save");
        AddOverflowItem(_forgetRotation, "gallery.forget-rotation", keepOpen: true,
            label: () => Texts.T("viewer.view.forgetRotation"), iconKey: "rotate-ccw");
        _rememberRotation.Click += (_, _) => RequestSavedRotation(_rotation);
        _forgetRotation.Click += (_, _) => RequestSavedRotation(0);
        AutomationProperties.SetLiveSetting(_savedRotationStatus, AutomationLiveSetting.Polite);
        _overflowPanel.Children.Add(_savedRotationStatus);
    }

    private void ResetSavedRotation()
    {
        _canRememberRotation = _rotationImageVerified = false;
        _rotationToRestore = null;
        _savedRotation = 0;
        _savedRotationMessage = null;
        RefreshSavedRotationMenu();
    }

    private bool IsSavedRotationCurrent(int request, GalleryEntry entry, CancellationToken token) =>
        !_viewerInteractionStopped && request == _request && !token.IsCancellationRequested
        && _entry is { } current && current.Key == entry.Key && current.Asset.Length == entry.Asset.Length
        && string.Equals(current.Asset.Sha256, entry.Asset.Sha256, StringComparison.OrdinalIgnoreCase)
        && AllowsMedia?.Invoke(current) != false;

    private async Task LoadSavedRotationAsync(GalleryEntry entry, int request, bool keepCurrentView, CancellationToken token)
    {
        if (entry.Kind != SavedMediaKind.Image || FileMetadata is not { } store || !store.CanUse(entry)) return;
        try
        {
            if (_rotationWriteAsset == entry.Key) await _rotationWrite.WaitAsync(token);
            if (!IsSavedRotationCurrent(request, entry, token)) return;
            int degrees = await store.ReadRotationAsync(entry, token);
            if (!IsSavedRotationCurrent(request, entry, token)) return;
            _canRememberRotation = true;
            _savedRotation = degrees;
            _rotationToRestore = keepCurrentView ? null : degrees;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsSavedRotationStorageError(error))
        {
            if (IsSavedRotationCurrent(request, entry, token))
                _savedRotationMessage = "viewer.view.rotationReadFailed";
        }
    }

    private void AdoptVerifiedImageRotation()
    {
        if (_rotationImageVerified) return;
        _rotationImageVerified = true;
        if (_rotationToRestore is int degrees) _rotation = degrees;
        _rotationToRestore = null;
        RefreshSavedRotationMenu();
    }

    private void RefreshSavedRotationMenu()
    {
        bool ready = _rotationImageVerified && !_mediaFailed && _info != null;
        bool available = ready && _canRememberRotation;
        bool editable = available && _rotationWrite.IsCompleted;
        _rememberRotation.IsVisible = _forgetRotation.IsVisible = available;
        _rememberRotation.IsEnabled = editable && _rotation != 0 && _rotation != _savedRotation;
        _forgetRotation.IsEnabled = editable && _savedRotation != 0;
        _savedRotationStatus.Text = _savedRotationMessage is { } key ? Texts.T(key) : null;
        _savedRotationStatus.IsVisible = ready && _savedRotationMessage != null;
    }

    private void RequestSavedRotation(int degrees)
    {
        if (FileMetadata is not { } store || _entry is not { } entry
            || !(degrees == 0 ? _forgetRotation.IsEnabled : _rememberRotation.IsEnabled)) return;
        if (_rememberRotation.IsKeyboardFocusWithin || _forgetRotation.IsKeyboardFocusWithin)
            _rotate.Focus(NavigationMethod.Tab);
        _rotationWriteAsset = entry.Key;
        _rotationWrite = WriteSavedRotationAsync(store, entry, _request, degrees, _rotation, _sessionCancellation);
        RefreshSavedRotationMenu();
        OpenActions.Start(() => RefreshWhenRotationSavedAsync(_rotationWrite), "gallery.savedRotation");
    }

    private async Task RefreshWhenRotationSavedAsync(Task write)
    {
        await write;
        if (!_viewerInteractionStopped) RefreshSavedRotationMenu();
    }

    private async Task WriteSavedRotationAsync(GalleryFileMetadataStore store, GalleryEntry entry, int request,
        int degrees, int angleAtRequest, CancellationToken token)
    {
        if (!IsSavedRotationCurrent(request, entry, token)) return;
        try
        {
            await using Stream original = await entry.Manifest.OpenVerifiedReadAsync(entry.Asset.AssetId, token);
            await store.SetRotationAsync(entry, degrees, token);
            if (!IsSavedRotationCurrent(request, entry, token)) return;
            bool clearDisplayedAngle = degrees == 0 && angleAtRequest == _savedRotation && _rotation == angleAtRequest;
            _savedRotation = degrees;
            _savedRotationMessage = degrees == 0 ? "viewer.view.rotationForgotten" : "viewer.view.rotationRemembered";
            if (clearDisplayedAngle) RotateView(-_rotation / GalleryRotation.Step);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsSavedRotationStorageError(error))
        {
            if (IsSavedRotationCurrent(request, entry, token))
                _savedRotationMessage = "viewer.view.rotationWriteFailed";
        }
    }

    private static bool IsSavedRotationStorageError(Exception error) =>
        error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or InvalidOperationException;
}
