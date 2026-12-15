using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using Serilog;

namespace MeowChan;

public partial class AboutWindow
{
    private const double ReleaseNoteTextWidth = 520;
    private const double ReleaseNoteTitleInset = WorkspaceMetrics.IconNormal + WorkspaceMetrics.IconTextGap;
    private readonly List<(AboutReleaseNoteSection Source, TextBlock Heading, ToggleButton Button)> _releaseNoteHeadings = new();
    private bool _releaseNotesRequested;
    private TextBlock? _releaseNoteJumpTarget;

    private void ResetReleaseNotePosition()
    {
        _releaseNoteJumpTarget = null;
        WhatsNewScroll.Offset = default;
    }

    private void FocusReleaseNotes()
    {
        if (WhatsNewNavigation.IsVisible && _releaseNoteHeadings[0].Button.Focus()) return;
        WhatsNewScroll.Focus();
    }

    private void LocalizeReleaseNotes()
    {
        WhatsNewUnavailable.Text = Texts.T("about.whatsNewUnavailable");
        WhatsNewLanguageNote.Text = Texts.T("about.whatsNewEnglishOnly");
        WhatsNewLanguageNote.IsVisible = WhatsNewSections.Children.Count > 0
            && !Texts.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        AutomationProperties.SetName(WhatsNewNavigation, Texts.T("sections.open"));

        foreach (var (section, heading, button) in _releaseNoteHeadings)
        {
            string label = AboutReleaseNotes.HeadingKey(section.Heading) is { } key ? Texts.T(key) : section.Heading!;
            heading.Text = section.IsPlainText ? label : $"{label} · {section.Entries.Count.ToString(Texts.Culture)}";
            ((TextBlock)button.Content!).Text = label;
            AutomationProperties.SetName(button, label);
        }
    }

    private void LoadReleaseNotesIfSelected()
    {
        if (_closed || _releaseNotesRequested || AboutTabs.SelectedItem != WhatsNewTab) return;
        _releaseNotesRequested = true;
        OpenActions.Start(LoadReleaseNotesAsync, "about.whats-new");
    }

    private async Task LoadReleaseNotesAsync()
    {
        IReadOnlyList<AboutReleaseNoteSection>? sections = null;
        try { sections = await Task.Run(_readReleaseNotes); }
        catch (IOException error) { Log.Warning(error, "Could not read the bundled changelog."); }
        if (_closed) return;

        WhatsNewUnavailable.IsVisible = sections == null;
        if (sections == null) return;

        // Keep input and layout work moving while controls for longer changelog sections are created.
        foreach (AboutReleaseNoteSection section in sections)
        {
            StackPanel content = new();
            TextBlock? heading = section.Heading == null ? null : new() { Classes = { "release-notes-heading" } };
            if (heading != null)
            {
                heading.Classes.Set("release-notes-highlights", section.Heading == "Highlights");
                AutomationProperties.SetHeadingLevel(heading, 2);
                content.Children.Add(heading);
            }

            Panel entries = section.Heading == "Highlights" && !section.IsPlainText ? new ReleaseNoteHighlights() : new StackPanel();
            content.Children.Add(entries);
            for (int i = 0; i < section.Entries.Count; i++)
            {
                if (i % 8 == 0)
                {
                    await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
                    if (_closed) return;
                }
                AboutReleaseNoteEntry entry = section.Entries[i];
                entries.Children.Add(section.IsPlainText ? BuildReleaseNoteText(entry.Summary, selectable: true) : BuildReleaseNoteEntry(entry, i > 0));
            }

            if (heading != null) AddReleaseNoteJump(section, heading);
            WhatsNewSections.Children.Add(new Border { Classes = { "dialog-section-card" }, Child = content });
            LocalizeReleaseNotes();
        }

        WhatsNewNavigation.IsVisible = _releaseNoteHeadings.Count > 1;
        if (WhatsNewScroll.IsFocused) FocusReleaseNotes();
    }

    private void AddReleaseNoteJump(AboutReleaseNoteSection section, TextBlock heading)
    {
        ToggleButton button = new()
        {
            Classes = { "segment", "segment-single" },
            Content = new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "release-notes-navigation-label" } },
            IsChecked = _releaseNoteHeadings.Count == 0
        };
        button.Click += (_, _) =>
        {
            _releaseNoteJumpTarget = heading;
            UpdateReleaseNoteNavigation();
        };
        _releaseNoteHeadings.Add((section, heading, button));
        WhatsNewNavigation.Children.Add(button);
    }

    private double? HeadingOffset(TextBlock heading) => heading.TranslatePoint(default, WhatsNewScrollContent)?.Y;

    private void UpdateReleaseNoteNavigation()
    {
        if (!WhatsNewNavigation.IsEffectivelyVisible || _releaseNoteHeadings.Count == 0) return;
        if (HeadingOffset(_releaseNoteHeadings[^1].Heading) is { } lastHeading)
        {
            // Supply just enough space to align even a short final section with the viewport top.
            WhatsNewEndSpace.Height = Math.Ceiling(Math.Max(0, lastHeading + WhatsNewScroll.Viewport.Height - WhatsNewSections.Bounds.Bottom));
        }
        if (_releaseNoteJumpTarget is { } target && HeadingOffset(target) is { } position
            && position <= WhatsNewScroll.ScrollBarMaximum.Y)
        {
            // A jump can arrive before the first layout pass that includes the end spacer.
            _releaseNoteJumpTarget = null;
            WhatsNewScroll.Offset = new Vector(0, position);
        }
        double top = WhatsNewScroll.Offset.Y;
        ToggleButton active = _releaseNoteHeadings[0].Button;
        foreach (var (_, heading, button) in _releaseNoteHeadings)
        {
            if (HeadingOffset(heading) is not { } offset || offset > top + 0.5) break;
            active = button;
        }
        foreach (var (_, _, button) in _releaseNoteHeadings)
            button.IsChecked = ReferenceEquals(button, active);
    }

    private Border BuildReleaseNoteEntry(AboutReleaseNoteEntry entry, bool separated)
    {
        bool expandable = entry.Details.Count > 0;
        StackPanel text = new() { Spacing = WorkspaceMetrics.Space4 };
        if (entry.Title is { } title)
        {
            TextBlock label = new() { Text = title, Classes = { "release-notes-title" }, MaxWidth = ReleaseNoteTextWidth,
                HorizontalAlignment = HorizontalAlignment.Left, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetHeadingLevel(label, 3);
            text.Children.Add(label);
        }
        if (entry.Summary.Count > 0)
        {
            TextBlock summary = BuildReleaseNoteText(entry.Summary, selectable: !expandable, bullet: entry.IsListItem && entry.Title == null);
            summary.Classes.Add("release-notes-summary");
            text.Children.Add(summary);
        }

        Grid header = new() { ColumnSpacing = WorkspaceMetrics.IconTextGap };
        header.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(WorkspaceMetrics.IconNormal)));
        header.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        Grid.SetColumn(text, 1);
        header.Children.Add(text);
        Border row = new() { Classes = { "release-notes-entry" }, VerticalAlignment = VerticalAlignment.Top };
        row.Classes.Set("release-notes-divided", separated);
        Thickness inset = new(0, WorkspaceMetrics.Space12);
        if (!expandable)
        {
            row.Padding = inset;
            row.Child = header;
            return row;
        }

        IconGlyph chevron = new() { Role = WorkspaceIcons.ChevronRight, VerticalAlignment = VerticalAlignment.Top };
        header.Children.Insert(0, chevron);
        DisclosureButton toggle = new()
        {
            Classes = { "disclosure", "release-notes-toggle" }, Content = header, Padding = inset,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(toggle, entry.Title ?? string.Concat(entry.Summary.Select(span => span.Text)));
        Border details = new()
        {
            Classes = { "release-notes-details" }, IsVisible = false,
            Margin = new Thickness(ReleaseNoteTitleInset, 0, 0, WorkspaceMetrics.Space12)
        };
        row.Classes.Add("release-notes-expandable");
        row.Child = new StackPanel { Children = { toggle, details } };
        toggle.PropertyChanged += (_, e) =>
        {
            if (e.Property != ToggleButton.IsCheckedProperty) return;
            bool expanded = toggle.IsChecked == true;
            if (expanded && details.Child == null)
            {
                StackPanel paragraphs = new() { Spacing = WorkspaceMetrics.Space8 };
                foreach (IReadOnlyList<AboutReleaseNoteSpan> paragraph in entry.Details)
                    paragraphs.Children.Add(BuildReleaseNoteText(paragraph, selectable: true));
                details.Child = paragraphs;
            }
            details.IsVisible = expanded;
            chevron.Role = expanded ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight;
        };
        return row;
    }

    private TextBlock BuildReleaseNoteText(IReadOnlyList<AboutReleaseNoteSpan> spans, bool selectable, bool bullet = false)
    {
        TextBlock text = selectable ? new SelectableTextBlock { IsTabStop = false } : new TextBlock();
        text.TextWrapping = TextWrapping.Wrap;
        text.Classes.Add("release-notes-text");
        text.MaxWidth = ReleaseNoteTextWidth;
        text.HorizontalAlignment = HorizontalAlignment.Left;
        InlineCollection inlines = new();
        text.Inlines = inlines;
        if (bullet) inlines.Add(new Run("• "));
        foreach (AboutReleaseNoteSpan span in spans)
        {
            if (span.Link is { } uri)
            {
                HyperlinkButton link = new()
                {
                    Content = new TextBlock { Text = span.Text, TextWrapping = TextWrapping.Wrap, Classes = { "release-notes-text" } },
                    Tag = uri.AbsoluteUri, Padding = default, MinHeight = 0, MinWidth = 0
                };
                AutomationProperties.SetName(link, span.Text);
                AutomationProperties.SetControlTypeOverride(link, AutomationControlType.Hyperlink);
                link.Click += OnLinkClick;
                inlines.Add(new InlineUIContainer(link));
                continue;
            }
            Run run = new(span.Text);
            if (span.Style == AboutReleaseNoteStyle.Bold)
                run[!TextElement.FontWeightProperty] = new DynamicResourceExtension("Workspace.Type.BodyStrong.Weight");
            if (span.Style == AboutReleaseNoteStyle.Code)
                run[!TextElement.FontFamilyProperty] = new DynamicResourceExtension(ReaderFonts.MonoFamilyResource);
            inlines.Add(run);
        }
        return text;
    }

    // Auto rows keep the height change below the toggled entry, even in the two-column layout.
    private sealed class ReleaseNoteHighlights : Grid
    {
        private const double TwoColumnWidth = 660;
        private int _columns;

        protected override Size MeasureOverride(Size availableSize)
        {
            int columns = availableSize.Width >= TwoColumnWidth && Children.Count > 1 ? 2 : 1;
            if (_columns != columns)
            {
                _columns = columns;
                ColumnDefinitions = new ColumnDefinitions(columns == 2 ? "*,*" : "*");
                ColumnSpacing = columns == 2 ? WorkspaceMetrics.Space12 : 0;
                RowDefinitions.Clear();
                for (int i = 0; i < Children.Count; i++)
                {
                    if (i % columns == 0) RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    SetRow(Children[i], i / columns);
                    SetColumn(Children[i], i % columns);
                    Children[i].Classes.Set("release-notes-divided", i >= columns);
                }
            }
            return base.MeasureOverride(availableSize);
        }
    }
}
