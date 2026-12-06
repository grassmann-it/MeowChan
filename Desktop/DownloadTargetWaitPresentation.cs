using System;
using System.Collections.Generic;
using Avalonia.Controls.Notifications;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>One warning banner for paused download targets, bundled across every waiting target.</summary>
internal sealed record DownloadTargetWaitBannerModel(string Message, string AccessibleName, int Count)
{
    internal static DownloadTargetWaitBannerModel? From(
        IReadOnlyList<MeowChan.Downloader.DownloadTargetWaitState> states)
    {
        if (states.Count == 0) return null;
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        List<MeowChan.Downloader.DownloadTargetWaitState> distinct = new(states.Count);
        foreach (MeowChan.Downloader.DownloadTargetWaitState state in states)
        {
            bool duplicate = false;
            for (int index = 0; index < distinct.Count; index++)
            {
                if (string.Equals(distinct[index].Path, state.Path, comparison)
                    && string.Equals(distinct[index].Reason, state.Reason, comparison))
                {
                    duplicate = true;
                    break;
                }
            }
            if (!duplicate) distinct.Add(state);
        }
        if (distinct.Count == 0) return null;

        MeowChan.Downloader.DownloadTargetWaitState first = distinct[0];
        string firstLine = DesktopLog.RedactText(first.Path) + " · " + Reason(first.Reason);
        string message = distinct.Count == 1
            ? firstLine + " · " + Texts.T("targets.nextCheck", first.NextCheckAt.ToLocalTime())
            : firstLine + " · " + Texts.Count("downloads.targetWait.more", distinct.Count - 1);
        return new DownloadTargetWaitBannerModel(message,
            WorkspaceBanner.AnnouncedText(NotificationType.Warning, message), distinct.Count);
    }

    private static string Reason(string reason) => Texts.T(reason switch
    {
        "free-space-reserve" => "targets.freeSpace",
        "disk-full" => "targets.diskFull",
        _ => "targets.unavailable"
    });
}
