using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Templates;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan;

public partial class MainWindow
{
    private sealed record InspectorProblem(string Cause, string Name, string? Detail = null, int? Attempts = null,
        DateTimeOffset? FailedAt = null, string? Source = null, MediaWork? Media = null, long? Watch = null,
        DownloadsWatcherFindingProblem? Finding = null, DiagnosticTarget? CheckTarget = null);

    private sealed record InspectorProblemListItem(string? Group, InspectorProblem? Problem);

    private void InitializeInspectorProblems()
    {
        InspectorProblemList.ItemTemplate = new FuncDataTemplate<InspectorProblemListItem?>((item, _) =>
        {
            if (item is null) return new Control();
            if (item.Problem is { } problem) return CreateInspectorProblemRow(problem);
            return new TextBlock
            {
                Text = item.Group, Classes = { "card-title" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            };
        });
    }

    private void ShowInspectorProblems(InspectorProblem[] problems, string? guidance = null, bool canRetry = false,
        bool watcherDetailsCurrent = true)
    {
        bool watcher = IsDownloadsWatcherTab;
        bool hasProblems = problems.Length > 0;
        bool focusTab = !hasProblems && ActiveInspectorTab == InspectorDetailTab.Problems
            && (InspectorProblemsBody.IsKeyboardFocusWithin || InspectorProblemsTab.IsKeyboardFocusWithin);
        if (!hasProblems)
        {
            if (watcher && _watcherInspectorSessionTab == InspectorDetailTab.Problems) _watcherInspectorSessionTab = InspectorDetailTab.Info;
            if (!watcher && _inspectorSessionTab == InspectorDetailTab.Problems) _inspectorSessionTab = InspectorDetailTab.Posts;
        }
        InspectorProblemsTab.IsVisible = hasProblems;
        ArrangeInspectorTabs();
        RestoreInspectorTab();
        if (focusTab) FocusInspectorPreviewTabs();

        string tabName = Texts.T("detail.problemsTab", problems.Length);
        InspectorProblemsTabLabel.Text = Texts.T("detail.infoProblems");
        InspectorProblemsTabCount.Text = problems.Length.ToString(Texts.Culture);
        AutomationProperties.SetName(InspectorProblemsTab, tabName);
        ToolTip.SetTip(InspectorProblemsTab, tabName);
        InspectorProblemsBody.IsVisible = !_downloadsDetailsBar && hasProblems && ActiveInspectorTab == InspectorDetailTab.Problems;

        InspectorNextStep.Text = problems.Any(problem => problem.CheckTarget == null) ? Texts.T("detail.problemsHelp") : null;
        ApplyInspectorContentDensity();
        if (!InspectorProblemsBody.IsVisible)
        {
            if (InspectorProblemList.ItemsSource is not null)
                InspectorProblemList.ItemsSource = null;
            return;
        }

        string? gesture = CommandCatalog.ShortcutDisplay("watch.retry-media");
        string label = Texts.T("detail.problemsRetry");
        if (!string.IsNullOrEmpty(gesture)) label += " (" + gesture + ")";
        if (AutomationProperties.GetName(InspectorMediaRetryButton) != label)
            CommandBindings.ApplyLabeled(InspectorMediaRetryButton, "watch.retry-media", label, _ => label, wrapLabel: true);
        WorkViewGate.Apply(InspectorMediaRetryButton, ConfiguredWorkView,
            watcher ? problems.Any(problem => problem.Finding?.CanRetry == true) : canRetry);
        if (watcher)
            InspectorMediaRetryButton.IsEnabled = watcherDetailsCurrent && CanUseDownloadsWatchers && !_retryingDownloadsWatcherProblems;
        ToolTip.SetTip(InspectorNextStep, string.IsNullOrWhiteSpace(guidance) ? InspectorNextStep.Text : guidance);
        AutomationProperties.SetHelpText(InspectorNextStep, guidance ?? string.Empty);
        AutomationProperties.SetName(InspectorProblemList, tabName);
        InspectorProblemList.IsEnabled = watcherDetailsCurrent;

        List<InspectorProblemListItem> rows = new();
        foreach (var group in problems.GroupBy(problem => problem.Cause))
        {
            rows.Add(new(group.Key, null));
            rows.AddRange(group.Select(problem => new InspectorProblemListItem(null, problem)));
        }
        if (InspectorProblemList.ItemsSource is not InspectorProblemListItem[] previous || !previous.SequenceEqual(rows))
            InspectorProblemList.ItemsSource = rows.ToArray();
    }

    private static InspectorProblem[] ThreadInspectorProblems(ThreadRow thread)
    {
        ThreadSnapshot snapshot = thread.Snapshot;
        List<InspectorProblem> problems = new();
        AddThreadFailure(snapshot.LastCheckFailure, DiagnosticOperation.Thread, Texts.T("detail.infoLastCheck"), snapshot.LastCheckAtUtc,
            new DiagnosticTarget(DiagnosticTargetKind.Thread, thread.WatchId));
        AddThreadFailure(snapshot.Content?.CaptureFailure, DiagnosticOperation.Capture, Texts.T("nav.archive"));
        AddThreadFailure(snapshot.Content?.SelectionFailure, DiagnosticOperation.Selection, Texts.T("nav.rules"));

        HashSet<string>? journalIds = snapshot.MediaFailures.Count > 0
            ? snapshot.Work?.Media.Select(media => media.MediaIdentifier).ToHashSet(StringComparer.Ordinal) : null;
        if (snapshot.Work is { } work)
        {
            if (work.CapturePending && !work.ArchiveOnce && snapshot.Content?.CaptureFailure is null)
                problems.Add(new(Texts.T("nav.archive"), Texts.T("command.watch.check"), Texts.T("work.capturePending"), Source: thread.Url));
            var covered = work.Media.Where(item => ArchivePreviewMedia.IsPreviewVariant(item.Variant) && item.Status != MediaWorkStatus.Excluded)
                .Select(item => item.MediaIdentifier).ToHashSet(StringComparer.Ordinal);
            foreach (MediaWork item in work.Media)
            {
                if (item.Status == MediaWorkStatus.Excluded
                    || (!item.RequiresTargetConfirmation && (item.Status == MediaWorkStatus.Succeeded || item.ManualAttempt))
                    || (item.Status == MediaWorkStatus.Expired && item.FailureReason == MediaWorkFailureReason.ArchivedOriginalMissing
                        && covered.Contains(item.MediaIdentifier))) continue;
                snapshot.MediaFailures.TryGetValue(item.MediaIdentifier, out FailureInfo? failure);
                if (!item.RequiresTargetConfirmation && item.Status is not (MediaWorkStatus.NeedsIntervention or MediaWorkStatus.Expired)
                    && !item.HasFailure && item.HttpStatus is null && failure is null) continue;
                string cause = item is { FailureReason: null, HttpStatus: null, RequiresTargetConfirmation: false } && failure is not null
                    ? DiagnosticFailurePresentation.Short(failure, DiagnosticOperation.Media)
                    : WorkStatusFormatter.FormatCause(WorkStatusFormatter.ClassifyCause(item));
                string? detail = item.RequiresTargetConfirmation ? Texts.T("work.guidance.confirmLocation")
                    : item.FailureReason == MediaWorkFailureReason.SourceRemoved ? Texts.T("work.guidance.sourceRemoved")
                    : item.Failure ?? failure?.Message;
                string name = item.OriginalFileName ?? Path.GetFileName(item.DestinationPath);
                DateTimeOffset? failedAt = item.Status == MediaWorkStatus.Succeeded ? null : item.LastAttemptAt;
                string source = ReaderExternalLink.Parse(item.DownloadUrl) is null ? thread.Url : item.DownloadUrl;
                problems.Add(new(cause, string.IsNullOrWhiteSpace(name) ? Texts.T("work.unnamedMedia") : name,
                    detail, item.Attempts, failedAt, source, item, thread.WatchId));
            }
        }
        foreach (var (identifier, failure) in snapshot.MediaFailures)
        {
            if (journalIds?.Contains(identifier) == true) continue;
            problems.Add(new(DiagnosticFailurePresentation.Short(failure, DiagnosticOperation.Media),
                identifier, failure.Message, Source: thread.Url));
        }
        if (snapshot.Work is null && problems.Count == 0 && thread.IssueDetails.Length > 0)
            problems.Add(new(Texts.T("work.transferFailure"), thread.IssueDetails, Source: thread.Url));
        return problems.ToArray();

        void AddThreadFailure(FailureInfo? failure, DiagnosticOperation operation, string name, DateTimeOffset? failedAt = null,
            DiagnosticTarget? checkTarget = null)
        {
            if (failure is not null) problems.Add(new(DiagnosticFailurePresentation.Short(failure, operation), name,
                DiagnosticFailurePresentation.Inspector(failure, operation), FailedAt: failedAt, Source: thread.Url, CheckTarget: checkTarget));
        }
    }

    private Control CreateInspectorProblemRow(InspectorProblem problem)
    {
        string? detail = problem.Detail is { Length: > 0 } text ? DesktopLog.RedactText(text) : null;
        string timeUnknown = Texts.T("status.unknown");
        bool checkFailure = problem.CheckTarget != null;
        string? time = TimestampText.Detail(problem.FailedAt, includeSeconds: checkFailure);
        Grid row = new()
        {
            Classes = { "inspector-problem-row" }, ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            RowDefinitions = new RowDefinitions("Auto,Auto"), ColumnSpacing = WorkspaceMetrics.Space8, RowSpacing = WorkspaceMetrics.Space4
        };
        var name = new TrimTipTextBlock { Text = problem.Name, AlwaysTip = true };
        StackPanel description = new() { Spacing = WorkspaceMetrics.Space4, Children = { name } };
        row.Children.Add(description);
        if (problem.Media != null || problem.Finding != null || time != null)
        {
            string attempts = problem.Attempts?.ToString(Texts.Culture) ?? timeUnknown;
            string metadata = problem.Media != null || problem.Finding != null
                ? Texts.T("detail.problemAttempts", attempts) + " · " : string.Empty;
            string facts = metadata + Texts.T("detail.problemTime", time ?? timeUnknown);
            if (checkFailure)
            {
                TextBlock attempt = new() { Text = facts, Classes = { "workspace-meta" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
                AutomationProperties.SetLiveSetting(attempt, AutomationLiveSetting.Polite);
                description.Children.Add(attempt);
            }
            else description.Children.Add(new TrimTipTextBlock { Text = facts, Classes = { "workspace-meta", "inspector-problem-meta" } });
            ToolTip.SetTip(name, problem.Name + Environment.NewLine + facts);
        }
        ToolTip.SetTip(row, detail);
        if (detail != null) AutomationProperties.SetHelpText(row, detail);

        MinLineWrapPanel actions = new()
        {
            Classes = { "inspector-problem-actions" }, ItemSpacing = WorkspaceMetrics.Space4, LineSpacing = WorkspaceMetrics.Space4
        };
        if (problem.CheckTarget is { } target && GetWorkspaceSelection() is ThreadRow { IsHistorical: false })
        {
            Button check = AddAction("command.watch.check", () => OpenActions.Start(() => RunCheckTargetsAsync([target], retry: false,
                item => IsCurrentThreadProblem(problem) && IsCurrentDownloadTarget(item) && _session.CanRequestCheck(item)), "watch.check"));
            check.Bind(IsEnabledProperty, InspectorCheckButton.GetObservable(IsEnabledProperty));
        }
        if (problem.Media is { } media && problem.Watch is long watch)
        {
            if (GetWorkspaceSelection() is ThreadRow thread && CanRetryInspectorFile(thread, media))
                AddAction("detail.infoRetry", () => OpenActions.Start(() => RetryInspectorThreadMediaAsync(watch, media), "media.retry"));
            if (media.CommittedAssetId is { } asset && GetWorkspaceSelection() is ThreadRow localThread)
                AddAction("detail.problemOpenFile", () => OpenActions.Start(() => OpenInspectorProblemFileAsync(localThread.Snapshot.Id,
                    asset, media.DestinationPath, () => IsCurrentThreadProblem(problem)), "media.open-external"));
        }
        if (problem.Finding is { } finding)
        {
            if (finding.CanRetry)
                AddAction("detail.infoRetry", () => OpenActions.Start(() => RetryDownloadsWatcherProblemsAsync(finding), "media.retry"));
            if (finding.AssetId is { } asset && finding.LocalPath is { } path)
                AddAction("detail.problemOpenFile", () => OpenActions.Start(() => OpenDownloadsWatcherProblemFileAsync(finding, asset, path), "media.open-external"));
        }
        if (ReaderExternalLink.Parse(problem.Source) is { } uri)
            AddAction("detail.problemOpenSource", () =>
            {
                if (problem.Finding is { } finding)
                    OpenActions.Start(() => OpenDownloadsWatcherProblemSourceAsync(finding, uri), "location.open-source");
                else if (IsCurrentThreadProblem(problem)) OpenTarget(uri.AbsoluteUri);
            });

        if (actions.Children.Count > 0) row.Children.Add(actions);
        return new Border
        {
            Classes = { "workspace-card" }, Padding = new Thickness(WorkspaceMetrics.Space8),
            Margin = new Thickness(0, 0, 0, WorkspaceMetrics.Space4), Child = row
        };

        Button AddAction(string key, Action invoke)
        {
            string label = Texts.T(key);
            Button button = new() { Content = label, Classes = { "subtle" }, Padding = new Thickness(WorkspaceMetrics.Space4, WorkspaceMetrics.Space2) };
            AutomationProperties.SetName(button, label + " · " + problem.Name);
            button.Click += (_, _) => invoke();
            actions.Children.Add(button);
            return button;
        }
    }

    private static bool CanRetryInspectorFile(ThreadRow thread, MediaWork item) =>
        item.CanRequestRetry && DesktopSessionHost.HasRetriableMedia(thread.Snapshot.Work, item.MediaIdentifier)
        && thread.Snapshot.Work?.Media.Contains(item) == true;

    private bool IsCurrentThreadProblem(InspectorProblem problem) =>
        !_isClosing && !WorkspaceCommandBusy && InspectorProblemsBody.IsEffectivelyVisible && !IsDownloadsWatcherTab
        && InspectorProblemList.Items.OfType<InspectorProblemListItem>().Any(item => item.Problem == problem)
        && (problem.Watch is null || GetWorkspaceSelection() is ThreadRow thread && thread.WatchId == problem.Watch
            && thread.Snapshot.Work?.Media.Contains(problem.Media!) == true);

    private async Task OpenInspectorProblemFileAsync(ResourceId thread, string assetId, string path, Func<bool> current)
    {
        if (!current() || !Path.IsPathFullyQualified(path) || Path.GetDirectoryName(path) is not { } directory) return;
        DesktopSessionHost session = _session;
        MediaAssetSnapshot manifest = await session.OpenMediaManifestAsync(directory, CancellationToken.None);
        if (!ReferenceEquals(session, _session) || !current()) return;
        if (manifest.FindById(assetId) is not { } asset
            || (BooruMediaIdentity.TryGetPostKey(thread, out var post) && !BooruMediaProjection.IsTheOriginalOf(asset, post)))
        {
            ShowNotification(Texts.T("notification.error"), Texts.T("location.openFailed"), NotificationType.Warning,
                operation: "media.open-external");
            return;
        }
        await OpenMediaFileExternallyAsync(new GalleryEntry(new(thread, directory, assetId), manifest, asset,
            null, null, Historical: false, Unassigned: false));
    }
}
