using System;
using System.IO;
using System.Text.Json;
using MeowChan.Persistence;
using MeowChan.PluginHost.Http;
using MeowChan.Secrets;

namespace MeowChan.Desktop.Booru;

/// <summary>Profile-local consent for sending a manually supplied identifier in the metadata User-Agent.</summary>
internal sealed class DanbooruUserAgentPreference
{
    private readonly ProfileLease _lease;
    private readonly object _gate;
    private readonly string _path;
    private string? _userId;

    internal DanbooruUserAgentPreference(ProfileLease lease, object gate)
    {
        _lease = lease;
        _gate = gate;
        _path = Path.Combine(lease.ProfileDirectory, BooruSecretReference.DanbooruUserAgentFileName);
        try
        {
            _userId = lease.RunExclusive(() =>
            {
                lease.EnsureDirectoryIdentity();
                string? json = RegularProfileFile.ReadBoundedText(_path, 64);
                string? id = json is null ? null : JsonSerializer.Deserialize<string>(json);
                return BooruUserAgent.IsValidUserId(id) ? id : null;
            });
        }
        catch (Exception error) when (error is JsonException or IOException or InvalidDataException
            or UnauthorizedAccessException or InvalidOperationException) { }
    }

    internal string? UserId
    {
        get { lock (_gate) return _lease.IsHeld ? _userId : null; }
    }

    internal void SetUserId(string? approvedId)
    {
        if (approvedId is not null && !BooruUserAgent.IsValidUserId(approvedId))
            throw new ArgumentException(BooruUserAgent.InvalidDanbooruUserIdMessage, nameof(approvedId));

        lock (_gate)
        {
            using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter();
            _lease.RunStoreWrite(admission, () =>
            {
                _lease.EnsureDirectoryIdentity();
                if (approvedId is null) File.Delete(_path);
                else ProfileSnapshot.PublishJson(_path, approvedId, JsonSerializerOptions.Default);
                _userId = approvedId;
                return true;
            });
        }
    }
}
