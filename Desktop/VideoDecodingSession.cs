using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace MeowChan.Desktop;

/// <summary>One profile session shares decoder failures and a crash guard across all playback surfaces.</summary>
internal sealed class VideoDecodingSession
{
    internal const string MarkerName = ".video-hardware-active";
    internal const string AutomaticOption = "--avcodec-hw=any", SoftwareOption = "--avcodec-hw=none";
    internal const string MacDisableHardwareOption = "--no-videotoolbox";

    // On macOS, VLC's VideoToolbox decoder module outranks avcodec and ignores --avcodec-hw=none;
    // software playback, crash recovery and poster decoding must disable videotoolbox explicitly.
    internal static string[] DecoderOptions(bool automatic, bool isMacOS) =>
        automatic ? [AutomaticOption]
            : isMacOS ? [SoftwareOption, MacDisableHardwareOption] : [SoftwareOption];

    internal static string[] PlaybackEngineOptions(bool automatic, bool isMacOS) =>
        ["--ignore-config", "--no-video-title-show", "--no-media-library", "--stats", .. DecoderOptions(automatic, isMacOS)];

    internal static string[] PosterEngineOptions(bool isMacOS) =>
        ["--no-audio", "--no-spu", "--no-osd", "--no-video-title-show", "--no-media-library", .. DecoderOptions(automatic: false, isMacOS)];

    private readonly object _sync = new();
    private readonly string? _marker;
    private readonly HashSet<uint> _softwareCodecs = new();
    private readonly HashSet<string> _softwareAssets = new(StringComparer.OrdinalIgnoreCase);
    private int _active;
    private bool _hardwareAllowed = true;
    private bool _recoveryNotice;

    internal VideoDecodingSession(string? profile = null, string setting = Config.VideoDecodingAutomatic)
    {
        Setting = setting;
        if (profile == null) return;
        _marker = Path.Combine(profile, MarkerName);
        try
        {
            _ = File.GetAttributes(_marker);
            _hardwareAllowed = false;
            _recoveryNotice = true;
        }
        catch (FileNotFoundException) { }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _hardwareAllowed = false;
            Serilog.Log.Warning(exception, "Could not check the hardware video recovery marker.");
        }
    }

    private string _setting = Config.VideoDecodingAutomatic;
    internal string Setting
    {
        get => Volatile.Read(ref _setting);
        set => Volatile.Write(ref _setting, value);
    }

    internal bool TakeRecoveryNotice()
    {
        lock (_sync)
        {
            if (!_recoveryNotice) return false;
            _recoveryNotice = false;
            DeleteMarker();
            return true;
        }
    }

    internal bool HasCodecFailures
    {
        get { lock (_sync) return _softwareCodecs.Count != 0; }
    }

    internal bool AllowsAutomatic(string asset, uint codec = 0)
    {
        lock (_sync) return AllowsAutomaticLocked(asset, codec);
    }

    private bool AllowsAutomaticLocked(string asset, uint codec) =>
        _hardwareAllowed && Setting != Config.VideoDecodingOff
            && !_softwareAssets.Contains(asset) && !_softwareCodecs.Contains(codec);

    internal void UseSoftware(string asset, uint codec)
    {
        lock (_sync)
        {
            _softwareAssets.Add(asset);
            if (codec != 0) _softwareCodecs.Add(codec);
        }
    }

    // Acquired immediately before Play, released only once native Stop or Dispose returns.
    // The marker covers the automatic attempt even when VLC ends up using software itself.
    internal bool BeginAutomatic(string asset, uint codec = 0)
    {
        lock (_sync)
        {
            if (!AllowsAutomaticLocked(asset, codec)) return false;
            try
            {
                if (_active == 0 && _marker != null)
                {
                    using FileStream marker = new(_marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    marker.Flush(flushToDisk: true);
                }
                _active++;
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _hardwareAllowed = false;
                Serilog.Log.Warning(exception, "Could not arm hardware video recovery. Playback will use software.");
                return false;
            }
        }
    }

    internal void EndAutomatic()
    {
        lock (_sync)
        {
            if (--_active == 0) DeleteMarker();
        }
    }

    private void DeleteMarker()
    {
        if (_marker == null) return;
        try { File.Delete(_marker); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _hardwareAllowed = false;
            Serilog.Log.Warning(exception, "Could not clear the hardware video recovery marker.");
        }
    }
}
