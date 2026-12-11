using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using MeowChan.Desktop.Commands;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// DS-P3/UIX-15: the one empty-state pattern of a list or grid surface. A state is centred in its area, keeps one muted sentence and at
/// most one next step. UIX-15 adds an optional display title and the theme's Mila/Simba mascot; the compact form puts the mascot beside
/// the copy for the first-run dialog. Alignment, width, margin, spacing, typography and mascot size come from Workspace tokens through
/// WorkspaceStyles.axaml. A page keeps its own names, texts and actions and decides when the state is visible.
/// </summary>
/// <remarks>
/// Rule 2.6 (polish plan 04.12.2026): the state stands in the area that otherwise shows the content, never as a line at the top left of
/// a large area or in a footer. "Filtered empty" and "really empty" are two sentences; the filtered one offers "Reset filters" as its
/// action. A dependent area (details, preview) without a selection uses the same control. Existing callers that do not set
/// <see cref="Title"/> keep the former sentence-only shape.
/// </remarks>
internal sealed class WorkspaceEmptyState : StackPanel
{
    /// <summary>The style class of the sentence: muted body text, centred and wrapped.</summary>
    internal const string TextClass = "workspace-empty-text";

    /// <summary>The style class of the optional UIX-15 display title.</summary>
    internal const string TitleClass = "workspace-empty-title";

    /// <summary>The style class of the theme-following Mila/Simba image.</summary>
    internal const string MascotClass = "workspace-empty-mascot";

    /// <summary>The style class of the compact first-run form.</summary>
    internal const string CompactClass = "workspace-empty-compact";

    /// <summary>The centred form with smaller artwork and insets for narrow panels.</summary>
    internal const string NarrowClass = "workspace-empty-narrow";

    /// <summary>The style class of the copy column in the compact form.</summary>
    internal const string CompactContentClass = "workspace-empty-compact-content";

    /// <summary>The name of the sentence <see cref="Create"/> makes, unless the caller names it.</summary>
    internal const string SentenceName = "WorkspaceEmptyStateText";

    /// <summary>The name of the optional title.</summary>
    internal const string TitleName = "WorkspaceEmptyStateTitle";

    /// <summary>The name of the theme-following mascot.</summary>
    internal const string MascotName = "WorkspaceEmptyStateMascot";

    /// <summary>The name of the compact copy column.</summary>
    internal const string CompactContentName = "WorkspaceEmptyStateCompactContent";

    private Image? _mascot;
    private Border? _iconField;
    private Control? HeaderGraphic => (Control?)_iconField ?? _mascot;

    public string? IconRole
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Classes.Set("workspace-empty-icon-state", value != null);
            if (_titleText is null) return;
            RemoveHeaderGraphic();
            EnsureHeaderGraphic();
            PlaceHeader();
        }
    }
    private bool _mascotFollowing;
    private TextBlock? _titleText;
    private StackPanel? _compactContent;
    private string? _title;
    private bool _compact;
    private bool _automationOwned;
    private Control? _action;

    private Panel ContentOwner => _compactContent ?? this;

    // A bordered host can include its horizontal chrome in the panel width.
    internal double HostHorizontalInset { get; set; }
    internal double NarrowWidth { get; set; } = 280;

    protected override Size MeasureCore(Size availableSize)
    {
        // Use the panel's width before the empty state's own margin and reading-width limit are applied.
        Classes.Set(NarrowClass, availableSize.Width + HostHorizontalInset < NarrowWidth);
        return base.MeasureCore(availableSize);
    }

    /// <summary>The sentence of the state (the first text with <see cref="TextClass"/>), or null before one is added.</summary>
    internal TextBlock? Sentence => ContentOwner.Children.OfType<TextBlock>().FirstOrDefault(text => text.Classes.Contains(TextClass));

    /// <summary>The one next step below the sentence, or null.</summary>
    internal Control? Action => _action ??= ContentOwner.Children.OfType<Button>().FirstOrDefault();

    /// <summary>The optional display title.</summary>
    internal string? Title
    {
        get => _title;
        set
        {
            string? normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (string.Equals(_title, normalized, StringComparison.Ordinal)) return;
            _title = normalized;
            if (normalized == null)
            {
                RemoveHeader();
                UpdateAutomation();
                return;
            }

            bool newHeader = _titleText == null;
            EnsureTitleText().Text = normalized;
            if (newHeader)
            {
                EnsureHeaderGraphic();
                PlaceHeader();
            }
            UpdateAutomation();
        }
    }

    /// <summary>The compact form keeps the mascot beside the title, sentence and action.</summary>
    internal bool IsCompact
    {
        get => _compact;
        set
        {
            if (_compact == value) return;
            _compact = value;
            if (value)
            {
                StackPanel compact = new() { Name = CompactContentName, Classes = { CompactContentClass } };
                _compactContent = compact;
                Control[] content = Children.Where(child => !ReferenceEquals(child, HeaderGraphic)).ToArray();
                foreach (Control child in content) Children.Remove(child);
                // The title is already one of the children (PlaceHeader put it there): each child moves exactly once.
                foreach (Control child in content) compact.Children.Add(child);
                Children.Add(compact);
                Classes.Add(CompactClass);
            }
            else
            {
                Classes.Remove(CompactClass);
                if (_compactContent != null)
                {
                    Control[] content = _compactContent.Children.ToArray();
                    _compactContent.Children.Clear();
                    foreach (Control child in content) Children.Add(child);
                    Children.Remove(_compactContent);
                    _compactContent = null;
                }
            }
            PlaceHeader();
        }
    }

    /// <summary>The theme-following mascot, created only for a titled state.</summary>
    internal Image? Mascot => _mascot;

    /// <summary>The stable title text block, created only for a titled state.</summary>
    internal TextBlock? TitleText => _titleText;

    /// <summary>
    /// A new empty state with <paramref name="sentence"/> and at most one <paramref name="action"/> (a button the caller names and wires).
    /// <paramref name="name"/> names the state, <paramref name="sentenceName"/> the sentence (default <see cref="SentenceName"/>).
    /// </summary>
    internal static WorkspaceEmptyState Create(string? name, string sentence, Control? action = null, string? sentenceName = null)
    {
        WorkspaceEmptyState state = new() { Name = name };
        state.Children.Add(new TextBlock { Name = sentenceName ?? SentenceName, Classes = { TextClass } });
        state.Show(sentence, action);
        return state;
    }

    /// <summary>
    /// Shows <paramref name="sentence"/> and replaces the action with <paramref name="action"/> (null removes it): the switch between
    /// "really empty" and "filtered empty" (with "Reset filters"). The sentence and optional title keep their controls, so a screen
    /// reader's place survives. A non-null <paramref name="title"/> opts into the UIX-15 mascot/title form.
    /// </summary>
    internal void Show(string sentence, Control? action = null, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(sentence);
        if (title != null) Title = title;
        TextBlock text = Sentence ?? AddSentence();
        text.Text = sentence;
        UpdateAutomation();
        Control? current = Action;
        if (ReferenceEquals(current, action)) return;
        if (current != null && current.Parent is Panel owner) owner.Children.Remove(current);
        _action = action;
        if (action == null) return;
        if (action.Parent is Panel previous) previous.Children.Remove(action);
        ContentOwner.Children.Add(action);
    }

    private TextBlock AddSentence()
    {
        TextBlock text = new() { Name = SentenceName, Classes = { TextClass } };
        int index = _titleText == null ? 0 : ReferenceEquals(ContentOwner, _compactContent) ? 1 : 2;
        ContentOwner.Children.Insert(index, text);
        return text;
    }

    private TextBlock EnsureTitleText()
    {
        if (_titleText != null) return _titleText;
        _titleText = new TextBlock { Name = TitleName, Classes = { TitleClass } };
        return _titleText;
    }

    private void EnsureHeaderGraphic()
    {
        if (IconRole is null)
        {
            EnsureMascot();
            return;
        }
        Control icon = CommandBindings.IconFromKey(IconRole, deferMask: true);
        icon[!TextElement.ForegroundProperty] = new DynamicResourceExtension("Workspace.EmptyStateIcon");
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        _iconField = new Border
        {
            Classes = { "workspace-empty-icon" }, IsHitTestVisible = false,
            Child = icon
        };
        AutomationProperties.SetAccessibilityView(_iconField, AccessibilityView.Raw);
    }

    private Image EnsureMascot()
    {
        if (_mascot != null) return _mascot;
        Image mascot = new() { Name = MascotName, Classes = { MascotClass }, IsHitTestVisible = false };
        AutomationProperties.SetAccessibilityView(mascot, AccessibilityView.Raw);
        mascot.AttachedToVisualTree += (_, _) => FollowMascot();
        _mascot = mascot;
        _mascotFollowing = false;
        return mascot;
    }

    private void FollowMascot()
    {
        if (_mascotFollowing || _mascot == null) return;
        _mascotFollowing = true;
        Image mascot = _mascot;
        ThemeLogo.Follow(mascot, variant =>
        {
            bool shown = !MascotStore.IsHidden;
            mascot.IsVisible = shown;
            mascot.Source = shown ? ThemeLogo.BitmapFor(variant) : null;
        });
    }

    private void PlaceHeader()
    {
        if (_compact)
        {
            if (HeaderGraphic is { } graphic)
            {
                Children.Remove(graphic);
                Children.Insert(0, graphic);
            }
            if (_titleText != null && _compactContent != null)
            {
                _compactContent.Children.Remove(_titleText);
                _compactContent.Children.Insert(0, _titleText);
            }
            return;
        }

        if (HeaderGraphic is { } header)
        {
            Children.Remove(header);
            Children.Insert(0, header);
        }
        if (_titleText != null)
        {
            Children.Remove(_titleText);
            Children.Insert(HeaderGraphic != null ? 1 : 0, _titleText);
        }
    }

    private void RemoveHeader()
    {
        if (_titleText?.Parent is Panel titleOwner) titleOwner.Children.Remove(_titleText);
        _titleText = null;
        RemoveHeaderGraphic();
    }

    private void RemoveHeaderGraphic()
    {
        if (HeaderGraphic is { Parent: Panel owner } graphic) owner.Children.Remove(graphic);
        _mascot = null;
        _iconField = null;
    }

    internal void RefreshAutomation() => UpdateAutomation();

    private void UpdateAutomation()
    {
        if (_title != null)
        {
            AutomationProperties.SetName(this, _title);
            AutomationProperties.SetHelpText(this, Sentence?.Text ?? string.Empty);
            _automationOwned = true;
        }
        else if (_automationOwned)
        {
            AutomationProperties.SetName(this, string.Empty);
            AutomationProperties.SetHelpText(this, string.Empty);
            _automationOwned = false;
        }
    }
}
