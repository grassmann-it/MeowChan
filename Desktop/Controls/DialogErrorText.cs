using System;
using System.IO;
using System.Text.Json;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan.Desktop.Controls;

/// <summary>Localizable dialog summary with a separate, verbatim diagnostic.</summary>
internal sealed record DialogErrorText(string Key, string? Details = null, string? ReasonKey = null, string? ReasonArgument = null)
{
    internal static DialogErrorText FromException(string key, Exception error) =>
        new(key, Diagnostic(error), GetReasonKey(error),
            error is ProfileBackupBlockedException blocked ? blocked.FileName : null);

    internal static string Diagnostic(Exception error) => error.GetType().Name + ": " + error.Message;

    internal static string GetReasonKey(Exception error) => error switch
    {
        ObjectDisposedException => "dialog.error.sessionEnding",
        JsonException or InvalidDataException => "dialog.error.invalidData",
        IOException or UnauthorizedAccessException => "dialog.error.fileAccess",
        DesktopSessionBusyException => "queue.error.busy",
        ProfileBackupBlockedException { Reason: ProfileBackupBlockReason.NewerVersion } => "store.backupBlocked.newer",
        ProfileBackupBlockedException => "store.backupBlocked.unreadable",
        _ => "dialog.error.retry"
    };

    internal string Render() => ReasonKey is { } reason
        ? Texts.T(Key) + " " + (ReasonArgument is { } argument ? Texts.T(reason, argument) : Texts.T(reason))
        : Texts.T(Key);
}
