using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Avalonia.Media;
using MeowChan.Desktop.Localization;
using Ursa.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// C1: one chip language for tags, filter values and badges. The look lives in WorkspaceStyles.axaml (<c>chip*</c> classes and the
/// <c>Workspace.Chip*</c> tokens); this class only names the classes and builds the two purely visual chips (source tag, badge).
/// Own tags are filled, source tags (Danbooru) dashed with a category mark, so both are told apart without colour.
/// Adding classes changes no behaviour: focus, keyboard activation and automation names stay with each caller.
/// </summary>
internal static class WorkspaceChips
{
    internal const string Chip = "chip";
    /// <summary>An own tag (filled).</summary>
    internal const string Own = "chip-own";
    /// <summary>An own tag that is offered but unassigned, such as a suggestion in the tag bar.</summary>
    internal const string Available = "chip-available";
    /// <summary>An own tag that comes from the thread, not from the file; the chip shows a small thread mark besides.</summary>
    internal const string Thread = "chip-thread";
    /// <summary>A provider tag with a dashed outline and category mark.</summary>
    internal const string Source = "chip-source";
    /// <summary>An applied or drafted filter value; removable.</summary>
    internal const string Filter = "chip-filter";
    /// <summary>An excluded value in a filter or search draft, with a thicker error-coloured outline.</summary>
    internal const string Exclude = "chip-exclude";
    /// <summary>The small size for tiles and cards.</summary>
    internal const string Compact = "chip-compact";
    /// <summary>A static fact (provider, rating, version); not interactive.</summary>
    internal const string Badge = "chip-badge";
    /// <summary>
    /// The explicit mark of a control that wears a chip, link or button look on purpose but does nothing when clicked (a decorative chip). The
    /// headless guard of the dead-affordance audit (DeadAffordanceGuardTests) accepts nothing that looks clickable unless it acts, or is a
    /// <see cref="Badge"/>, or carries this mark.
    /// </summary>
    internal const string ReadOnly = "read-only";
    /// <summary>A selectable list item whose content is a chip: the chip itself shows the selection.</summary>
    internal const string Item = "chip-item";
    internal const string CategoryMark = "chip-category-mark";
    internal const string Label = "chip-label";
    internal const string ThreadMark = "chip-thread-mark";
    /// <summary>
    /// F05: the one height of every item in a filter chip row (chips, "+ Filter", "Reset filters"), in dip. A layout measure like the other
    /// sizes of this class, no setting. Wide enough for the 13 dip label with the 2 dip exclusion edge, so no item grows beyond its neighbours.
    /// </summary>
    internal const double RowHeight = WorkspaceMetrics.FilterChipHeight;

    /// <summary>
    /// F05: gives an item of a filter chip row the common height, the common vertical inset (none: the height centres the content) and a
    /// vertically centred label, so the chips, "+ Filter" button and "Reset filters" link stand level.
    /// </summary>
    internal static T MarkRowItem<T>(T control) where T : Control
    {
        control.Height = RowHeight;
        control.MinHeight = 0;
        control.VerticalAlignment = VerticalAlignment.Center;
        if (control is TemplatedControl templated) templated.Padding = new Thickness(8, 0); // Workspace.Inset.Chip's 8 dip sides
        if (control is ContentControl content) content.VerticalContentAlignment = VerticalAlignment.Center;
        return control;
    }
    /// <summary>
    /// The tag pill (UX review 15.11.): the 28 dip full pill of the tag panel, the reader tag bar and the tiles (the compact tile form keeps its size),
    /// added to a chip button or a source-tag outline. Rest is a quiet filled pill, hover and pressed follow the toolbar buttons.
    /// </summary>
    internal const string TagPill = "tag-pill";
    /// <summary>A tag pill that is assigned (accent tint, accent edge, no check mark); the section it sits in and the label's tooltip state it too.</summary>
    internal const string TagPillAssigned = "tag-pill-assigned";
    /// <summary>A tag pill that is on some of a selection (quiet fill, accent edge, a dash).</summary>
    internal const string TagPillPartial = "tag-pill-partial";
    /// <summary>The content row of a tag pill (glyph or key hint, label); its gap is the Workspace.Space.TagKey token.</summary>
    internal const string TagPillContent = "tag-pill-content";
    /// <summary>A button whose content is a source-tag chip (I8: the chip is the action, e.g. "add to search").</summary>
    internal const string SourceButton = "chip-source-button";

    /// <summary>Keeps the two halves of an assigned tag flush at their shared edge and at the same height.</summary>
    internal static Grid JoinTagPill(Button chip, Button remove)
    {
        chip.Margin = remove.Margin = default;
        chip.HorizontalAlignment = HorizontalAlignment.Right;
        remove.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(remove, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto"), Children = { chip, remove } };
    }

    /// <summary>The provider tag categories with their own mark colour; anything else is shown as general.</summary>
    internal static readonly string[] Categories = { "artist", "copyright", "character", "meta", "general" };

    /// <summary>
    /// The content of a chip that removes itself when pressed: the name (a TextBlock, so underscores stay literal) and a small drawn
    /// cross, not a "✕" in the text. The chip's tooltip and accessible name say what pressing it does.
    /// </summary>
    internal static StackPanel RemovableContent(string name)
    {
        TextBlock label = new() { Text = name, VerticalAlignment = VerticalAlignment.Center };
        Control cross = WorkspaceIcons.Create(WorkspaceIcons.CloseSmall);
        cross.VerticalAlignment = VerticalAlignment.Center; // F05: the cross sits on the label's centre line, not at the top of the row
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center,
            Children = { label, cross } };
    }

    /// <summary>The name a chip built by <see cref="RemovableContent"/> shows (without the cross), or null for other content.</summary>
    internal static string? RemovableName(object? content) =>
        (content as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault()?.Text;

    /// <summary>Marks a chip-looking control as decorative on purpose (see <see cref="ReadOnly"/>).</summary>
    internal static T MarkReadOnly<T>(T control) where T : Control => Add(control, ReadOnly);
    internal static T MarkOwn<T>(T control, bool compact = false) where T : Control => Add(control, Chip, Own, compact ? Compact : null);
    internal static T MarkOffered<T>(T control) where T : Control => Add(control, Chip, Available);
    /// <summary>Gives a chip button (or a source-tag outline) the tag pill look; <paramref name="state"/> is <see cref="TagPillAssigned"/>, <see cref="TagPillPartial"/> or null.</summary>
    internal static T MarkTagPill<T>(T control, string? state = null) where T : Control => Add(control, TagPill, state);
    internal static T MarkFilter<T>(T control, bool exclude = false) where T : Control => Add(control, Chip, Filter, exclude ? Exclude : null);

    /// <summary>The class of a provider category, e.g. "chip-source-artist"; unknown categories use the general mark.</summary>
    internal static string CategoryClass<TCategory>(TCategory category) where TCategory : struct, Enum
    {
        string name = category.ToString().ToLowerInvariant();
        return "chip-source-" + (Array.IndexOf(Categories, name) >= 0 ? name : "general");
    }

    /// <summary>
    /// A provider tag: dashed outline, a 3-px category mark (colour is an addition, the category is also named by the caller)
    /// and the provider's exact spelling. Not focusable; a list item or card around it owns input.
    /// </summary>
    internal static ChipOutline CreateSourceTag<TCategory>(string name, TCategory category, bool compact, bool wrap = false) where TCategory : struct, Enum
    {
        Border mark = new() { Classes = { CategoryMark }, VerticalAlignment = VerticalAlignment.Stretch, IsHitTestVisible = false };
        AutomationProperties.SetAccessibilityView(mark, AccessibilityView.Raw);
        TextBlock label = new() { Text = name, Classes = { Label }, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (wrap)
        {
            label.TextWrapping = TextWrapping.Wrap;
            label.TextTrimming = TextTrimming.None;
            label.MaxLines = 0;
        }
        DockPanel content = new() { Children = { mark, label } };
        DockPanel.SetDock(mark, Dock.Left);
        ChipOutline chip = new() { Child = content, Classes = { Chip, Source, CategoryClass(category) }, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        if (compact) chip.Classes.Add(Compact);
        return chip;
    }

    // ---- rule 2.7 status tones (polish plan 04.12.2026) ---------------------------------------------------------------

    /// <summary>A plain fact (type, version): raised surface, no accent.</summary>
    internal const string ToneNeutral = "chip-neutral";
    /// <summary>A property such as "Experimental", "Preview" or "Beta": neutral like <see cref="ToneNeutral"/>, never a warning colour.</summary>
    internal const string ToneExperimental = "chip-experimental";
    /// <summary>Restricted or about to run out (paused, cooldown, little space left).</summary>
    internal const string ToneWarning = "chip-warning";
    /// <summary>An error or a state that needs the user ("Needs attention", failed).</summary>
    internal const string ToneAttention = "chip-attention";
    /// <summary>Done or already there (saved, already in the library).</summary>
    internal const string ToneSuccess = "chip-success";

    private static readonly string[] ToneClasses = { ToneNeutral, ToneExperimental, ToneWarning, ToneAttention, ToneSuccess };

    /// <summary>The style classes of <paramref name="tone"/>; an experimental chip is a neutral chip with its own mark.</summary>
    internal static IReadOnlyList<string> ToneClassesOf(ChipTone tone) => tone switch
    {
        ChipTone.Neutral => new[] { ToneNeutral },
        ChipTone.Experimental => new[] { ToneNeutral, ToneExperimental },
        ChipTone.Warning => new[] { ToneWarning },
        ChipTone.Attention => new[] { ToneAttention },
        ChipTone.Success => new[] { ToneSuccess },
        _ => throw new ArgumentOutOfRangeException(nameof(tone), tone, null)
    };

    /// <summary>
    /// Gives a badge chip exactly one status tone (rule 2.7): every other tone class goes, so a chip that changes from "Needs attention" to
    /// "Experimental" never keeps the error or warning colour. Colour is only an addition: the caller's label names the state.
    /// </summary>
    internal static T SetTone<T>(T control, ChipTone tone) where T : StyledElement
    {
        ArgumentNullException.ThrowIfNull(control);
        IReadOnlyList<string> wanted = ToneClassesOf(tone);
        foreach (string name in ToneClasses) control.Classes.Set(name, wanted.Contains(name));
        return control;
    }

    /// <summary>The tone a chip shows now, read back from its classes (tests and smokes); the strongest tone wins.</summary>
    internal static ChipTone? ToneOf(StyledElement control)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (control.Classes.Contains(ToneAttention)) return ChipTone.Attention;
        if (control.Classes.Contains(ToneWarning)) return ChipTone.Warning;
        if (control.Classes.Contains(ToneSuccess)) return ChipTone.Success;
        if (control.Classes.Contains(ToneExperimental)) return ChipTone.Experimental;
        return control.Classes.Contains(ToneNeutral) ? ChipTone.Neutral : null;
    }

    /// <summary>A static badge (provider, rating, stored version): filled with the accent surface, outlined like a chip.</summary>
    internal static Border CreateBadge(string name, string text, bool compact = false)
    {
        TextBlock label = new() { Text = text, Classes = { Label }, TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap };
        Border badge = new() { Name = name, Child = label, Classes = { Chip, Badge } };
        if (compact) badge.Classes.Add(Compact);
        AutomationProperties.SetName(badge, text);
        return badge;
    }

    /// <summary>
    /// The small house mark of a thread tag on a tile chip (R7): a shape, so it does not depend on a font glyph. The geometry is made
    /// once the mark is shown, because building it needs the platform's render interface.
    /// </summary>
    internal static Avalonia.Controls.Shapes.Path CreateThreadMark()
    {
        Avalonia.Controls.Shapes.Path mark = new() { Classes = { ThreadMark }, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        AutomationProperties.SetAccessibilityView(mark, AccessibilityView.Raw);
        mark.AttachedToVisualTree += (_, _) => mark.Data ??= WorkspaceIcons.SharedGeometry("M1,6 L6,1 L11,6 M2.5,4.8 L2.5,11 L9.5,11 L9.5,4.8");
        return mark;
    }

    // ---- I7 tile corners -------------------------------------------------------------------------------------------
    internal const string Corner = "tile-corner";
    internal const string FavoriteToggleClass = "tile-favorite";
    internal const string MarkMissing = "M6,1 A5,5 0 1 1 5.99,1 Z M2.5,2.5 L9.5,9.5";
    internal const string MarkUntagged = "M1,1 L6,1 L11,6 L6,11 L1,6 Z M3.6,3.6 L3.7,3.7 M1,11 L11,1";
    internal const string MarkWithdrawn = "M1,1 L11,11 M11,1 L1,11";

    /// <summary>A compact badge for a fixed corner of a preview (type, provider). Static; its text is also in the tile's name.</summary>
    internal static Border CreateCornerBadge(string name, HorizontalAlignment horizontal, VerticalAlignment vertical)
    {
        Border badge = CreateBadge(name, string.Empty, compact: true);
        badge.Classes.Add(Corner);
        badge.HorizontalAlignment = horizontal; badge.VerticalAlignment = vertical;
        badge.IsVisible = false; badge.IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(badge, AccessibilityView.Raw);
        return badge;
    }

    /// <summary>
    /// A glyph badge for a corner ("not saved", "no media tags", "withdrawn"): a shape, not a font glyph, with its meaning in the
    /// tooltip. Hit-testable for the tooltip, never focusable; the tile's own name carries the same text.
    /// </summary>
    internal static Border CreateCornerMark(string name, HorizontalAlignment horizontal, VerticalAlignment vertical)
    {
        Avalonia.Controls.Shapes.Path glyph = new() { Classes = { "tile-mark-glyph" }, Stretch = Stretch.Uniform, IsHitTestVisible = false };
        glyph.AttachedToVisualTree += (_, _) => ApplyMark(glyph);
        Border mark = new() { Name = name, Child = glyph, Classes = { Chip, Badge, Compact, Corner, "tile-mark" }, IsVisible = false,
            HorizontalAlignment = horizontal, VerticalAlignment = vertical };
        AutomationProperties.SetAccessibilityView(mark, AccessibilityView.Raw);
        return mark;
    }

    /// <summary>Shows the corner mark with this geometry and tooltip, or hides it when <paramref name="geometry"/> is null.</summary>
    internal static void SetCornerMark(Border mark, string? geometry, string? tip)
    {
        mark.IsVisible = geometry != null;
        mark.Tag = geometry;
        ToolTip.SetTip(mark, geometry == null ? null : tip);
        if (mark.Child is Avalonia.Controls.Shapes.Path glyph) ApplyMark(glyph);
    }

    private static void ApplyMark(Avalonia.Controls.Shapes.Path glyph)
    {
        if (!glyph.IsAttachedToVisualTree() || glyph.Parent is not Border { Tag: string geometry }) return;
        if (!Equals(glyph.Tag, geometry)) { glyph.Data = WorkspaceIcons.SharedGeometry(geometry); glyph.Tag = geometry; }
    }

    /// <summary>
    /// The Media tile's favourite toggle, with an outline or filled heart on a solid disc. The tile names it and handles Click.
    /// </summary>
    internal static ToggleButton CreateFavoriteToggle(string name)
    {
        ToggleButton toggle = new()
        {
            Name = name, Classes = { FavoriteToggleClass }, IsVisible = false, BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom
        };
        Border? selected = null, unselected = null;
        void ShowMark()
        {
            // A recycled tile can alternate between both states without rebuilding the icon.
            toggle.Content = toggle.IsChecked == true
                ? selected ??= FavoriteStar.Create(true) : unselected ??= FavoriteStar.Create(false);
        }
        toggle.IsCheckedChanged += (_, _) => ShowMark();
        ShowMark();
        return toggle;
    }

    /// <summary>A chosen chip: tint plus a solid 2-px accent outline (A11Y M7). Add or remove it; nothing animates.</summary>
    internal const string Selected = "chip-selected";
    private const string CheckGeometry = "M1,6.4 L4.6,10 L11,2.4";

    /// <summary>
    /// D4: the check mark a selected tile shows in its preview corner besides the list's tint and bar, so a selection is never colour
    /// alone. A drawn path (not a font glyph); hidden until <see cref="ShowSelection"/>; the tile's own name and the list item's
    /// selection state carry the meaning for assistive technology, so the mark is raw to automation.
    /// </summary>
    internal static Border CreateSelectionCheck(string name, bool keepLayout = false)
    {
        Border mark = new() { Name = name, Classes = { "tile-selection-check" }, IsVisible = keepLayout, VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetAccessibilityView(mark, AccessibilityView.Raw);
        if (keepLayout) ShowSelection(mark, false, keepLayout: true);
        return mark;
    }

    internal static Border CreateTileFrame(string? name = null)
    {
        Border frame = new()
        {
            Name = name, Classes = { "tile-selection-ring" }, IsHitTestVisible = false,
            Child = new Border { Classes = { "tile-selection-gap" } }
        };
        AutomationProperties.SetAccessibilityView(frame, AccessibilityView.Raw);
        return frame;
    }

    internal static Border CreateTileHover()
    {
        Border hover = new()
        {
            Classes = { "tile-hover-edge" }, IsHitTestVisible = false
        };
        AutomationProperties.SetAccessibilityView(hover, AccessibilityView.Raw);
        return hover;
    }

    /// <summary>Shows or hides the selection check and the optional square selection ring with the check's tooltip ("Selected").</summary>
    internal static void ShowSelection(Border check, bool selected, Border? ring = null, bool keepLayout = false)
    {
        if ((selected || keepLayout) && check.Child is null)
        {
            Avalonia.Controls.Shapes.Path glyph = new() { Classes = { "tile-selection-glyph" }, Stretch = Stretch.Uniform, IsHitTestVisible = false };
            glyph.AttachedToVisualTree += (_, _) => glyph.Data ??= WorkspaceIcons.SharedGeometry(CheckGeometry);
            check.Child = glyph;
        }
        if (keepLayout)
        {
            check.Opacity = selected ? 1 : 0;
            check.IsHitTestVisible = selected;
        }
        else check.IsVisible = selected;
        if (ring != null) ring.Classes.Set("tile-frame-visible", selected);
        ToolTip.SetTip(check, selected ? Texts.T("media.tile.selected") : null);
    }

    /// <summary>Keeps <paramref name="check"/> and the optional <paramref name="ring"/> in step with the selection of the list item that hosts <paramref name="tile"/>; null when there is no list item.</summary>
    internal static IDisposable? ObserveSelection(Control tile, Border check, Border? ring = null, bool keepLayout = false)
    {
        ListBoxItem? item = tile.FindAncestorOfType<ListBoxItem>();
        return item?.GetObservable(ListBoxItem.IsSelectedProperty).Subscribe(new SelectionObserver(check, ring, keepLayout));
    }

    private sealed class SelectionObserver(Border check, Border? ring, bool keepLayout) : IObserver<bool>
    {
        public void OnNext(bool value) => ShowSelection(check, value, ring, keepLayout);
        public void OnError(Exception error) { }
        public void OnCompleted() { }
    }

    // ---- M2 filter term chips ----------------------------------------------------------------------------------------

    /// <summary>The name of the include/exclude switch inside a negatable term chip (tests and smokes find it by this name).</summary>
    internal const string TermToggleName = "MediaFilterTagToggle";

    private sealed class ChipCommand(Action action) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => action();
    }

    /// <summary>
    /// M2: the one chip of an applied or drafted filter value, on the media page and in the archive. A chip is <c>chip chip-filter</c>,
    /// an exclusion additionally <c>chip-exclude</c> (its label says "Without …"); the chip's own close mark removes it.
    /// <para>A <paramref name="negatable"/> chip (tag, type, source, board) also carries a 24×24 switch in front of the label, and a click
    /// on its body does the same (E4): both call <paramref name="toggle"/>. Enter or Space on the chip switches as well, Delete or
    /// Backspace removes. <paramref name="valueName"/> is what the switch names ("Switch to exclude: surface").</para>
    /// <para>Every other chip only removes: Enter, Space, Delete or Backspace remove it, as before.</para>
    /// <para><paramref name="menu"/> gives the chip its context menu (<see cref="FilterChipMenu"/>, opened by <see cref="ContextMenuHost"/>
    /// on a right-click, the Menu key and Shift+F10, focus returning to the chip): the include/exclude switch for a negatable chip, the
    /// page's extras from <see cref="FilterChipMenuOptions"/> (Show only this, Edit…, Copy filters as text, Copy tag name, Add all
    /// shown to the tagging queue…, Reset all) and Remove filter.</para>
    /// The content is a TextBlock (plain chip) or a StackPanel of the switch and the TextBlock; <see cref="TermChipLabel"/> reads both.
    /// </summary>
    internal static ClosableTag CreateTermChip(string label, bool negatable, bool exclude, Action remove, Action? toggle = null,
        string? valueName = null, FilterChipMenuOptions? menu = null)
    {
        ArgumentNullException.ThrowIfNull(remove);
        if (negatable) ArgumentNullException.ThrowIfNull(toggle);
        // A plain chip's tooltip names its label ("Remove filter: …"); a negatable chip's tooltip is its help, so its label carries the full text itself
        // while the 320 dip cap trims it (narrow-window sweep, 16.11.2026: a long tag name used to end in "…" with no way to read the rest).
        TextBlock text = negatable ? new TrimTipTextBlock { Text = label, MaxWidth = 320, VerticalAlignment = VerticalAlignment.Center }
            : new TextBlock { Text = label, MaxWidth = 320, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        // Give the label only its final owner. Setting Content=text before inserting the
        // same label into the toggle panel makes the later Content replacement clear
        // its parent while it is still in the panel's LogicalChildren.
        ClosableTag tag = new() { Command = new ChipCommand(remove), Focusable = true };
        MarkFilter(tag, exclude);
        MarkRowItem(tag);
        MeowChan.Desktop.Commands.CommandPresentation.SetId(tag, "archive.clear-filter");
        if (menu != null)
            InstallMenu(tag, () => menu.IsSuppressed?.Invoke() == true ? null
                : FilterChipMenu.Compose(TermChipLabel(tag), menu.TagName ?? valueName, exclude, negatable ? toggle : null, remove, menu, menu.IsAvailable?.Invoke() ?? true));
        if (!negatable)
        {
            tag.Content = text;
            string accessible = Texts.T("archive.removeFilter", label);
            ToolTip.SetTip(tag, accessible); AutomationProperties.SetName(tag, accessible);
            tag.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space or Key.Delete or Key.Back) { e.Handled = true; remove(); } };
            return tag;
        }
        string name = Texts.T(exclude ? "tags.filter.toInclude" : "tags.filter.toExclude", valueName ?? label);
        Avalonia.Controls.Shapes.Path glyph = new()
        {
            Width = 12, Height = 12, Stretch = Stretch.None, StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Round,
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
        };
        string geometry = exclude ? MarkMissing : "M6,2 L6,10 M2,6 L10,6";
        glyph.AttachedToVisualTree += (_, _) => glyph.Data ??= Geometry.Parse(geometry);
        Button button = new()
        {
            Name = TermToggleName, Content = glyph, Width = 24, Height = 24, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        glyph.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, button.GetObservable(TemplatedControl.ForegroundProperty));
        button.Click += (_, e) => { e.Handled = true; toggle!(); };
        ToolTip.SetTip(button, name); AutomationProperties.SetName(button, name);
        tag.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { button, text } };
        // The chip names its value and state (the label says "Without …"); what a click and the keys do is its help and tooltip.
        string help = Texts.T("media.filter.chip.help");
        ToolTip.SetTip(tag, help);
        AutomationProperties.SetName(tag, label);
        AutomationProperties.SetHelpText(tag, help);
        tag.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space) { e.Handled = true; toggle!(); }
            else if (e.Key is Key.Delete or Key.Back) { e.Handled = true; remove(); }
        };
        // E4: a click on the body switches; a press on the switch or on the close mark is theirs (both are buttons inside the chip).
        tag.AddHandler(InputElement.TappedEvent, (_, e) =>
        {
            if (!TapSwitches(e.Source as Visual, tag)) return;
            e.Handled = true;
            toggle!();
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        return tag;
    }

    /// <summary>Whether a tap that started on <paramref name="source"/> is a click on the chip's body: not on a button inside it (the switch, the close mark).</summary>
    internal static bool TapSwitches(Visual? source, Visual chip) =>
        source == null || !source.GetSelfAndVisualAncestors().TakeWhile(visual => !ReferenceEquals(visual, chip)).OfType<Button>().Any();

    /// <summary>The text of a term chip (plain or with its switch), or empty.</summary>
    internal static string TermChipLabel(ClosableTag tag) =>
        (tag.Content as TextBlock ?? (tag.Content as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault())?.Text ?? string.Empty;

    /// <summary>The include/exclude switch of a negatable term chip, or null for a plain chip.</summary>
    internal static Button? TermChipToggle(ClosableTag tag) => (tag.Content as StackPanel)?.Children.OfType<Button>().FirstOrDefault();

    private sealed record ChipMenu(ContextMenuHost Host, Func<ContextMenuBuilder?> Compose);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, ChipMenu> Menus = new();

    /// <summary>
    /// Gives a filter chip (or the media page's chip row) its context menu: right-click, the Menu key and Shift+F10 open it, the menu is composed fresh at every opening
    /// and the keyboard focus returns to where it was. The one way a filter chip gets a menu, whether the chip is a term chip of the
    /// media page, a tag chip of the archive or a plain archive chip. A chip has one menu; a second call replaces the first.
    /// </summary>
    internal static ContextMenuHost AttachMenu(Control chip, Func<ContextMenuBuilder?> compose, Action? fallbackFocus = null)
        => InstallMenu(chip, compose, fallbackFocus).Host;

    // The chip registration owns the host when the caller has no independent lifetime to manage.
    internal static void SetMenu(Control chip, Func<ContextMenuBuilder?> compose)
        => InstallMenu(chip, compose);

    private static ChipMenu InstallMenu(Control chip, Func<ContextMenuBuilder?> compose, Action? fallbackFocus = null)
    {
        ArgumentNullException.ThrowIfNull(chip);
        ArgumentNullException.ThrowIfNull(compose);
        if (Menus.TryGetValue(chip, out ChipMenu? previous)) previous.Host.Dispose();
        Menus.Remove(chip);
        return Menus.GetValue(chip, origin => new ChipMenu(new ContextMenuHost(origin, compose, fallbackFocus), compose));
    }

    /// <summary>Whether the chip has its context menu already.</summary>
    internal static bool HasMenu(Control chip) => Menus.TryGetValue(chip, out _);

    /// <summary>The menu host of a chip, or null.</summary>
    internal static ContextMenuHost? MenuHostOf(Control chip) => Menus.TryGetValue(chip, out ChipMenu? menu) ? menu.Host : null;

    /// <summary>The menu the chip would open now as plain data (tests); null without a menu or when it opens nothing.</summary>
    internal static ContextMenuModel? MenuModelOf(Control chip) => Menus.TryGetValue(chip, out ChipMenu? menu) ? menu.Compose()?.ToModel() : null;

    private static T Add<T>(T control, params string?[] classes) where T : Control
    {
        foreach (string? name in classes)
            if (name != null && !control.Classes.Contains(name)) control.Classes.Add(name);
        return control;
    }
}

/// <summary>The meaning of a status chip's colour (rule 2.7); see <see cref="WorkspaceChips.SetTone"/>.</summary>
internal enum ChipTone
{
    /// <summary>A plain fact.</summary>
    Neutral,
    /// <summary>A property (Experimental, Preview, Beta): neutral, never the warning colour.</summary>
    Experimental,
    /// <summary>Restricted or about to run out.</summary>
    Warning,
    /// <summary>An error or a state that needs the user.</summary>
    Attention,
    /// <summary>Done or already there.</summary>
    Success
}
