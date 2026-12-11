using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace MeowChan.Desktop.Controls;

/// <summary>The layout role of a child in a <see cref="PageHeader"/>.</summary>
public enum PageHeaderRole
{
    /// <summary>The page's title and subtitle (normally one <c>workspace-page-header</c> stack). Always at the start edge.</summary>
    Title,
    /// <summary>The page's actions (a toolbar or WrapPanel of buttons): top right beside the title, or under it when they do not fit.</summary>
    Actions,
    /// <summary>A short statement about the page (a count or status strip): right-aligned under the actions, or between the title and the actions when stacked.</summary>
    Aside,
    /// <summary>The help button, displayed at the right edge and declared after the action row for keyboard navigation.</summary>
    Help,
    /// <summary>The trimmable context of a toolbar-only header.</summary>
    Context,
    /// <summary>The trailing menu button of a toolbar-only header.</summary>
    More,
    /// <summary>The page's content tabs, at the start edge before the toolbar context.</summary>
    LeadingTabs,
    /// <summary>The page's content tabs, at the end edge after the toolbar context.</summary>
    TrailingTabs
}

/// <summary>
/// Implemented by overflow-capable action bars hosted in a <see cref="PageHeader"/> with <see cref="PageHeader.InlineOverflow"/> enabled
/// (UIX-11: <see cref="ActionToolBar"/>). Reports the minimum single-row width needed to keep the
/// primary action and the overflow button visible beside the title without mutating overflow state during the probe.
/// </summary>
internal interface IPageHeaderOverflowActions
{
    double MeasureMinimumInlineWidth();
}

/// <summary>
/// The one head row of a workspace page (narrow-window sweep, Tom 16.11.2026: "headings and texts must never vanish into nowhere in small
/// windows"): the title block at the start edge, the page's actions at the end edge. When the actions' natural single-row width leaves the
/// title less than <see cref="TitleMinWidth"/> (or the row is narrower than <see cref="StackBelowWidth"/>), the header stacks: title on the
/// full width, then the aside, then the actions at the start edge, where a WrapPanel of actions wraps onto further lines.
/// The help button has a separate column at the right edge, alongside the final line of actions when stacked.
/// </summary>
/// <remarks>
/// <para>Headers with a <see cref="PageHeaderRole.LeadingTabs"/>, <see cref="PageHeaderRole.Context"/> or <see cref="PageHeaderRole.More"/> slot
/// use a toolbar row. Tabs start the row, the menu and actions stay at the end, and the trimmable context uses the space between them.</para>
/// <para>The bug it replaces: a plain <c>Grid ColumnDefinitions="*,Auto"</c> measures the Auto action column at infinity, so a long action row
/// (Sources: "Show [Sources ▾] [+ Add plugin…] [Refresh status] [Open plugin folder] [Review bundled repairs] [?]", longer in German) took the
/// whole width; the star column of the title became 0 dip wide, and a title block with a MinWidth was then centred on that empty column, i.e.
/// pushed out of the page to the left with the start of every line cut off. A fixed page breakpoint (900 dip) cannot know the length of the
/// row in twelve languages and four work views; the header measures it.</para>
/// <para>The header is a <see cref="Grid"/> so the placement stays readable for callers and smokes (<c>Grid.GetRow(actions) &gt;= 1</c> means
/// stacked), but it owns its definitions and its children's row, column, span, the actions' top margin and the start/end alignment of
/// actions and aside: do not set them in XAML. The decision depends only on the available width and on natural widths that do not depend on
/// the decision, so it cannot flip back and forth between two layout passes.</para>
/// </remarks>
public sealed class PageHeader : Grid
{
    /// <summary>
    /// The built-in title offset at standard density. Views use the live <c>Workspace.Inset.Page</c>
    /// or the corresponding heading inset when the title has its own margin.
    /// </summary>
    public const double PageTopOffset = WorkspacePageGrid.TopInset;

    /// <summary>Style class for the shared single-row page toolbar.</summary>
    public const string ToolbarHeaderClass = "page-header-toolbar";

    /// <summary>The least room the title block keeps beside the actions before the header stacks, in dip (Config.PageHeaderTitleMinWidthDefault).</summary>
    public const double DefaultTitleMinWidth = 280;

    /// <summary>Minimum allowed value of <see cref="TitleMinWidth"/> in dip (Config.PageHeaderTitleMinWidthMinimum).</summary>
    public const double MinimumTitleMinWidth = 160;

    /// <summary>Maximum allowed value of <see cref="TitleMinWidth"/> in dip (Config.PageHeaderTitleMinWidthMaximum).</summary>
    public const double MaximumTitleMinWidth = 480;

    /// <summary>Clamps a configured title minimum width into [<see cref="MinimumTitleMinWidth"/>, <see cref="MaximumTitleMinWidth"/>].</summary>
    public static double ClampTitleMinWidth(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, MinimumTitleMinWidth, MaximumTitleMinWidth) : DefaultTitleMinWidth;

    private static double s_configuredTitleMinWidth = DefaultTitleMinWidth;

    /// <summary>Applies the user setting (Config.PageHeaderTitleMinWidth); headers without an explicit <see cref="TitleMinWidth"/> follow it.</summary>
    public static void Configure(double titleMinWidth) => s_configuredTitleMinWidth = ClampTitleMinWidth(titleMinWidth);

    /// <summary>The title room in effect: the header's own <see cref="TitleMinWidth"/> when set, else the configured one.</summary>
    internal double EffectiveTitleMinWidth => this.IsSet(TitleMinWidthProperty) ? TitleMinWidth : s_configuredTitleMinWidth;

    /// <summary>The room between the title block and the actions in the side-by-side layout, in dip.</summary>
    public const double DefaultSpacing = 12;

    /// <summary>The room above the actions when they stand under the title, in dip.</summary>
    public const double StackedActionsGap = 8;

    private const double HelpGap = 8;
    private const double InlineReturnRoom = 16;
    private const double ToolbarContextRoom = 120;

    /// <summary>The least room the title keeps beside the actions; less, and the actions go under it.</summary>
    public static readonly StyledProperty<double> TitleMinWidthProperty =
        AvaloniaProperty.Register<PageHeader, double>(nameof(TitleMinWidth), DefaultTitleMinWidth);

    /// <summary>A row narrower than this (dip) always stacks, whatever fits; 0 (the default) leaves the decision to the fit alone.</summary>
    public static readonly StyledProperty<double> StackBelowWidthProperty =
        AvaloniaProperty.Register<PageHeader, double>(nameof(StackBelowWidth));

    /// <summary>The room between the title block and the actions side by side.</summary>
    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<PageHeader, double>(nameof(Spacing), DefaultSpacing);

    /// <summary>
    /// UIX-11: when true, an overflow-capable <see cref="PageHeaderRole.Actions"/> bar (<see cref="IPageHeaderOverflowActions"/>)
    /// receives the remaining finite star width beside the title and folds secondary actions into its "More" overflow before
    /// the header falls back to stacking onto a second row.
    /// </summary>
    public static readonly StyledProperty<bool> InlineOverflowProperty =
        AvaloniaProperty.Register<PageHeader, bool>(nameof(InlineOverflow));

    /// <summary>Keeps this much room for context beside the tabs before putting it on a second row. Zero keeps one row.</summary>
    public static readonly StyledProperty<double> ToolbarContextMinWidthProperty =
        AvaloniaProperty.Register<PageHeader, double>(nameof(ToolbarContextMinWidth));

    /// <summary>The localized, semantic page name for a toolbar-only header.</summary>
    public static readonly StyledProperty<string?> PageNameProperty =
        AvaloniaProperty.Register<PageHeader, string?>(nameof(PageName));

    /// <summary>The role of a child (default <see cref="PageHeaderRole.Title"/>).</summary>
    public static readonly AttachedProperty<PageHeaderRole> RoleProperty =
        AvaloniaProperty.RegisterAttached<PageHeader, Control, PageHeaderRole>("Role");

    static PageHeader()
    {
        AffectsMeasure<PageHeader>(TitleMinWidthProperty, StackBelowWidthProperty, SpacingProperty, InlineOverflowProperty,
            ToolbarContextMinWidthProperty);
        RoleProperty.Changed.AddClassHandler<Control>((control, _) => (control.Parent as PageHeader)?.InvalidateMeasure());
    }

    public PageHeader()
    {
        // Title (or stacked actions), title gap, actions, help gap, help.
        ColumnDefinitions = new ColumnDefinitions("*,0,Auto,0,Auto");
        RowDefinitions = new RowDefinitions("Auto,Auto,Auto");
    }

    public double TitleMinWidth { get => GetValue(TitleMinWidthProperty); set => SetValue(TitleMinWidthProperty, value); }

    public double StackBelowWidth { get => GetValue(StackBelowWidthProperty); set => SetValue(StackBelowWidthProperty, value); }

    public double Spacing { get => GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    public bool InlineOverflow { get => GetValue(InlineOverflowProperty); set => SetValue(InlineOverflowProperty, value); }

    public double ToolbarContextMinWidth
    {
        get => GetValue(ToolbarContextMinWidthProperty);
        set => SetValue(ToolbarContextMinWidthProperty, value);
    }

    public string? PageName { get => GetValue(PageNameProperty); set => SetValue(PageNameProperty, value); }

    public static PageHeaderRole GetRole(Control control) => control.GetValue(RoleProperty);

    public static void SetRole(Control control, PageHeaderRole value) => control.SetValue(RoleProperty, value);

    /// <summary>True while the actions stand under the title (pseudo-class <c>:stacked</c>).</summary>
    internal bool IsStacked { get; private set; }
    private bool _stackedAtFiniteWidth;

    /// <summary>
    /// The pure decision: whether a header <paramref name="available"/> dip wide stacks, given the actions' natural single-row width, the
    /// title block's natural width (a short title alone needs no more than itself) and the title's minimum room.
    /// Once stacked, the header waits for 16 dip of spare room before returning inline.
    /// </summary>
    internal static bool ShouldStack(double available, double actionsWidth, double titleNaturalWidth, double titleMinWidth, double spacing,
        double stackBelowWidth = 0, bool currentlyStacked = false)
    {
        if (actionsWidth <= 0 || !double.IsFinite(available)) return false;
        double titleNeed = Math.Min(Math.Max(0, titleNaturalWidth), Math.Max(0, titleMinWidth));
        double inlineNeed = Math.Max(stackBelowWidth, actionsWidth + spacing + titleNeed);
        return available < inlineNeed + (currentlyStacked ? InlineReturnRoom : 0);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (ToolbarOnly)
        {
            return MeasureToolbarRow(constraint);
        }

        double titleWidth = 0, actionsWidth = 0, asideWidth = 0, helpWidth = 0;
        bool hasOverflowActions = false;
        ActionToolBar? actionBar = null;
        bool inlineOverflow = InlineOverflow;
        Size natural = new(double.PositiveInfinity, constraint.Height);
        foreach (Control child in Children)
        {
            if (!child.IsVisible) continue;
            PageHeaderRole role = GetRole(child);
            if (role == PageHeaderRole.Actions && child is ActionToolBar toolbar)
            {
                actionBar = toolbar;
                if (!inlineOverflow)
                {
                    actionsWidth = Math.Max(actionsWidth, toolbar.MeasurePreferredInlineWidth());
                    continue;
                }
            }
            if (role == PageHeaderRole.Actions && inlineOverflow && child is IPageHeaderOverflowActions overflowActions)
            {
                hasOverflowActions = true;
                actionsWidth = Math.Max(actionsWidth, overflowActions.MeasureMinimumInlineWidth());
                continue;
            }
            child.Measure(natural);
            double width = child.DesiredSize.Width;
            switch (role)
            {
                case PageHeaderRole.Title: titleWidth = Math.Max(titleWidth, width); break;
                case PageHeaderRole.Actions: actionsWidth = Math.Max(actionsWidth, width); break;
                case PageHeaderRole.Aside: asideWidth = Math.Max(asideWidth, width); break;
                case PageHeaderRole.Help: helpWidth = Math.Max(helpWidth, width); break;
            }
        }

        double helpGap = actionsWidth > 0 && helpWidth > 0 ? HelpGap : 0;
        double actionsReach = actionsWidth + helpGap + helpWidth;
        // A trimmable aside shares the trailing span while the primary action and overflow fit beside the title.
        double endWidth = inlineOverflow && hasOverflowActions ? actionsReach : Math.Max(asideWidth, actionsReach);
        bool stacked = ShouldStack(constraint.Width, endWidth, titleWidth, EffectiveTitleMinWidth, Spacing, StackBelowWidth, _stackedAtFiniteWidth);
        // A parent's unbounded natural-width probe must leave the preceding finite decision intact.
        if (double.IsFinite(constraint.Width)) _stackedAtFiniteWidth = stacked;
        bool hasEndContent = actionsWidth > 0 || asideWidth > 0 || helpWidth > 0;
        double titleGap = stacked || !hasEndContent ? 0 : Spacing;
        bool starActions = !stacked && inlineOverflow && hasOverflowActions && double.IsFinite(constraint.Width);
        double titleMax = starActions ? Math.Max(0, constraint.Width - actionsReach - titleGap) : double.PositiveInfinity;
        Apply(stacked, titleGap, helpGap, starActions, titleMax);
        if (actionBar != null && double.IsFinite(constraint.Width))
        {
            double titleRoom = stacked ? 0 : Math.Min(titleWidth, EffectiveTitleMinWidth) + titleGap;
            actionBar.SetHeaderActionWidth(Math.Max(0, constraint.Width - titleRoom - helpGap - helpWidth));
        }
        return base.MeasureOverride(constraint);
    }

    private bool ToolbarOnly => Children.Any(child => GetRole(child) is PageHeaderRole.LeadingTabs or PageHeaderRole.TrailingTabs or PageHeaderRole.Context or PageHeaderRole.More);

    private Control? VisibleSlot(PageHeaderRole role) => Children.FirstOrDefault(child => child.IsVisible && GetRole(child) == role);

    private (Control? Tabs, Control? Context, Control? Actions, Control? More, double TabGap, double ContextGap) ToolbarSlots()
    {
        Control? tabs = VisibleSlot(PageHeaderRole.LeadingTabs);
        Control? context = VisibleSlot(PageHeaderRole.Context);
        Control? actions = VisibleSlot(PageHeaderRole.Actions);
        Control? more = VisibleSlot(PageHeaderRole.More);
        bool hasTrailingControls = actions != null || more != null;
        return (tabs, context, actions, more,
            tabs != null && (context != null || hasTrailingControls) ? Spacing : 0,
            context != null && hasTrailingControls ? Spacing : 0);
    }

    private Size MeasureToolbarRow(Size constraint)
    {
        var (tabs, context, actions, more, tabGap, contextGap) = ToolbarSlots();
        if (VisibleSlot(PageHeaderRole.TrailingTabs) is { } trailingTabs && context != null)
            return MeasureTabsAndContext(trailingTabs, context, constraint, Spacing);
        if (tabs != null && context != null && actions == null && more == null && ToolbarContextMinWidth > 0)
            return MeasureTabsAndContext(tabs, context, constraint, tabGap);
        SetStacked(false);
        more?.Measure(constraint);
        Size moreSize = more?.DesiredSize ?? default;
        double gaps = tabGap + contextGap + (actions != null && more != null ? ActionToolBarPanel.ItemGap : 0);
        double room = Math.Max(0, constraint.Width - moreSize.Width - gaps);
        context?.Measure(new Size(double.PositiveInfinity, constraint.Height));
        double contextWidth = context?.DesiredSize.Width ?? 0;
        double contextRoom = Math.Min(contextWidth, MinimumToolbarContextRoom(room, context != null));
        tabs?.Measure(new Size(room - contextRoom, constraint.Height));
        Size tabsSize = tabs?.DesiredSize ?? default;
        room = Math.Max(0, room - tabsSize.Width);
        actions?.Measure(new Size(room - Math.Min(contextWidth, MinimumToolbarContextRoom(room, context != null)), constraint.Height));
        Size actionsSize = actions?.DesiredSize ?? default;
        context?.Measure(new Size(Math.Max(0, room - actionsSize.Width), constraint.Height));
        Size contextSize = context?.DesiredSize ?? default;
        return new Size(tabsSize.Width + contextSize.Width + actionsSize.Width + moreSize.Width + gaps,
            Math.Max(Math.Max(tabsSize.Height, contextSize.Height), Math.Max(actionsSize.Height, moreSize.Height)));
    }

    private Size MeasureTabsAndContext(Control tabs, Control context, Size constraint, double gap)
    {
        tabs.Measure(constraint);
        Size tabsSize = tabs.DesiredSize;
        context.Measure(new Size(double.PositiveInfinity, constraint.Height));
        SetStacked(ShouldStack(constraint.Width, tabsSize.Width, context.DesiredSize.Width, ToolbarContextMinWidth, gap));
        if (IsStacked)
        {
            double topRow = tabsSize.Height + StackedActionsGap;
            context.Measure(new Size(constraint.Width, Math.Max(0, constraint.Height - topRow)));
            return new Size(Math.Max(tabsSize.Width, context.DesiredSize.Width), topRow + context.DesiredSize.Height);
        }
        double start = tabsSize.Width + gap;
        context.Measure(new Size(Math.Max(0, constraint.Width - start), constraint.Height));
        return new Size(start + context.DesiredSize.Width, Math.Max(tabsSize.Height, context.DesiredSize.Height));
    }

    internal double ToolbarActionsRoom(double width, double moreWidth, bool hasContext = true, bool hasMore = true,
        double contextWidth = double.PositiveInfinity)
    {
        double gaps = (hasContext ? Spacing : 0) + (hasMore ? ActionToolBarPanel.ItemGap : 0);
        double room = Math.Max(0, width - moreWidth - gaps);
        return room - Math.Min(contextWidth, MinimumToolbarContextRoom(room, hasContext));
    }

    private static double MinimumToolbarContextRoom(double room, bool hasContext) =>
        hasContext ? Math.Min(ToolbarContextRoom, room / 6) : 0;

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!ToolbarOnly) return base.ArrangeOverride(finalSize);
        var (tabs, context, actions, more, tabGap, contextGap) = ToolbarSlots();
        if (VisibleSlot(PageHeaderRole.TrailingTabs) is { } trailingTabs && context != null)
        {
            double tabsWidth = Math.Min(finalSize.Width, trailingTabs.DesiredSize.Width);
            double contextHeight = IsStacked ? context.DesiredSize.Height : finalSize.Height;
            double contextWidth = IsStacked ? finalSize.Width : Math.Max(0, finalSize.Width - tabsWidth - Spacing);
            context.Arrange(new Rect(0, 0, contextWidth, contextHeight));
            double tabsTop = IsStacked ? contextHeight + StackedActionsGap : 0;
            trailingTabs.Arrange(new Rect(finalSize.Width - tabsWidth, tabsTop, tabsWidth, Math.Max(0, finalSize.Height - tabsTop)));
            return finalSize;
        }
        if (IsStacked && tabs != null && context != null)
        {
            double tabsHeight = tabs.DesiredSize.Height;
            tabs.Arrange(new Rect(0, 0, Math.Min(finalSize.Width, tabs.DesiredSize.Width), tabsHeight));
            double y = tabsHeight + StackedActionsGap;
            context.Arrange(new Rect(0, y, finalSize.Width, Math.Max(0, finalSize.Height - y)));
            return finalSize;
        }
        double edge = finalSize.Width;
        if (more != null)
        {
            double width = more.DesiredSize.Width;
            edge -= width;
            more.Arrange(new Rect(edge, 0, width, finalSize.Height));
            if (actions != null) edge -= ActionToolBarPanel.ItemGap;
        }
        if (actions != null)
        {
            double width = actions.DesiredSize.Width;
            edge -= width;
            actions.Arrange(new Rect(edge, 0, width, finalSize.Height));
        }
        double start = 0;
        if (tabs != null)
        {
            double width = Math.Min(tabs.DesiredSize.Width, Math.Max(0, edge - tabGap - contextGap));
            tabs.Arrange(new Rect(0, 0, width, finalSize.Height));
            start = width + tabGap;
        }
        context?.Arrange(new Rect(start, 0, Math.Max(0, edge - start - contextGap), finalSize.Height));
        return finalSize;
    }

    private void SetStacked(bool stacked)
    {
        if (IsStacked == stacked) return;
        IsStacked = stacked;
        PseudoClasses.Set(":stacked", stacked);
    }

    private void Apply(bool stacked, double titleGap, double helpGap, bool starActions, double titleMax)
    {
        SetStacked(stacked);
        ColumnDefinition titleColumn = ColumnDefinitions[0];
        ColumnDefinition actionsColumn = ColumnDefinitions[2];
        GridLength targetTitleWidth = starActions ? GridLength.Auto : GridLength.Star;
        GridLength targetActionsWidth = starActions ? GridLength.Star : GridLength.Auto;
        if (titleColumn.Width != targetTitleWidth) titleColumn.Width = targetTitleWidth;
        if (titleColumn.MaxWidth != titleMax) titleColumn.MaxWidth = titleMax;
        if (actionsColumn.Width != targetActionsWidth) actionsColumn.Width = targetActionsWidth;
        if (ColumnDefinitions[1].Width.Value != titleGap) ColumnDefinitions[1].Width = new GridLength(titleGap);
        if (ColumnDefinitions[3].Width.Value != helpGap) ColumnDefinitions[3].Width = new GridLength(helpGap);
        foreach (Control child in Children)
        {
            PageHeaderRole role = GetRole(child);
            (int row, int column, int columnSpan, int rowSpan) = (role, stacked) switch
            {
                (PageHeaderRole.Title, false) => (0, 0, 1, 2),
                (PageHeaderRole.Title, true) => (0, 0, 5, 1),
                (PageHeaderRole.Aside, false) => (1, 2, 3, 1),
                (PageHeaderRole.Aside, true) => (1, 0, 5, 1),
                (PageHeaderRole.Help, false) => (0, 4, 1, 1),
                (PageHeaderRole.Help, true) => (2, 4, 1, 1),
                (_, false) => (0, 2, 1, 1),
                (_, true) => (2, 0, 3, 1)
            };
            if (GetRow(child) != row) SetRow(child, row);
            if (GetColumn(child) != column) SetColumn(child, column);
            if (GetColumnSpan(child) != columnSpan) SetColumnSpan(child, columnSpan);
            if (GetRowSpan(child) != rowSpan) SetRowSpan(child, rowSpan);
            if (role == PageHeaderRole.Title) continue;
            HorizontalAlignment alignment = stacked && role != PageHeaderRole.Help ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            if (child.HorizontalAlignment != alignment) child.HorizontalAlignment = alignment;
            if (child is TextBlock text)
            {
                TextAlignment textAlignment = stacked ? TextAlignment.Left : TextAlignment.Right;
                if (text.TextAlignment != textAlignment) text.TextAlignment = textAlignment;
            }
            if (role is PageHeaderRole.Actions or PageHeaderRole.Help)
            {
                Thickness margin = stacked ? new Thickness(0, StackedActionsGap, 0, 0) : default;
                if (child.Margin != margin) child.Margin = margin;
            }
            if (role == PageHeaderRole.Help)
            {
                VerticalAlignment verticalAlignment = stacked ? VerticalAlignment.Bottom : VerticalAlignment.Top;
                if (child.VerticalAlignment != verticalAlignment) child.VerticalAlignment = verticalAlignment;
            }
        }
    }
}
