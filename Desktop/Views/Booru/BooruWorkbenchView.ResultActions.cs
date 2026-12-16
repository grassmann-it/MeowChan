using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    private enum ResultAction { Load, Cancel, Retry, ShowInMedia, FindSimilar, Open, Copy }

    private sealed record ResultCommand(
        ResultAction Action, string Prefix, string Label, string Name, string Icon, string Tip,
        string? WorkViewId = null, string? Reason = null);

    private readonly record struct ResultLinkScope(BooruResultTarget Target, object? Tab);

    private sealed record ResultStatus(Border Card, Action<BooruResultRowView> Present, Func<bool>? CanReplaceActions = null);

    private readonly Dictionary<BooruPostKey, ResultStatus> _resultStatuses = new();

    private static bool ResultStatusChanged(BooruResultRowView previous, BooruResultRowView current) =>
        previous.Load != current.Load || previous.LoadCode != current.LoadCode || previous.Local != current.Local;

    private bool TryUpdateResultStatuses(ImmutableArray<BooruResultRowView> rows)
    {
        if (_resultView == BooruResultView.Gallery || _renderedRows.IsDefault || _renderedRows.Length != rows.Length)
            return false;
        IReadOnlyList<Control> cards = ResultCards;
        if (cards.Count != rows.Length) return false;

        // Validate the entire visible page before changing any controls. Structural, authorization and
        // media-evidence changes still use the full render path.
        List<(ResultStatus Status, BooruResultRowView Row)> changed = new();
        for (int i = 0; i < rows.Length; i++)
        {
            BooruResultRowView previous = _renderedRows[i], current = rows[i];
            if (!ReferenceEquals(previous.Post, current.Post) || previous.Media != current.Media) return false;
            if (!ResultStatusChanged(previous, current)) continue;
            BooruPostKey post = current.Post.Identity;
            if (_resultView == BooruResultView.Grid && _tileSize == MediaTileSize.Large && _decodeSavedOriginal is not null
                && (previous.Load == BooruRowLoad.AlreadyLoaded || current.Load == BooruRowLoad.AlreadyLoaded))
                return false;
            if ((previous.LocalState == BooruLocalState.ContentBlocked) != (current.LocalState == BooruLocalState.ContentBlocked)
                || !_resultStatuses.TryGetValue(post, out ResultStatus? status) || !ReferenceEquals(cards[i], status.Card)
                || status.CanReplaceActions?.Invoke() == false
                || !_resultPreviews.TryGetValue(post, out ResultPreview? preview)
                || preview.Presentation.Treatment != PreviewTreatment(current.Post))
                return false;
            changed.Add((status, current));
        }

        _resultMiddleClick.Cancel();
        foreach (var (status, row) in changed)
        {
            ContextMenuHost.InstalledOn(status.Card)?.Close();
            if (_sidebarContent is { } content && ReferenceEquals(content.Row.Post, row.Post))
            {
                _sidebarPictureMenu?.Close();
                _sidebarViewMenu?.Close();
            }
            status.Present(row);
        }
        return true;
    }

    private ResultLinkScope? CaptureResultLink(BooruResultTarget? target) =>
        target != null ? new(target, _tabs.SelectedItem) : null;

    private bool IsCurrentResultLink(ResultLinkScope scope) =>
        !_closed && ReferenceEquals(scope.Tab, _tabs.SelectedItem) && _model.Search.ResultRow(scope.Target) != null;

    private BooruAttribution? CreateAttribution(BooruPostView post, ResultActions result)
    {
        if (post.SourceId != DerpibooruRules.SourceId && SzurubooruSource.Host(post.SourceId) is null) return null;
        BooruAttribution credit = new()
        {
            OpenSource = url =>
            {
                if (result.IsCurrent() && _model.Search.IsMediaAllowed(result.Target.Post))
                    OpenActions.Start(() => OpenLinkAsync(url, result.Target), "booru.attribution");
            }
        };
        credit.Present(post);
        return credit;
    }

    private Task ShowResultInMediaAsync(BooruResultTarget target)
    {
        ResultLinkScope scope = new(target, _tabs.SelectedItem);
        return ShowInMediaAsync(target.Post.Identity, () => IsCurrentResultLink(scope), scope);
    }

    private Task FindResultSimilarAsync(BooruResultTarget target)
    {
        ResultLinkScope scope = new(target, _tabs.SelectedItem);
        return FindSimilarAsync(target.Post.Identity, () => IsCurrentResultLink(scope), scope);
    }

    /// <summary>One binding shared by the tile or list row and every surface that acts on it.</summary>
    private sealed class ResultActions(BooruWorkbenchView owner, BooruResultTarget target)
    {
        private readonly string? _url = BooruPostLinks.TryCanonical(target.Post, out string url) ? url : null;

        internal BooruResultTarget Target => target;
        internal string PostId => target.Post.PostId;
        internal bool IsCurrent() => owner.IsSearchItem(owner._tabs.SelectedItem) && CurrentRow() != null;

        internal MediaSourceMenuData SourceMenuData(BooruPostView post) =>
            new(MediaSourceMenu.PublicUrl(post.OriginalAccess == BooruOriginalAccess.Available ? post.Original?.Url?.OriginalString : null)
                ?? _url ?? post.PostUrl?.OriginalString, post.Tags.Select(tag => tag.Name));

        internal Task CopyTagTextAsync(string text) => owner._model.Services.Links.Copy?.Invoke(text)
            ?? MenuClipboard.CopyAsync(owner, text);

        internal string? AttributionText(BooruResultRowView row) => BooruAttribution.Citation(row.Post, _url);

        internal void CopyAttribution()
        {
            if (CurrentRow() is not { } row || AttributionText(row) is not { } text) return;
            OpenActions.Start(() => owner.CopyBooruTextAsync(text, target,
                ("booru.ui.attribution.copied", string.Empty, false), "ctxmenu.copyFailed"), "booru.attribution.copy");
        }

        internal Task OpenImageSearchAsync(string address) => owner._model.Services.Links.Open(address);

        internal bool HasFindSimilarHost => owner._findSimilar != null;

        internal (bool Available, string? Reason) EvaluateFindSimilar(BooruResultRowView row)
        {
            if (owner._findSimilar == null) return (false, MediaMenuReasons.Unavailable);
            if (owner._model.Search.PublishedResultMedia(target, row) is { } media)
                return media switch
                {
                    _ when row.LocalState == BooruLocalState.ContentBlocked => (false, MediaMenuReasons.Unavailable),
                    _ when row.Load != BooruRowLoad.AlreadyLoaded => (false, MediaMenuReasons.NotSaved),
                    BooruResultMediaStatus.Unavailable => (false, MediaMenuReasons.Unavailable),
                    BooruResultMediaStatus.SavedPhoto => (true, null),
                    BooruResultMediaStatus.SavedNotPhoto => (false, Texts.T("phash.menu.reason.notPhoto")),
                    _ => (false, MediaMenuReasons.NotSaved)
                };
            if (!owner._model.Search.IsMediaAllowed(row.Post)) return (false, MediaMenuReasons.Unavailable);
            if (row.Load != BooruRowLoad.AlreadyLoaded) return (false, MediaMenuReasons.NotSaved);
            if (owner._canFindSimilar is { } probe) return probe(target.Post.Identity);
            if (owner._isPostSavedInMedia != null && !owner._isPostSavedInMedia(target.Post.Identity))
                return (false, MediaMenuReasons.NotSaved);
            return SupportsSimilarity(row)
                ? (true, null) : (false, Texts.T("phash.menu.reason.notPhoto"));
        }

        internal bool MayOfferFindSimilar(BooruResultRowView row) =>
            HasFindSimilarHost && (owner._canFindSimilar != null || SupportsSimilarity(row));

        private bool CanShowInMedia(BooruResultRowView row)
        {
            if (row.Load != BooruRowLoad.AlreadyLoaded || owner._showInMedia is null) return false;
            return owner._model.Search.PublishedResultMedia(target, row) switch
            {
                null => owner._isPostSavedInMedia?.Invoke(target.Post.Identity) != false,
                BooruResultMediaStatus.SavedWithoutDirectory or BooruResultMediaStatus.SavedNotPhoto
                    or BooruResultMediaStatus.SavedPhoto => true,
                _ => false
            };
        }

        private static bool SupportsSimilarity(BooruResultRowView row)
        {
            string? ext = row.Post.Original?.Extension;
            SavedMediaKind kind = SavedMediaTypes.Classify(string.IsNullOrWhiteSpace(ext) ? string.Empty : "original." + ext.TrimStart('.'));
            return PhotoSimilarityMenu.IsSupportedKind(kind);
        }

        internal bool CanRun(ResultAction action) => CurrentRow() is { } row && IsAvailable(action, row);

        internal bool IsAvailable(ResultAction action, BooruResultRowView row) => action switch
        {
            ResultAction.Load => row.CanLoad && !row.CanRetry,
            ResultAction.Cancel => row.CanCancel,
            ResultAction.Retry => row.CanRetry,
            ResultAction.ShowInMedia => CanShowInMedia(row),
            ResultAction.FindSimilar => EvaluateFindSimilar(row).Available,
            ResultAction.Open or ResultAction.Copy => _url != null,
            _ => false
        };

        internal bool Run(ResultAction action)
        {
            if (!CanRun(action)) return false;
            OpenActions.Start(() => ExecuteAsync(action), "booru.result." + action);
            return true;
        }

        private Task ExecuteAsync(ResultAction action) => action switch
        {
            ResultAction.Load => owner._model.Search.LoadOriginalAsync(PostId, target),
            ResultAction.Cancel => owner._model.Search.CancelOriginalAsync(PostId, target),
            ResultAction.Retry => owner._model.Search.RetryOriginalAsync(PostId, target),
            ResultAction.ShowInMedia => owner.ShowResultInMediaAsync(target),
            ResultAction.FindSimilar => owner.FindResultSimilarAsync(target),
            ResultAction.Open => owner.OpenLinkAsync(_url!, target),
            ResultAction.Copy => owner.CopyLinkAsync(_url!, target),
            _ => Task.CompletedTask
        };

        internal ResultCommand LoadCommand(BooruResultRowView row)
        {
            bool withdrawn = row.Post.IsDeleted || row.Post.IsBanned;
            string original = BooruText.Original(row.Post.OriginalAccess, withdrawn, row.Post.SourceId);
            string? reason = row.Post.OriginalAccess != BooruOriginalAccess.Available ? original : BooruText.LocalLoad(row);
            string loadName = Texts.T("booru.ui.loadFor", PostId);
            return new(ResultAction.Load, LoadPrefix, Texts.T("booru.ui.load"), loadName, CardMenuIcons.Load,
                reason ?? loadName + Environment.NewLine + original, "booru.result.load", reason);
        }

        internal IEnumerable<ResultCommand> Commands(BooruResultRowView row)
        {
            string postTitle = Texts.T("booru.ui.post.title", PostId);
            string cancel = Texts.T("booru.ui.cancel");
            string cancelName = $"{cancel}: {postTitle}";
            ResultCommand load = LoadCommand(row);
            string? reason = load.Reason;
            string retry = BooruText.RetryOriginal(row);

            if (row.CanRetry)
                yield return new(ResultAction.Retry, RetryLoadPrefix, retry, $"{retry}: {postTitle}", CardMenuIcons.Retry,
                    reason ?? $"{retry}: {postTitle}", "booru.result.retry", reason);
            if (row.CanCancel)
                yield return new(ResultAction.Cancel, CancelLoadPrefix, cancel, cancelName, CardMenuIcons.Cancel,
                    row.CanRetry ? cancelName : reason ?? cancelName, "booru.result.cancel", row.CanRetry ? null : reason);
            if (!row.CanRetry && !row.CanCancel)
                yield return load;

            foreach (ResultCommand link in LinkCommands()) yield return link;
            if (IsAvailable(ResultAction.ShowInMedia, row))
            {
                string name = Texts.T("booru.ui.result.showInMediaFor", PostId);
                yield return new(ResultAction.ShowInMedia, ShowInMediaPrefix, Texts.T("booru.ui.result.showInMedia"), name,
                    CommandCatalog.Get("thread.show-in-media").Icon, name);
            }
            if (IsAvailable(ResultAction.FindSimilar, row)) yield return FindSimilarCommand();
        }

        internal ResultCommand FindSimilarCommand()
        {
            string label = CommandCatalog.Label(PhotoSimilarityMenu.CommandId);
            string name = $"{label}: {Texts.T("booru.ui.post.title", PostId)}";
            string tip = CommandBindings.Tooltip(PhotoSimilarityMenu.CommandId, visibleLabel: name, keyContext: "booru");
            return new(ResultAction.FindSimilar, FindSimilarPrefix, label, name, CommandCatalog.Get(PhotoSimilarityMenu.CommandId).Icon, tip);
        }

        internal IEnumerable<ResultCommand> LinkCommands()
        {
            if (_url == null) yield break;
            yield return new(ResultAction.Open, OpenPostPrefix, Texts.T("booru.media.openPost"),
                Texts.T("booru.ui.post.openFor", PostId), CommandCatalog.Get("post.open-source").Icon,
                Texts.T("booru.ui.post.openTip", _url, BooruText.ProviderName(target.Post.SourceId)), "booru.result.open");
            yield return new(ResultAction.Copy, CopyLinkPrefix, Texts.T("booru.media.copyPost"),
                Texts.T("booru.ui.post.copyFor", PostId), CommandCatalog.Get("post.copy-link").Icon,
                Texts.T("booru.ui.post.copy") + Environment.NewLine + _url, "booru.result.copy-link");
        }

        internal BooruResultRowView? CurrentRow() => owner._closed ? null : owner._model.Search.ResultRow(target);
    }

    private ResultActions BindResult(BooruSearchView view, BooruResultRowView row) =>
        new(this, BooruResultTarget.From(view, row));

    private void AddResultCommands(BooruResultRowView row, ResultActions result, Panel actions)
    {
        bool primary = true;
        foreach (ResultCommand command in result.Commands(row))
        {
            Button button = new() { Name = command.Prefix + result.PostId, Content = command.Label };
            if (command.Action is ResultAction.Open or ResultAction.Copy)
            {
                button.Classes.Add("ghost");
                IconButtons.Apply(button, command.Action == ResultAction.Copy ? "copy" : command.Icon, command.Name);
                SizeCompactAction(button);
            }
            else
            {
                if (primary) button.Classes.Add("primary");
                if (command.Action is ResultAction.ShowInMedia or ResultAction.FindSimilar) button.Classes.Add("ghost");
                CompactAction(button, command.Icon);
            }
            primary = false;
            button.IsEnabled = result.IsAvailable(command.Action, row);
            AutomationProperties.SetAutomationId(button, button.Name);
            AutomationProperties.SetName(button, command.Name);
            ToolTip.SetTip(button, command.Tip);
            ToolTip.SetShowOnDisabled(button, true);
            if (command.Reason != null) AutomationProperties.SetHelpText(button, command.Reason);
            button.Click += (_, _) => { if (result.IsCurrent()) result.Run(command.Action); };
            if (command.WorkViewId is { } id) RegisterWorkViewAction(button, id, _resultWorkViewButtons);
            actions.Children.Add(button);
        }
    }
}
