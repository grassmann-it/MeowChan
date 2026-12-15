using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using MeowChan.Desktop.Controls;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Booru;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

internal sealed class BooruWatcherCheckReportExpander : Expander
{
    private const string TextPrefix = "booru.ui.watcher.checkReport.";
    private BooruWatcherCheckReportView? _report;
    private string? _language;
    private string? _query;

    internal Action<string>? OpenFinding { get; set; }
    internal bool GroupResults { get; init; }

    protected override Type StyleKeyOverride => typeof(Expander);

    internal BooruWatcherCheckReportExpander()
    {
        IsVisible = false;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        PropertyChanged += (_, args) =>
        {
            if (args.Property == IsExpandedProperty) RefreshDetails();
        };
    }

    internal void Update(BooruWatcherView watcher, BooruWatcherListModel list, BooruWorkspaceContent? content)
    {
        if (content?.Snapshot is not { State: BooruContentProfileState.Ready, Settings.MaximumRating: not null } snapshot
            || watcher.FindingsRevision != list.FindingsRevision
            || !ReferenceEquals(watcher.FindingsFilter, snapshot.Filter))
        {
            Clear();
            return;
        }

        BooruWatcherCheckReportView? report = watcher.LastCheckReport;
        string language = Texts.Language;
        bool languageChanged = _language != language;
        bool changed = !SameReport(_report, report);
        bool refreshDetails = IsExpanded && (Content is null || languageChanged || changed);
        _report = report;
        if (languageChanged || GroupResults && changed)
        {
            _language = language;
            string title = GroupResults && report is not null
                ? Texts.T("downloads.watcher.details.report", report.Rows.Count) : Texts.T(TextPrefix + "title");
            Header = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetName(this, title);
        }
        if (!string.Equals(_query, watcher.Query, StringComparison.Ordinal))
        {
            _query = watcher.Query;
            AutomationProperties.SetHelpText(this, watcher.Query);
        }
        IsVisible = true;
        if (refreshDetails) RefreshDetails();
    }

    private static bool SameReport(BooruWatcherCheckReportView? previous, BooruWatcherCheckReportView? current) =>
        ReferenceEquals(previous, current)
        || (previous is not null && current is not null && previous.FinishedAtUtc == current.FinishedAtUtc
            && previous.Kind == current.Kind && previous.Rows.SequenceEqual(current.Rows));

    private void RefreshDetails()
    {
        if (!IsExpanded || !IsVisible)
        {
            Content = null;
            return;
        }

        StackPanel details = new() { Spacing = 4 };
        if (_report is not { } report)
            details.Children.Add(ReportLine(Texts.T(TextPrefix + "missing")));
        else
        {
            details.Children.Add(ReportLine(Texts.T(TextPrefix + "finished", DisplayTime.Exact(report.FinishedAtUtc),
                Texts.T(TextPrefix + "kind" + report.Kind))));
            if (report.Kind == DanbooruWatcherCheckKind.Completed && report.Rows.Count == 0)
                details.Children.Add(ReportLine(Texts.T(TextPrefix + "empty")));
            if (GroupResults)
            {
                foreach (var group in report.Rows.GroupBy(row => row.State))
                {
                    details.Children.Add(ReportLine(Texts.T(TextPrefix + "state" + group.Key) + " · " + group.Count().ToString(Texts.Culture)));
                    var posts = new MinLineWrapPanel { ItemSpacing = 4, LineSpacing = 4 };
                    foreach (var row in group)
                    {
                        var chip = new Button
                        {
                            Content = "#" + row.PostId, Classes = { "subtle", "tnum" },
                            Padding = new Thickness(WorkspaceMetrics.Space8, WorkspaceMetrics.Space2),
                            [!Button.MinHeightProperty] = new DynamicResourceExtension("Workspace.Size.ControlCompact")
                        };
                        chip.Click += (_, _) => OpenFinding?.Invoke(row.PostId);
                        AutomationProperties.SetName(chip, Texts.T(TextPrefix + "row", row.PostId, Texts.T(TextPrefix + "state" + group.Key)));
                        posts.Children.Add(chip);
                    }
                    details.Children.Add(posts);
                }
            }
            else
                foreach (BooruWatcherCheckRowView row in report.Rows)
                    details.Children.Add(ReportLine(Texts.T(TextPrefix + "row", row.PostId,
                        Texts.T(TextPrefix + "state" + row.State))));
        }
        Content = details;
    }

    internal void Clear()
    {
        IsVisible = false;
        IsExpanded = false;
        Content = null;
        _query = null;
        _report = null;
        _language = null;
    }

    private static TextBlock ReportLine(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Classes = { "workspace-meta" }
    };
}
