using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Controls.Templates;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

/// <summary>
/// The details of one downloaded Danbooru medium, shared by the media page and the gallery. Everything shown comes
/// from the local catalog and the saved file: it never contacts the provider. The provider's rating and tags are
/// shown as provider data; a separate explicit action can copy selected claims to private tags.
/// </summary>
internal sealed class BooruMediaDetailsDialog : Window
{
    internal const string DialogName = "BooruMediaDetailsDialog";
    private readonly string _postId;
    private readonly string _providerName;
    // Every localized string of the built body, so a language change re-applies it without re-reading the catalog.
    private readonly List<Action> _textUpdates = new();
    private bool _closed;
    private readonly TextBlock _status = new() { Name = "BooruDetailsStatus", Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Func<bool>? _allowsContent;
    private bool _revoked;
    private readonly Func<Uri, Task> _open;
    private readonly Func<Uri, Task> _copy;
    private readonly Func<string, Task> _copyText;
    private readonly Func<string, (bool Opened, int? Limit)>? _useAsSearch;
    private readonly Func<bool>? _isSearchAvailable;
    private readonly Func<Window, Task<bool>>? _prepareSearch;
    private readonly List<ListBox> _tagLists = new();
    private readonly Dictionary<ListBox, BooruPostClaimTagCategory> _tagCategories = new();
    private readonly TextBlock _tagStatus = new() { Name = "BooruSourceTagStatus", Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _tagSelection = new() { Name = "BooruSourceTagSelection", TextWrapping = TextWrapping.Wrap };
    private readonly Button _copySelectedTags = new() { Name = "BooruCopySelectedTags", IsEnabled = false };
    private readonly Button _useAsSearchButton = new() { Name = "BooruUseAsSearch", IsEnabled = false };
    private readonly Button _promoteTags = new() { Name = "BooruPromoteTags", IsEnabled = false };
    private readonly Button _undoPromotion = new() { Name = "BooruUndoPromotion", IsVisible = false };
    private bool _promotionBusy;

    /// <param name="fileLines">File name, size and checksum of the saved original, already formatted by the caller.</param>
    /// <param name="details">The catalog's data for the post, or null when the catalog cannot be read right now.</param>
    /// <param name="open">Opens the post page in the browser; injected so tests never start a browser.</param>
    /// <param name="copyText">Puts source tags (or a search query) on the clipboard.</param>
    /// <param name="useAsSearch">Opens a checked query in a new Danbooru search tab or reports why it could not open.
    /// The live gate still has to admit the originating Booru composition.</param>
    /// <param name="isSearchAvailable">A live presentation/lifetime gate. It is evaluated while the source-tag action is
    /// built and again immediately before the handoff, so a hidden, unavailable or replaced Booru cannot receive a stale query.</param>
    /// <param name="prepareSearch">Completes any first-use choice before handing over the query.</param>
    internal BooruMediaDetailsDialog(string postId, IReadOnlyList<string> fileLines, BooruMediaDetails? details,
        Func<Uri, Task> open, Func<Uri, Task> copy, Func<string, Task> copyText, Func<string, (bool Opened, int? Limit)>? useAsSearch,
        Func<bool>? isSearchAvailable = null, Func<Window, Task<bool>>? prepareSearch = null, string? providerName = null,
        Func<bool>? allowsContent = null,
        Func<Window, IReadOnlyList<BooruPostClaimTag>, CancellationToken, Task<Func<CancellationToken, Task>?>>? promote = null)
    {
        _allowsContent = allowsContent;
        _open = open ?? throw new ArgumentNullException(nameof(open));
        _copy = copy ?? throw new ArgumentNullException(nameof(copy));
        _copyText = copyText ?? throw new ArgumentNullException(nameof(copyText));
        _useAsSearch = useAsSearch;
        _isSearchAvailable = isSearchAvailable;
        _prepareSearch = prepareSearch;
        Name = DialogName;
        _postId = postId;
        _providerName = providerName ?? Texts.T("booru.media.badge");
        Title = Texts.T("booru.media.detail.title", _postId, _providerName);
        // Modals plan MD2: a read-only modal details dialog on the form step (fitted to the screen). The title stands in
        // the title bar only, and a lone Close button is left out: × at the top right and Escape close it. An 80-tag list
        // is worth the maximize button this step offers.
        DialogWindow.Configure(this, DialogSize.M, modal: true);

        StackPanel body = new()
        {
            Classes = { "workspace-dialog-content" },
            [!MarginProperty] = new DynamicResourceExtension("Workspace.Inset.DialogBody")
        };
        StackPanel file = new() { Classes = { "workspace-section-header" }, Children = { Badges(details) } };
        foreach (string line in fileLines)
            file.Children.Add(new SelectableTextBlock { Text = line, TextWrapping = TextWrapping.Wrap });
        if (details == null) file.Children.Add(Note("BooruDetailsUnavailable", "booru.media.details.unavailable"));
        else file.Children.Add(PostRow(details));
        body.Children.Add(new Border { Classes = { "workspace-section" }, Child = file });
        if (details != null)
        {
            body.Children.Add(Section("BooruVersions", "booru.media.variants.heading", () => VariantLines(details), "booru.media.variants.note"));
            body.Children.Add(Section("BooruProvider", "booru.media.provider.heading", () => ProviderLines(details), "booru.media.provider.note"));
            body.Children.Add(Section("BooruFindings", "booru.media.findings.heading", () => FindingLines(details), "booru.media.findings.note"));
            body.Children.Add(new Border { Classes = { "workspace-section" }, Child = SourceTags(details, promote) });
            AutomationProperties.SetLiveSetting(_tagStatus, AutomationLiveSetting.Polite);
        }
        body.Children.Add(new Border { Classes = { "workspace-section" }, Child = OwnTags(details is not null && promote is not null) });
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        DialogWindow.Frame(this, DialogFrame.Build(header: null, body, footer: null), modal: true);
        DialogEscape.Attach(this);
        Texts.Changed += OnLanguageChanged;
        Closed += (_, _) => { _closed = true; Texts.Changed -= OnLanguageChanged; };
        // Like the other dialogs, start on the first action: the post page when the catalog has the post, otherwise the window.
        Opened += (_, _) => (_initialFocus ?? this).Focus();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => { if (!_closed && !_revoked) ApplyTexts(); });

    /// <summary>Re-applies every localized string of the built body; nothing here reads the catalog again.</summary>
    private void ApplyTexts()
    {
        Title = Texts.T("booru.media.detail.title", _postId, _providerName);
        foreach (Action update in _textUpdates) update();
        UpdateTagSelection();
    }

    private Control? _initialFocus;

    internal TextBlock Status => _status;
    internal TextBlock TagStatus => _tagStatus;

    /// <summary>
    /// The source-tag handoff is a presentation action, not a fallback provider operation. The
    /// live gate belongs to the host because only it knows whether the profile/plugin composition
    /// that opened this dialog still owns the target page.
    /// </summary>
    internal static bool IsSearchActionAvailable(Func<bool>? availability, Func<string, (bool Opened, int? Limit)>? handoff) =>
        handoff != null && (availability?.Invoke() ?? true);

    internal static (bool Opened, int? Limit) TryUseAsSearch(Func<bool>? availability, Func<string, (bool Opened, int? Limit)>? handoff, string query) =>
        IsSearchActionAvailable(availability, handoff) ? handoff!(query) : default;

    internal bool RefreshContentBoundary()
    {
        if (!_revoked && _allowsContent?.Invoke() != false) return true;
        _revoked = true;
        Content = null;
        Title = string.Empty;
        if (IsVisible) Close();
        return false;
    }

    private bool IsSearchActionAvailable() => !_revoked && IsSearchActionAvailable(_isSearchAvailable, _useAsSearch);

    private void RemoveUnavailableSearchAction()
    {
        _useAsSearchButton.IsEnabled = false;
        _useAsSearchButton.IsVisible = false;
    }

    private Control Badges(BooruMediaDetails? details)
    {
        WrapPanel row = new() { Name = "BooruBadges", Classes = { "workspace-tool-group" } };
        _textUpdates.Add(() => { row.Children.Clear(); AddBadges(row, details); });
        AddBadges(row, details);
        return row;
    }

    private void AddBadges(WrapPanel row, BooruMediaDetails? details)
    {
        row.Children.Add(Chip("BooruBadgeSource", _providerName));
        if (details == null) return;
        row.Children.Add(Chip("BooruBadgeRating", RatingText(details)));
        row.Children.Add(Chip("BooruBadgeOriginal", VariantText(details.Original)));
        if (details.IsDeleted) row.Children.Add(Chip("BooruBadgeDeleted", Texts.T("booru.post.deleted")));
        if (details.IsBanned) row.Children.Add(Chip("BooruBadgeBanned", Texts.T("booru.post.banned")));
    }

    // C1: static facts are chip badges (filled accent surface, chip outline), not tags.
    private static Border Chip(string name, string text) => WorkspaceChips.CreateBadge(name, text);

    private Control PostRow(BooruMediaDetails details)
    {
        TextBlock where = new() { Name = "BooruPostLine", Text = Texts.T("booru.media.detail.post", details.PostId), TextWrapping = TextWrapping.Wrap };
        if (details.PostUrl is not { } postUrl) return where;
        Button open = new() { Name = "BooruOpenPost", Content = Texts.T("booru.media.openPost") };
        Button copy = new() { Name = "BooruCopyPost", Content = Texts.T("booru.media.copyPost") };
        _textUpdates.Add(() =>
        {
            open.Content = Texts.T("booru.media.openPost");
            copy.Content = Texts.T("booru.media.copyPost");
        });
        CommandBindings.ShowIconBeforeText(open, "external-link", wrapLabel: true);
        CommandBindings.ShowIconBeforeText(copy, "copy", wrapLabel: true);
        ToolTip.SetTip(open, postUrl.AbsoluteUri);
        ToolTip.SetTip(copy, postUrl.AbsoluteUri);
        AutomationProperties.SetHelpText(open, postUrl.AbsoluteUri);
        AutomationProperties.SetHelpText(copy, postUrl.AbsoluteUri);
        _initialFocus = open;
        open.Click += async (_, _) => await RunAsync(() => _open(postUrl), null, "booru.media.openFailed");
        copy.Click += async (_, _) => await RunAsync(() => _copy(postUrl), "booru.media.copied", "booru.media.copyFailed");
        WrapPanel actions = new() { Classes = { "workspace-tool-group" }, Children = { open, copy } };
        var post = new PageHeader { Children = { where, actions } };
        PageHeader.SetRole(actions, PageHeaderRole.Actions);
        return new StackPanel { Name = "BooruPostRow", Classes = { "workspace-field" }, Children = { post, _status } };
    }

    private async Task RunAsync(Func<Task> action, string? successKey, string failureKey)
    {
        try
        {
            if (!RefreshContentBoundary()) return;
            await action();
            SetFeedback(_status, successKey == null ? null : Texts.T(successKey));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SetFeedback(_status, Texts.T(failureKey), error: true);
        }
    }

    private static void SetFeedback(TextBlock target, string? message, bool error = false)
    {
        target.Classes.Set("workspace-error", error);
        AutomationProperties.SetLiveSetting(target, error ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
        target.IsVisible = !string.IsNullOrEmpty(message);
        target.Text = message;
    }

    private static string VariantText(BooruMediaVariant variant) =>
        BooruMessages.MediaRole(variant.Role) + ": " + Texts.T("booru.media.variant." + variant.State);

    private static IEnumerable<string> VariantLines(BooruMediaDetails details) => details.Variants.Select(variant =>
    {
        List<string> parts = new() { VariantText(variant) };
        if (variant.Width is int width && variant.Height is int height) parts.Add(width + "×" + height);
        if (variant.ExpectedSize is long size) parts.Add(SizeText.Format(size));
        return string.Join(" · ", parts);
    });

    private static string RatingText(BooruMediaDetails details) => Texts.T("booru.rating.badge",
        details.RatingKnown ? BooruMessages.Rating(details.Rating) : Texts.T("booru.field.absent"));

    private static IEnumerable<string> ProviderLines(BooruMediaDetails details)
    {
        yield return RatingText(details);
        yield return details.Score is int score ? Texts.T("booru.media.provider.score", score) : Texts.T("booru.media.provider.score", Texts.T("booru.field.absent"));
        if (details.FavoriteCount is int favorites) yield return Texts.T("booru.media.provider.favorites", favorites);
        if (details.CreatedAtUtc is { } created) yield return Texts.T("booru.media.provider.created", TimestampText.Detail(created));
        if (!string.IsNullOrWhiteSpace(details.SourceClaim)) yield return Texts.T("booru.media.provider.source", details.SourceClaim!);
        yield return Texts.T("booru.media.provider.seen", TimestampText.Detail(details.FirstSeenAtUtc), TimestampText.Detail(details.LastSeenAtUtc));
    }

    internal static string FindingText(BooruMediaFinding finding)
    {
        List<string> parts = new() { BooruMessages.Finding(finding.Kind) };
        if (!string.IsNullOrEmpty(finding.Query)) parts.Add("“" + finding.Query + "”");
        parts.Add(TimestampText.Detail(finding.FoundAtUtc));
        if (finding.Watcher == BooruMediaWatcherStatus.Removed) parts.Add(Texts.T("booru.media.finding.watcherRemoved"));
        else if (finding.Watcher == BooruMediaWatcherStatus.Observing && finding.WatcherState != null)
            parts.Add(Texts.T("booru.media.finding.watcherState", WatcherStateText(finding.WatcherState)));
        return string.Join(" · ", parts);
    }

    private static string WatcherStateText(string state) =>
        Texts.T(BuiltInCatalog.English.ContainsKey("booru.watcher.state." + state) ? "booru.watcher.state." + state : "booru.watcher.state.Unknown");

    private static IEnumerable<string> FindingLines(BooruMediaDetails details) => details.Findings.Count == 0
        ? new[] { Texts.T("booru.media.findings.none") }
        : details.Findings.Select(FindingText);

    private Control SourceTags(BooruMediaDetails details,
        Func<Window, IReadOnlyList<BooruPostClaimTag>, CancellationToken, Task<Func<CancellationToken, Task>?>>? promote)
    {
        StackPanel panel = new() { Name = "BooruSourceTags", Classes = { "workspace-section-header" } };
        TextBlock heading = new() { Text = Texts.T("booru.tags.sourceLabel"), TextWrapping = TextWrapping.Wrap };
        heading.Classes.Add("section-title");
        _textUpdates.Add(() => heading.Text = Texts.T("booru.tags.sourceLabel"));
        panel.Children.Add(heading);
        if (details.Tags.Count == 0)
        {
            panel.Children.Add(Note("BooruSourceTagsNone", "booru.media.tags.none"));
            panel.Children.Add(Note("BooruSourceTagsNote", "booru.media.sourceTags.note"));
            return panel;
        }

        // Actions first, so they are reachable without scrolling past a long tag list. Copying never needs the provider.
        Button copyAll = new() { Name = "BooruCopyAllTags", Content = Texts.T("booru.media.tags.copyAll") };
        CommandBindings.EnsureIconBeforeText(copyAll, "copy", wrapLabel: true);
        copyAll.Click += async (_, _) => await CopyTagsAsync(details.Tags.Select(tag => tag.Name).ToArray());
        _copySelectedTags.Content = Texts.T("booru.media.tags.copySelected");
        _textUpdates.Add(() =>
        {
            copyAll.Content = Texts.T("booru.media.tags.copyAll");
            _copySelectedTags.Content = Texts.T("booru.media.tags.copySelected");
            _useAsSearchButton.Content = Texts.T("booru.media.tags.useAsSearch");
        });
        CommandBindings.EnsureIconBeforeText(_copySelectedTags, "copy", wrapLabel: true);
        ToolTip.SetShowOnDisabled(_copySelectedTags, true);
        _copySelectedTags.Click += async (_, _) => await CopyTagsAsync(SelectedTagNames());
        WrapPanel actions = new() { Name = "BooruSourceTagActions", Classes = { "workspace-toolbar" } };
        actions.Children.Add(copyAll);
        actions.Children.Add(_copySelectedTags);
        if (promote is not null)
        {
            _promoteTags.Content = Texts.T("tags.promotion.preview");
            _undoPromotion.Content = Texts.T("tags.promotion.undo");
            Func<CancellationToken, Task>? undo = null;
            _promoteTags.Click += async (_, _) => await RunPromotionAsync(async token =>
            {
                var next = await promote(this, SelectedSourceTags(), token);
                if (next is not null) undo = next;
                _undoPromotion.IsVisible = undo is not null;
            });
            _undoPromotion.Click += async (_, _) => await RunPromotionAsync(async token =>
            {
                if (undo is not null) await undo(token);
                undo = null;
                _undoPromotion.IsVisible = false;
            });
            actions.Children.Add(_promoteTags);
            actions.Children.Add(_undoPromotion);
        }
        if (IsSearchActionAvailable())
        {
            _useAsSearchButton.Content = Texts.T("booru.media.tags.useAsSearch");
            CommandBindings.EnsureIconBeforeText(_useAsSearchButton, "search", wrapLabel: true);
            ToolTip.SetShowOnDisabled(_useAsSearchButton, true);
            _useAsSearchButton.Click += (_, _) => OpenActions.Start(OpenSelectedTagDraftAsync, "booru.source-tags.open-search-draft");
            actions.Children.Add(_useAsSearchButton);
        }
        panel.Children.Add(actions);
        _tagSelection.Classes.Add("workspace-meta");
        panel.Children.Add(_tagSelection);
        panel.Children.Add(_tagStatus);

        foreach (IGrouping<BooruPostClaimTagCategory, BooruPostClaimTag> group in details.Tags.GroupBy(tag => tag.Category))
        {
            // The category names the group; each tag keeps the provider's exact spelling. Tags are selectable list items
            // (one tab stop per category, arrow keys inside), not tag chips of the user's own: C1 source-tag chips (dashed, category
            // mark), and a marked tag turns solid with a 2-px accent outline. The item keeps the tag's exact name for screen readers.
            string category = BooruMessages.TagCategory(group.Key);
            string[] names = group.Select(tag => tag.Name).ToArray();
            TextBlock title = new()
            {
                Name = "BooruSourceTagCategory", Text = category, VerticalAlignment = VerticalAlignment.Center,
                FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
                [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.TagCategory." + CategoryToken(group.Key))
            };
            Button copyCategory = new() { Name = "BooruCopyCategory:" + group.Key, Content = Texts.T("booru.media.tags.copyCategory") };
            CommandBindings.EnsureIconBeforeText(copyCategory, "copy", wrapLabel: true);
            AutomationProperties.SetName(copyCategory, Texts.T("booru.media.tags.copyCategoryFor", category));
            ToolTip.SetTip(copyCategory, Texts.T("booru.media.tags.copyCategoryFor", category));
            copyCategory.Click += async (_, _) => await CopyTagsAsync(names);
            PageHeader header = new() { Children = { title, copyCategory } };
            PageHeader.SetRole(copyCategory, PageHeaderRole.Actions);

            ListBox list = new()
            {
                Name = "BooruSourceTagList:" + group.Key, SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle,
                ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { ItemSpacing = WorkspaceTokens.Space(4), LineSpacing = WorkspaceTokens.Space(4) }),
                ItemsSource = names.Select(name => SourceTagItem(name, group.Key)).ToArray()
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            AutomationProperties.SetName(list, Texts.T("booru.media.tags.listFor", category));
            _textUpdates.Add(() =>
            {
                string name = BooruMessages.TagCategory(group.Key);
                title.Text = name;
                copyCategory.Content = Texts.T("booru.media.tags.copyCategory");
                string tip = Texts.T("booru.media.tags.copyCategoryFor", name);
                AutomationProperties.SetName(copyCategory, tip);
                ToolTip.SetTip(copyCategory, tip);
                AutomationProperties.SetName(list, Texts.T("booru.media.tags.listFor", name));
            });
            list.SelectionChanged += (_, _) => UpdateTagSelection();
            list.KeyDown += async (_, e) =>
            {
                if (e.Handled || !IsCopyGesture(e)) return;
                e.Handled = true;
                await CopyTagsAsync(SelectedTagNames());
            };
            _tagLists.Add(list);
            _tagCategories.Add(list, group.Key);
            panel.Children.Add(new StackPanel { Classes = { "workspace-field" }, Children = { header, list } });
        }
        panel.Children.Add(Note("BooruSourceTagsNote", "booru.media.sourceTags.note"));
        UpdateTagSelection();
        return panel;
    }

    private static ListBoxItem SourceTagItem(string name, BooruPostClaimTagCategory category)
    {
        ListBoxItem item = new() { Content = WorkspaceChips.CreateSourceTag(name, category, compact: false), Tag = name, Classes = { WorkspaceChips.Item } };
        AutomationProperties.SetName(item, name);
        return item;
    }

    private static string CategoryToken(BooruPostClaimTagCategory category) => category switch
    {
        BooruPostClaimTagCategory.Artist => "Artist",
        BooruPostClaimTagCategory.Copyright => "Copyright",
        BooruPostClaimTagCategory.Character => "Character",
        BooruPostClaimTagCategory.Meta => "Meta",
        _ => "General"
    };

    private bool IsCopyGesture(KeyEventArgs e) =>
        Application.Current?.PlatformSettings?.HotkeyConfiguration.Copy.Any(gesture => gesture.Matches(e))
        ?? (e.Key == Key.C && e.KeyModifiers == PlatformManners.Current.PrimaryKeyModifier);

    /// <summary>The marked source tags in the order the dialog lists them.</summary>
    internal IReadOnlyList<string> SelectedTagNames() => SelectedSourceTags().Select(tag => tag.Name).ToArray();

    private BooruPostClaimTag[] SelectedSourceTags() => _tagLists.SelectMany(list => list.Items.OfType<ListBoxItem>()
        .Where(item => item.IsSelected).Select(item => new BooruPostClaimTag((string)item.Tag!, _tagCategories[list]))).ToArray();

    private async Task RunPromotionAsync(Func<CancellationToken, Task> run)
    {
        if (_promotionBusy || !RefreshContentBoundary()) return;
        using var lifetime = new CancellationTokenSource();
        void Stop(object? sender, EventArgs args) => lifetime.Cancel();
        Closed += Stop;
        _promotionBusy = true;
        UpdateTagSelection();
        try { SetFeedback(_tagStatus, null); await run(lifetime.Token); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        { if (RefreshContentBoundary()) SetFeedback(_tagStatus, Texts.T(TagPromotionDialog.Error(error)), error: true); }
        finally { Closed -= Stop; _promotionBusy = false; UpdateTagSelection(); }
    }

    private void UpdateTagSelection()
    {
        int count = SelectedTagNames().Count;
        _copySelectedTags.IsEnabled = count > 0;
        _promoteTags.IsEnabled = count > 0 && !_promotionBusy;
        _undoPromotion.IsEnabled = !_promotionBusy;
        string? emptyReason = count == 0 ? Texts.T("booru.media.tags.search.none") : null;
        ToolTip.SetTip(_copySelectedTags, emptyReason);
        AutomationProperties.SetHelpText(_copySelectedTags, emptyReason);
        string searchTip = emptyReason ?? Texts.T("booru.media.tags.useAsSearch.tip");
        ToolTip.SetTip(_useAsSearchButton, searchTip);
        AutomationProperties.SetHelpText(_useAsSearchButton, searchTip);
        bool searchAvailable = IsSearchActionAvailable();
        _useAsSearchButton.IsEnabled = count > 0 && searchAvailable;
        if (!searchAvailable) _useAsSearchButton.IsVisible = false;
        _tagSelection.Text = count == 0 ? Texts.T("booru.media.tags.selection.none")
            : count > BooruSourceTagSearch.MaximumTags ? Texts.Count("booru.media.tags.selection.tooMany", count, count, BooruSourceTagSearch.MaximumTags)
            : Texts.Count("booru.media.tags.selection.count", count);
    }

    private async Task CopyTagsAsync(IReadOnlyList<string> names)
    {
        if (!RefreshContentBoundary()) return;
        if (names.Count == 0) { SetFeedback(_tagStatus, Texts.T("booru.media.tags.search.none")); return; }
        try
        {
            await _copyText(BooruSourceTagSearch.Written(names));
            SetFeedback(_tagStatus, Texts.Count("booru.media.tags.copied", names.Count));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SetFeedback(_tagStatus, Texts.T("booru.media.tags.copyFailed"), error: true);
        }
    }

    // The marked tags become an editable draft in a new Danbooru search tab.
    private async Task OpenSelectedTagDraftAsync()
    {
        if (!RefreshContentBoundary()) return;
        BooruTagSearchPlan plan = BooruSourceTagSearch.Plan(SelectedTagNames());
        switch (plan.Problem)
        {
            case BooruTagSearchProblem.NothingSelected: SetFeedback(_tagStatus, Texts.T("booru.media.tags.search.none")); return;
            case BooruTagSearchProblem.TooMany:
                SetFeedback(_tagStatus, Texts.T("booru.media.tags.search.tooMany", BooruSourceTagSearch.MaximumTags, plan.Count)); return;
            case BooruTagSearchProblem.Unusable:
                SetFeedback(_tagStatus, Texts.T("booru.media.tags.search.unusable", plan.Tag!)); return;
        }
        string query = plan.Query!;
        // Re-check immediately before invoking the host. A dialog can outlive a disabled plugin,
        // profile switch or the presentation preference; none of those states may hand a stale
        // query to the newly composed page (or silently turn this action into a copy operation).
        if (!IsSearchActionAvailable())
        {
            RemoveUnavailableSearchAction();
            return;
        }
        if (_prepareSearch != null && (!await _prepareSearch(this) || !IsVisible))
        {
            if (IsVisible && !IsSearchActionAvailable()) RemoveUnavailableSearchAction();
            return;
        }
        if (!RefreshContentBoundary()) return;
        (bool opened, int? limit) = TryUseAsSearch(_isSearchAvailable, _useAsSearch, query);
        if (opened) { Close(); return; }
        if (limit is { } count)
        {
            SetFeedback(_tagStatus, Texts.T("booru.tabs.limit", count));
            return;
        }
        // A host handoff that became stale while it was being resolved is not allowed to fall
        // through to the old copy fallback. Copying remains available through the explicit copy
        // actions above, but this button is no longer a Booru search action.
        if (!IsSearchActionAvailable())
        {
            RemoveUnavailableSearchAction();
            return;
        }
        try
        {
            if (!RefreshContentBoundary()) return;
            await _copyText(query);
            SetFeedback(_tagStatus, Texts.T("booru.media.tags.search.copied", query));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SetFeedback(_tagStatus, Texts.T("booru.media.tags.copyFailed"), error: true);
        }
    }

    private Control OwnTags(bool canPromote)
    {
        StackPanel panel = new() { Name = "BooruOwnTags", Classes = { "workspace-field" } };
        TextBlock heading = new() { Text = Texts.T("booru.media.ownTags.heading"), TextWrapping = TextWrapping.Wrap };
        heading.Classes.Add("section-title");
        _textUpdates.Add(() => heading.Text = Texts.T("booru.media.ownTags.heading"));
        panel.Children.Add(heading);
        panel.Children.Add(Note("BooruOwnTagsNote", canPromote ? "tags.promotion.sourceHint" : "booru.media.ownTags.unavailable"));
        return panel;
    }

    private Control Section(string name, string headingKey, Func<IEnumerable<string>> lines, string noteKey)
    {
        StackPanel panel = new() { Name = name, Classes = { "workspace-field" } };
        TextBlock title = new() { Text = Texts.T(headingKey), TextWrapping = TextWrapping.Wrap };
        title.Classes.Add("section-title");
        panel.Children.Add(title);
        List<SelectableTextBlock> blocks = new();
        foreach (string line in lines())
        {
            SelectableTextBlock text = new() { Name = name + "Line", Text = line, TextWrapping = TextWrapping.Wrap };
            blocks.Add(text);
            panel.Children.Add(text);
        }
        panel.Children.Add(Note(name + "Note", noteKey));
        _textUpdates.Add(() =>
        {
            title.Text = Texts.T(headingKey);
            int index = 0;
            foreach (string line in lines())
            {
                if (index < blocks.Count) blocks[index].Text = line;
                index++;
            }
        });
        return new Border { Classes = { "workspace-section" }, Child = panel };
    }

    private TextBlock Note(string name, string key)
    {
        TextBlock note = new() { Name = name, Text = Texts.T(key), TextWrapping = TextWrapping.Wrap };
        note.Classes.Add("workspace-meta");
        _textUpdates.Add(() => note.Text = Texts.T(key));
        return note;
    }
}
