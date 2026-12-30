using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Tags;

namespace MeowChan.Desktop.Controls;

/// <summary>Where the keyboard focus is inside the quick tag surface.</summary>
internal enum QuickTagFocus { Field, Suggestions, Assigned, Other }

/// <summary>What a key means to the quick tag surface (PLAN-SCHNELL-TAGGEN §1.2).</summary>
internal enum QuickTagKeyAction
{
    None, ToggleSuggestion, ToggleBadge, Move, MoveFirst, MoveLast, ToggleFocused, RemoveFocused,
    FocusField, FocusSuggestions, FocusAssigned, FocusLastAssigned, Undo, CloseList, Close, LeaveToPicture,
    /// <summary>Esc with text in the field: the text goes (and its suggestion list with it); the next Esc closes the surface.</summary>
    ClearField,
    Next, Previous, MarkNext, UnmarkPrevious, CommitAndNext, CopyPrevious, ThreadSection,
    /// <summary>Ctrl+Shift+Enter (⌘⇧↩): give the stamp set to the shown medium or selection.</summary>
    ApplyStamp
}

/// <summary>
/// A routed key: the action and its value (the 0-based suggestion of <see cref="QuickTagKeyAction.ToggleSuggestion"/>, the
/// step of <see cref="QuickTagKeyAction.Move"/>, the upper-case letter of <see cref="QuickTagKeyAction.ToggleBadge"/>).
/// </summary>
internal readonly record struct QuickTagKeyRoute(QuickTagKeyAction Action, int Value = 0)
{
    internal static readonly QuickTagKeyRoute None = new(QuickTagKeyAction.None);
}

/// <summary>The gallery moves requested from the panel (TP2 wires them; a popover leaves navigation off).</summary>
internal enum QuickTagNavigation { Next, Previous, MarkNext, UnmarkPrevious }

/// <summary>
/// Fixed focus navigation and effective command routing of the quick tag surface. Rebindable commands have no local aliases;
/// only Escape, focus movement, focused-chip activation/removal and letter mnemonics remain structural keys.
/// </summary>
internal static class QuickTagKeys
{
    internal static KeyModifiers ChooseModifier(ShortcutPlatform platform) => platform == ShortcutPlatform.MacOS ? KeyModifiers.Control : KeyModifiers.Alt;
    internal static KeyModifiers PrimaryModifier(ShortcutPlatform platform) => platform == ShortcutPlatform.MacOS ? KeyModifiers.Meta : KeyModifiers.Control;

    /// <summary>1–9 of the main row or the number pad, else null.</summary>
    internal static int? Digit(Key key) =>
        key is >= Key.D1 and <= Key.D9 ? key - Key.D0 : key is >= Key.NumPad1 and <= Key.NumPad9 ? key - Key.NumPad0 : null;

    internal static char? Letter(Key key) => key is >= Key.A and <= Key.Z ? (char)('A' + (key - Key.A)) : null;

    /// <param name="listOpen">The field's suggestion list is open.</param>
    /// <param name="fieldEmpty">The field holds no text (Ctrl+Z then is the surface's undo, not the editor's).</param>
    /// <param name="navigation">The host moves through media (gallery panel); off in a popover.</param>
    internal static QuickTagKeyRoute Route(Key key, KeyModifiers modifiers, QuickTagFocus focus, bool listOpen, bool fieldEmpty,
        bool navigation, ShortcutPlatform platform, EffectiveShortcutBindings? bindings = null) =>
        Route(new KeyEventArgs { Key = key, KeyModifiers = modifiers }, focus, listOpen, fieldEmpty,
            navigation, bindings ?? EffectiveShortcutBindings.Build(platform: platform));

    internal static QuickTagKeyRoute Route(KeyEventArgs press, QuickTagFocus focus, bool listOpen, bool fieldEmpty,
        bool navigation, EffectiveShortcutBindings bindings, bool commands = true, bool hasPictureLayer = false)
    {
        QuickTagKeyRoute command = RouteCommand(press, focus, listOpen, fieldEmpty, navigation, bindings, commands: commands);
        if (command.Action != QuickTagKeyAction.None) return command;
        Key key = press.Key;
        KeyModifiers modifiers = press.KeyModifiers;
        if (key == Key.Escape && modifiers == KeyModifiers.None)
            return new(focus == QuickTagFocus.Field && listOpen ? QuickTagKeyAction.CloseList
                : focus == QuickTagFocus.Field && !fieldEmpty ? QuickTagKeyAction.ClearField
                : hasPictureLayer && focus != QuickTagFocus.Other ? QuickTagKeyAction.LeaveToPicture
                : QuickTagKeyAction.Close);
        if (modifiers != KeyModifiers.None) return QuickTagKeyRoute.None;
        switch (focus)
        {
            case QuickTagFocus.Field:
                if (listOpen || !fieldEmpty) return QuickTagKeyRoute.None;
                return key switch
                {
                    Key.Back => new(QuickTagKeyAction.FocusLastAssigned),
                    Key.Tab or Key.Down => new(QuickTagKeyAction.FocusSuggestions),
                    Key.Up => new(QuickTagKeyAction.FocusAssigned),
                    _ => QuickTagKeyRoute.None
                };
            case QuickTagFocus.Suggestions:
                if (Letter(key) is { } letter) return new(QuickTagKeyAction.ToggleBadge, letter);
                return key switch
                {
                    Key.Left => new(QuickTagKeyAction.Move, -1),
                    Key.Right => new(QuickTagKeyAction.Move, 1),
                    Key.Home => new(QuickTagKeyAction.MoveFirst),
                    Key.End => new(QuickTagKeyAction.MoveLast),
                    Key.Space or Key.Enter => new(QuickTagKeyAction.ToggleFocused),
                    Key.Up => new(QuickTagKeyAction.FocusField),
                    Key.Down => new(QuickTagKeyAction.FocusAssigned),
                    _ => QuickTagKeyRoute.None
                };
            case QuickTagFocus.Assigned:
                return key switch
                {
                    Key.Delete or Key.Back => new(QuickTagKeyAction.RemoveFocused),
                    Key.Left => new(QuickTagKeyAction.Move, -1),
                    Key.Right => new(QuickTagKeyAction.Move, 1),
                    Key.Home => new(QuickTagKeyAction.MoveFirst),
                    Key.End => new(QuickTagKeyAction.MoveLast),
                    Key.Space or Key.Enter => new(QuickTagKeyAction.ToggleFocused),
                    Key.Up => new(QuickTagKeyAction.FocusSuggestions),
                    _ => QuickTagKeyRoute.None
                };
            default:
                return QuickTagKeyRoute.None;
        }
    }

    /// <summary>All rebindable quick-tag actions resolve from the same snapshot as the shortcut table.</summary>
    internal static QuickTagKeyRoute RouteCommand(KeyEventArgs press, QuickTagFocus focus, bool listOpen,
        bool fieldEmpty, bool navigation, EffectiveShortcutBindings bindings, string? context = null, bool commands = true) =>
        commands ? ResolveCommand(press, focus, listOpen, fieldEmpty, navigation, bindings, context).Route : QuickTagKeyRoute.None;

    internal static (string? Id, QuickTagKeyRoute Route) ResolveCommand(KeyEventArgs press, QuickTagFocus focus, bool listOpen,
        bool fieldEmpty, bool navigation, EffectiveShortcutBindings bindings, string? context = null, bool picture = false)
    {
        if (focus == QuickTagFocus.Field && FieldOwnsCharacter(press, bindings.Platform)) return (null, QuickTagKeyRoute.None);
        foreach (string id in QuickTagCommands.All)
        {
            if (id == QuickTagCommands.FocusField || !bindings.Matches(press, id, context ?? EffectiveShortcutBindings.CurrentKeyContext, tagPicture: picture)
                || GalleryTagPanelCommands.RouteOf(id) is not { } route) continue;
            if (route.Action == QuickTagKeyAction.Undo && focus == QuickTagFocus.Field && !fieldEmpty) break;
            bool moves = route.Action is QuickTagKeyAction.Next or QuickTagKeyAction.Previous or QuickTagKeyAction.MarkNext
                or QuickTagKeyAction.UnmarkPrevious or QuickTagKeyAction.CommitAndNext or QuickTagKeyAction.CopyPrevious
                or QuickTagKeyAction.ThreadSection;
            if (moves && (!navigation || focus == QuickTagFocus.Field && listOpen)) break;
            return (id, route);
        }
        return (null, QuickTagKeyRoute.None);
    }

    // Option-number can produce text even when the platform leaves KeySymbol empty.
    internal static bool FieldOwnsCharacter(KeyEventArgs press, ShortcutPlatform platform) =>
        TextEntryKeys.TypesText(press, platform)
        || press.Key == Key.Space && press.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift
        || EffectiveShortcutBindings.IsSingleCharacterKey(new ShortcutGesture(press.Key.ToString(), ModifierNames(press.KeyModifiers)))
        || platform == ShortcutPlatform.MacOS && press.Key is >= Key.D0 and <= Key.D9
            && press.KeyModifiers is KeyModifiers.Alt or (KeyModifiers.Alt | KeyModifiers.Shift);

    private static IReadOnlyList<string> ModifierNames(KeyModifiers modifiers) =>
        new[] { (KeyModifiers.Control, "Control"), (KeyModifiers.Meta, "Meta"), (KeyModifiers.Alt, "Alt"), (KeyModifiers.Shift, "Shift") }
            .Where(part => modifiers.HasFlag(part.Item1)).Select(part => part.Item2).ToArray();

    /// <summary>The effective suggestion binding (0-based); null when unbound or beyond the numbered ones.</summary>
    internal static string? SuggestionGesture(int index, ShortcutPlatform platform) =>
        index is < 0 or >= QuickTagOptions.NumberedSuggestions ? null
        : BoundGesture(QuickTagCommands.Suggestion(index + 1), platform);

    private static readonly object PlatformBindingsLock = new();
    private static long _cachedRevision = -1;
    private static ShortcutPlatform _cachedPlatform;
    private static EffectiveShortcutBindings? _cachedBindings;

    internal static EffectiveShortcutBindings BindingsFor(ShortcutPlatform platform)
    {
        EffectiveShortcutBindings current = ShortcutService.Current;
        if (current.Platform == platform) return current;
        long revision = ShortcutService.Revision;
        lock (PlatformBindingsLock)
        {
            if (_cachedBindings != null && _cachedRevision == revision && _cachedPlatform == platform)
                return _cachedBindings;
            EffectiveShortcutBindings built = EffectiveShortcutBindings.Build(ShortcutService.CurrentSection, platform);
            _cachedRevision = revision;
            _cachedPlatform = platform;
            _cachedBindings = built;
            return built;
        }
    }

    /// <summary>
    /// The shortcut text of a command as it is bound now (the person may have changed or removed it, or a default may have yielded to another
    /// command), several gestures joined by " / "; null when the command has no key. The help texts name this, never the catalog default.
    /// </summary>
    internal static string? BoundGesture(string commandId, ShortcutPlatform platform, string? context = null)
    {
        EffectiveShortcutBindings bindings = BindingsFor(platform);
        IReadOnlyList<ShortcutGesture> gestures = context == null ? bindings.For(commandId)
            : bindings.For(commandId).Where(gesture => !bindings.IsYielded(commandId, gesture, context)).ToArray();
        return gestures.Count == 0 ? null : string.Join(" / ", gestures.Select(gesture => gesture.Display(platform)));
    }

    internal static string? UndoGesture(ShortcutPlatform platform) => BoundGesture(QuickTagCommands.Undo, platform);
    internal static string? CommitNextGesture(ShortcutPlatform platform) => BoundGesture(QuickTagCommands.CommitNext, platform);
    internal static string? StampGesture(ShortcutPlatform platform) => BoundGesture(QuickTagCommands.StampApply, platform);

    /// <summary>The text <paramref name="key"/> with the gesture, or <c>key + "NoKey"</c> (the same text without a shortcut) when the command has none.</summary>
    internal static string TextWithKey(string key, string? gesture, params object[] leading) =>
        gesture is null ? Texts.T(key + "NoKey", leading) : Texts.T(key, leading.Append(gesture).ToArray());
}

/// <summary>
/// How many suggestion chips fit a slot: the greedy line wrap of a wrap panel (items left to right, a new row when the next does not fit
/// the width, rows without line spacing) over the chips' measured sizes. The first <c>minimum</c> chips (the configured suggestion count)
/// are always taken, even when they overflow; later ones only while their row still fits the height. Pure, so it is tested without a window.
/// </summary>
internal struct QuickTagStripFit(double width, double height, double itemSpacing, int minimum, int minimumRows = 0, int maximumRows = 0)
{
    private double _x, _used, _rowHeight;
    private int _row = 1;

    /// <summary>Places the chip of <paramref name="size"/> as number <paramref name="index"/> (0-based); false when it does not fit (and is not placed).</summary>
    internal bool TryAdd(int index, Size size)
    {
        bool newRow = _x > 0 && _x + itemSpacing + size.Width > width;
        double rowsAbove = newRow ? _used + _rowHeight : _used;
        double thisRow = newRow ? size.Height : Math.Max(_rowHeight, size.Height);
        int row = newRow ? _row + 1 : _row;
        if (maximumRows > 0 && row > maximumRows) return false;
        if (index >= minimum && row > minimumRows && rowsAbove + thisRow > height) return false;
        _row = row;
        if (newRow) { _used += _rowHeight; _x = size.Width; _rowHeight = size.Height; }
        else { _x += (_x > 0 ? itemSpacing : 0) + size.Width; _rowHeight = thisRow; }
        return true;
    }

    /// <summary>
    /// True when the size of a chip has to be measured (again): it never was, or it was measured for another strip width (a chip's
    /// desired size can follow the width it is offered, so a size kept across a resize is a stale one).
    /// </summary>
    internal static bool NeedsMeasure(bool measured, double measuredWidth, double width) => !measured || measuredWidth != width;

    /// <summary>The number of chips of <paramref name="sizes"/> (in order) that fit, at least <paramref name="minimum"/> of them (or all, if fewer).</summary>
    internal static int Count(IReadOnlyList<Size> sizes, double width, double height, double itemSpacing, int minimum, int minimumRows = 0)
    {
        QuickTagStripFit fit = new(width, height, itemSpacing, minimum, minimumRows);
        for (int index = 0; index < sizes.Count; index++)
            if (!fit.TryAdd(index, sizes[index])) return index;
        return sizes.Count;
    }
}

/// <summary>Number and letter keys of the suggestion chips.</summary>
internal static class QuickTagBadges
{
    /// <summary>
    /// The letter key of each name: the first letter A–Z of the name (case ignored) that no earlier chip took, else none.
    /// Only ASCII letters, because the key is matched by the physical key while the strip has focus.
    /// </summary>
    internal static char?[] Letters(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        HashSet<char> taken = new();
        char?[] letters = new char?[names.Count];
        for (int index = 0; index < names.Count; index++)
            foreach (char raw in names[index] ?? string.Empty)
            {
                char letter = char.ToUpperInvariant(raw);
                if (letter is < 'A' or > 'Z' || !taken.Add(letter)) continue;
                letters[index] = letter;
                break;
            }
        return letters;
    }

    internal static (string? Legend, string?[] PerChip) Legend(IReadOnlyList<ShortcutGesture?> gestures, ShortcutPlatform platform)
    {
        string?[] badges = gestures.Select(gesture => gesture?.Display(platform)).ToArray();
        var numbered = gestures.Select((gesture, index) => (Gesture: gesture, Index: index))
            .Where(item => Number(item.Index) is { } number && item.Gesture is { Symbol: null } gesture
                && gesture.Resolve(platform) is { } resolved && resolved.Key == Key.D0 + number
                && resolved.KeyModifiers != KeyModifiers.None)
            .GroupBy(item => item.Gesture!.Resolve(platform).KeyModifiers)
            .OrderByDescending(group => group.Count())
            .FirstOrDefault();
        if (numbered == null || numbered.Count() == 1 && badges.Count(badge => badge != null) > 1)
            return (null, badges);

        List<string> ranges = new();
        int first = 0, last = 0;
        foreach (var item in numbered)
        {
            int number = item.Index + 1;
            badges[item.Index] = number.ToString(Texts.Culture);
            if (first != 0 && number != last + 1)
            {
                ranges.Add(NumberRange(first, last));
                first = 0;
            }
            if (first == 0) first = number;
            last = number;
        }
        ranges.Add(NumberRange(first, last));
        var modifiers = ShortcutGesture.DisplayParts(new KeyGesture(Key.None, numbered.Key), platform);
        string separator = platform == ShortcutPlatform.MacOS ? "" : "+";
        return (string.Join(separator, modifiers.Append(string.Join(", ", ranges))), badges);
    }

    private static string NumberRange(int first, int last) => first == last
        ? first.ToString(Texts.Culture)
        : first.ToString(Texts.Culture) + "–" + last.ToString(Texts.Culture);

    /// <summary>The 1-based number of a chip, or null beyond the numbered ones.</summary>
    internal static int? Number(int index) => index is >= 0 and < QuickTagOptions.NumberedSuggestions ? index + 1 : null;
}

/// <summary>Localized reason texts of the suggestion chips.</summary>
internal static class QuickTagReasons
{
    internal static string Text(QuickTagReason reason, string? detail = null) => reason switch
    {
        QuickTagReason.Recent => Texts.T("tags.quick.reason.recent"),
        QuickTagReason.Thread => Texts.T("tags.quick.reason.thread"),
        QuickTagReason.Neighbour => Texts.T("tags.quick.reason.neighbour"),
        QuickTagReason.SameFile => string.IsNullOrWhiteSpace(detail) ? Texts.T("tags.quick.reason.sameFile") : Texts.T("tags.quick.reason.sameFileIn", detail),
        QuickTagReason.FileName => Texts.T("tags.quick.reason.fileName"),
        QuickTagReason.Title => Texts.T("tags.quick.reason.title"),
        QuickTagReason.SourceTag => Texts.T("tags.quick.reason.sourceTag"),
        QuickTagReason.Stamp => Texts.T("tags.quick.reason.stamp"),
        _ => Texts.T("tags.quick.reason.frequent")
    };
}

/// <summary>
/// The shared core of the gallery tag panel (TP2) and the right-click tag popover (TP3): header with the title on the left and the
/// isolated close button on the right edge, the tag field (own tags, Danbooru source tags, "New tag"), the numbered suggestion
/// strip with reasons, the assigned chips (tri-state for a selection), the status line and the footer actions on the left
/// (undo, stamp, "Open tag editor"). Every change is written at once through <see cref="QuickTagSession"/>; nothing is assigned
/// automatically. The host frames it (overlay panel or flyout), handles <see cref="CloseRequested"/>,
/// <see cref="AdvancedRequested"/> and, in the gallery, <see cref="NavigationRequested"/>, and disposes it.
/// </summary>
internal sealed class QuickTagSurface : UserControl, IDisposable
{
    /// <summary>Below this width (the gallery side panel) the footer buttons are stacked, one per line at full width; from it they sit in one row. Both show icon and text.</summary>
    internal const double CompactWidth = 320;
    /// <summary>Gap between footer buttons, on the 8 dip grid.</summary>
    internal const double FooterGap = 8;
    /// <summary>Horizontal gap between suggestion chips (the strip's wrap panel).</summary>
    private const double StripItemSpacing = 8;
    /// <summary>Gaps between assigned pills: 8 across and 8 between rows (a pill is 28 high, its remove half joined to it is 28 high too).</summary>
    private const double AssignedItemSpacing = 8, AssignedLineSpacing = 8;
    /// <summary>Minimum suggestion capacity in the shared scroll flow; each 28 dip pill has an 8 dip vertical hit-zone inset.</summary>
    internal const int MinimumSuggestionRows = 3;
    /// <summary>
    /// r92: the tag field of the tagging page and the ★ flyout show at most two rows of suggestions; the rest is one click away in the
    /// "More…" list of the heading row. Only the gallery panel, which fills a tall viewport, keeps the three-row floor.
    /// </summary>
    internal const int FlowSuggestionRows = 2;
    internal const double SuggestionRowHeight = 36;
    /// <summary>Delay of the re-fit after the panel was resized, in milliseconds (a drag fires many size changes).</summary>
    private const int FitDebounceMs = 60;
    private const string UndoIcon = "corner-up-left", StampIcon = "check-square", StampDoneIcon = "check", AdvancedIcon = "external-link";
    private readonly QuickTagSession _session;
    private readonly QuickTagOptions _options;
    private readonly ShortcutPlatform _platform;
    private readonly string _name;
    private readonly bool _inline;
    private readonly SourceTagSuggestions _sourceTags = new();
    // Gallery marking (E4): "3 marked" with a button that clears the marks; shown below the field while the host has marks.
    private readonly Border _markedBadge;
    private readonly TextBlock _markedLabel;
    private readonly Button _markedClear = new() { Classes = { "subtle" } };
    private readonly StackPanel _markBar;
    // The field with what sits around it: an optional decision row above (PT6), the field, the marks bar under it.
    private readonly StackPanel _fieldArea;
    private Control? _decisionContent;
    private MediaPanelSections? _sidebarSections;
    private ContentControl? _sidebarActions;
    // The hairline between the decision row and the field (12 dip of air on both sides: the field area's 8 plus the line's own 4).
    private Border? _decisionDivider;
    private IQuickTagExtraUndo? _extraUndo;
    private readonly Grid _header;
    private bool _dockChrome;
    private readonly TextBlock _title = new() { Classes = { "workspace-panel-title" }, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly PanelCloseButton _close;
    private readonly IdentitySuggestionBox _input = new() { ProtectComposition = true, EndArrowCompletes = true };
    private readonly TextBlock _suggestionsHeading = new TrimTipTextBlock { FontWeight = FontWeight.SemiBold, Classes = { "workspace-meta" } };
    private readonly TextBlock _layerHeading = new() { Classes = { "workspace-meta" }, IsVisible = false };
    private readonly TextBlock _layerActions = new() { Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap, Name = "QuickTagLayerActions" };
    private readonly TextBlock _layerEscape = new() { Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap, Name = "QuickTagLayerEscape" };
    private StackPanel? _layerHint;
    private TagKeyLayer _layer = TagKeyLayer.Picture;
    private bool _canSkip;
    private readonly TextBlock _suggestionLegend = new() { Classes = { "workspace-meta" }, VerticalAlignment = VerticalAlignment.Center };
    private IReadOnlyList<ShortcutGesture>[] _suggestionGestures = Array.Empty<IReadOnlyList<ShortcutGesture>>();
    private (string? Legend, string?[] PerChip) _writingBadges = (null, []);
    private ShortcutGesture?[] _writingLegendGestures = [], _pictureLegendGestures = [];
    private (string? Legend, string?[] PerChip) _pictureBadges = (null, []);
    private bool ShowsPictureBindings => HasPictureLayer && _layer == TagKeyLayer.Picture;
    private Window? _chordWindow;
    private KeyModifiers _previewChord;
    private readonly WrapPanel _strip = new() { ItemSpacing = StripItemSpacing, LineSpacing = 0, VerticalAlignment = VerticalAlignment.Top };
    // Assigned tags and suggestions share one viewport.
    private readonly ScrollViewer _flow = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Focusable = false };
    private Border? _sidebarFooter;
    private readonly Border _stripHost = new();
    private readonly Grid _suggestionArea;
    private readonly Border _upper = new();
    private readonly WorkspaceEmptyState _stripEmpty = WorkspaceEmptyState.CreateInline(null, "SuggestionsEmpty", "search");
    private readonly Button _more = new() { Classes = { "ghost" }, BorderThickness = default, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    // r92: the status line of the last change and, beside it, Undo while there is something to undo (tag field and flyout).
    private readonly Grid _statusRow;
    // r92: true while Undo sits in the status row and Stamp under the suggestions (tag field, flyout); false in the gallery panel.
    private bool _actionsInFlow = true;
    private readonly TextBlock _allHeading = new() { Classes = { "workspace-meta" }, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel _allChips = new() { ItemSpacing = AssignedItemSpacing, LineSpacing = AssignedLineSpacing };
    private readonly TextBlock _someHeading = new() { Classes = { "workspace-meta" }, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel _someChips = new() { ItemSpacing = AssignedItemSpacing, LineSpacing = AssignedLineSpacing };
    private readonly WorkspaceEmptyState _assignedEmpty = WorkspaceEmptyState.CreateInline(null, "AssignedEmpty", "tag");
    private readonly StackPanel _assigned;
    private readonly ContentControl _extra = new() { IsVisible = false };
    private GalleryThreadDock? _sidebarDock;
    private Border? _sidebarDockShadow;
    private Control? _sidebarSuggestionArea;
    // Two lines, then the ellipsis; a status cut there shows in full as its tooltip (narrow-window sweep, 16.11.2026).
    private readonly TextBlock _status = new TrimTipTextBlock { Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _undo = new();
    private readonly Button _stamp = new();
    private readonly Button _advanced = new();
    private readonly List<SuggestionChip> _suggestionChips = new();
    // One entry per chip now in the strip (the hit zone and its measured size); _suggestionChips is the same list seen as chips.
    private readonly List<StripItem> _stripItems = new();
    // The ranked suggestions the strip may show (up to the cap), and their letter keys; _shown is the prefix that is on screen.
    private IQuickTagTarget? _numberedTarget;
    private IReadOnlyList<QuickTagSuggestion> _candidates = Array.Empty<QuickTagSuggestion>();
    private char?[] _candidateLetters = Array.Empty<char?>();
    private DispatcherTimer? _fitTimer;
    private bool _fillSuggestions;
    private bool _compactSuggestionStrip;
    private bool _stripMeasured;
    // True while Refresh rebuilds the blocks: the strip is fitted by Refresh itself, against the layout it just took.
    private bool _refreshing;
    private readonly List<AssignedChip> _assignedChips = new();
    private IQuickTagSuggestionSource _source = FrequentQuickTagSuggestions.Instance;
    // The source the strip asks: the stamp set in front of _source, whatever source the host passes.
    private IQuickTagSuggestionSource _decorated = null!;
    private IReadOnlyList<QuickTagSuggestion> _shown = Array.Empty<QuickTagSuggestion>();
    private string _targetLabel = string.Empty;
    private int _markedCount;
    // A short host notice (a mark was set or refused) in the polite status line; it gives way to the next step's status.
    private string? _notice;
    private Func<string?>? _noticeBuilder;
    private QuickTagStatus? _noticeBase;
    private bool _compact;
    private bool _attached;
    private bool _disposed;
    private bool _refreshQueued;
    internal bool AwaitingFirstTarget { get; set; }
    internal Func<bool>? CanEditTarget { get; set; }
    internal Func<bool>? CanUndoTarget { get; set; }
    private bool MayEditTarget => !AwaitingFirstTarget && CanEditTarget?.Invoke() != false && IsEnabled;

    internal QuickTagSurface(QuickTagSession session, QuickTagOptions? options = null, string name = "QuickTag", ShortcutPlatform? platform = null, bool inline = false)
    {
        _inline = inline;
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _options = (options ?? QuickTagOptions.Default).Normalized();
        _platform = platform ?? EffectiveShortcutBindings.CurrentPlatform;
        _name = string.IsNullOrWhiteSpace(name) ? "QuickTag" : name;
        Name = _name;
        Focusable = false;
        _close = new PanelCloseButton(_name + "Close");
        _input.Name = _name + "Input"; _strip.Name = _name + "Suggestions"; _more.Name = _name + "More";
        _input.Template = new FuncControlTemplate<IdentitySuggestionBox>(BuildTagInput);
        _allChips.Name = _name + "Assigned"; _someChips.Name = _name + "AssignedSome"; _status.Name = _name + "Status";
        _undo.Name = _name + "Undo"; _stamp.Name = _name + "Stamp"; _advanced.Name = _name + "Advanced"; _title.Name = _name + "Title"; _extra.Name = _name + "Extra";
        _stripHost.Name = _name + "SuggestionsHost"; _upper.Name = _name + "Body"; _flow.Name = _name + "Scroll";
        _stripEmpty.Sentence!.Name = _name + "SuggestionsEmpty";
        _assignedEmpty.Sentence!.Name = _name + "AssignedEmpty";
        _markedClear.Name = _name + "MarkedClear";
        AutomationProperties.SetAutomationId(_input, _input.Name);
        _mediaDockAdd.Click += (_, _) => OpenActions.Start(() => AddTypedAsync(), "tags.quick.add.button");
        AutomationProperties.SetAutomationId(_advanced, _advanced.Name);

        _markedBadge = WorkspaceChips.CreateBadge(_name + "Marked", string.Empty, compact: true);
        _markedLabel = (TextBlock)_markedBadge.Child!;
        _markedBadge.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(_markedBadge, AutomationLiveSetting.Polite);
        _markBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, IsVisible = false, Name = _name + "MarkBar", Children = { _markedBadge, _markedClear } };

        Grid header = _header = new() { Height = WorkspaceMetrics.InputHeight, ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Name = _name + "Header" };
        header.Children.Add(_title);
        header.Children.Add(_close); Grid.SetColumn(_close, 1);
        _close.VerticalAlignment = VerticalAlignment.Center;

        _assigned = new StackPanel { Spacing = 4, Children = { _allHeading, _allChips, _someHeading, _someChips, _assignedEmpty } };
        // Natural-height siblings: scroll past every assigned row to reach the complete suggestion block.
        _upper.Child = new StackPanel { Spacing = 8, Children = { _assigned, _extra } };
        _stripHost.Child = new StackPanel { Children = { _strip, _stripEmpty } };
        // r92: heading row "Suggestions · Alt+1–9 · More… · ?", at most two rows of chips, and the stamp under them while it holds tags.
        Grid suggestionArea = _suggestionArea = new() { RowDefinitions = new RowDefinitions("Auto,Auto,Auto"), RowSpacing = 4, Name = _name + "SuggestionArea" };
        Control suggestionsHeader = SuggestionsHeader();
        suggestionArea.Children.Add(suggestionsHeader);
        suggestionArea.Children.Add(_stripHost); Grid.SetRow(_stripHost, 1);
        suggestionArea.Children.Add(_stamp); Grid.SetRow(_stamp, 2);
        _stamp.Margin = new Thickness(0, 4, 0, 0);

        // r92: the status of the last change with Undo at its right end; one fixed row, so neither appearing moves anything.
        _statusRow = new Grid
        {
            Name = _name + "StatusRow", ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8,
            MinHeight = WorkspaceMetrics.InputHeight, Children = { _status, _undo }
        };
        Grid.SetColumn(_undo, 1);
        _status.VerticalAlignment = VerticalAlignment.Center;
        _undo.VerticalAlignment = VerticalAlignment.Center;

        // The footer: the commands that leave the editor ("Open tag editor…", performers). In the gallery panel also Undo and Stamp.
        Grid actions = new() { Name = _name + "Actions" };
        actions.Children.Add(_advanced);
        Footer = actions;
        BuildFooterButton(_undo, UndoIcon);
        BuildFooterButton(_stamp, StampIcon);
        BuildFooterButton(_advanced, AdvancedIcon);
        SizeFooterButton(_undo, compactSpacing: true);
        SizeFooterButton(_stamp, compactSpacing: true, fill: true);
        ((IconLabel)_stamp.Content!).SlotThenCenter = false;
        ((IconLabel)_stamp.Content!).Label.TextTrimming = TextTrimming.CharacterEllipsis;
        _stamp.Classes.Add("quick-tag-stamp");
        _undo.Classes.Add("quick-tag-undo");
        ApplyFooterLayout(stacked: false);
        _advanced.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) UpdateFooterVisibility(); };

        Grid layout = new() { RowDefinitions = new RowDefinitions("32,Auto,Auto,Auto,Auto,Auto"), RowSpacing = 12, VerticalAlignment = VerticalAlignment.Top };
        layout.Children.Add(header);
        // The field with the marks bar under it (a single row, so a hidden bar leaves no gap).
        StackPanel fieldArea = new() { Spacing = 8, Children = { _input, _markBar }, Name = _name + "Field" };
        _fieldArea = fieldArea;
        layout.Children.Add(fieldArea); Grid.SetRow(fieldArea, 1);
        layout.Children.Add(_upper); Grid.SetRow(_upper, 2);
        layout.Children.Add(suggestionArea); Grid.SetRow(suggestionArea, 3);
        layout.Children.Add(_statusRow); Grid.SetRow(_statusRow, 4);
        layout.Children.Add(actions); Grid.SetRow(actions, 5);
        if (inline)
        {
            layout.Children.Clear();
            _allHeading.IsVisible = false;
            _advanced.IsVisible = false;
            // The field of the tagging page: nothing leaves it, so there is no footer (the stage bar has the media commands).
            _assigned.MinHeight = SuggestionRowHeight - WorkspaceMetrics.Space8;
            // r98: the field first (its row can carry the host's ♡ · rating · label at the right end), then the set tags, then the suggestions.
            _fieldRow = new QuickTagFieldRow(fieldArea, _input) { Name = _name + "FieldRow" };
            Content = new StackPanel
            {
                Spacing = WorkspaceMetrics.Space8,
                Children = { _fieldRow, _upper, suggestionArea, _statusRow }
            };
        }
        else
        {
            _flow.Content = layout;
            Content = _flow;
        }
        // Keyboard navigation retains its existing order; reveal targets below the fold through the same viewport.
        _flow.AddHandler(GotFocusEvent, (_, e) =>
        {
            if (_flow.BringIntoViewOnFocusChange && e.Source is Control control) control.BringIntoView();
        });
        Header = header;
        // Focus order (the visual one): field, assigned chips, extra section, "More…", suggestions, stamp, undo, "Open tag editor", and the close button last
        // (a popover cycles, so Shift+Tab from the field reaches it directly).
        KeyboardNavigation.SetTabIndex(header, 1);

        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _strip.PropertyChanged += OnStripPropertyChanged;
        _flow.SizeChanged += OnStripHostSizeChanged;
        _stripHost.SizeChanged += OnSuggestionWidthChanged;
        _close.Click += OnClose;
        _markedClear.Click += OnMarkedClear;
        _undo.Click += OnUndo;
        _stamp.Click += OnStamp;
        KeepFocusOnPointer(_undo);
        KeepFocusOnPointer(_stamp);
        _advanced.Click += OnAdvanced;
        PopupToggle.Prepare(_more);
        AutomationProperties.SetAutomationId(_input, _input.Name);
        _more.Click += OnMore;
        _input.PropertyChanged += (_, e) =>
        {
            if (e.Property == IdentitySuggestionBox.IsDropDownOpenProperty) PopupToggle.Present(_more, _input.IsDropDownOpen);
        };
        _decorated = new QuickTagStampSource(_source, _session.Stamp);
        TagSuggestionInput.Attach(_input, () => _session.Busy ? null : _session.Snapshot, _session.OnAll, () => OpenActions.Start(() => AddTypedAsync(), "tags.quick.add.key"), _sourceTags);
        // Rate-and-tag opens with the rating row focused for R.  Some Avalonia/Ursa templates do not
        // transfer mouse focus from the flyout frame to the inner editor reliably, leaving the field
        // visibly clickable but sending subsequent typing to the star row.  Claim focus on an explicit
        // left click in the field after the template has processed the pointer, without changing the
        // normal caret/selection gesture.
        _input.AddHandler(PointerPressedEvent, OnInputPointerPressed, RoutingStrategies.Tunnel);
        _input.AddHandler(KeyDownEvent, OnInputKey, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, HoldFieldLayoutDuringButtonPress, RoutingStrategies.Tunnel);
        SizeChanged += OnSizeChanged;
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        MeowChan.Desktop.Theming.ThemeRuntime.FollowApplied(this, UpdateSidebarDockTheme);
        Localize();
        Refresh();
    }

    private static Control BuildTagInput(IdentitySuggestionBox input, INameScope scope)
    {
        TextBox editor = new()
        {
            Name = "PART_TextBox",
            [!Layoutable.MinHeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeInput),
            Classes = { "quick-tag-input" }
        };
        editor.Bind(TextBox.PlaceholderTextProperty, input.GetObservable(IdentitySuggestionBox.PlaceholderTextProperty));
        editor.Bind(AutomationProperties.NameProperty, input.GetObservable(AutomationProperties.NameProperty));
        AutomationProperties.SetAutomationId(editor, input.Name + "Editor");
        scope.Register("PART_TextBox", editor);

        ListBox matches = new() { Name = "PART_SelectingItemsControl", IsTabStop = false };
        matches.Bind(ItemsControl.ItemTemplateProperty, input.GetObservable(IdentitySuggestionBox.ItemTemplateProperty));
        KeyboardNavigation.SetTabNavigation(matches, KeyboardNavigationMode.None);
        ScrollViewer.SetHorizontalScrollBarVisibility(matches, ScrollBarVisibility.Disabled);
        ScrollViewer.SetIsScrollChainingEnabled(matches, false);
        AutomationProperties.SetAutomationId(matches, input.Name + "Suggestions");
        scope.Register("PART_SelectingItemsControl", matches);

        // The AutoCompleteBox selection adapter takes care of keyboard navigation
        // and pointer acceptance. Lay its results out in the same flow as the chips.
        Border results = new()
        {
            Child = matches,
            Margin = new Thickness(0, 4, 0, 0),
            [!MaxHeightProperty] = new DynamicResourceExtension("AutoCompleteMaxDropdownHeight"),
            [!Border.BackgroundProperty] = new DynamicResourceExtension("AutoCompleteBoxPopupBackground"),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("AutoCompleteBoxPopupBorderBrush"),
            [!Border.BorderThicknessProperty] = new DynamicResourceExtension("AutoCompleteBoxPopupBorderThickness"),
            [!Border.CornerRadiusProperty] = new DynamicResourceExtension("AutoCompleteBoxPopupCornerRadius")
        };
        results.Bind(IsVisibleProperty, input.GetObservable(IdentitySuggestionBox.IsDropDownOpenProperty));
        return new StackPanel { Children = { editor, results } };
    }

    private void HoldFieldLayoutDuringButtonPress(object? sender, PointerPressedEventArgs e)
    {
        if (_input.Bounds.Height <= WorkspaceMetrics.InputHeight || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || e.Pointer.Captured is not InputElement captured
            || !captured.GetSelfAndVisualAncestors().OfType<Button>().Any()) return;

        // Focus can close the suggestions on press. Keep the button under the pointer
        // until its release is delivered, even if a layout pass happens in between.
        _fieldArea.MinHeight = _fieldArea.Bounds.Height;
        captured.AddHandler(PointerCaptureLostEvent, OnCaptureLost);

        void OnCaptureLost(object? source, PointerCaptureLostEventArgs lost)
        {
            if (!ReferenceEquals(lost.Pointer, e.Pointer)) return;
            captured.RemoveHandler(PointerCaptureLostEvent, OnCaptureLost);
            _fieldArea.ClearValue(MinHeightProperty);
        }
    }

    /// <summary>HB2: the "Suggestions" heading with the help button at the right edge (how suggestions are ranked and toggled).</summary>
    private Grid SuggestionsHeader()
    {
        HelpButton help = new() { Name = _name + "SuggestionsHelp", HelpKey = "help.tagSuggestions" };
        _suggestionsHeading.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_suggestionLegend, 1);
        Grid.SetColumn(_more, 2);
        Grid.SetColumn(help, 3);
        _more.MinHeight = 0;
        _more.Padding = new Thickness(WorkspaceMetrics.Space8, WorkspaceMetrics.Space4);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"), ColumnSpacing = 8, Name = _name + "SuggestionsHeader",
            Children = { _suggestionsHeading, _suggestionLegend, _more, help } };
    }

    private bool _mediaDockCompact;
    private Control FieldFocusTarget => _input;
    private readonly StackPanel _mediaDockFieldActions = new() { Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4 };
    private readonly Button _mediaDockAdd = new()
    {
        Classes = { "subtle" }, Height = 32, MinHeight = 32, VerticalAlignment = VerticalAlignment.Center
    };
    private bool _mediaDockAssignmentsExternal;

    internal string? MediaDockShortcuts => _suggestionLegend.Text is { Length: > 0 } legend ? legend + " · Esc" : null;

    internal void UseSeparateMediaAssignments(bool separate)
    {
        if (_mediaDockAssignmentsExternal == separate) return;
        _mediaDockAssignmentsExternal = separate;
        Refresh();
    }

    internal Control BuildMediaAssignments(Func<bool> current)
    {
        WrapPanel row = new() { ItemSpacing = WorkspaceMetrics.Space8, LineSpacing = WorkspaceMetrics.Space8 };
        foreach (QuickTagAssignment assignment in _session.Assignments().Where(item => item.State != TagToggleState.None))
        {
            AssignedChip chip = AssignedChip.Create(_name + "SectionTag" + row.Children.Count, assignment, _session.IsSelection);
            chip.Button.Height = chip.Remove.Height = 24;
            chip.Button.MinHeight = chip.Remove.MinHeight = 24;
            chip.Remove.Click += (_, _) =>
            {
                if (current()) OpenActions.Start(() => Guard(() => _session.RemoveAsync(chip.Tag, WriteToken), "tags.quick.remove"), "tags.quick.remove");
            };
            row.Children.Add(chip.Host);
        }
        if (row.Children.Count == 0)
            row.Children.Add(new TextBlock { Text = Texts.T("tags.quick.assigned.empty"), Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap });
        return row;
    }


    internal void UseMediaDockCompact(bool compact)
    {
        if (!_inline || _mediaDockCompact == compact || _suggestionArea.Children[0] is not Grid heading) return;
        _mediaDockCompact = compact;
        if (compact)
        {
            Control help = heading.Children.Single(child => child is HelpButton);
            heading.Children.Remove(_more);
            heading.Children.Remove(help);
            _mediaDockFieldActions.Children.AddRange([_mediaDockAdd, _more, help]);
            _fieldRow!.FieldMinimum = 0;
            SetFieldTrailing(_mediaDockFieldActions);
        }
        else
        {
            SetFieldTrailing(null);
            var actions = _mediaDockFieldActions.Children.ToArray();
            _mediaDockFieldActions.Children.Clear();
            heading.Children.AddRange(actions.Where(action => !ReferenceEquals(action, _mediaDockAdd)));
            _fieldRow!.FieldMinimum = QuickTagFieldRow.MinimumFieldWidth;
        }
        heading.IsVisible = true;
        _suggestionLegend.IsVisible = !compact;
        _assigned.MinHeight = compact ? 0 : SuggestionRowHeight - WorkspaceMetrics.Space8;
        _statusRow.MinHeight = compact ? 0 : WorkspaceMetrics.InputHeight;
        Refresh();
    }

    internal QuickTagSession Session => _session;
    internal QuickTagOptions Options => _options;
    internal IdentitySuggestionBox Input => _input;
    internal Button CloseButton => _close;
    internal Button UndoButton => _undo;
    /// <summary>The footer button that gives the stamp set to the shown medium or selection.</summary>
    internal Button StampButton => _stamp;
    internal Button AdvancedButton => _advanced;
    internal TextBlock SuggestionsHeading => _suggestionsHeading;
    internal Button MoreButton => _more;
    /// <summary>"Alt+1–9" in the heading row: the number keys of the chips on screen.</summary>
    internal TextBlock SuggestionLegend => _suggestionLegend;
    /// <summary>The status of the last change with Undo at its end (tag field and flyout).</summary>
    internal Grid StatusRow => _statusRow;
    internal TextBlock Status => _status;
    internal TextBlock Title => _title;
    internal Grid Header { get; }

    /// <summary>Uses the gallery header and the shared panel section order.</summary>
    internal void UseSidebarHeader()
    {
        if (_sidebarSections != null) return;
        // The gallery panel keeps Undo and Stamp in its pinned footer row and the status as a line of its own.
        _actionsInFlow = false;
        Detach(_undo); Detach(_stamp); Detach(_status);
        _stamp.Margin = default;
        _undo.ClearValue(VerticalAlignmentProperty);
        if (_stamp.Content is IconLabel stampContent) stampContent.Label.ClearValue(TextBlock.TextTrimmingProperty);
        _stamp.Classes.Remove("quick-tag-stamp");
        _undo.Classes.Remove("quick-tag-undo");
        // The flow hid them while unusable; the panel shows both (disabled while unusable) in its pinned row.
        _undo.ClearValue(IsVisibleProperty);
        _stamp.ClearValue(IsVisibleProperty);
        _stamp.Classes.Remove("stamp-complete");
        if (_stamp.Content is IconLabel { IconSlot.Tag: not StampIcon } stampFace)
        {
            stampFace.IconSlot.Tag = StampIcon;
            stampFace.Icon = new ContentControl();
        }
        BuildFooterButton(_advanced, CommandCatalog.Get("media.tags.edit").Icon);
        Grid layout = (Grid)_flow.Content!;
        Control suggestionArea = layout.Children[3];
        _sidebarSuggestionArea = suggestionArea;
        layout.Children.Clear();
        Header.Children.Clear();
        _close.IsVisible = false;
        _title.Classes.Remove("workspace-panel-title");
        _title.Classes.Add("workspace-meta");
        ((Panel)_upper.Child!).Children.Remove(_extra);
        StackPanel tags = new() { Name = _name + "Tags", Spacing = 8,
            Children = { new StackPanel { Spacing = 4, Children = { new DockPanel { Children = { _layerHeading, _title } }, _fieldArea } }, _upper, suggestionArea, _status } };
        DockPanel.SetDock(_layerHeading, Dock.Right);
        if (HasPictureLayer)
        {
            _layerHint = new StackPanel { Spacing = WorkspaceMetrics.Space4,
                Children = { _layerActions, _layerEscape } };
            _fieldArea.Children.Add(_layerHint);
            _input.PropertyChanged += (_, e) =>
            {
                if (e.Property == IdentitySuggestionBox.TextProperty) PresentLayer();
            };
        }
        _sidebarActions = new ContentControl { IsVisible = false };
        UseWrappingActions();
        StackPanel actions = new() { Spacing = FooterGap, Children = { _sidebarActions, Footer } };
        _sidebarSections = new MediaPanelSections { Tags = tags, Actions = actions };
        _more.Focusable = true;
        _more.GettingFocus += (_, e) =>
        {
            // A second pointer click must reach the open list's toggle before focus loss dismisses it.
            if (e.NavigationMethod == NavigationMethod.Pointer && _input.IsKeyboardFocusWithin) e.TryCancel();
        };
        _flow.Content = _sidebarSections;
        _sidebarSections.ReserveScrollGutter(_flow);
        ApplyFooterMode();
        Localize();
        RefreshTexts();
    }

    internal Control? FieldNote
    {
        set { if (value != null) _fieldArea.Children.Add(value); }
    }

    internal void UseCompactSidebarSpacing(bool compact) => _sidebarSections?.UseCompactSpacing(compact);

    internal void SetSidebarDock(GalleryThreadDock dock)
    {
        _sidebarDock = dock;
        Content = null;
        _sidebarSections?.ReserveScrollGutter(_flow, new Thickness(WorkspaceMetrics.SectionInset, 0, WorkspaceMetrics.SectionInset, WorkspaceMetrics.MediaPanelSectionGap));
        Border shadow = new()
        {
            Name = "GalleryThreadDockShadow",
            Classes = { "thread-dock-shadow" },
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            IsVisible = _extra.IsVisible
        };
        _sidebarDockShadow = shadow;
        // Only the list shrinks and scrolls. Undo and Stamp keep their own row above the thread dock.
        Border pinned = PinFooter();
        _sidebarFooter = pinned;
        _flow.ClipToBounds = true;
        Grid layout = new() { RowDefinitions = new RowDefinitions("*,Auto,Auto"), Children = { _flow, shadow, pinned, dock } };
        Grid.SetRow(pinned, 1);
        Grid.SetRow(dock, 2);
        dock.IsVisible = _extra.IsVisible;
        dock.SetContent(_extra);
        Content = layout;
        UpdateSidebarDockTheme();
    }

    private Border PinFooter()
    {
        if (Footer.Parent is Panel previous) previous.Children.Remove(Footer);
        if (Footer.Children is [PanelActionStack stack])
        {
            stack.FillRow = true;
            // The pinned undo/stamp row stays one row of two equal columns at every panel width; it never stacks.
            stack.StackBelowWidth = 0;
            stack.FixedColumns = 2;
            SizeFooterButton(_undo, compactSpacing: true, fill: true);
            SizeFooterButton(_stamp, compactSpacing: true, fill: true);
        }
        return new Border
        {
            Name = _name + "PinnedActions",
            Margin = new Thickness(WorkspaceMetrics.SectionInset, 0, WorkspaceMetrics.SectionInset, WorkspaceMetrics.MediaPanelSectionGap),
            Child = Footer
        };
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e) => UpdateSidebarDockTheme();

    private void UpdateSidebarDockTheme()
    {
        if (_sidebarDockShadow is null) return;
        _sidebarDockShadow.Classes.Set("thread-dock-dark", MeowChan.Desktop.Theming.ThemePreference.IsDark(ActualThemeVariant));
        _sidebarDockShadow.IsVisible = _extra.IsVisible && !VideoPlayMark.IsHighContrast(this);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_sidebarDock is { } dock && _sidebarFooter is { } footer)
        {
            footer.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            dock.LimitHeight(Math.Max(0, availableSize.Height - footer.DesiredSize.Height));
        }
        return base.MeasureOverride(availableSize);
    }

    internal void UsePopoverLayout()
    {
        // Semi's default scroll presenter spans the scrollbar column. Keep the popover body beside it.
        _flow.Classes.Add("InsetContent");
        _flow.ClipToBounds = true;
        var body = (Grid)_flow.Content!;
        body.Margin = new Thickness(0, 0, WorkspaceMetrics.Space4, 0);
        _compactSuggestionStrip = true;
        _strip.ClearValue(MinHeightProperty);
        _more.Margin = default;
        if (_dockChrome) return; // A short dock can scroll to every action.
        body.Children.Remove(Footer);
        body.RowDefinitions.RemoveAt(body.RowDefinitions.Count - 1);
        Content = null;
        Grid.SetRow(Footer, 1);
        Content = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            RowSpacing = WorkspaceMetrics.Space8,
            Children = { _flow, Footer }
        };
    }

    private bool _stageEditor;
    internal void UseStageEditor(Control? labels)
    {
        _stageEditor = true;
        RefreshTexts();
        Input.PlaceholderText = Texts.T("tags.filter.add");
        var body = (Grid)_flow.Content!;
        body.Children.Remove(_upper);
        _fieldArea.Children.Insert(0, _upper);
        if (labels != null) _fieldArea.Children.Insert(0, labels);
        body.RowSpacing = WorkspaceMetrics.Space4;
    }

    internal void UseDockActions(Button? additional)
    {
        _dockChrome = true;
        _title.Classes.Add("dock-rating-title");
        _title.Text = QuickTagPopover.DockHeading;
        _header.Children.Remove(_title);
        IconLabel heading = new(CommandBindings.NamedIcon("star"), _title)
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            LabelGap = WorkspaceMetrics.IconTextGapCompact
        };
        heading.Classes.Add("dock-rating-title");
        _header.Children.Insert(0, heading);

        UseWrappingActions(additional, fillRow: true);
    }

    internal void UseWrappingActions(Button? additional = null, bool fillRow = false)
    {
        Footer.Children.Clear();
        Footer.ColumnDefinitions.Clear();
        Footer.RowDefinitions.Clear();
        Button[] buttons = FooterButtons(additional);
        PanelActionStack actions = new(_name + "FooterActions") { FillRow = fillRow, FixedColumns = fillRow ? 2 : 0 };
        foreach (Button button in buttons)
        {
            SizeFooterButton(button, compactSpacing: _dockChrome, fill: fillRow);
            button.Classes.Remove("quick-tag-compact-action");
            button.Classes.Remove("quick-tag-stacked-action");
            actions.Children.Add(button);
        }
        Footer.Children.Add(actions);
        FooterStacked = false;
        UpdateFooterVisibility();
    }

    // The footer's buttons: in the tag field and the flyout only the commands that leave the editor; the gallery panel adds Undo and Stamp.
    private Button[] FooterButtons(Button? additional)
    {
        List<Button> buttons = _actionsInFlow ? [_advanced] : [_undo, _stamp, _advanced];
        if (additional != null) buttons.Add(additional);
        return buttons.ToArray();
    }

    private static void Detach(Control control)
    {
        if (control.Parent is Panel panel) panel.Children.Remove(control);
    }

    // A footer without a visible button takes no row (the flyout without "Open tag editor…").
    private void UpdateFooterVisibility()
    {
        if (!_actionsInFlow) return;
        Footer.IsVisible = Footer.Children.Any(child => child is Panel panel ? panel.Children.Any(item => item.IsVisible) : child.IsVisible);
    }

    internal void SetSidebarInfo(Control info, PanelActionStack actions)
    {
        if (_sidebarSections == null || _sidebarActions == null) return;
        _sidebarSections.Info = info;
        // Keep the thread and editor commands together when the current post's actions are rebuilt.
        if (_advanced.Parent is Panel previous) previous.Children.Remove(_advanced);
        SizeFooterButton(_advanced, compactSpacing: true, fill: actions.FillRow);
        actions.Children.Add(_advanced);
        _sidebarActions.Content = actions;
        _sidebarActions.IsVisible = true;
    }

    /// <summary>The footer: undo, stamp and the tag editor, in a row (wide host) or stacked (narrow host).</summary>
    internal Grid Footer { get; }
    /// <summary>True while the footer buttons are stacked, one per line at full width.</summary>
    internal bool FooterStacked { get; private set; }
    /// <summary>The icon name and the label text a footer button shows (null for any other control).</summary>
    internal (string Icon, string Text)? FooterLabelOf(Button button) =>
        button.Content is IconLabel { IconSlot.Tag: string icon } content ? (icon, content.Text) : null;
    /// <summary>The footer button's label control (to read its trimming), or null.</summary>
    internal TextBlock? FooterTextOf(Button button) => (button.Content as IconLabel)?.Label;
    /// <summary>The suggestions now shown as chips, in order (chip n = index n − 1).</summary>
    internal IReadOnlyList<QuickTagSuggestion> Shown => _shown;
    /// <summary>The suggestion chip buttons, in order.</summary>
    internal IReadOnlyList<Button> SuggestionButtons => _suggestionChips.Select(chip => chip.Button).ToArray();
    /// <summary>The assigned chips (on all, then on some), in order, with the tag each one stands for.</summary>
    internal IReadOnlyList<(Button Chip, Button Remove, TagId Tag)> AssignedButtons => _assignedChips.Select(chip => (chip.Button, chip.Remove, chip.Tag)).ToArray();
    /// <summary>The letter key of each shown suggestion (null when its name has no free letter A–Z).</summary>
    internal IReadOnlyList<char?> Letters { get; private set; } = Array.Empty<char?>();

    /// <summary>The file name or selection the surface tags; shown after "Tags ·" and in the accessible name.</summary>
    internal string TargetLabel
    {
        get => FormatTargetLabel?.Invoke() ?? _targetLabel;
        set { _targetLabel = value ?? string.Empty; RefreshTexts(); }
    }

    internal Func<string>? FormatTargetLabel { get; init; }

    /// <summary>How many media the host has marked ("3 marked" with a clear button under the field); 0 hides the bar.</summary>
    internal int MarkedCount
    {
        get => _markedCount;
        set { value = Math.Max(0, value); if (_markedCount == value) return; _markedCount = value; RefreshTexts(); }
    }

    internal Border MarkedBadge => _markedBadge;
    internal StackPanel MarkBar => _markBar;
    internal Button MarkedClearButton => _markedClear;

    /// <summary>
    /// Says <paramref name="text"/> once in the polite status line (a medium was marked, unmarked or refused). The next accepted
    /// tag change, undo or error replaces it, and an error of the session is never hidden by it.
    /// </summary>
    internal void Announce(string? text)
    {
        _noticeBuilder = null;
        _notice = string.IsNullOrWhiteSpace(text) ? null : text;
        _noticeBase = _session.Status;
        RefreshTexts();
    }

    /// <summary>
    /// Like <see cref="Announce(string?)"/>, but the text is built from its key and arguments by <paramref name="build"/> and built
    /// again whenever the panel is rewritten, so a language change turns a shown announcement too.
    /// </summary>
    internal void Announce(Func<string?> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        _noticeBuilder = build;
        _notice = build() is { } text && !string.IsNullOrWhiteSpace(text) ? text : null;
        _noticeBase = _session.Status;
        RefreshTexts();
    }

    /// <summary>
    /// The ranked suggestions of the strip; the most used own tags until the host passes the context source. The stamp set always
    /// stands in front of them (<see cref="QuickTagStampSource"/>), so a host never has to decorate its own source.
    /// </summary>
    internal IQuickTagSuggestionSource Suggestions
    {
        get => _source;
        set
        {
            _numberedTarget = null;
            _source = value ?? FrequentQuickTagSuggestions.Instance;
            _decorated = new QuickTagStampSource(_source, _session.Stamp);
            Refresh();
        }
    }

    /// <summary>The Danbooru catalog reader for the field's source tag group; read once per <see cref="LoadSourceTags"/>.</summary>
    internal Func<MeowChan.Archive.BooruCatalogSnapshot?>? ReadSourceTags
    {
        get => _sourceTags.Read;
        set => _sourceTags.Read = value;
    }

    /// <summary>The gallery panel moves through media with Page Down/Up and Ctrl+Enter; off for a popover.</summary>
    internal bool NavigationEnabled
    {
        get => _navigation;
        set { if (_navigation == value) return; _navigation = value; if (!_disposed) Localize(); }
    }
    private bool _navigation;

    // The host supplies the shortcut context for effective bindings and their hints.
    internal string ShortcutContext { get; set; } = "gallery";

    /// <summary>Extra content, hosted in the gallery's dock in sidebar mode.</summary>
    internal Control? ExtraContent
    {
        get => _extra.Content as Control;
        set
        {
            _extra.Content = value;
            _extra.IsVisible = value != null;
            if (_sidebarDock != null) _sidebarDock.IsVisible = _extra.IsVisible;
            if (_sidebarDockShadow != null) _sidebarDockShadow.IsVisible = _extra.IsVisible && !VideoPlayMark.IsHighContrast(this);
        }
    }

    /// <summary>
    /// A row above the field (the gallery panel's favorite and rating row, PT6); null removes it. It follows the field's tab order
    /// position visually: Shift+Tab from the field reaches it.
    /// </summary>
    internal Control? DecisionContent
    {
        get => _decisionContent;
        set
        {
            if (ReferenceEquals(_decisionContent, value)) return;
            if (_sidebarSections != null)
            {
                _sidebarSections.Rating = _decisionContent = value;
                return;
            }
            if (_decisionContent != null) _fieldArea.Children.Remove(_decisionContent);
            if (_decisionDivider != null) { _fieldArea.Children.Remove(_decisionDivider); _decisionDivider = null; }
            _decisionContent = value;
            ApplyFooterMode();
            if (value == null) return;
            _fieldArea.Children.Insert(0, value);
            // One divider between what is decided (favourite, rating) and what is typed (tags): the one line of the popover and the panel.
            _decisionDivider = new Border { Classes = { "quick-tag-divider" }, IsHitTestVisible = false, Name = _name + "DecisionDivider" };
            AutomationProperties.SetAccessibilityView(_decisionDivider, AccessibilityView.Raw);
            _fieldArea.Children.Insert(1, _decisionDivider);
        }
    }

    /// <summary>
    /// A second undo stack that shares the undo key and the undo button (the gallery panel's rating and favorite steps): the newest step of
    /// the two is undone first. Null: the button and the key undo tag changes only.
    /// </summary>
    internal IQuickTagExtraUndo? ExtraUndo
    {
        get => _extraUndo;
        set
        {
            if (ReferenceEquals(_extraUndo, value)) return;
            if (_extraUndo != null) _extraUndo.Changed -= OnSessionUpdated;
            _extraUndo = value;
            if (value != null) value.Changed += OnSessionUpdated;
            if (!_disposed) RefreshTexts();
        }
    }

    /// <summary>Puts the focus into the field when the surface is shown (both hosts want it; off for tests and special hosts).</summary>
    internal bool FocusOnAttach { get; set; } = true;

    /// <summary>The optional lifetime of writes started from this surface.</summary>
    internal CancellationToken WriteToken { get; set; }
    internal Func<CancellationToken, Task<bool>>? VerifyBeforeWriteAsync { get; set; }

    internal void ResetWriteContext(CancellationToken token)
    {
        WriteToken = token;
        _deferredAdd = null;
        _notice = null;
        _noticeBuilder = null;
    }

    internal event Action? CloseRequested;
    /// <summary>The marks button was pressed: the host clears its marks and retargets the surface.</summary>
    internal event Action? MarksClearRequested;
    internal event Action? AdvancedRequested;
    internal event Action<QuickTagNavigation>? NavigationRequested;
    /// <summary>Ctrl+T while navigation is on: the panel opens or focuses its thread tags section.</summary>
    internal event Action? ThreadSectionRequested;
    /// <summary>K1: copies net own tags added on the previous medium to the current medium in the focus walk.</summary>
    internal event Action? CopyPreviousRequested;
    /// <summary>
    /// A stamp run was tried (key or footer button) and ended with the given outcome. The tagging mode listens to go on to the next
    /// medium, but only when the outcome is complete for the medium it still shows; a partial or refused run keeps the medium open.
    /// The surface itself never moves.
    /// </summary>
    internal event Action<QuickTagStampResult>? StampApplied;

    /// <summary>Starts the background read of source tags (each time the host opens the surface).</summary>
    internal void LoadSourceTags() => _sourceTags.Load();

    /// <summary>Puts the focus into the tag field (opening the surface, after a medium switch).</summary>
    internal void FocusField() => FocusField(NavigationMethod.Unspecified);
    internal void FocusField(NavigationMethod method) => _input.Focus(method);

    internal void FocusFieldWithoutScrolling()
    {
        _flow.BringIntoViewOnFocusChange = false;
        try { FocusField(); }
        finally { _flow.ClearValue(ScrollViewer.BringIntoViewOnFocusChangeProperty); }
    }

    /// <summary>
    /// Text typed while another part of the host holds the keyboard (the stars after Tab, a chip, a footer button): the field takes the focus and the text,
    /// at its caret, as if it had been typed there (TG-02: the letters went nowhere). The host marks the key handled, so the platform raises no TextInput
    /// of its own. False when the field cannot take it (disabled, disposed, not realized).
    /// </summary>
    internal bool TypeIntoField(string text)
    {
        if (_disposed || string.IsNullOrEmpty(text) || !_input.IsEffectivelyEnabled || !_input.IsEffectivelyVisible) return false;
        _input.Focus(NavigationMethod.Unspecified);
        if (_input.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box => box.IsFocused) is not { IsReadOnly: false } box) return false;
        box.RaiseEvent(new TextInputEventArgs { RoutedEvent = TextInputEvent, Text = text });
        return true;
    }

    /// <summary>Switches to another target (the next medium, a marked set) and its label; the undo stack stays.</summary>
    internal void Retarget(IQuickTagTarget target, string label)
    {
        if (!ReferenceEquals(_session.Target, target)) _deferredAdd = null;
        _session.Retarget(target);
        _targetLabel = label ?? string.Empty;
        Refresh();
    }

    // ---- refresh ------------------------------------------------------------------------------------------------------

    private void OnSessionUpdated()
    {
        // Session updates may come from a write's continuation: repaint once, on the UI thread.
        if (_disposed || _refreshQueued || !MayEditTarget) return;
        _refreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_refreshQueued) return;
            _refreshQueued = false;
            if (!_disposed && MayEditTarget) Refresh();
        });
    }

    /// <summary>Rebuilds chips and texts from the session; keeps the focus on the same tag (or its neighbour) where it was.</summary>
    internal void Refresh()
    {
        if (_disposed) return;
        _refreshQueued = false;
        (QuickTagFocus zone, TagId? tag, string? key, int index) = CurrentFocus();
        PrivateTagStoreSnapshot? snapshot = _session.Snapshot;
        IReadOnlySet<TagId> carried = _session.Carried();
        int cap = SuggestionCap;
        _refreshing = true;
        try
        {
            // Keep the candidates and chips in agreement while refreshing the layout. The fit uses only the outer viewport,
            // never the residual height after assigned tags: those may grow beyond the fold without starving suggestions.
            BuildAssigned();
            if (_fillSuggestions && _attached)
            {
                RefreshTexts();
                UpdateLayout();
            }
            if (!ReferenceEquals(_numberedTarget, _session.Target))
            {
                _numberedTarget = null;
                _candidates = snapshot == null ? Array.Empty<QuickTagSuggestion>() : Normalize(_decorated.Suggest(
                    new QuickTagSuggestionRequest(snapshot, carried, cap)), snapshot, carried, cap);
            }
            _candidateLetters = QuickTagBadges.Letters(_candidates.Select(item => item.Name.Display).ToArray());
            BuildSuggestions();
        }
        finally { _refreshing = false; }
        _input.IsEnabled = snapshot != null || AwaitingFirstTarget;
        if (snapshot == null) _input.Dismiss();
        RefreshTexts();
        RestoreFocus(zone, tag, key, index);
        // A write the surface did not start (the host's) has ended: take an Enter that waited for it.
        if (_deferredAdd != null) OpenActions.Start(ReplayDeferredAddAsync, "tags.quick.add.deferred");
    }

    /// <summary>
    /// Drops carried tags, duplicates and anything over the limit, whatever the source returned. A name that already is an own
    /// tag (a source tag created earlier) stands for that tag: offered as it, or dropped when the target carries it.
    /// </summary>
    internal static IReadOnlyList<QuickTagSuggestion> Normalize(IReadOnlyList<QuickTagSuggestion>? items, PrivateTagStoreSnapshot snapshot,
        IReadOnlySet<TagId> carried, int limit)
    {
        if (items == null || limit <= 0) return Array.Empty<QuickTagSuggestion>();
        Dictionary<string, PrivateTagDefinition>? own = null;
        HashSet<string> keys = new(StringComparer.Ordinal);
        List<QuickTagSuggestion> result = new();
        foreach (QuickTagSuggestion? candidate in items)
        {
            if (candidate is not { } item) continue;
            QuickTagSuggestion shown = item;
            if (item.Id == null)
            {
                own ??= snapshot.Tags.GroupBy(tag => tag.Name.Key, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
                if (own.TryGetValue(item.Name.Key, out PrivateTagDefinition? existing)) shown = item with { Name = existing.Name, Id = existing.Id };
            }
            if (shown.Id is { } id && carried.Contains(id) || !keys.Add(shown.Name.Key)) continue;
            result.Add(shown);
            if (result.Count >= limit) break;
        }
        return result;
    }

    /// <summary>
    /// Bounded candidate pool for either host. Width determines how many chips make three complete rows; the configured count
    /// remains a floor, not a one-row ceiling. The gallery may additionally fill a viewport worth of rows.
    /// </summary>
    private int SuggestionCap => Math.Max(_options.SuggestionCount, _options.PanelSuggestionLimit);

    /// <summary>
    /// True for a fixed-height gallery panel: realize up to a viewport worth of suggestions. Off: keep the configured count
    /// or three complete wrapped rows, whichever needs more chips. Both modes share the same scroll flow.
    /// </summary>
    internal bool FillSuggestions
    {
        get => _fillSuggestions;
        set
        {
            if (_fillSuggestions == value) return;
            _fillSuggestions = value;
            if (!_disposed) Refresh();
        }
    }

    /// <summary>
    /// The chips the strip always keeps, whatever the height: the configured suggestion count (<see cref="QuickTagOptions.SuggestionCount"/>).
    /// At least three complete rows are retained when available, independently of how many assigned tags precede them.
    /// </summary>
    internal int StripMinimum => _options.SuggestionCount;

    private void BuildSuggestions()
    {
        ClearStrip();
        ApplyFit();
    }

    private void ClearStrip()
    {
        foreach (StripItem item in _stripItems) item.Chip.Button.Click -= OnSuggestionClick;
        _stripItems.Clear();
        _suggestionChips.Clear();
        _strip.Children.Clear();
    }

    // Bound realization by the host viewport, not by the space left after assigned tags. Always keep three complete rows
    // (when candidates suffice) and the configured count. The content then overflows only through the shared scroll owner.
    // The viewport is independent of the content height, avoiding a measure/fit feedback loop.
    private void ApplyFit()
    {
        double width = _stripHost.Bounds.Width;
        double height = InlineSuggestionRows.HasValue ? double.PositiveInfinity : _fillSuggestions ? _flow.Bounds.Height : 0;
        bool measurable = width > 0 && (_inline || _flow.Bounds.Height > 0);
        _stripMeasured = measurable;
        int limit = measurable ? _candidates.Count : Math.Min(_candidates.Count, _options.SuggestionCount);
        if (InlineSuggestionRows == 0) limit = 0;
        if (_stageEditor) limit = Math.Min(limit, QuickTagOptions.NumberedSuggestions);
        int count = 0;
        QuickTagStripFit fit = InlineSuggestionRows.HasValue
            ? new(width, height, StripItemSpacing, 0, 0, MaximumSuggestionRows)
            : new(width, height, StripItemSpacing, StripMinimum, MinimumSuggestionRows, MaximumSuggestionRows);
        for (int index = 0; index < limit; index++)
        {
            StripItem item = EnsureItem(index);
            if (measurable)
            {
                if (!item.Zone.IsMeasureValid || QuickTagStripFit.NeedsMeasure(item.Measured, item.MeasuredWidth, width))
                {
                    item.Zone.Measure(new Size(width, double.PositiveInfinity));
                    item.Size = item.Zone.DesiredSize;
                    item.MeasuredWidth = width;
                    item.Measured = true;
                }
                if (!fit.TryAdd(index, item.Size)) break;
            }
            count++;
        }
        TrimItems(count);
        // The rows the strip may take stay reserved, so accepting a chip (which leaves the strip) never moves what lies below it.
        _strip.MinHeight = count == 0 || _mediaDockCompact ? 0 : MaximumSuggestionRows > 0 ? MaximumSuggestionRows * SuggestionRowHeight
            : !_compactSuggestionStrip ? MinimumSuggestionRows * SuggestionRowHeight : 0;
        _shown = count == _candidates.Count ? _candidates : _candidates.Take(count).ToArray();
        Letters = count == _candidateLetters.Length ? _candidateLetters : _candidateLetters.Take(count).ToArray();
        for (int index = 0; index < count; index++)
        {
            Button button = _stripItems[index].Chip.Button;
            string name = button.Classes.Contains(WorkspaceChips.TagPillAssigned)
                ? Texts.T("tags.quick.chip.remove", _shown[index].Name.Display)
                : AccessibleName(_shown[index], index, count);
            AutomationProperties.SetName(button, name);
        }
        ShowLetters(_strip.IsKeyboardFocusWithin);
        PresentSuggestionLegend();
    }

    /// <summary>The most rows of suggestion chips: two in the tag field and the flyout, no cap in the gallery panel (0).</summary>
    internal int MaximumSuggestionRows => InlineSuggestionRows
        ?? (_stageEditor ? 4 : _actionsInFlow && !_fillSuggestions ? FlowSuggestionRows : 0);

    private int? _inlineSuggestionRows;

    /// <summary>
    /// The number of complete suggestion rows the horizontal dock can show. A side editor uses its normal layout.
    /// </summary>
    internal int? InlineSuggestionRows
    {
        get => _inlineSuggestionRows;
        set
        {
            if (_inlineSuggestionRows == value) return;
            _inlineSuggestionRows = value;
            if (_inline)
            {
                _suggestionArea.IsVisible = value != 0;
                Refresh();
            }
        }
    }

    // Exclude the current strip from the measured content so a refit cannot count its own rows twice.
    internal int FitInlineSuggestionRows(double availableHeight, int configuredRows, int fallback)
    {
        fallback = Math.Min(configuredRows, fallback);
        if (!_inline || !_suggestionArea.IsVisible || _stripHost.Bounds.Width <= 0 || !IsArrangeValid) return fallback;
        double room = availableHeight - (Bounds.Height - _stripHost.Bounds.Height);
        int rows = (int)Math.Floor(Math.Max(0, room) / SuggestionRowHeight);
        return Math.Clamp(rows, fallback, configuredRows);
    }

    private readonly QuickTagFieldRow? _fieldRow;

    /// <summary>The inline field's row (field left, the host's decisions right); null outside the inline field.</summary>
    internal Panel? FieldRow => _fieldRow;

    /// <summary>
    /// r98: puts a host control (♡ · rating · label) at the right end of the field's row; under a field narrower than
    /// <see cref="QuickTagFieldRow.MinimumFieldWidth"/> it stands above the field instead. Null takes it out again. Inline field only.
    /// </summary>
    internal void SetFieldTrailing(Control? trailing) => _fieldRow?.SetTrailing(trailing);

    private StripItem EnsureItem(int index)
    {
        if (index < _stripItems.Count) return _stripItems[index];
        QuickTagSuggestion suggestion = _candidates[index];
        IReadOnlyList<ShortcutGesture> gestures = index < _suggestionGestures.Length ? _suggestionGestures[index] : Array.Empty<ShortcutGesture>();
        string? badge = SuggestionBadge(index, ShowsPictureBindings) ?? SuggestionBadge(index, !ShowsPictureBindings);
        SuggestionChip chip = SuggestionChip.Create(_name + "Suggestion" + (index + 1), suggestion, index, _candidateLetters[index], badge, gestures, _platform, ShowPictureSuggestionNote(index, gestures));
        if (SuggestionId(suggestion) is { } id)
        {
            TagToggleState state = _session.StateOf(id);
            chip.Button.Classes.Set(WorkspaceChips.TagPillAssigned, state == TagToggleState.All);
            chip.Button.Classes.Set(WorkspaceChips.TagPillPartial, state == TagToggleState.Some);
        }
        KeepFocusOnPointer(chip.Button);
        chip.Button.Click += OnSuggestionClick;
        if (suggestion.Id is { } offered) AttachStampMenu(chip.Button, offered);
        StripItem item = new(chip, HitZone(chip.Button));
        _stripItems.Add(item);
        _suggestionChips.Add(chip);
        _strip.Children.Add(item.Zone);
        return item;
    }

    private bool ShowPictureSuggestionNote(int index, IReadOnlyList<ShortcutGesture> gestures) =>
        index < QuickTagCommands.SuggestionCount && gestures.Any(gesture =>
            QuickTagKeys.BindingsFor(_platform).IsPictureOnlyTagSuggestion(QuickTagCommands.Suggestion(index + 1), gesture));

    // Drops the chips beyond the fit; a focused one hands the focus to the last chip that stays or to the field.
    private void TrimItems(int count)
    {
        if (_stripItems.Count <= count) return;
        bool focused = _stripItems.Skip(count).Any(item => item.Chip.Button.IsKeyboardFocusWithin);
        NavigationMethod method = WorkspaceFocusInput.Current;
        for (int index = _stripItems.Count - 1; index >= count; index--)
        {
            _stripItems[index].Chip.Button.Click -= OnSuggestionClick;
            _stripItems.RemoveAt(index);
            _suggestionChips.RemoveAt(index);
            _strip.Children.RemoveAt(index);
        }
        if (focused) (count > 0 ? (Control)_stripItems[count - 1].Chip.Button : FieldFocusTarget).Focus(method);
    }

    // Only viewport changes affect capacity, never the growing assigned block. The first fit is immediate; later resizes are debounced.
    private void OnStripHostSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (_disposed) return;
        // Refresh fits the strip itself right after the layout it asked for: nothing to schedule for this change.
        if (_refreshing) return;
        if (!_stripMeasured) { RefitStrip(); return; }
        _fitTimer ??= CreateFitTimer();
        _fitTimer.Stop();
        _fitTimer.Start();
    }

    // A scrollbar appearing/disappearing can change content width without resizing the outer viewer.
    private void OnSuggestionWidthChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) OnStripHostSizeChanged(sender, e);
    }

    private DispatcherTimer CreateFitTimer()
    {
        DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(FitDebounceMs) };
        timer.Tick += (_, _) => { timer.Stop(); if (!_disposed) RefitStrip(); };
        return timer;
    }

    // Fits again with the chips already built (grows or trims the strip); the ranking is not asked again.
    internal void RefitStrip()
    {
        if (_disposed) return;
        int before = _stripItems.Count;
        (QuickTagFocus zone, TagId? tag, string? key, int index) = CurrentFocus();
        ApplyFit();
        if (_stripItems.Count != before) RefreshTexts();
        // Only suggestions can disappear during a refit. Moving focus from a held
        // assigned-tag remove button to its sibling cancels the pending click.
        if (zone == QuickTagFocus.Suggestions) RestoreFocus(zone, tag, key, index);
    }

    private sealed class StripItem(SuggestionChip chip, Control zone)
    {
        internal SuggestionChip Chip { get; } = chip;
        internal Control Zone { get; } = zone;
        internal Size Size { get; set; }
        internal bool Measured { get; set; }
        // The strip width the size was measured for.
        internal double MeasuredWidth { get; set; }
    }

    private void BuildAssigned()
    {
        foreach (AssignedChip chip in _assignedChips) { chip.Button.Click -= OnAssignedClick; chip.Remove.Click -= OnRemoveClick; }
        _assignedChips.Clear();
        _allChips.Children.Clear();
        _someChips.Children.Clear();
        IReadOnlyList<QuickTagAssignment> assignments = _session.Assignments();
        foreach (QuickTagAssignment assignment in assignments)
        {
            AssignedChip chip = AssignedChip.Create(_name + "Assigned" + (_assignedChips.Count + 1), assignment, _session.IsSelection);
            KeepFocusOnPointer(chip.Button);
            KeepFocusOnPointer(chip.Remove);
            chip.Button.Click += OnAssignedClick;
            chip.Remove.Click += OnRemoveClick;
            AttachStampMenu(chip.Button, assignment.Tag.Id);
            _assignedChips.Add(chip);
            (assignment.State == TagToggleState.Some ? _someChips : _allChips).Children.Add(chip.Host);
        }
        // All first, then some: the order of the chips in the focus cycle follows what is seen.
        _assignedChips.Sort((left, right) => (left.State == TagToggleState.All ? 0 : 1).CompareTo(right.State == TagToggleState.All ? 0 : 1));
    }

    private void RefreshTexts()
    {
        if (_disposed) return;
        string label = TargetLabel.Trim();
        TagCoverage coverage = _session.Coverage();
        if (_sidebarSections != null && _markedCount > 0) label = Texts.Count("tags.quick.files", _markedCount);
        else if (_session.IsSelection && coverage.Total > 1 && label.Length == 0) label = Texts.Count("tags.quick.files", coverage.Total);
        _title.Text = _dockChrome && !_stageEditor ? QuickTagPopover.DockHeading
            : _sidebarSections != null || label.Length == 0 ? Texts.T("tags.quick.heading") : Texts.T("tags.quick.title", label);
        ToolTip.SetTip(_title, _title.Text);
        bool hasSuggestions = _shown.Count > 0;
        _stripEmpty.IsVisible = !_mediaDockCompact && !hasSuggestions && !AwaitingFirstTarget;
        _strip.IsVisible = hasSuggestions;
        _more.IsVisible = _session.Snapshot is { Tags.Count: > 0 };
        int all = _assignedChips.Count(chip => chip.State == TagToggleState.All), some = _assignedChips.Count - all;
        _allHeading.Text = _session.IsSelection ? Texts.T("tags.quick.assignedAll", all) : Texts.T("tags.quick.assigned", all);
        _someHeading.Text = Texts.T("tags.quick.assignedSome", some);
        _allHeading.IsVisible = !_inline && !AwaitingFirstTarget && (_sidebarSections == null || all > 0);
        _allChips.IsVisible = all > 0;
        _someHeading.IsVisible = _someChips.IsVisible = some > 0;
        _assignedEmpty.IsVisible = !_mediaDockCompact && _assignedChips.Count == 0 && !AwaitingFirstTarget && _layerHint?.IsVisible != true;
        if (_sidebarSuggestionArea != null)
        {
            bool loaded = _session.Snapshot != null;
            _assignedEmpty.IsVisible &= loaded;
            _assignedEmpty.Sentence!.Text = hasSuggestions ? Texts.T("tags.quick.dock.mediaEmpty") : _stripEmpty.Sentence!.Text;
            if (_assignedEmpty.IsVisible) _stripEmpty.IsVisible = false;
            _sidebarSuggestionArea.IsVisible = loaded && (hasSuggestions || _stripEmpty.IsVisible || _more.IsVisible);
        }

        QuickTagStatus status = AwaitingFirstTarget ? QuickTagStatus.None : _session.Status;
        bool noticed = _notice != null && !status.IsError && ReferenceEquals(_noticeBase, status);
        if (!noticed) { _notice = null; _noticeBuilder = null; }
        else if (_noticeBuilder != null) _notice = _noticeBuilder() is { } rebuilt && !string.IsNullOrWhiteSpace(rebuilt) ? rebuilt : _notice;
        _markBar.IsVisible = _markedCount > 0;
        if (_sidebarSections != null)
            AutomationProperties.SetName(_input, _markedCount > 0
                ? Texts.T("tags.quick.dock.markedMediaField", _markedCount)
                : Texts.T("tags.quick.dock.mediaField"));
        _markedLabel.Text = _markedCount > 0 ? Texts.T("tags.quick.marked", _markedCount.ToString(Texts.Culture)) : string.Empty;
        AutomationProperties.SetName(_markedBadge, _markedLabel.Text);
        _status.Text = noticed ? _notice! : status.Text;
        _status.IsVisible = _status.Text.Length > 0;
        _status.Classes.Set("workspace-error", status.IsError);
        _status.Classes.Set("workspace-meta", !status.IsError);
        AutomationProperties.SetLiveSetting(_status, status.IsError ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);

        // Not disabled while a write runs (the session ignores the click), so a focused undo button keeps the focus.
        int extraSteps = _extraUndo?.Steps ?? 0;
        bool canUndo = _session.HasUndoTarget || extraSteps > 0;
        _statusRow.IsVisible = !_mediaDockCompact || _status.IsVisible || canUndo;
        _undo.IsVisible = !_mediaDockCompact || canUndo;
        _assigned.IsVisible = !_mediaDockAssignmentsExternal && (!_mediaDockCompact || _assignedChips.Count > 0);
        if (_inline) _upper.IsVisible = !_mediaDockCompact || _assigned.IsVisible || _extra.IsVisible;
        if (_inline) _suggestionArea.IsVisible = _mediaDockCompact ? hasSuggestions || _stamp.IsVisible : InlineSuggestionRows != 0;
        _undo.IsEnabled = canUndo;
        AutomationProperties.SetName(_undo, Texts.T("tags.quick.undoName", _session.UndoSteps.Count + extraSteps));
        _stamp.IsEnabled = _session.Snapshot != null && _session.Stamp.Count > 0;
        string stampName = StampName();
        AutomationProperties.SetName(_stamp, stampName);
        ToolTip.SetTip(_stamp, _actionsInFlow ? stampName + Environment.NewLine + StampHelp() : FooterTip("tags.quick.stamp.button", stampName));
        if (_actionsInFlow) PresentFlowActions(canUndo);
        _advanced.IsEnabled = _session.Snapshot != null;

        AutomationProperties.SetName(this, Texts.T("tags.quick.name", label.Length == 0 ? Texts.T("tags.quick.heading") : label));
        AutomationProperties.SetName(_flow, AutomationProperties.GetName(this));
        AutomationProperties.SetHelpText(this, Texts.T("tags.quick.help", _shown.Count, _assignedChips.Count));
    }

    private void Localize()
    {
        TagSuggestionInput.Localize(_input);
        _input.PlaceholderText = Texts.T("tags.filter.add");
        string hint = Texts.T("tags.suggest.hint") + " " + Texts.T("tags.quick.fieldNavigation") + " " + Texts.T("tags.quick.fieldHint");
        if (NavigationEnabled) hint += " " + QuickTagKeys.TextWithKey("tags.quick.fieldHintNavigation", QuickTagKeys.CommitNextGesture(_platform));
        AutomationProperties.SetHelpText(_input, hint);
        ToolTip.SetTip(_input, hint);
        _close.Localize(Texts.T("tags.quick.close"));
        _suggestionsHeading.Text = Texts.T("tags.quick.suggestions");
        var bindings = QuickTagKeys.BindingsFor(_platform);
        _suggestionGestures = Enumerable.Range(1, QuickTagOptions.NumberedSuggestions)
            .Select(index => QuickTagCommands.Suggestion(index))
            .Select(id => (IReadOnlyList<ShortcutGesture>)bindings.For(id)
                .Where(gesture => !bindings.IsYielded(id, gesture, ShortcutContext))
                .Where(gesture => HasPictureLayer || !bindings.IsPictureOnlyTagSuggestion(id, gesture)).ToArray()).ToArray();
        _writingLegendGestures = _suggestionGestures.Select((gestures, index) => gestures.FirstOrDefault(gesture =>
            !bindings.IsPictureOnlyTagSuggestion(QuickTagCommands.Suggestion(index + 1), gesture))).ToArray();
        _pictureLegendGestures = HasPictureLayer ? _suggestionGestures.Select(gestures => gestures.FirstOrDefault()).ToArray() : _writingLegendGestures;
        _writingBadges = QuickTagBadges.Legend(_writingLegendGestures, _platform);
        _pictureBadges = HasPictureLayer ? QuickTagBadges.Legend(_pictureLegendGestures, _platform) : _writingBadges;
        PresentSuggestionLegend();
        PresentLayer();
        AutomationProperties.SetName(_strip, Texts.T("tags.quick.suggestions"));
        AutomationProperties.SetHelpText(_strip, Texts.T("tags.quick.suggestions.help"));
        _stripEmpty.Sentence!.Text = Texts.T("tags.quick.suggestions.empty");
        _markedClear.Content = Texts.T("tags.quick.marked.clear");
        AutomationProperties.SetName(_markedClear, Texts.T("tags.quick.marked.clearName"));
        ToolTip.SetTip(_markedClear, Texts.T("tags.quick.marked.clearName"));
        WorkspaceIcons.MakeSquare(_more, WorkspaceIcons.More, Texts.T("tags.quick.moreActions"));
        if (_more.Content is Control icon) icon.RenderTransform = new RotateTransform(90);
        _more.Width = _more.MinWidth = 28;
        _more.Padding = default;
        AutomationProperties.SetHelpText(_more, Texts.T("tags.quick.more"));
        AutomationProperties.SetHelpText(_allChips, Texts.T("tags.quick.assigned.help"));
        AutomationProperties.SetHelpText(_someChips, Texts.T("tags.quick.assigned.help"));
        _assignedEmpty.Sentence!.Text = Texts.T("tags.quick.assigned.empty");
        _mediaDockAdd.Content = "+";
        _mediaDockAdd.Width = _mediaDockAdd.MinWidth = 28;
        _mediaDockAdd.Padding = default;
        ToolTip.SetTip(_mediaDockAdd, Texts.T("tags.add"));
        AutomationProperties.SetName(_mediaDockAdd, Texts.T("tags.add"));
        ToolTip.SetTip(_undo, FooterTip("tags.quick.undo", QuickTagKeys.TextWithKey("tags.quick.undoTip", QuickTagKeys.UndoGesture(_platform))));
        if (QuickTagKeys.StampGesture(_platform) is { } stampKey) AutomationProperties.SetAcceleratorKey(_stamp, stampKey);
        else _stamp.ClearValue(AutomationProperties.AcceleratorKeyProperty);
        string advancedName = Texts.T("tags.quick.advancedName");
        AutomationProperties.SetName(_advanced, _sidebarSections == null ? advancedName : Texts.T(AdvancedLabelKey));
        ToolTip.SetTip(_advanced, FooterTip(AdvancedLabelKey, advancedName));
        AutomationProperties.SetHelpText(_undo, QuickTagKeys.TextWithKey("tags.quick.undoHelp", QuickTagKeys.UndoGesture(_platform)));
        AutomationProperties.SetHelpText(_stamp, QuickTagKeys.TextWithKey("tags.quick.stamp.help", QuickTagKeys.StampGesture(_platform)));
        AutomationProperties.SetHelpText(_advanced, Texts.T("tags.quick.advancedHelp"));
        // A disabled button still explains itself (the stamp says why it is empty).
        foreach (Button button in new[] { _undo, _stamp, _advanced }) ToolTip.SetShowOnDisabled(button, true);
        ApplyFooterMode();
    }

    private string FooterTip(string labelKey, string description)
    {
        if (_sidebarSections == null) return description;
        string label = Texts.T(labelKey);
        return description.StartsWith(label, StringComparison.Ordinal) ? description : label + " · " + description;
    }

    // On the UI thread the texts are rewritten at once: a post would leave the panel (and its accessible names) in the old language
    // for the frames in between, and a label rewritten by another path first would run ahead of its name.
    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) { RelocalizeAll(); return; }
        Dispatcher.UIThread.Post(RelocalizeAll);
    }

    private void RelocalizeAll()
    {
        if (_disposed) return;
        Localize();
        Refresh();
    }

    // The help texts name the keys as bound now: a rebinding in the shortcut window rewrites them (the surface is attached while it can show).
    private void OnShortcutsChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_disposed || !_attached) return;
        Localize();
        Refresh();
    });

    // Below the compact width (the side panel) the footer buttons are stacked at full width; icon and text stay in both layouts.
    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        _sidebarDock?.ApplyRestoredState(e.NewSize.Height);
        ApplyWidth(e.NewSize.Width);
    }

    /// <summary>Chooses the footer layout for a surface of <paramref name="width"/> dip (0 or less keeps the current one).</summary>
    internal void ApplyWidth(double width)
    {
        bool compact = width > 0 && width < CompactWidth;
        if (width <= 0 || compact == _compact) return;
        _compact = compact;
        ApplyFooterMode();
    }

    // The icon is filled once the surface is attached. IconLabel measures the full text and trims it only if the host is too narrow.
    private static void BuildFooterButton(Button button, string icon)
    {
        IconLabel content = new(new ContentControl(), new TextBlock { Classes = { "panel-action-label" } });
        content.IconSlot.Tag = icon;
        button.Content = content;
    }

    private static void SizeFooterButton(Button button, bool compactSpacing = false, bool fill = false)
    {
        PanelActionStack.SizeButton(button, compactSpacing, fill);
        if (button.Content is IconLabel { IconSlot.Tag: string } content)
        {
            content.SlotThenCenter = fill;
            content.LabelGap = compactSpacing ? WorkspaceMetrics.IconTextGapCompact : WorkspaceMetrics.IconTextGap;
        }
    }

    private void ApplyFooterLayout(bool stacked)
    {
        if (_dockChrome || Footer.Children is [PanelActionStack]) return;
        FooterStacked = stacked;
        Button[] buttons = FooterButtons(null);
        Footer.ColumnDefinitions.Clear();
        Footer.RowDefinitions.Clear();
        if (stacked)
        {
            Footer.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            for (int index = 0; index < buttons.Length; index++) Footer.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Footer.RowSpacing = FooterGap;
            Footer.ColumnSpacing = 0;
            Footer.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        else
        {
            // The first buttons take their text on the left; the last one ("Edit tags…", it leaves the surface) sits at the right edge, in the column that
            // takes the rest of the row, and trims when a language needs more.
            for (int index = 0; index < buttons.Length - 1; index++) Footer.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            Footer.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            Footer.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Footer.RowSpacing = 0;
            Footer.ColumnSpacing = FooterGap;
            Footer.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        for (int index = 0; index < buttons.Length; index++)
        {
            Button button = buttons[index];
            button.Classes.Set("quick-tag-compact-action", !stacked && _compact);
            button.Classes.Set("quick-tag-stacked-action", stacked);
            ((IconLabel)button.Content!).SlotThenCenter = stacked;
            Grid.SetRow(button, stacked ? index : 0);
            Grid.SetColumn(button, stacked ? 0 : index);
            button.HorizontalAlignment = stacked ? HorizontalAlignment.Stretch : index == buttons.Length - 1 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }
    }

    private void ApplyFooterMode()
    {
        ApplyFooterLayout(_sidebarSections != null || _compact && _decisionContent == null);
        SetFooterLabel(_undo, Texts.T("tags.quick.undo"));
        SetFooterLabel(_stamp, StampLabel());
        SetFooterLabel(_advanced, Texts.T(AdvancedLabelKey));
    }

    private string AdvancedLabelKey => _sidebarSections == null ? "tags.quick.advanced" : "gallery.post.tags.edit";

    private void SetFooterLabel(Button button, string label)
    {
        if (button.Content is not IconLabel { IconSlot.Tag: string icon } content) return;
        content.Text = label;
        // The gallery's Edit tags button is named by its visible label: they change together, whichever path rewrites the label.
        if (_sidebarSections != null && ReferenceEquals(button, _advanced)) AutomationProperties.SetName(button, label);
        content.Label.Classes.Set("compact-action-label", _sidebarSections != null);
        // At the popover minimum keep the full command names; the outbound editor retains its arrow.
        content.IconSlot.IsVisible = _dockChrome || Footer.Children is [PanelActionStack] || !_compact || FooterStacked || ReferenceEquals(button, _advanced)
            || _actionsInFlow;
        // The icon follows the label's foreground (also its disabled look). Only a control in a window can load it.
        if (_attached && content.Icon is ContentControl)
            content.Icon = CommandBindings.ButtonIcon(icon, (int)WorkspaceMetrics.IconNormal, content.Label, byKey: true);
    }

    // ---- actions ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Enter (or Ctrl+Enter with <paramref name="thenNext"/>) in the field: adds the typed name. While another write runs the
    /// draft stays and the Enter is taken once, right after that write, if the field still holds the same text. After the
    /// write only the text that was written is cleared: what the user typed meanwhile for the next tag stays in the field.
    /// False when the draft stays in the field (a write is running or the name was refused).
    /// </summary>
    internal async Task<bool> AddTypedAsync(bool thenNext = false, bool deferWhenBusy = true)
    {
        if (!MayEditTarget) return false;
        string name = _input.DraftText ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(name))
        {
            if (!_session.Ready)
            {
                if (deferWhenBusy && _session.Snapshot != null) _deferredAdd = (name, thenNext);
                return false;
            }
            CancellationToken token = WriteToken;
            IQuickTagTarget target = _session.Target;
            if (!await Guard(() => _session.AddAsync(name, token), "tags.quick.add")
                || _disposed || token.IsCancellationRequested || _session.Status.IsError
                || !ReferenceEquals(target, _session.Target)) return false;
            if (string.Equals(_input.DraftText, name, StringComparison.Ordinal))
            {
                _input.Text = string.Empty;
                if (_input.Editor() is { } editor && editor.Text == name) editor.Text = string.Empty;
            }
        }
        if (thenNext) NavigationRequested?.Invoke(QuickTagNavigation.Next);
        return true;
    }

    // An Enter that came while a write was running; taken once that write is done (see AddTypedAsync).
    private (string Name, bool ThenNext)? _deferredAdd;

    private async Task ReplayDeferredAddAsync()
    {
        if (_deferredAdd is not { } deferred || _disposed || !_session.Ready) return;
        _deferredAdd = null;
        // The user went on editing after that Enter: the draft is theirs again, nothing is written for them.
        if (string.Equals(_input.Text, deferred.Name, StringComparison.Ordinal)) await AddTypedAsync(deferred.ThenNext);
    }

    /// <summary>
    /// Takes over the typed name like Enter, without moving on (the tagging mode's Ctrl+Enter then finishes the medium itself). False when
    /// the draft stays in the field: a write is running or the name was refused.
    /// </summary>
    internal Task<bool> CommitTypedAsync(bool deferWhenBusy = true) => AddTypedAsync(deferWhenBusy: deferWhenBusy);

    private async void OnSuggestionClick(object? sender, RoutedEventArgs e)
    {
        if (_suggestionChips.FirstOrDefault(chip => ReferenceEquals(chip.Button, sender)) is { } chip) await OpenActions.RunAsync(() => AcceptSuggestionAsync(chip.Suggestion), "tags.quick.suggestion.click");
    }

    /// <summary>Toggles suggestion <paramref name="index"/> (0-based), as a click, Alt+n or n in the strip does.</summary>
    internal Task ToggleSuggestionAsync(int index) =>
        index < 0 || index >= _shown.Count ? Task.CompletedTask : AcceptSuggestionAsync(_shown[index]);

    private TagId? SuggestionId(QuickTagSuggestion suggestion) =>
        suggestion.Id ?? _session.Snapshot?.Tags.FirstOrDefault(tag => tag.Name.Key == suggestion.Name.Key)?.Id;

    private Task AcceptSuggestionAsync(QuickTagSuggestion suggestion) => Guard(() =>
    {
        // A numbered shortcut keeps its target even after assigning the chip changes the ranking inputs.
        _numberedTarget = _session.Target;
        return _session.AcceptAsync(suggestion with { Id = SuggestionId(suggestion) }, WriteToken);
    }, "tags.quick.suggestion");

    private async void OnAssignedClick(object? sender, RoutedEventArgs e)
    {
        if (_assignedChips.FirstOrDefault(chip => ReferenceEquals(chip.Button, sender)) is { } chip)
            await OpenActions.RunAsync(() => Guard(() => _session.ToggleAsync(chip.Tag, WriteToken), "tags.quick.toggle"), "tags.quick.toggle.click");
    }

    private async void OnRemoveClick(object? sender, RoutedEventArgs e)
    {
        if (_assignedChips.FirstOrDefault(chip => ReferenceEquals(chip.Remove, sender)) is { } chip) await OpenActions.RunAsync(() => RemoveAsync(chip), "tags.quick.remove.click");
    }

    private async Task RemoveAsync(AssignedChip chip)
    {
        int index = _assignedChips.IndexOf(chip);
        _pendingAssignedFocus = index;
        await Guard(() => _session.RemoveAsync(chip.Tag, WriteToken), "tags.quick.remove");
    }

    private int? _pendingAssignedFocus;

    private async void OnUndo(object? sender, RoutedEventArgs e)
    {
        await OpenActions.RunAsync(UndoAsync, "tags.quick.undo.click");
        // The last step is gone and the button with it: the focus goes back to the field instead of nowhere.
        if (!_disposed && _session.UndoSteps.Count == 0 && (_extraUndo?.Steps ?? 0) == 0 && _undo.IsKeyboardFocusWithin) _input.Focus();
    }

    // The newest step of the two stacks goes first: a rating or favorite change made after the last tag change is undone before it.
    internal Task UndoAsync() => Guard(async () =>
    {
        if (_extraUndo is { IsNewest: true } extra)
        {
            if (extra.CanUndo) Announce(await extra.UndoAsync());
            return;
        }
        await _session.UndoAsync(WriteToken);
    }, "tags.quick.undo", CanUndoTarget);

    private void OnMarkedClear(object? sender, RoutedEventArgs e) => MarksClearRequested?.Invoke();

    private async void OnStamp(object? sender, RoutedEventArgs e) => await OpenActions.RunAsync(() => ApplyStampAsync(), "tags.quick.stamp.click");

    internal Action? ConfirmStamp { get; set; }
    internal Func<bool>? CanUseStamp { get; set; }
    /// <summary>Runs a write of several tags while the owner keeps the target; null when the owner never replaces it by itself.</summary>
    internal Func<Func<Task>, Task>? HoldTarget { get; set; }

    /// <summary>Gives the stamp set to the shown medium or selection (Ctrl+Shift+Enter, the footer button).</summary>
    internal async Task<QuickTagStampResult> ApplyStampAsync(bool reportAlreadyComplete = false)
    {
        if (CanUseStamp?.Invoke() == false) return QuickTagStampResult.None;
        if (ConfirmStamp is { } confirm)
        {
            if (!_disposed && MayEditTarget && StampButton.IsEnabled && !WriteToken.IsCancellationRequested) confirm();
            return QuickTagStampResult.None;
        }
        QuickTagStampResult result = QuickTagStampResult.None;
        await Guard(async () =>
        {
            if (CanUseStamp?.Invoke() == false) return;
            CancellationToken token = WriteToken;
            if (HoldTarget is { } hold) await hold(StampAsync);
            else await StampAsync();

            async Task StampAsync()
            {
                result = await _session.ApplyStampWithOutcomeAsync(token);
                // Report to the walk before Guard can await an Enter typed during the check.
                if (!_disposed && !token.IsCancellationRequested && ReferenceEquals(result.Target, _session.Target)
                    && (result.Attempted || reportAlreadyComplete && result.Complete))
                    StampApplied?.Invoke(result);
            }
        }, "tags.quick.stamp");
        return result;
    }

    // The tooltip and name of the footer button: what it gives (or why it cannot), with its key.
    // r92: in the tag field and the flyout an action that cannot be used takes no room. Undo shows at the end of the status row while there
    // is a step to take back; the stamp shows under the suggestions while it holds tags, with its tags in the label and a check once all are set.
    private void PresentFlowActions(bool canUndo)
    {
        if (!canUndo && _undo.IsKeyboardFocusWithin) _input.Focus(WorkspaceFocusInput.Current);
        _undo.IsVisible = canUndo;
        bool stamped = _session.Stamp.Count > 0 && _session.Snapshot != null;
        if (!stamped && _stamp.IsKeyboardFocusWithin) _input.Focus(WorkspaceFocusInput.Current);
        _stamp.IsVisible = stamped;
        bool complete = stamped && !_session.Busy && _session.Ready && !_session.CanApplyStamp;
        _stamp.Classes.Set("stamp-complete", complete);
        string icon = complete ? StampDoneIcon : StampIcon;
        if (_stamp.Content is IconLabel content && !Equals(content.IconSlot.Tag, icon))
        {
            content.IconSlot.Tag = icon;
            // Loaded now when attached, else on attach (SetFooterLabel loads a placeholder).
            content.Icon = _attached ? CommandBindings.ButtonIcon(icon, (int)WorkspaceMetrics.IconNormal, content.Label, byKey: true) : new ContentControl();
        }
        SetFooterLabel(_stamp, StampLabel());
    }

    /// <summary>True when the stamp's tags are all set on the target (the stamp row shows a check and "Stamp set: …").</summary>
    internal bool StampShownComplete => _stamp.Classes.Contains("stamp-complete");

    // The visible label: "Stamp" in the gallery panel's footer; "Apply stamp: a, b" or "Stamp set: a, b" in the tag field and the flyout.
    private string StampLabel()
    {
        if (!_actionsInFlow) return Texts.T("tags.quick.stamp.button");
        string names = string.Join(", ", _session.Stamp.Resolve(_session.Snapshot).Select(tag => tag.Name.Display));
        if (names.Length == 0) names = string.Join(", ", _session.Stamp.Names.Select(name => name.Display));
        return Texts.T(_stamp.Classes.Contains("stamp-complete") ? "tags.quick.stamp.doneLabel" : "tags.quick.stamp.applyLabel", names);
    }

    private string StampHelp() => QuickTagKeys.TextWithKey("tags.quick.stamp.help", QuickTagKeys.StampGesture(_platform));

    private string StampName()
    {
        string? gesture = QuickTagKeys.StampGesture(_platform);
        if (_session.Stamp.Count == 0) return QuickTagKeys.TextWithKey("tags.quick.stamp.nameEmpty", gesture);
        string names = string.Join(", ", _session.Stamp.Resolve(_session.Snapshot).Select(tag => tag.Name.Display));
        return names.Length == 0 ? QuickTagKeys.TextWithKey("tags.quick.stamp.nameEmpty", gesture) : QuickTagKeys.TextWithKey("tags.quick.stamp.name", gesture, names);
    }

    // Right click, Menu key or Shift+F10 on a chip of an own tag: put it into the stamp or take it out. The menu is filled when it
    // opens (on the UI thread, and always with the current stamp), so a chip needs no item collection while the strip is rebuilt.
    internal Action<TagId>? FilterMediaByTag { get; set; }

    private void AttachStampMenu(Button chip, TagId tag)
    {
        ContextMenu menu = new();
        menu.Opening += (_, e) =>
        {
            ContextMenuBuilder builder = new();
            IReadOnlyList<MenuItem> stamp = StampMenuItems(tag);
            if (_session.Snapshot?.Find(tag) is { } definition)
            {
                builder = OwnTagChipMenu.IdentityActions(chip, definition.Name.Display, tag, FilterMediaByTag);
                if (stamp.Count > 0) builder.Append(new Separator());
            }
            e.Cancel = !builder.Append(stamp.ToArray()).Populate(menu);
        };
        chip.ContextMenu = menu;
        chip.AddHandler(InputElement.PointerPressedEvent, (_, e) => ContextClick.RequestOnMacControlPress(e, chip), RoutingStrategies.Tunnel);
        chip.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (!ContextClick.IsKey(e)) return;
            if (!menu.IsOpen)
            {
                ContextRequestedEventArgs request = new() { RoutedEvent = ContextRequestedEvent };
                chip.RaiseEvent(request);
                if (!request.Handled) return;
                ContextClick.ConsumeOpeningKeyRelease(menu, e.Key, TopLevel.GetTopLevel(chip));
            }
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>The context menu entries of the chip of <paramref name="tag"/>: "Add to stamp" or "Remove from stamp".</summary>
    internal IReadOnlyList<MenuItem> StampMenuItems(TagId tag)
    {
        bool inStamp = _session.InStamp(tag);
        string id = inStamp ? "tags.quick.stamp.menuRemove" : "tags.quick.stamp.menuAdd";
        string label = Texts.T(id);
        MenuItem item = new()
        {
            Header = label, Name = _name + (inStamp ? "StampRemove" : "StampAdd"), Tag = id,
            Icon = CommandBindings.IconFromKey(inStamp ? "x" : "plus", deferMask: true),
            IsEnabled = !_disposed && _session.Snapshot?.Find(tag) != null && CanUseStamp?.Invoke() != false
        };
        AutomationProperties.SetName(item, label);
        item.Click += (_, _) =>
        {
            if (!item.IsEnabled || _disposed || CanUseStamp?.Invoke() == false) return;
            if (inStamp) _session.RemoveFromStamp(tag);
            else _session.AddToStamp(tag);
        };
        return new[] { item };
    }

    private void OnAdvanced(object? sender, RoutedEventArgs e)
    {
        if (MayEditTarget) AdvancedRequested?.Invoke();
    }
    private void OnClose(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke();
    private void OnMore(object? sender, RoutedEventArgs e) => _input.ToggleExplicitList();

    private async Task<bool> Guard(Func<Task> action, string context, Func<bool>? canUseTarget = null)
    {
        bool completed = false;
        CancellationToken token = WriteToken;
        bool Current() => !_disposed && !token.IsCancellationRequested && token == WriteToken
            && (canUseTarget == null ? MayEditTarget : IsEnabled && !AwaitingFirstTarget && canUseTarget());
        try
        {
            IQuickTagTarget target = _session.Target;
            if (!Current() || VerifyBeforeWriteAsync is { } verify && !await verify(token)
                || !Current() || !ReferenceEquals(target, _session.Target)) return false;
            await action();
            completed = true;
        }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, context)) { /* Logged and shown. */ }
        await ReplayDeferredAddAsync();
        return completed;
    }

    // ---- keys ---------------------------------------------------------------------------------------------------------

    internal QuickTagFocus FocusZone() =>
        _input.IsKeyboardFocusWithin ? QuickTagFocus.Field
        : _strip.IsKeyboardFocusWithin ? QuickTagFocus.Suggestions
        : _assigned.IsKeyboardFocusWithin ? QuickTagFocus.Assigned
        : QuickTagFocus.Other;

    internal bool FieldHasComposition => _input.IsKeyboardFocusWithin && _input.IsComposing;

    // Any editor inside the surface, the host's extra content included (the gallery's thread tag field): its composition
    // owns Esc and the command keys, exactly as the main field's does.
    private bool FocusedEditorHasComposition() => FieldHasComposition
        || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused
            && this.IsVisualAncestorOf(focused)
            && focused.GetSelfAndVisualDescendants().OfType<TextPresenter>().Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText));

    internal void PresentLayer(TagKeyLayer layer, bool canSkip)
    {
        bool showedPictureBindings = ShowsPictureBindings;
        _layer = layer;
        _canSkip = canSkip;
        if (showedPictureBindings != ShowsPictureBindings)
        {
            PresentSuggestionLegend();
            ShowLetters(_strip.IsKeyboardFocusWithin);
        }
        PresentLayer();
    }

    private void PresentLayer()
    {
        if (_layerHint == null) return;
        bool picture = _layer == TagKeyLayer.Picture;
        string heading = Texts.T(picture ? "tags.quick.layer.picture" : "tags.quick.layer.writing");
        _layerHeading.Text = heading;
        _layerHeading.IsVisible = picture;
        _layerHint.IsVisible = string.IsNullOrEmpty(_input.Text);
        var actions = new List<string> { heading };
        if (!picture && _suggestionLegend.Text is { } legend) actions.Add(Texts.T("tags.quick.layer.suggestion", legend));
        if (TagKeyScope.RatingRange(QuickTagKeys.BindingsFor(_platform), ShortcutContext, shifted: !picture) is { } rating)
            actions.Add(Texts.T("tags.quick.layer.stars", rating));
        if (_canSkip)
        {
            var bindings = QuickTagKeys.BindingsFor(_platform);
            var gestures = bindings.For(TagKeyScope.Skip)
                .Where(gesture => !bindings.IsYielded(TagKeyScope.Skip, gesture, TagKeyScope.WalkContext))
                .Where(gesture => picture || gesture.Resolve(_platform).KeyModifiers != KeyModifiers.None)
                .Select(gesture => gesture.Display(_platform)).ToArray();
            if (gestures.Length > 0) actions.Add(Texts.T("tags.quick.layer.skip", string.Join(" / ", gestures)));
        }
        if (picture && QuickTagKeys.BoundGesture(QuickTagCommands.FocusField, _platform, TagKeyScope.WalkContext) is { } focus)
            actions.Add(Texts.T("tags.quick.layer.focus", focus));
        _layerActions.Text = string.Join(" · ", actions);
        _layerEscape.Text = Texts.T(picture ? "tags.quick.layer.escapePicture" : "tags.quick.layer.escapeWriting");
        _assignedEmpty.IsVisible = !_layerHint.IsVisible && _assignedChips.Count == 0 && !AwaitingFirstTarget
            && _sidebarSuggestionArea?.IsVisible == true;
    }

    internal bool HostRoutesCommands { get; set; }
    internal bool HasPictureLayer { get; set; }
    internal event Action? LeaveToPictureRequested;

    internal static void KeepFocusOnPointer(Control control) =>
        control.GettingFocus += (_, e) => { if (e.NavigationMethod == NavigationMethod.Pointer) e.TryCancel(); };

    internal bool RouteEscape() => Execute(QuickTagKeys.Route(
        new KeyEventArgs { Key = Key.Escape }, FocusZone(), _input.HasSuggestionList,
        string.IsNullOrEmpty(_input.Text), NavigationEnabled, ShortcutService.Current, commands: false, hasPictureLayer: HasPictureLayer));

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || FocusedEditorHasComposition()) return;
        if (_sidebarDock?.IsKeyboardFocusWithin == true) return;
        QuickTagFocus focus = FocusZone();
        QuickTagKeyRoute route = QuickTagKeys.Route(e, focus, _input.HasSuggestionList,
            string.IsNullOrEmpty(_input.Text), NavigationEnabled, ShortcutService.Current, commands: !HostRoutesCommands, hasPictureLayer: HasPictureLayer);
        if (Execute(route) || focus is QuickTagFocus.Suggestions or QuickTagFocus.Assigned && TagKeyScope.ChipOwnsCharacter(e, _platform))
            e.Handled = true;
    }

    /// <summary>Carries out a routed key; false when the key is not the surface's (it then goes on to the focused control).</summary>
    internal bool Execute(QuickTagKeyRoute route)
    {
        switch (route.Action)
        {
            case QuickTagKeyAction.ToggleSuggestion:
                if (route.Value >= _shown.Count) return route.Value < QuickTagOptions.NumberedSuggestions;
                OpenActions.Start(() => ToggleSuggestionAsync(route.Value), "tags.quick.suggestion.key");
                return true;
            case QuickTagKeyAction.ToggleBadge:
                int badge = Array.IndexOf(Letters.ToArray(), (char?)(char)route.Value);
                if (badge >= 0) OpenActions.Start(() => ToggleSuggestionAsync(badge), "tags.quick.suggestion.key");
                return badge >= 0;
            case QuickTagKeyAction.Move:
            case QuickTagKeyAction.MoveFirst:
            case QuickTagKeyAction.MoveLast:
                return Move(route);
            case QuickTagKeyAction.ToggleFocused:
                if (FocusedSuggestion() is { } suggestion) { OpenActions.Start(() => ToggleSuggestionAsync(suggestion.Index), "tags.quick.suggestion.key"); return true; }
                if (FocusedAssigned() is { } toggled) { OpenActions.Start(() => Guard(() => _session.ToggleAsync(toggled.Tag, WriteToken), "tags.quick.toggle"), "tags.quick.toggle.key"); return true; }
                return false;
            case QuickTagKeyAction.RemoveFocused:
                if (FocusedAssigned() is not { } removed) return false;
                OpenActions.Start(() => RemoveAsync(removed), "tags.quick.remove.key");
                return true;
            case QuickTagKeyAction.FocusField: return FieldFocusTarget.Focus(NavigationMethod.Directional);
            case QuickTagKeyAction.LeaveToPicture: LeaveToPictureRequested?.Invoke(); return true;
            case QuickTagKeyAction.FocusSuggestions:
                return FocusFirst(_suggestionChips.Select(chip => chip.Button));
            case QuickTagKeyAction.FocusAssigned: return FocusFirst(_assignedChips.Select(chip => chip.Button));
            case QuickTagKeyAction.FocusLastAssigned: return FocusFirst(_assignedChips.Select(chip => chip.Button).Reverse());
            case QuickTagKeyAction.Undo:
                if (_extraUndo is { IsNewest: true } newest)
                {
                    if (newest.CanUndo) OpenActions.Start(UndoAsync, "tags.quick.undo.key");
                    return true;
                }
                if (!_session.CanUndo) return _session.UndoSteps.Count > 0 || _session.Busy;
                OpenActions.Start(UndoAsync, "tags.quick.undo.key");
                return true;
            case QuickTagKeyAction.CloseList: _input.Dismiss(); return true;
            case QuickTagKeyAction.ClearField:
                _input.Text = string.Empty;
                _input.Dismiss(); // after the text: the emptied field must not open its list again
                return true;
            case QuickTagKeyAction.Close:
                // The host disposes the surface while handling the request (which clears the handlers): whether there was a host is asked before.
                Action? close = CloseRequested;
                close?.Invoke();
                return close != null;
            case QuickTagKeyAction.Next: return Navigate(QuickTagNavigation.Next);
            case QuickTagKeyAction.Previous: return Navigate(QuickTagNavigation.Previous);
            case QuickTagKeyAction.MarkNext: return Navigate(QuickTagNavigation.MarkNext);
            case QuickTagKeyAction.UnmarkPrevious: return Navigate(QuickTagNavigation.UnmarkPrevious);
            case QuickTagKeyAction.CommitAndNext:
                if (NavigationRequested == null) return false;
                OpenActions.Start(() => AddTypedAsync(thenNext: true), "tags.quick.add.key");
                return true;
            case QuickTagKeyAction.ApplyStamp:
                OpenActions.Start(() => ApplyStampAsync(), "tags.quick.stamp.key");
                return true;
            case QuickTagKeyAction.ThreadSection:
                ThreadSectionRequested?.Invoke();
                return ThreadSectionRequested != null;
            case QuickTagKeyAction.CopyPrevious:
                CopyPreviousRequested?.Invoke();
                return CopyPreviousRequested != null;
            default:
                return false;
        }
    }

    private bool Navigate(QuickTagNavigation navigation)
    {
        if (NavigationRequested == null) return false;
        NavigationRequested(navigation);
        return true;
    }

    private bool Move(QuickTagKeyRoute route)
    {
        Button[] row = FocusZone() switch
        {
            QuickTagFocus.Suggestions => _suggestionChips.Select(chip => chip.Button).ToArray(),
            QuickTagFocus.Assigned => _assignedChips.Select(chip => chip.Button).ToArray(),
            _ => Array.Empty<Button>()
        };
        if (row.Length == 0) return false;
        int at = Array.FindIndex(row, button => button.IsKeyboardFocusWithin);
        int next = route.Action switch
        {
            QuickTagKeyAction.MoveFirst => 0,
            QuickTagKeyAction.MoveLast => row.Length - 1,
            _ => Math.Clamp((at < 0 ? 0 : at) + route.Value, 0, row.Length - 1)
        };
        row[next].Focus(NavigationMethod.Directional);
        return true;
    }

    private static bool FocusFirst(IEnumerable<Button> buttons)
    {
        Button? target = buttons.FirstOrDefault(button => button.IsVisible);
        return target?.Focus(NavigationMethod.Directional) == true;
    }

    private SuggestionChip? FocusedSuggestion() => _suggestionChips.FirstOrDefault(chip => chip.Button.IsKeyboardFocusWithin);
    private AssignedChip? FocusedAssigned() => _assignedChips.FirstOrDefault(chip => chip.Button.IsKeyboardFocusWithin || chip.Remove.IsKeyboardFocusWithin);

    // A selected row is explicit only after keyboard navigation. Auto-highlight is a Tab completion.
    private async void OnInputKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
        if (_input.IsComposing || !_input.IsPreselected && TagSuggestionInput.FieldTakesEnter(_input, e)) return;
        e.Handled = true;
        _input.Dismiss();
        await OpenActions.RunAsync(() => AddTypedAsync(), "tags.quick.add.key");
    }

    private (QuickTagFocus Zone, TagId? Tag, string? Key, int Index) CurrentFocus()
    {
        QuickTagFocus zone = FocusZone();
        if (zone == QuickTagFocus.Suggestions && FocusedSuggestion() is { } suggestion)
            return (zone, suggestion.Suggestion.Id, suggestion.Suggestion.Name.Key, suggestion.Index);
        if (zone == QuickTagFocus.Assigned && FocusedAssigned() is { } assigned)
            return (zone, assigned.Tag, null, _pendingAssignedFocus ?? _assignedChips.IndexOf(assigned));
        return (zone, null, null, -1);
    }

    // After a rebuild the focus stays on the same tag; a toggled-away chip hands it to its neighbour, an empty row to the field.
    private void RestoreFocus(QuickTagFocus zone, TagId? tag, string? key, int index)
    {
        int? pending = _pendingAssignedFocus;
        _pendingAssignedFocus = null;
        if (!_attached || zone is QuickTagFocus.Field or QuickTagFocus.Other) return;
        NavigationMethod method = WorkspaceFocusInput.Current;
        if (zone == QuickTagFocus.Suggestions)
        {
            if (FocusedSuggestion() != null && _suggestionChips.Any(chip => chip.Button.IsKeyboardFocusWithin && chip.Suggestion.Name.Key == key)) return;
            SuggestionChip? same = _suggestionChips.FirstOrDefault(chip => chip.Suggestion.Name.Key == key);
            Button? target = same?.Button ?? (_suggestionChips.Count == 0 ? null : _suggestionChips[Math.Clamp(index, 0, _suggestionChips.Count - 1)].Button);
            ((Control?)target ?? FieldFocusTarget).Focus(method);
            return;
        }
        AssignedChip? kept = pending == null ? _assignedChips.FirstOrDefault(chip => chip.Tag == tag) : null;
        int at = pending ?? index;
        Button? next = kept?.Button ?? (_assignedChips.Count == 0 ? null : _assignedChips[Math.Clamp(at, 0, _assignedChips.Count - 1)].Button);
        // The section remembers removed tags even when the last assignment's row has collapsed.
        (next is { IsEffectivelyVisible: true } ? next : FieldFocusTarget).Focus(method);
    }

    private void OnStripPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsKeyboardFocusWithinProperty) ShowLetters(_strip.IsKeyboardFocusWithin);
    }

    private void PresentSuggestionLegend()
    {
        _suggestionLegend.Text = ShowsPictureBindings ? _pictureBadges.Legend : _writingBadges.Legend;
        // With a row cap fewer chips than numbers can be on screen: the legend names the numbers that have a chip ("Alt+1–6").
        if (MaximumSuggestionRows > 0 && _stripMeasured && _shown.Count < QuickTagOptions.NumberedSuggestions)
        {
            ShortcutGesture?[] gestures = ShowsPictureBindings ? _pictureLegendGestures : _writingLegendGestures;
            _suggestionLegend.Text = _shown.Count == 0 ? null : QuickTagBadges.Legend(gestures.Take(_shown.Count).ToArray(), _platform).Legend;
        }
        _suggestionLegend.IsVisible = _suggestionLegend.Text != null;
    }

    private string? SuggestionBadge(int index, bool picture)
    {
        var badges = picture ? _pictureBadges.PerChip : _writingBadges.PerChip;
        return index < badges.Length ? badges[index] : null;
    }

    private void ShowLetters(bool visible)
    {
        foreach (SuggestionChip chip in _suggestionChips)
        {
            if (chip.LetterBadge != null) chip.LetterBadge.IsVisible = visible;
            if (chip.ShortcutBadge != null)
            {
                string? badge = SuggestionBadge(chip.Index, ShowsPictureBindings);
                chip.ShortcutBadge.Text = badge;
                chip.ShortcutBadge.IsVisible = !visible && badge != null;
                chip.ShortcutBadge.SetChord(_previewChord != KeyModifiers.None && chip.PreviewModifiers.HasFlag(_previewChord));
            }
        }
    }

    private void SetChordPreview(KeyModifiers modifiers)
    {
        if (_previewChord == modifiers) return;
        _previewChord = modifiers;
        ShowLetters(_strip.IsKeyboardFocusWithin);
    }

    internal Func<bool>? PictureOwnsChordPreview { get; set; }
    internal void ClearChordPreview() => SetChordPreview(KeyModifiers.None);
    private void OnChordDown(object? sender, KeyEventArgs e) => ObserveChordKey(e);

    internal void ObserveChordKey(KeyEventArgs e)
    {
        bool galleryFocused = PictureOwnsChordPreview?.Invoke() == true;
        KeyModifiers modifier = e.Key switch
        {
            Key.LeftCtrl or Key.RightCtrl when _platform == ShortcutPlatform.MacOS => KeyModifiers.Control,
            Key.LeftAlt or Key.RightAlt when _platform != ShortcutPlatform.MacOS
                || HasPictureLayer && _layer == TagKeyLayer.Picture => KeyModifiers.Alt,
            _ => KeyModifiers.None
        };
        SetChordPreview(IsEffectivelyVisible && (IsKeyboardFocusWithin || galleryFocused)
            && !ShortcutService.IsCapturing && (e.KeyModifiers == KeyModifiers.None || e.KeyModifiers == modifier)
            ? modifier : KeyModifiers.None);
    }

    private void OnChordUp(object? sender, KeyEventArgs e) => ClearChordPreview();
    private void OnChordDeactivated(object? sender, EventArgs e) => ClearChordPreview();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsKeyboardFocusWithinProperty && !IsKeyboardFocusWithin) ClearChordPreview();
    }

    // ---- lifetime -----------------------------------------------------------------------------------------------------

    private void OnInputPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // Popup rows route through the input as logical children, but are not part of its editor's visual tree.
        // Refocusing the input during their captured press/release closes the popup on LostFocus, cancels the
        // candidate gesture and lets the adapter accept the old search text (the exact "New tag" row) instead.
        if (!_input.IsEffectivelyEnabled || e.Pointer.Type != PointerType.Mouse
            || e.GetCurrentPoint(_input).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed
            || e.Source is not Visual source || (source != _input && !_input.IsVisualAncestorOf(source))) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed && _input.IsEffectivelyEnabled && !_input.IsKeyboardFocusWithin) _input.Focus();
        }, DispatcherPriority.Input);
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_disposed || _attached) return;
        _attached = true;
        _session.Updated += OnSessionUpdated;
        Texts.Changed += OnLanguageChanged;
        ShortcutService.Changed += OnShortcutsChanged;
        _chordWindow = TopLevel.GetTopLevel(this) as Window;
        if (_chordWindow is { } window)
        {
            window.AddHandler(KeyDownEvent, OnChordDown, RoutingStrategies.Tunnel, handledEventsToo: true);
            window.AddHandler(KeyUpEvent, OnChordUp, RoutingStrategies.Tunnel, handledEventsToo: true);
            window.Deactivated += OnChordDeactivated;
        }
        Localize();
        ApplyFooterMode();
        UpdateSidebarDockTheme();
        Refresh();
        if (!FocusOnAttach) return;
        var focus = TopLevel.GetTopLevel(this)?.FocusManager;
        var previousFocus = focus?.GetFocusedElement();
        Dispatcher.UIThread.Post(() =>
        {
            if (!FocusOnAttach || !_attached || _disposed) return;
            FocusOnAttach = false;
            // Opening the field yields to a control the user focused while the surface was attaching.
            // Later layout transfers restore the existing focus through the gallery host.
            if (focus?.GetFocusedElement() is not { } current || ReferenceEquals(current, previousFocus))
                _input.Focus();
        }, DispatcherPriority.Input);
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (!_attached) return;
        _attached = false;
        _session.Updated -= OnSessionUpdated;
        Texts.Changed -= OnLanguageChanged;
        ShortcutService.Changed -= OnShortcutsChanged;
        if (_chordWindow is { } window)
        {
            window.RemoveHandler(KeyDownEvent, OnChordDown);
            window.RemoveHandler(KeyUpEvent, OnChordUp);
            window.Deactivated -= OnChordDeactivated;
        }
        _chordWindow = null;
        ClearChordPreview();
        _input.Dismiss();
    }

    public void Dispose()
    {
        if (_disposed) return;
        OnDetached(this, null!);
        _disposed = true;
        if (_extraUndo != null) { _extraUndo.Changed -= OnSessionUpdated; _extraUndo = null; }
        _input.Dispose();
        _sourceTags.End();
        _close.Click -= OnClose; _markedClear.Click -= OnMarkedClear; _undo.Click -= OnUndo; _stamp.Click -= OnStamp; _advanced.Click -= OnAdvanced; _more.Click -= OnMore;
        foreach (SuggestionChip chip in _suggestionChips) chip.Button.Click -= OnSuggestionClick;
        foreach (AssignedChip chip in _assignedChips) { chip.Button.Click -= OnAssignedClick; chip.Remove.Click -= OnRemoveClick; }
        _strip.PropertyChanged -= OnStripPropertyChanged;
        _flow.SizeChanged -= OnStripHostSizeChanged;
        _stripHost.SizeChanged -= OnSuggestionWidthChanged;
        if (_fitTimer != null) { _fitTimer.Stop(); _fitTimer = null; }
        _input.RemoveHandler(KeyDownEvent, OnInputKey);
        RemoveHandler(KeyDownEvent, OnKey);
        SizeChanged -= OnSizeChanged;
        AttachedToVisualTree -= OnAttached;
        DetachedFromVisualTree -= OnDetached;
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        CloseRequested = null; AdvancedRequested = null; NavigationRequested = null; ThreadSectionRequested = null; CopyPreviousRequested = null; MarksClearRequested = null; StampApplied = null;
    }

    // ---- chips --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A 28 dip tag pill in a transparent 36 dip hit zone: a tap beside the pill still reaches it. The 4 dip above and below also make the
    /// row gap of the strip 8 dip, the same as the column gap (<see cref="StripItemSpacing"/>); the fit measures the zone, so both flow through it.
    /// </summary>
    private static Control HitZone(Button chip)
    {
        Border zone = new() { Background = Brushes.Transparent, Padding = new Thickness(0, 4), Child = chip };
        AutomationProperties.SetAccessibilityView(zone, AccessibilityView.Raw);
        zone.Tapped += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, zone) || !chip.IsEffectivelyEnabled) return;
            e.Handled = true;
            chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        return zone;
    }

    private sealed class ShortcutKeyBadge : Border
    {
        protected override Type StyleKeyOverride => typeof(Border);
        internal string? Text
        {
            set
            {
                ((TextBlock)Child!).Text = value;
                Classes.Set("shortcut-digit", value is { Length: 1 } && char.IsDigit(value[0]));
            }
        }
        internal void SetChord(bool active) => PseudoClasses.Set(":chord", active);
    }

    private static ShortcutKeyBadge KeyBadge(string text)
    {
        TextBlock label = new() { Text = text, Classes = { WorkspaceChips.Label } };
        ShortcutKeyBadge badge = new() { Child = label, Text = text, Classes = { WorkspaceChips.Chip, WorkspaceChips.Badge, "chip-key" }, IsHitTestVisible = false };
        AutomationProperties.SetAccessibilityView(badge, AccessibilityView.Raw);
        return badge;
    }

    /// <summary>
    /// The mark of a stamp chip (the ⌁ of the plan, drawn as a path so it needs no font glyph): a small pulse line in the key badge
    /// shape. The shape marks the chip, the word "Stamp" is in its tooltip and accessible name, so colour is only an addition.
    /// </summary>
    internal static Border StampBadge()
    {
        Path pulse = new()
        {
            Width = 12, Height = 12, Stretch = Stretch.None, IsHitTestVisible = false, StrokeThickness = 1.5,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center,
            [!Shape.StrokeProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.OnAccent")
        };
        pulse.AttachedToVisualTree += (_, _) => pulse.Data ??= Geometry.Parse("M1,6 L3.5,6 L5,2 L7,10 L8.5,6 L11,6");
        Border badge = new() { Child = pulse, Name = "StampBadge", Classes = { WorkspaceChips.Chip, WorkspaceChips.Badge, "chip-key" }, IsHitTestVisible = false };
        AutomationProperties.SetAccessibilityView(badge, AccessibilityView.Raw);
        return badge;
    }

    private static TextBlock ChipLabel(string name) => new()
    {
        Text = name, MaxWidth = 200, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center, Classes = { WorkspaceChips.Label }
    };

    private sealed class SuggestionChip
    {
        internal required Button Button { get; init; }
        internal required QuickTagSuggestion Suggestion { get; init; }
        internal required int Index { get; init; }
        internal Border? LetterBadge { get; init; }
        internal ShortcutKeyBadge? ShortcutBadge { get; init; }
        internal KeyModifiers PreviewModifiers { get; init; }

        internal static SuggestionChip Create(string name, QuickTagSuggestion suggestion, int index, char? letter,
            string? badge, IReadOnlyList<ShortcutGesture> gestures, ShortcutPlatform platform, bool pictureOnlyOption)
        {
            string display = suggestion.Name.Display;
            StackPanel content = new() { Orientation = Orientation.Horizontal, Classes = { WorkspaceChips.TagPillContent } };
            ShortcutKeyBadge? shortcutBadge = badge == null ? null : KeyBadge(badge);
            bool keyed = shortcutBadge != null;
            if (shortcutBadge != null) content.Children.Add(shortcutBadge);
            Border? letterBadge = null;
            if (letter is { } key)
            {
                letterBadge = KeyBadge(key.ToString());
                letterBadge.IsVisible = false;
                content.Children.Add(letterBadge);
                keyed = true;
            }
            if (suggestion.Reason == QuickTagReason.Stamp) { content.Children.Add(StampBadge()); keyed = true; }
            content.Children.Add(ChipLabel(display));
            Button button = new() { Name = name, Focusable = true };
            AutomationProperties.SetAutomationId(button, name);
            if (suggestion.CreatesTag)
            {
                // A provider tag or a new name: the dashed source chip (I8), never mistaken for an own tag.
                ChipOutline outline = new() { Child = content, Classes = { WorkspaceChips.Chip, WorkspaceChips.Source, WorkspaceChips.CategoryClass(SourceCategory.General), WorkspaceChips.TagPill } };
                if (keyed) outline.Classes.Add("chip-keyed");
                button.Content = outline;
                button.Classes.Add(WorkspaceChips.SourceButton);
            }
            else
            {
                button.Content = content;
                WorkspaceChips.MarkOffered(button);
                WorkspaceChips.MarkTagPill(button);
                if (keyed) button.Classes.Add("chip-keyed");
            }
            string? shortcut = gestures.Count == 0 ? null : string.Join(" / ", gestures.Select(gesture => gesture.Display(platform)));
            Describe(button, suggestion, shortcut, pictureOnlyOption);
            if (shortcut != null) AutomationProperties.SetAcceleratorKey(button, shortcut);
            return new SuggestionChip { Button = button, Suggestion = suggestion, Index = index, LetterBadge = letterBadge,
                ShortcutBadge = shortcutBadge, PreviewModifiers = gestures.Select(gesture => gesture.Resolve(platform).KeyModifiers)
                    .Where(modifiers => modifiers is KeyModifiers.Alt or KeyModifiers.Control)
                    .Aggregate(KeyModifiers.None, (all, modifier) => all | modifier) };
        }

        private static void Describe(Button button, QuickTagSuggestion suggestion, string? shortcut, bool pictureOnlyOption)
        {
            string reason = QuickTagReasons.Text(suggestion.Reason, suggestion.Detail);
            string display = suggestion.Name.Display;
            string tip = shortcut != null
                ? Texts.T("tags.quick.suggestion.tipShortcut", display, reason, shortcut)
                : Texts.T("tags.quick.suggestion.tip", display, reason);
            if (pictureOnlyOption) tip += "\n" + Texts.T("tags.quick.help.macOption");
            ToolTip.SetTip(button, tip);
            AutomationProperties.SetHelpText(button, tip);
        }
    }

    /// <summary>Names a suggestion chip for assistive technology: name, position, reason, uses and what Enter does.</summary>
    internal static string AccessibleName(QuickTagSuggestion suggestion, int index, int count)
    {
        string reason = QuickTagReasons.Text(suggestion.Reason, suggestion.Detail);
        return suggestion.CreatesTag
            ? Texts.T("tags.quick.suggestion.nameCreate", suggestion.Name.Display, index + 1, count, reason)
            : Texts.T("tags.quick.suggestion.name", suggestion.Name.Display, index + 1, count, reason, suggestion.Uses);
    }

    /// <summary>Names an assigned chip: on this file, or on all / some of a selection, with what Delete and Space do.</summary>
    internal static string AccessibleName(QuickTagAssignment assignment, bool selection) =>
        !selection ? Texts.T("tags.quick.chip.on", assignment.Tag.Name.Display)
        : assignment.State == TagToggleState.All ? Texts.T("tags.quick.chip.all", assignment.Tag.Name.Display, assignment.Total)
        : Texts.T("tags.quick.chip.some", assignment.Tag.Name.Display, assignment.Carriers, assignment.Total);

    private sealed class AssignedChip
    {
        // The dash of a pill that is on some of a selection (a 12 dip wide line through the middle of the 12 dip glyph box).
        private const string DashGeometry = "M1.5,6 L10.5,6";
        /// <summary>The chip half of an assigned pill (left corners rounded, no right edge) and its remove half (right corners rounded, no left edge); WorkspaceStyles.axaml.</summary>
        internal const string JoinedClass = "tag-pill-joined", RemoveClass = "tag-pill-remove";
        internal required Control Host { get; init; }
        internal required Button Button { get; init; }
        internal required Button Remove { get; init; }
        internal required TagId Tag { get; init; }
        internal required TagToggleState State { get; init; }

        internal static AssignedChip Create(string name, QuickTagAssignment assignment, bool selection, bool mediaSection = false)
        {
            string display = assignment.Tag.Name.Display;
            StackPanel content = new() { Orientation = Orientation.Horizontal, Classes = { WorkspaceChips.TagPillContent } };
            // On all (or on the one file): no mark; the accent tint, the "On this media file" section and the joined cross say it. On some: a dash.
            if (!mediaSection && StateGlyph(assignment.State) is { } glyph) content.Children.Add(glyph);
            TextBlock caption = ChipLabel(display);
            if (mediaSection && assignment.State == TagToggleState.None)
                caption.TextDecorations = TextDecorations.Strikethrough;
            content.Children.Add(caption);
            Button chip = new() { Name = name, Content = content };
            AutomationProperties.SetAutomationId(chip, name);
            // All: the accent-tinted pill; some: the quiet pill with an accent edge and a dash (Tom, 16.11.2026: the check on assigned chips is dropped).
            if (assignment.State == TagToggleState.All) WorkspaceChips.MarkTagPill(WorkspaceChips.MarkOwn(chip), WorkspaceChips.TagPillAssigned);
            else WorkspaceChips.MarkTagPill(WorkspaceChips.MarkOffered(chip), WorkspaceChips.TagPillPartial);
            if (mediaSection)
            {
                string hint = assignment.State == TagToggleState.None ? Texts.T("tags.quick.undo") : Texts.T("tags.quick.chip.remove", display);
                AutomationProperties.SetName(chip, display + " · " + hint);
                ToolTip.SetTip(chip, hint);
                return new AssignedChip { Host = chip, Button = chip, Remove = new Button(), Tag = assignment.Tag.Id, State = assignment.State };
            }
            // One pill with two hit halves: the chip is the rounded start of it, the remove half (below) its rounded end; no gap between them.
            chip.Classes.Add(JoinedClass);
            string accessible = AccessibleName(assignment, selection);
            AutomationProperties.SetName(chip, accessible);
            ToolTip.SetTip(chip, accessible);
            Button remove = new() { Name = name + "Remove" };
            AutomationProperties.SetAutomationId(remove, remove.Name);
            string removeName = Texts.T(selection ? "tags.quick.chip.removeAll" : "tags.quick.chip.remove", display);
            remove.Content = WorkspaceIcons.Create(WorkspaceIcons.CloseSmall);
            remove.Classes.Add(WorkspaceIcons.SquareClass);
            // The end of the pill is 28 dip wide and stretches to the label's height.
            remove.Classes.Add(RemoveClass);
            remove.Classes.Add(assignment.State == TagToggleState.All ? WorkspaceChips.TagPillAssigned : WorkspaceChips.TagPillPartial);
            // Delete on the chip removes the tag as well (its name says so), so the Tab order has one stop per tag; the cross stays clickable and named.
            remove.IsTabStop = false;
            AutomationProperties.SetName(remove, removeName);
            ToolTip.SetTip(remove, removeName);
            Grid host = WorkspaceChips.JoinTagPill(chip, remove);
            return new AssignedChip { Host = host, Button = chip, Remove = remove, Tag = assignment.Tag.Id, State = assignment.State };
        }

        // State is never colour alone: "on all" is the accent-tinted pill without a mark, "on some" is the quiet pill with an accent edge and a dash, so the
        // two stay told apart by form as well. The dash is drawn (stroke 2, the icon weight), never a text character.
        private static Control? StateGlyph(TagToggleState state)
        {
            if (state == TagToggleState.All) return null;
            Path dash = new() { Width = 12, Height = 12, Stretch = Stretch.None, IsHitTestVisible = false, StrokeThickness = 2,
                StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center };
            dash.Bind(Shape.StrokeProperty, dash.GetObservable(TextElement.ForegroundProperty));
            dash.AttachedToVisualTree += (_, _) => dash.Data ??= Geometry.Parse(DashGeometry);
            AutomationProperties.SetAccessibilityView(dash, AccessibilityView.Raw);
            return dash;
        }
    }

    private enum SourceCategory { General }
}

/// <summary>
/// r98: the inline tag field's top row. The field fills the left, the trailing control (♡ · rating · label) stands right-aligned on the field's
/// centre line. When the field would get less than <see cref="MinimumFieldWidth"/>, the trailing control takes its own row above the field.
/// The tab order stays field first, then the trailing controls (the order of the children).
/// </summary>
internal sealed class QuickTagFieldRow : Panel
{
    internal const double MinimumFieldWidth = 280;
    private readonly Control _field;
    private readonly IdentitySuggestionBox _input;
    private Control? _trailing;

    internal QuickTagFieldRow(Control field, IdentitySuggestionBox input)
    {
        _field = field;
        _input = input;
        Children.Add(field);
    }

    internal Control? Trailing => _trailing;
    internal double FieldMinimum { get; set; } = MinimumFieldWidth;

    /// <summary>True while the trailing control stands above the field (too little width for one row).</summary>
    internal bool Stacked { get; private set; }

    internal void SetTrailing(Control? trailing)
    {
        if (ReferenceEquals(_trailing, trailing)) return;
        if (_trailing != null) Children.Remove(_trailing);
        _trailing = trailing;
        if (trailing != null)
        {
            (trailing.Parent as Panel)?.Children.Remove(trailing);
            Children.Add(trailing);
        }
        InvalidateMeasure();
    }

    private static double Gap => WorkspaceMetrics.Space8;

    private double InputLineHeight => _input.Editor()?.DesiredSize.Height ?? WorkspaceMetrics.InputHeight;

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = availableSize.Width;
        if (_trailing is not { IsVisible: true } trailing)
        {
            Stacked = false;
            _field.Measure(availableSize);
            return _field.DesiredSize;
        }
        trailing.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        Size tail = trailing.DesiredSize;
        Stacked = double.IsFinite(width) && width - tail.Width - Gap < FieldMinimum;
        if (Stacked)
        {
            _field.Measure(new Size(width, double.PositiveInfinity));
            return new Size(Math.Min(width, Math.Max(tail.Width, _field.DesiredSize.Width)), tail.Height + WorkspaceMetrics.Space8 + _field.DesiredSize.Height);
        }
        double fieldWidth = double.IsFinite(width) ? Math.Max(0, width - tail.Width - Gap) : double.PositiveInfinity;
        _field.Measure(new Size(fieldWidth, double.PositiveInfinity));
        return new Size(double.IsFinite(width) ? width : _field.DesiredSize.Width + Gap + tail.Width,
            Math.Max(_field.DesiredSize.Height + Math.Max(0, (tail.Height - InputLineHeight) / 2), tail.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_trailing is not { IsVisible: true } trailing)
        {
            _field.Arrange(new Rect(0, 0, finalSize.Width, _field.DesiredSize.Height));
            return finalSize;
        }
        Size tail = trailing.DesiredSize;
        if (Stacked)
        {
            trailing.Arrange(new Rect(0, 0, Math.Min(tail.Width, finalSize.Width), tail.Height));
            double top = tail.Height + WorkspaceMetrics.Space8;
            _field.Arrange(new Rect(0, top, finalSize.Width, _field.DesiredSize.Height));
            return finalSize;
        }
        double fieldWidth = Math.Max(0, finalSize.Width - tail.Width - Gap);
        // Align with the editor's first line even while its suggestions or selection actions are visible.
        double delta = (InputLineHeight - tail.Height) / 2;
        _field.Arrange(new Rect(0, Math.Max(0, -delta), fieldWidth, _field.DesiredSize.Height));
        trailing.Arrange(new Rect(finalSize.Width - tail.Width, Math.Max(0, delta), tail.Width, tail.Height));
        return finalSize;
    }
}
