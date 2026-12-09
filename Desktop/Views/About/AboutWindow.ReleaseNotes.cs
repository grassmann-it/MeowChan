using System;
using System.Collections.Generic;
using System.IO;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using Serilog;

namespace MeowChan;

public partial class AboutWindow
{
    private readonly List<(string Source, TextBlock Heading, Button Link)> _releaseNoteHeadings = new();
    private readonly List<Expander> _releaseNoteDetails = new();
    private bool _releaseNotesLoaded;

    private void FocusReleaseNotes()
    {
        if (WhatsNewNavigation.IsVisible && WhatsNewNavigation.Children[0].Focus()) return;
        WhatsNewScroll.Focus();
    }

    private void LocalizeReleaseNotes()
    {
        WhatsNewUnavailable.Text = Texts.T("about.whatsNewUnavailable");
        WhatsNewLanguageNote.Text = Texts.T("about.whatsNewEnglishOnly");
        WhatsNewLanguageNote.IsVisible = WhatsNewSections.Children.Count > 0
            && !Texts.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        AutomationProperties.SetName(WhatsNewNavigation, Texts.T("sections.open"));

        foreach (var (source, heading, link) in _releaseNoteHeadings)
        {
            string label = source switch
            {
                "Highlights" => Texts.T("about.whatsNew.highlights"),
                "Added" => Texts.T("about.whatsNew.added"),
                "Improved" => Texts.T("about.whatsNew.improved"),
                "Fixed" => Texts.T("about.whatsNew.fixed"),
                "Platforms" => Texts.T("about.whatsNew.platforms"),
                _ => source
            };
            heading.Text = label;
            link.Content = label;
        }

        foreach (Expander details in _releaseNoteDetails)
            details.Header = Texts.T("action.details");
    }

    private void LoadReleaseNotesIfSelected()
    {
        if (_closed || _releaseNotesLoaded || _releaseNotesVersion == null || AboutTabs.SelectedItem != WhatsNewTab) return;
        _releaseNotesLoaded = true;
        IReadOnlyList<AboutReleaseNoteSection>? sections = null;
        try { sections = AboutReleaseNotes.ReadBundled(_releaseNotesVersion); }
        catch (IOException error) { Log.Warning(error, "Could not read the bundled changelog."); }

        WhatsNewUnavailable.IsVisible = sections == null;
        if (sections != null)
        {
            foreach (AboutReleaseNoteSection section in sections)
                WhatsNewSections.Children.Add(BuildReleaseNoteSection(section));
            WhatsNewNavigation.IsVisible = _releaseNoteHeadings.Count > 1;
        }
        LocalizeReleaseNotes();
    }

    private StackPanel BuildReleaseNoteSection(AboutReleaseNoteSection section)
    {
        StackPanel entries = new() { Spacing = WorkspaceMetrics.Space16 };
        if (section.Heading is { } source)
        {
            TextBlock heading = new() { Classes = { "release-notes-heading" }, Focusable = true, IsTabStop = false };
            AutomationProperties.SetHeadingLevel(heading, 2);
            Button link = new() { Classes = { "link" } };
            link.Click += (_, _) =>
            {
                heading.Focus(NavigationMethod.Tab);
                if (WhatsNewScroll.Content is Control content && heading.TranslatePoint(default, content) is { } position)
                    WhatsNewScroll.Offset = new Vector(0, position.Y);
            };
            entries.Children.Add(heading);
            WhatsNewNavigation.Children.Add(link);
            _releaseNoteHeadings.Add((source, heading, link));
        }

        foreach (AboutReleaseNoteEntry entry in section.Entries)
            entries.Children.Add(BuildReleaseNoteEntry(entry));
        return entries;
    }

    private StackPanel BuildReleaseNoteEntry(AboutReleaseNoteEntry entry)
    {
        StackPanel panel = new() { Spacing = WorkspaceMetrics.Space4 };
        if (entry.Title is { } title)
        {
            SelectableTextBlock heading = new() { Text = title, TextWrapping = TextWrapping.Wrap, Classes = { "release-notes-text", "release-notes-title" } };
            AutomationProperties.SetHeadingLevel(heading, 3);
            panel.Children.Add(heading);
        }
        if (entry.Summary.Count > 0)
            panel.Children.Add(BuildReleaseNoteText(entry.Summary, bullet: entry.IsListItem && entry.Title == null));
        if (entry.Details.Count > 0)
        {
            StackPanel paragraphs = new() { Spacing = WorkspaceMetrics.Space8 };
            foreach (IReadOnlyList<AboutReleaseNoteSpan> paragraph in entry.Details)
                paragraphs.Children.Add(BuildReleaseNoteText(paragraph));
            Expander details = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Content = paragraphs };
            if (panel.Children[0] is SelectableTextBlock label)
                AutomationProperties.SetLabeledBy(details, label);
            _releaseNoteDetails.Add(details);
            panel.Children.Add(details);
        }
        return panel;
    }

    private static SelectableTextBlock BuildReleaseNoteText(IReadOnlyList<AboutReleaseNoteSpan> spans, bool bullet = false)
    {
        SelectableTextBlock text = new() { TextWrapping = TextWrapping.Wrap, Classes = { "release-notes-text" }, Inlines = new InlineCollection() };
        if (bullet) text.Inlines.Add(new Run("• "));
        foreach (AboutReleaseNoteSpan span in spans)
        {
            Run run = span.Style switch
            {
                AboutReleaseNoteStyle.Bold => new Run(span.Text) { FontWeight = FontWeight.SemiBold },
                AboutReleaseNoteStyle.Code => new Run(span.Text) { [!TextElement.FontFamilyProperty] = new DynamicResourceExtension(ReaderFonts.MonoFamilyResource) },
                _ => new Run(span.Text)
            };
            text.Inlines.Add(run);
        }
        return text;
    }
}
