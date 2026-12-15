using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    internal int StampOmittedEntries { get; init; }
    internal int? StampScopeTotal { get; init; }
    internal Func<IReadOnlyList<GalleryEntry>, bool>? AllowsStampWrite { get; init; }

    private MediaStampBar? _galleryStampBar;
    private MediaStampRun? _galleryStampRun;
    private QuickTagPopover? _galleryBulkTagPopover;
    private Button? _galleryMarkAll;
    private bool _galleryStampBusy;

    private void InstallGalleryStampBar(StackPanel section)
    {
        if (_tagging != null) return;
        MediaStampBar bar = new("GalleryStamp", "gallery", StartGalleryStampCommand, StartGalleryStampUndo, MediaStampBarLayout.List);
        _galleryStampBar = bar;
        section.Children.Add(new StackPanel
        {
            Spacing = section.Spacing,
            Children =
            {
                new Border { Classes = { "thread-dock-rule" }, Height = 1, IsHitTestVisible = false },
                bar
            }
        });
        Button markAll = new() { Name = "GalleryMarkAll" };
        Avalonia.Automation.AutomationProperties.SetAutomationId(markAll, "GalleryMarkAll");
        markAll.Click += (_, _) => MarkGalleryScope();
        _galleryMarkAll = markAll;
        bar.AddPreparingAction(markAll, "media.select-all");
        if (_tagController != null) _tagController.Session.Updated += UpdateGalleryStampBar;
        UpdateGalleryStampBar();
    }

    private void ReleaseGalleryStampBar()
    {
        if (_galleryStampBar is not { } bar) return;
        if (_tagController != null) _tagController.Session.Updated -= UpdateGalleryStampBar;
        _galleryStampBar = null;
        _galleryMarkAll = null;
        _galleryBulkTagPopover?.Close(QuickTagPopoverCloseReason.Stale);
        if (bar.Parent is StackPanel batch && batch.Parent is StackPanel dockBody) dockBody.Children.Remove(batch);
    }

    private bool GalleryStampBlocked => _terminalRetirement || _viewerInteractionStopped || _sessionCancellation.IsCancellationRequested
        || _tagging != null || _galleryStampBusy || _galleryBulkTagPopover != null || _tagSurface?.Session.Busy == true;

    private readonly record struct GalleryStampItem(GalleryEntry Entry, MediaTagSubject Subject);

    private GalleryStampItem[] GalleryStampItems(IGalleryTagPanelOwner owner, bool recheck = false)
    {
        IReadOnlyList<GalleryEntry> entries = owner.Entries;
        if (recheck && AllowsMedia is { } allowsMedia) entries = entries.Where(allowsMedia).ToArray();
        return entries.Select(entry => (Entry: entry, Subject: owner.SubjectOf(entry, out _)))
            .Where(item => item.Subject != null)
            .Select(item => new GalleryStampItem(item.Entry, item.Subject!))
            .ToArray();
    }

    private bool AllowsGalleryStampWrite(GalleryStampItem[] items, IReadOnlyList<MediaTagSubject> subjects)
    {
        // The panel's write token covers changes to the gallery list. Recheck the entries of this batch
        // against the content filter as well, even when the gallery has yet to process a rating change.
        HashSet<MediaTagSubject> written = subjects.Select(MediaTagSubjects.WithoutRegistration).ToHashSet();
        GalleryEntry[] targets = items.Where(item => written.Contains(MediaTagSubjects.WithoutRegistration(item.Subject)))
            .Select(item => item.Entry).ToArray();
        return (AllowsMedia is not { } allowsMedia || targets.All(allowsMedia))
            && AllowsStampWrite?.Invoke(targets) != false;
    }

    private int GalleryScopeTotal(IGalleryTagPanelOwner owner) =>
        StampScopeTotal ?? (owner.Entries.Count + Math.Max(StampOmittedEntries, ThreadPositions?.Unavailable ?? 0));

    private void UpdateGalleryStampBar()
    {
        if (_galleryStampBar is not { } bar || _tagOwner is not { } owner) return;
        GalleryStampItem[] items = GalleryStampItems(owner);
        var snapshot = _tagSurface?.Session.Snapshot ?? (items.Length == 0 ? null
            : owner.OpenSelectionTarget([items[0].Subject], out _)?.Snapshot);
        string? reason = GalleryStampBlocked || snapshot == null ? Texts.T("tags.unavailable") : null;
        string? allReason = reason ?? (items.Length == 0 ? Texts.T("media.selection.note.noneSaved") : null);
        string? selectionReason = reason ?? (_marks is { Count: > 0 } ? null : Texts.T("media.selection.reason.none"));
        IReadOnlyList<PrivateTagDefinition> stamp = owner.Stamp?.Resolve(snapshot) ?? Array.Empty<PrivateTagDefinition>();
        bar.ShowStampPreview(stamp.Select(tag => tag.Name.Display).ToArray());
        bar.Show(MediaStampRun.ScopeLabel(items.Length, GalleryScopeTotal(owner)), stamp.Count,
            allReason, selectionReason, _galleryStampRun, GalleryStampBlocked);

        if (_galleryMarkAll is { } markAll && _marks is { } marks)
        {
            int count = items.Select(item => item.Subject).Distinct().Count();
            string? markReason = allReason ?? (count > marks.Limit ? Texts.T("tags.quick.marked.announce.limit", marks.Limit) : null);
            markAll.Content = CommandCatalog.Label("media.select-all");
            markAll.IsEnabled = markReason == null;
            string tip = CommandBindings.Tooltip("media.select-all", markReason, keyContext: "gallery");
            ToolTip.SetTip(markAll, tip);
            Avalonia.Automation.AutomationProperties.SetHelpText(markAll, tip);
        }
    }

    private void MarkGalleryScope()
    {
        if (GalleryStampBlocked || _tagOwner is not { } owner || _tagController is not { } controller || _tagSurface is not { } surface) return;
        GalleryStampItem[] items = GalleryStampItems(owner, recheck: true).DistinctBy(item => item.Subject).ToArray();
        if (items.Length == 0 || items.Length > controller.Marks.Limit) return;
        controller.ClearMarks();
        foreach (GalleryStampItem item in items) controller.Marks.Mark(item.Subject, item.Entry);
        RetargetForMarks(controller, surface);
    }

    private bool RouteGalleryStampKey(KeyEventArgs e)
    {
        if (_galleryStampBar == null) return false;
        foreach (string command in new[] { MediaStampBar.TagAll, MediaStampBar.StampAll, QuickTagCommands.StampApply, "media.select-all" })
        {
            bool matches = command == QuickTagCommands.StampApply
                ? _marks is { Count: > 0 } && ShortcutService.Current.Matches(e, command)
                : CommandBindings.Matches(e, command);
            if (!matches) continue;
            if (command == "media.select-all") MarkGalleryScope();
            else StartGalleryStampCommand(command, _threadDock is { IsExpanded: false } dock ? dock.Header : _galleryStampBar);
            e.Handled = true;
            return true;
        }
        return false;
    }

    private void StartGalleryStampCommand(string command, Control origin)
    {
        if (GalleryStampBlocked || _tagOwner is not { } owner || _tagController is not { } controller) return;
        CancellationToken writeToken = controller.WriteToken;
        GalleryStampItem[] items = GalleryStampItems(owner, recheck: true);
        int total = GalleryScopeTotal(owner);
        if (command == QuickTagCommands.StampApply && _marks is { Count: > 0 } marks)
        {
            items = items.Where(item => marks.IsMarked(item.Subject)).DistinctBy(item => item.Subject).ToArray();
            total = marks.Count;
        }
        else if (command == QuickTagCommands.StampApply) return;

        if (items.Length == 0 || owner.OpenSelectionTarget(items.Select(item => item.Subject).Distinct().ToArray(), out _,
            subjects => AllowsGalleryStampWrite(items, subjects)) is not { } target) return;
        int files = items.Length;
        string CountLabel() => MediaStampRun.ScopeLabel(files, total);
        TagContext context = QuickTagPopoverContext.ContextOf(items[0].Entry, owner.Entries, threadTitle: null) with { Sha256 = null };
        QuickTagPopoverOptions options = new()
        {
            Quick = owner.Options,
            Stamp = owner.Stamp,
            Recent = owner.Recent,
            ReadSourceTags = owner.ReadSourceTags,
            TooltipKeyContext = "gallery"
        };
        if (command == MediaStampBar.TagAll)
        {
            OpenGalleryBulkTags(origin, target, options, context, CountLabel, writeToken);
            return;
        }
        if (options.Stamp?.Resolve(target.Snapshot).Count is not > 0) return;
        MediaStampRun run = new(options, target, CountLabel, _galleryStampRun);
        _galleryStampRun = run;
        OpenActions.Start(() => RunGalleryStampAsync(async token =>
        {
            _galleryStampRun = await run.ApplyAsync(token);
        }, writeToken), command);
    }

    private void OpenGalleryBulkTags(Control origin, IQuickTagTarget target, QuickTagPopoverOptions options, TagContext context, Func<string> countLabel,
        CancellationToken writeToken)
    {
        QuickTagPopover popover = QuickTagPopover.Open(origin, options.NewSession(target), string.Empty, options with
        {
            FormatTargetLabel = countLabel,
            Suggestions = new GalleryTagPanelSuggestions(_tagOwner?.ContextOptions) { Context = context, Recent = _tagOwner?.Recent is { } recent ? recent.Snapshot : null },
            IsCurrent = () => !_terminalRetirement && !_sessionCancellation.IsCancellationRequested && _tagPanelOpen && !writeToken.IsCancellationRequested,
            AdvancedAvailable = false,
            FocusFallback = method => origin.Focus(method)
        });
        if (popover.Surface is { } surface)
        {
            CancellationTokenSource writes = CancellationTokenSource.CreateLinkedTokenSource(writeToken, _sessionCancellation);
            surface.WriteToken = writes.Token;
            popover.WhenClosed(() => { using (writes) writes.Cancel(); });
        }
        _galleryBulkTagPopover = popover;
        int navigation = _threadDockNavigation;
        QuickTagSession? session = popover.Surface?.Session;
        UpdateGalleryStampBar();
        popover.WhenClosed(() =>
        {
            _galleryBulkTagPopover = null;
            if (_terminalRetirement) return;
            if (navigation == _threadDockNavigation && session?.Status is { Kind: not QuickTagStatusKind.None } status)
                _threadDockResult = () => status.Text;
            ReloadTagPanel();
            UpdateGalleryStampBar();
        });
    }

    private void StartGalleryStampUndo()
    {
        if (GalleryStampBlocked || _galleryStampRun is not { CanUndo: true } run || _tagController is not { } controller) return;
        CancellationToken writeToken = controller.WriteToken;
        OpenActions.Start(() => RunGalleryStampAsync(run.UndoAsync, writeToken), "gallery.stamp.undo");
    }

    private async Task RunGalleryStampAsync(Func<CancellationToken, Task> action, CancellationToken writeToken)
    {
        int navigation = _threadDockNavigation;
        using CancellationTokenSource writes = CancellationTokenSource.CreateLinkedTokenSource(writeToken, _sessionCancellation);
        _galleryStampBusy = true;
        // A previous success is not a verdict for the scope still being checked.
        _threadDockResult = null;
        RefreshThreadDockSummary();
        UpdateGalleryStampBar();
        try { await action(writes.Token); }
        finally
        {
            _galleryStampBusy = false;
            if (!_terminalRetirement)
            {
                if (navigation == _threadDockNavigation) _threadDockResult = _galleryStampRun?.CaptureDockStatus();
                ReloadTagPanel();
                UpdateGalleryStampBar();
            }
        }
    }
}
