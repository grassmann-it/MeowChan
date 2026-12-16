using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;

namespace MeowChan.Desktop.Booru;

/// <summary>What a key on a focused Booru hit asks for.</summary>
internal enum BooruHitKey { None, Activate, Previous, Next, First, Last, PageUp, PageDown,
    /// <summary>Tile view only: the closest tile one row up or down.</summary>
    RowUp, RowDown }

/// <summary>
/// The key routing of the Booru hit cards (interaction audit V11), without any control state so it can be checked on its own.
/// Enter is the card's primary action wherever the focus is not on a part with its own meaning (a button, selectable text);
/// navigation keys move between hits from the card or its masked preview. The context keys (Menu, Shift+F10 and the
/// rebindable command) are not routed here: <see cref="ContextMenuHost"/> owns them.
/// </summary>
internal static class BooruHitKeys
{
    internal static BooruHitKey Route(KeyEventArgs e, Avalonia.Visual card, bool shortcutCapture = false, bool tiles = false,
        BooruPreviewPresentation? preview = null)
    {
        if (e.Handled || shortcutCapture || e.KeyModifiers != KeyModifiers.None) return BooruHitKey.None;
        if (ItemActivation.IsPrimaryKey(e))
            return ItemActivation.IsOwnedByInteractivePart(e.Source, card) ? BooruHitKey.None : BooruHitKey.Activate;
        if (!ReferenceEquals(e.Source, card) && (preview is null || !ReferenceEquals(e.Source, preview))) return BooruHitKey.None;
        // In the tile view Left and Right step by one tile, Up and Down by a row; in the list Up and Down step by one hit and Left and Right do nothing.
        return e.Key switch
        {
            Key.Left when tiles => BooruHitKey.Previous,
            Key.Right when tiles => BooruHitKey.Next,
            Key.Up => tiles ? BooruHitKey.RowUp : BooruHitKey.Previous,
            Key.Down => tiles ? BooruHitKey.RowDown : BooruHitKey.Next,
            Key.Home => BooruHitKey.First,
            Key.End => BooruHitKey.Last,
            Key.PageUp when preview is not null => BooruHitKey.PageUp,
            Key.PageDown when preview is not null => BooruHitKey.PageDown,
            _ => BooruHitKey.None
        };
    }

    /// <summary>The index of the hit that <paramref name="key"/> moves to (without wrapping); -1 when there is none.</summary>
    internal static int Target(BooruHitKey key, int index, int count)
    {
        if (count <= 0 || index < 0 || index >= count) return -1;
        return key switch
        {
            BooruHitKey.Previous => Math.Max(0, index - 1),
            BooruHitKey.Next => Math.Min(count - 1, index + 1),
            BooruHitKey.First => 0,
            BooruHitKey.Last => count - 1,
            _ => -1
        };
    }

    /// <summary>Finds the closest column in the next row or the first row at least one viewport away.</summary>
    internal static int TargetRow(IReadOnlyList<Control> cards, int index, bool down, double minimumTravel = 0)
    {
        if (index < 0 || index >= cards.Count) return -1;
        int direction = down ? 1 : -1;
        Rect origin = cards[index].Bounds;
        int closest = index;
        for (int candidate = index + direction; candidate >= 0 && candidate < cards.Count; candidate += direction)
        {
            Rect bounds = cards[candidate].Bounds;
            if (bounds.Y == origin.Y) continue;
            Rect nearest = cards[closest].Bounds;
            if (bounds.Y != nearest.Y)
            {
                if (closest != index && Math.Abs(nearest.Y - origin.Y) >= minimumTravel) break;
                closest = candidate;
            }
            else if (Math.Abs(bounds.Center.X - origin.Center.X) < Math.Abs(nearest.Center.X - origin.Center.X))
                closest = candidate;
        }
        return closest;
    }
}

/// <summary>Keyboard, focus and menu of the result cards, and the double click of the watcher cards.</summary>
internal sealed partial class BooruWorkbenchView
{
    internal const string MenuSearchOtherSource = "booru.menu.search-other-source";
    private readonly MiddleClickTracker _resultMiddleClick = new();

    private void InitializeHitList()
    {
        AutomationProperties.SetControlTypeOverride(_results, AutomationControlType.List);
        AutomationProperties.SetControlTypeOverride(_watchers, AutomationControlType.List);
        AddHandler(InputElement.PointerPressedEvent, (_, _) => _resultMiddleClick.Cancel(), RoutingStrategies.Tunnel, handledEventsToo: true);
        InitializeGallery();
    }

    /// <summary>Numbers the hits for assistive technology ("3 of 20") once the whole page of cards exists.</summary>
    private static List<Control> NumberHits(List<Control> cards)
    {
        for (int index = 0; index < cards.Count; index++)
        {
            AutomationProperties.SetPositionInSet(cards[index], index + 1);
            AutomationProperties.SetSizeOfSet(cards[index], cards.Count);
        }
        return cards;
    }

    /// <summary>
    /// Makes a hit card reachable by keyboard: a tab stop with the shared focus ring and a name (post, provider rating, local copy
    /// yes or no), Enter and the double click run the primary action, and the arrow keys move between hits. The context menu is the card's
    /// one menu of BooruWorkbenchView.CardMenus.cs (AttachCardMenu): the card's ContextMenuHost opens it on a right click, the Menu key,
    /// Shift+F10 and the context-open command, here from the focused card as well.
    /// </summary>
    private void ConfigureHitCard(Border card, BooruResultRowView row, ResultActions result, Action<ContextMenuBuilder>? extendMenu = null)
    {
        string postId = row.Post.PostId;
        ResultPreview preview = _resultPreviews[row.Post.Identity];
        card.Classes.Add("workspace-card-focusable");
        card.Focusable = true;
        card.IsTabStop = true;
        AutomationProperties.SetControlTypeOverride(card, AutomationControlType.ListItem);
        string providerFacts = BooruText.ProviderRatingAndScore(row.Post);
        AutomationProperties.SetName(card, Texts.T("booru.ui.post.title", postId) + " · " + providerFacts);
        AutomationProperties.SetAutomationId(card, card.Name);
        AutomationProperties.SetHelpText(card, DescribeHitStatus(row, result));
        card.AddHandler(ContextRequestedEvent, (sender, e) =>
        {
            if (e.TryGetPosition(card, out _) && result.IsCurrent()) card.Focus(NavigationMethod.Pointer);
        });
        bool OwnsTarget() => card.IsAttachedToVisualTree() && card.IsEffectivelyVisible;
        bool Activate() => OwnsTarget() && result.IsCurrent() && CanOpenResultMedia(result) && OpenGallery(postId);
        ContextMenuHost.InstallForMedia(card, () =>
        {
            ContextMenu built = BuildResultMediaMenu(result, card, OwnsTarget, Activate, otherSources: true, extendMenu: extendMenu);
            built.Closed += (_, _) => Dispatcher.UIThread.Post(() => RestoreHitFocusAfterMenuClose(card, built, result, postId),
                DispatcherPriority.Background);
            return built;
        }, () =>
        {
            if (result.IsCurrent()) FocusHit(postId, WorkspaceFocusInput.Current);
        });
        card.DoubleTapped += (_, e) =>
        {
            if (ItemActivation.IsCardDoubleClick(e, card)) e.Handled = Activate();
        };
        ConfigureMiddleClick(card, result);
        ConfigureHitCursor(card, result);
        card.LostFocus += (_, _) => preview.Presentation.EndKeyboardReveal();
        card.KeyUp += (_, e) => preview.Presentation.RevealKeyUp(e);
        card.KeyDown += (_, e) =>
        {
            if (!result.IsCurrent()) return;
            if (!e.Handled && !ShortcutServiceCapturing() && !CommandRouter.IsNativeInput(e.Source, e.Key))
            {
                if (ShortcutService.Current.Matches(e, "media.export-original", "booru") && OwnsTarget())
                {
                    e.Handled = true;
                    if (PreviewTreatment(result.Target.Post) != BooruPreviewTreatment.Hide)
                    {
                        if (result.CurrentRow()?.Load == BooruRowLoad.AlreadyLoaded && TopLevel.GetTopLevel(card) is MainWindow shell)
                            OpenActions.Start(async () =>
                            {
                                if (await shell.ResolveBooruMenuOriginalAsync(result.Target.Post.Identity, CancellationToken.None) is { } entry
                                    && OwnsTarget() && CanOpenResultMedia(result) && MediaFileActions.IsPresent(entry))
                                    await shell.ExportResolvedMediaAsync(entry, card);
                            }, "booru.menu.export");
                        else if (result.CurrentRow()?.Load != BooruRowLoad.AlreadyLoaded) result.Run(ResultAction.Load);
                    }
                    return;
                }
                if (ShortcutService.Current.Matches(e, PhotoSimilarityMenu.CommandId, "booru"))
                {
                    e.Handled = true;
                    TryRunFindSimilar(result);
                    return;
                }
            }
            if (ReferenceEquals(e.Source, card) && ReferenceEquals(preview.Frame.Child, preview.Presentation)
                && preview.Presentation.TryRevealKeyDown(e)) return;
            if (TryToggleSelectionKey(e, card, postId)) { e.Handled = true; return; }
            BooruHitKey key = BooruHitKeys.Route(e, card, ShortcutServiceCapturing(),
                tiles: card.Parent is BooruTilePanel, preview: preview.Presentation);
            switch (key)
            {
                case BooruHitKey.Activate:
                    e.Handled = Activate();
                    break;
                case BooruHitKey.None:
                    break;
                default:
                    e.Handled = true;
                    MoveHitFocus(card.Parent as Panel ?? _results, card, key, _resultScroll.Viewport.Height);
                    break;
            }
        };
    }

    private static string DescribeHitStatus(BooruResultRowView row, ResultActions result)
    {
        string local = result.IsAvailable(ResultAction.ShowInMedia, row) ? Texts.T("booru.ui.result.localYes")
            : BooruText.LocalLoad(row) ?? Texts.T("booru.ui.result.localNo");
        return Texts.T("booru.ui.result.hitName", row.Post.PostId, BooruText.Rating(row.Post.Rating), local);
    }

    private void AddOtherSourceMenu(ContextMenuBuilder menu, ResultActions result, Func<bool> current)
    {
        if (result.Target.Query is not { } query) return;
        BooruPostView post = result.Target.Post;
        ContextMenuBuilder destinations = new();
        foreach (BooruWorkbenchServices services in _model.Sources)
        {
            IBooruSearchPort source = services.Search;
            if (source.ProviderId == post.SourceId && source.InstanceId == post.Identity.InstanceId) continue;
            destinations.Item(OtherSourceMenuId(source), source.ProviderName, () =>
            {
                if (current()) SearchOtherSource(query, source);
            }, availableWhen: current, icon: CommandCatalog.Get("booru.open").Icon);
        }
        foreach (BooruDisabledSourceInfo disabled in _model.DisabledSources)
        {
            if (disabled.Source.SourceId == post.SourceId && post.Identity.InstanceId == MeowChan.Booru.BooruPostKey.DefaultInstance) continue;
            string label = disabled.Source.Name + " · " + Texts.T("plugins.state.disabled");
            destinations.Item($"{MenuSearchOtherSource}:{disabled.Source.SourceId}:{MeowChan.Booru.BooruPostKey.DefaultInstance}",
                label, () =>
                {
                    if (current()) SearchOtherDisabledSource(query, disabled);
                }, availableWhen: current, icon: CommandCatalog.Get("booru.open").Icon);
        }
        ContextMenuModel choices = destinations.ToModel();
        if (choices.Entries.Any())
            menu.Section().Choices(MenuSearchOtherSource, Texts.T("booru.tabs.searchOtherSource"), choices, "search", heading: true);
    }

    internal static string OtherSourceMenuId(IBooruSearchPort source) =>
        $"{MenuSearchOtherSource}:{source.ProviderId}:{source.InstanceId}";

    /// <summary>
    /// Dead-affordance review 15.11.: a middle click on a hit card (not on a button, a tag or selectable text; press and release on the same card)
    /// opens the post page in the browser with the same availability rules as the context menu.
    /// </summary>
    private void ConfigureMiddleClick(Border card, ResultActions result)
    {
        card.AddHandler(InputElement.PointerPressedEvent, (object? _, PointerPressedEventArgs e) =>
        {
            if (MiddleClickTracker.IsPress(e, card) && result.IsCurrent() && !ItemActivation.IsOwnedByInteractivePart(e.Source, card))
                _resultMiddleClick.Pressed(result);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        card.AddHandler(InputElement.PointerReleasedEvent, (object? _, PointerReleasedEventArgs e) =>
        {
            if (e.Handled || !MiddleClickTracker.IsRelease(e)) return;
            bool onHit = new Rect(card.Bounds.Size).Contains(e.GetPosition(card)) && !ItemActivation.IsOwnedByInteractivePart(e.Source, card);
            if (_resultMiddleClick.Released(onHit ? result : null) && card.IsAttachedToVisualTree() && result.IsCurrent())
                e.Handled = result.Run(ResultAction.Open);
        }, RoutingStrategies.Tunnel);
    }

    private static void MoveHitFocus(Panel list, Border card, BooruHitKey key, double pageHeight = 0)
    {
        int index = list.Children.IndexOf(card);
        int target = key switch
        {
            BooruHitKey.RowUp or BooruHitKey.RowDown when list is BooruTilePanel tiles =>
                tiles.AdjacentRowTile(index, down: key == BooruHitKey.RowDown),
            BooruHitKey.PageUp or BooruHitKey.PageDown =>
                BooruHitKeys.TargetRow(list.Children, index, down: key == BooruHitKey.PageDown, minimumTravel: pageHeight),
            _ => BooruHitKeys.Target(key, index, list.Children.Count)
        };
        if (target < 0 || target == index) return;
        Control next = list.Children[target];
        next.BringIntoView();
        next.Focus(NavigationMethod.Directional);
    }

    internal Control? ResultsPaneFocusTarget => _gallery.IsEffectivelyVisible && ReferenceEquals(_gallery.Parent, _results)
        ? _gallery.Stage
        : ResultCards.FirstOrDefault(card => card.Name == "BooruResult:" + _cursorPostId) ?? ResultCards.FirstOrDefault();

    /// <summary>Scrolls to the same hit and restores focus after its card has been rebuilt.</summary>
    private void FocusHit(string postId, NavigationMethod method = NavigationMethod.Directional)
    {
        if (_resultView == BooruResultView.Gallery && ReferenceEquals(_gallery.Parent, _results)) { FocusGalleryStage(); return; }
        IReadOnlyList<Control> cards = ResultCards;
        Control? card = cards.FirstOrDefault(child => child.Name == "BooruResult:" + postId);
        if (card is { IsEffectivelyVisible: true })
        {
            card.BringIntoView();
            card.Focus(card is ResultTile ? method : NavigationMethod.Directional);
        }
        else FocusSearchInput();
    }

    private void RestoreHitFocusAfterMenuClose(Border card, ContextMenu menu, ResultActions result, string postId)
    {
        // ContextMenuHost restores focus itself while the card remains mounted; if a menu action rebuilt
        // the result panel, detaching the old card disposed its host before the fallback could run.
        if (_closed || menu.IsOpen || card.IsAttachedToVisualTree() || !result.IsCurrent() || !IsCurrentSearchSurface()) return;
        TopLevel? top = TopLevel.GetTopLevel(this);
        if (top is Window owner && owner.OwnedWindows.Any(window => window.IsVisible)) return;
        if (top?.FocusManager?.GetFocusedElement() is Control current && current is not TopLevel
            && current.Focusable && current.IsAttachedToVisualTree() && current.IsEffectivelyVisible && current.IsEffectivelyEnabled
            && !current.GetSelfAndVisualAncestors().OfType<ContextMenu>().Any())
            return;
        FocusHit(postId, WorkspaceFocusInput.Current);
    }

    // ---- watcher cards ---------------------------------------------------------------------------------------

    /// <summary>
    /// Interaction audit V12: a double click on a watcher card (not on a button or selectable text) shows its query in the search box.
    /// Nothing is submitted and nothing is checked; the search field has the focus with the caret behind the query.
    /// Dead-affordance review 15.11.: the card is a keyboard stop like a hit card (the shared focus ring, a name, Up/Down/Home/End between
    /// cards), Enter on it does what the double click does, and its menu (the card's ContextMenuHost) opens from the focused card on the Menu
    /// key and Shift+F10 as well.
    /// </summary>
    private void ConfigureWatcherCard(Border card, string query, Action showSearchDraft)
    {
        card.Classes.Add("workspace-card-focusable");
        card.Focusable = true;
        card.IsTabStop = true;
        AutomationProperties.SetControlTypeOverride(card, AutomationControlType.ListItem);
        AutomationProperties.SetName(card, query);
        card.DoubleTapped += (_, e) =>
        {
            if (_closed || !ItemActivation.IsCardDoubleClick(e, card)) return;
            e.Handled = true;
            showSearchDraft();
        };
        card.KeyDown += (_, e) =>
        {
            if (_closed) return;
            BooruHitKey key = BooruHitKeys.Route(e, card, ShortcutServiceCapturing());
            switch (key)
            {
                case BooruHitKey.None:
                    break;
                case BooruHitKey.Activate:
                    e.Handled = true;
                    showSearchDraft();
                    break;
                default:
                    e.Handled = true;
                    MoveHitFocus(_watchers, card, key);
                    break;
            }
        };
    }

}
