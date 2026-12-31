using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

[SuppressMessage("Design", "CA1001", Justification = "Each asynchronous read disposes its own cancellation source. Closing the window cancels the last read.")]
internal sealed class MediaSizeOverviewWindow : Window
{
    private readonly TextBlock _basis = Text("MediaSizeBasis");
    private readonly TextBlock _status = Text("MediaSizeStatus");
    private readonly TextBlock _totals = Text("MediaSizeTotals");
    private readonly TextBlock _coverage = Text("MediaSizeCoverage");
    private readonly TextBlock _aliases = Text("MediaSizeAliases");
    private readonly TextBlock _formatLabel = Text("MediaSizeFormatLabel");
    private readonly ComboBox _format = new() { Name = "MediaSizeFormat", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _listLabel = Text("MediaSizeLargestLabel");
    private readonly ListBox _largest = new() { Name = "MediaSizeLargest", MinHeight = 96 };
    private readonly SelectableTextBlock _details = new() { Name = "MediaSizeDetails", TextWrapping = TextWrapping.Wrap, Focusable = true };
    private readonly WorkspaceEmptyState _empty = WorkspaceEmptyState.Create("MediaSizeEmpty", Texts.T("media.sizes.noSizes"),
        sentenceName: "MediaSizeEmptyText");

    private IReadOnlyList<MediaLibraryEntry>? _matches;
    private bool _includeMissing;
    private string? _note;
    private CancellationTokenSource? _read;
    private MediaLibrarySizeFormatKey? _formatKey;
    private IReadOnlyList<MediaLibrarySizeContent> _ranked = [];
    private bool _rendering;
    internal MediaLibrarySizeOverview? Overview { get; private set; }

    internal MediaSizeOverviewWindow()
    {
        Name = "MediaSizeOverviewWindow";
        DialogWindow.Configure(this, DialogSize.M, modal: false);
        _totals.Classes.Add("section-title");
        _listLabel.Classes.Add("section-title");
        _basis.Classes.Add("workspace-help");
        _status.Classes.Add("workspace-meta");
        _formatLabel.Classes.Add("workspace-field-label");
        _totals.Classes.Add("tnum");
        _coverage.Classes.Add("workspace-meta");
        _coverage.Classes.Add("tnum");
        _aliases.Classes.Add("workspace-meta");
        _details.Classes.Add("workspace-meta");
        _details.Classes.Add("tnum");
        AutomationProperties.SetAutomationId(this, Name);
        foreach (Control control in new Control[] { _format, _largest, _totals, _coverage, _details, _status })
            AutomationProperties.SetAutomationId(control, control.Name);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        ScrollViewer.SetHorizontalScrollBarVisibility(_largest, ScrollBarVisibility.Disabled);
        _largest.ItemTemplate = new FuncDataTemplate<string>((value, _) =>
        {
            TextBlock text = new() { Text = value, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTip.SetTip(text, string.IsNullOrEmpty(value) ? null : value);
            return text;
        });
        // The ranked list takes the room that is left (and scrolls itself); the summary above and the details below keep their size.
        StackPanel top = new() { Spacing = WorkspaceMetrics.Space8 };
        foreach (Control control in new Control[] { _basis, _status, _formatLabel, _format, _totals, _coverage, _aliases, _listLabel })
            top.Children.Add(control);
        Grid listHost = new() { Children = { _largest, _empty } };
        Grid.SetRow(listHost, 1);
        Grid.SetRow(_details, 2);
        Grid body = new()
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = WorkspaceMetrics.Space8,
            Children = { top, listHost, _details }
        };
        Border inset = DialogFrame.Body(body);
        Grid frame = DialogFrame.Build(null, inset, footer: null, fillBody: true);
        ScrollViewer viewport = frame.Children.OfType<ScrollViewer>().Single();
        // Keep the list's own viewport bounded. When the wrapped summary and
        // selection no longer fit around it, make the whole body scrollable.
        void FitBody()
        {
            double height = viewport.Bounds.Height;
            if (height <= 0) return;
            double minimum = inset.Padding.Top + top.Bounds.Height + 2 * body.RowSpacing + _largest.MinHeight
                + (_details.IsVisible ? _details.Bounds.Height : 0) + inset.Padding.Bottom;
            bool scroll = height < minimum;
            ScrollBarVisibility mode = scroll ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            if (viewport.VerticalScrollBarVisibility == mode) return;
            body.RowDefinitions[1].Height = scroll ? new GridLength(_largest.MinHeight) : new GridLength(1, GridUnitType.Star);
            if (!scroll) viewport.Offset = default;
            viewport.VerticalScrollBarVisibility = mode;
        }
        viewport.SizeChanged += (_, _) => FitBody();
        top.SizeChanged += (_, _) => FitBody();
        _details.SizeChanged += (_, _) => FitBody();
        _details.PropertyChanged += (_, change) => { if (change.Property == IsVisibleProperty) FitBody(); };
        DialogWindow.Frame(this, frame, modal: false);
        DialogEscape.Attach(this);
        _format.SelectionChanged += (_, _) =>
        {
            if (_rendering || Overview == null || _format.SelectedIndex < 0) return;
            _formatKey = _format.SelectedIndex == 0 ? null : Overview.Formats[_format.SelectedIndex - 1].Key;
            BeginRead(Overview);
        };
        _largest.SelectionChanged += (_, _) => RenderSelection();
        Opened += (_, _) => { Texts.Changed += OnLanguageChanged; _format.Focus(); };
        Closed += (_, _) => { Texts.Changed -= OnLanguageChanged; CancelRead(); };
        Render();
    }

    private static TextBlock Text(string name) => new() { Name = name, TextWrapping = TextWrapping.Wrap };

    internal void SetMatches(IReadOnlyList<MediaLibraryEntry>? matches, bool includeMissing, string? note)
    {
        if (ReferenceEquals(_matches, matches) && _includeMissing == includeMissing && note == _note) return;
        _matches = matches;
        _includeMissing = includeMissing;
        _note = note;
        CancelRead();
        Overview = null;
        _ranked = [];
        Render();
        if (matches != null) BeginRead(null);
    }

    private void BeginRead(MediaLibrarySizeOverview? existing)
    {
        if (_matches is not { } matches) return;
        CancelRead();
        _ranked = [];
        _largest.ItemsSource = null;
        _details.IsVisible = _empty.IsVisible = false;
        _status.IsVisible = true;
        _status.Text = Texts.T("media.sizes.wait");
        OpenActions.Start(() => ReadAsync(matches, _includeMissing, existing, _formatKey), "media.sizes");
    }

    private async Task ReadAsync(IReadOnlyList<MediaLibraryEntry> matches, bool includeMissing,
        MediaLibrarySizeOverview? existing, MediaLibrarySizeFormatKey? preferred)
    {
        using CancellationTokenSource read = new();
        _read = read;
        try
        {
            var result = await Task.Run(() =>
            {
                CancellationToken token = read.Token;
                MediaLibrarySizeOverview model = existing ?? MediaLibrarySizeOverview.Build(
                    includeMissing ? matches : matches.Where(entry => entry.Presence == MediaLibraryPresence.Present), token);
                MediaLibrarySizeFormatKey? format = preferred.HasValue && model.Formats.Any(row => row.Key == preferred) ? preferred : null;
                return (Model: model, Format: format, Largest: model.Largest(format, cancellationToken: token));
            }, read.Token);
            if (read.IsCancellationRequested) return;
            Overview = result.Model;
            _formatKey = result.Format;
            _ranked = result.Largest;
            _read = null;
            Render(rebuildChoices: existing == null);
        }
        catch (OperationCanceledException) when (read.IsCancellationRequested) { }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "media.sizes"))
        {
            if (read.IsCancellationRequested) return;
            Overview = null;
            _read = null;
            _note = "media.sizes.unavailable";
            Render();
        }
        finally
        {
            if (ReferenceEquals(_read, read)) _read = null;
        }
    }

    private void CancelRead()
    {
        _read?.Cancel();
        _read = null;
    }

    private void OnLanguageChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => { if (IsVisible) Render(); });

    private static string FormatName(MediaLibrarySizeFormatKey key) => key.Kind switch
    {
        MediaLibrarySizeFormatKind.Extension => "." + key.Extension,
        MediaLibrarySizeFormatKind.Mixed => Texts.T("media.sizes.mixed"),
        _ => Texts.T("media.sizes.unknown")
    };

    private static string Size(decimal bytes)
    {
        string exact = bytes.ToString("N0", Texts.Culture) + " B";
        return bytes is >= 1024 and <= long.MaxValue ? SizeText.Format((long)bytes) + " (" + exact + ")" : exact;
    }

    private void Render(bool rebuildChoices = true)
    {
        _rendering = true;
        try
        {
            Title = Texts.T("media.sizes.title");
            _basis.Text = Texts.T("media.sizes.basis");
            _formatLabel.Text = Texts.T("media.sizes.format");
            _listLabel.Text = Texts.T("media.sizes.largest");
            AutomationProperties.SetName(_format, _formatLabel.Text);
            AutomationProperties.SetName(_largest, _listLabel.Text);
            string? status = _read != null ? "media.sizes.wait" : _note;
            _status.Text = status == null ? null : Texts.T(status);
            _status.IsVisible = status != null;
            MediaLibrarySizeOverview? model = Overview;
            _format.IsVisible = _formatLabel.IsVisible = _totals.IsVisible = _coverage.IsVisible = _listLabel.IsVisible = model != null;
            _aliases.IsVisible = model?.Formats.Any(row => row.Key.Kind == MediaLibrarySizeFormatKind.Mixed) == true;
            _aliases.Text = Texts.T("media.sizes.aliases");
            _empty.Show(Texts.T("media.sizes.noSizes"));
            _empty.IsVisible = model != null && _read == null && _ranked.Count == 0;
            _largest.IsVisible = model != null && _ranked.Count > 0;
            int fileIndex = _largest.SelectedIndex;
            _largest.ItemsSource = _ranked.Select(row => FileName(row) + "  ·  " + SizeText.Format(row.LogicalBytes)).ToArray();
            _largest.SelectedIndex = fileIndex >= 0 && fileIndex < _ranked.Count ? fileIndex : -1;
            RenderSelection();
            if (model == null) { _format.ItemsSource = null; _totals.Text = _coverage.Text = null; return; }
            if (rebuildChoices)
                _format.ItemsSource = new[] { Texts.T("media.sizes.all") }.Concat(model.Formats.Select(
                    row => FormatName(row.Key) + "  ·  " + (row.Totals.LogicalBytes <= long.MaxValue
                        ? SizeText.Format((long)row.Totals.LogicalBytes) : Size(row.Totals.LogicalBytes)))).ToArray();
            int index = 0;
            if (_formatKey.HasValue)
                while (index < model.Formats.Count && model.Formats[index].Key != _formatKey) index++;
            _format.SelectedIndex = _formatKey.HasValue ? index + 1 : 0;
            MediaLibrarySizeTotals totals = _formatKey.HasValue ? model.Formats[index].Totals : model.Totals;
            bool mixed = _formatKey?.Kind == MediaLibrarySizeFormatKind.Mixed;
            _coverage.IsVisible = !mixed;
            _totals.Text = mixed
                ? Texts.T("media.sizes.mixedSummary", totals.KnownContents, Size(totals.LogicalBytes),
                    totals.UnknownSizeContents, totals.ConflictingSizeContents)
                : Texts.T("media.sizes.summary", totals.Occurrences, totals.KnownContents, Size(totals.LogicalBytes));
            _coverage.Text = Texts.T("media.sizes.details", totals.MissingOccurrences, totals.ExternalOccurrences,
                totals.PreviewOnlyOccurrences, totals.UnknownHashOccurrences, totals.UnknownSizeOccurrences,
                totals.UnknownSizeContents, totals.ConflictingSizeContents);
        }
        finally { _rendering = false; }
    }

    private static string FileName(MediaLibrarySizeContent row) =>
        string.IsNullOrWhiteSpace(row.Representative.Name) ? Texts.T("media.sizes.unnamed") : row.Representative.Name;

    private void RenderSelection()
    {
        int index = _largest.SelectedIndex;
        _details.IsVisible = index >= 0 && index < _ranked.Count;
        if (!_details.IsVisible) { _details.Text = null; return; }
        MediaLibrarySizeContent row = _ranked[index];
        _details.Text = string.Join(Environment.NewLine, new[] { FileName(row), ThreadTitlePresentation.ForEntry(row.Representative),
            Size(row.LogicalBytes), row.Sha256 ?? Texts.T("media.sizes.noHash") }.Where(value => !string.IsNullOrWhiteSpace(value)));
    }
}
