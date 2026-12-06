using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using Serilog;

namespace MeowChan.Desktop.Booru;

internal sealed class BooruMd5BatchWindow : Window
{
    private const string Key = "booru.md5.batch.";
    private readonly BooruMd5Batch _batch;
    private readonly Func<bool, Task> _saveOptIn;
    private readonly CancellationToken _lifetime;
    private bool _contentReady;
    private readonly ObservableCollection<BooruMd5Match> _matches = [];
    private readonly CheckBox _optIn;
    private readonly ListBox _results;
    private readonly TextBox _details = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    private readonly Button _close = new();
    private readonly Button _runButton;
    private readonly Button _stopButton;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-meta" } };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _progress = new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-meta" } };
    private CancellationTokenSource? _run;
    private bool _saving;
    private bool _revoked;
    private bool _started;
    private bool _closed;
    private bool _enabled;
    private string? _statusKey;
    private DateTimeOffset? _retryAt;

    internal BooruMd5BatchWindow(BooruMd5Batch batch, bool enabled, Func<bool, Task> saveOptIn,
        CancellationToken lifetime)
    {
        _batch = batch;
        _lifetime = lifetime;
        _contentReady = batch.ContentReady;
        _saveOptIn = saveOptIn;
        _enabled = enabled;
        DialogWindow.Configure(this, DialogSize.M, modal: true);
        TextBlock optInLabel = new() { TextWrapping = TextWrapping.Wrap };
        _optIn = new CheckBox { Content = optInLabel, IsChecked = enabled };
        AutomationProperties.SetAutomationId(_optIn, Key + "optIn");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_status, Key + "status");
        AutomationProperties.SetAutomationId(_error, Key + "error");
        AutomationProperties.SetAutomationId(_progress, Key + "progress");
        _optIn.Click += async (_, _) => await SaveOptInAsync(_optIn.IsChecked == true);

        _runButton = new Button { Classes = { "primary" } };
        AutomationProperties.SetAutomationId(_runButton, Key + "run");
        _runButton.Click += async (_, _) => await RunBatchAsync();
        _stopButton = new Button();
        AutomationProperties.SetAutomationId(_stopButton, Key + "stop");
        _stopButton.Click += (_, _) => _run?.Cancel();
        _close.Click += (_, _) => Close();
        Closing += (_, e) => e.Cancel = _saving && !_revoked;
        DialogEscape.Attach(this, tryCancelLocal: () =>
        {
            if (_run is not { IsCancellationRequested: false } run) return false;
            run.Cancel();
            return true;
        }, isBusy: () => _saving);

        _results = new ListBox { ItemsSource = _matches };
        AutomationProperties.SetAutomationId(_results, Key + "matches");
        AutomationProperties.SetAutomationId(_details, Key + "details");
        _results.SelectionChanged += (_, _) => UpdateDetails();
        Grid body = new() { RowDefinitions = new RowDefinitions("*,Auto,*"), RowSpacing = 8 };
        body.Children.Add(_results);
        TextBlock tagsLabel = new() { Classes = { "section-title" } };
        Grid.SetRow(tagsLabel, 1);
        body.Children.Add(tagsLabel);
        Grid.SetRow(_details, 2);
        body.Children.Add(_details);
        StackPanel header = new() { Spacing = 8, Children = { _optIn, _progress } };
        // The body brings no inset of its own, so the frame's body inset is the only one: 16 at the sides and the bottom.
        // Stop manages the running lookup, so it stands at the left edge and never between Close and the primary action.
        DialogWindow.Frame(this, DialogFrame.Build(header, DialogFrame.Body(body),
            DialogFooter.Build(_runButton, [_close], _status, leading: [_stopButton]), DialogFrame.ErrorStrip(_error), fillBody: true), modal: true);
        Opened += (_, _) =>
        {
            Texts.Changed -= OnLanguageChanged;
            Texts.Changed += OnLanguageChanged;
            Localize();
            (_runButton.IsEnabled ? (Control)_runButton : _optIn).Focus();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            Texts.Changed -= OnLanguageChanged;
            _run?.Cancel();
        };
        Localize();

        void OnLanguageChanged(object? sender, EventArgs e)
        {
            if (Dispatcher.UIThread.CheckAccess()) Localize();
            else Dispatcher.UIThread.Post(Localize);
        }

        void Localize()
        {
            if (_closed) return;
            Title = Texts.T(Key + "title");
            optInLabel.Text = Texts.T(Key + "optIn");
            AutomationProperties.SetName(_optIn, optInLabel.Text);
            _stopButton.Content = Texts.T(Key + "stop");
            _close.Content = Texts.T("action.close");
            AutomationProperties.SetName(_results, Texts.T(Key + "matches"));
            tagsLabel.Text = Texts.T("booru.ui.tags.label");
            AutomationProperties.SetName(_details, tagsLabel.Text);
            Render();
        }
    }

    internal void RefreshContentBoundary()
    {
        if (_closed) return;
        if (!_batch.SourcesAllowed)
        {
            _revoked = true;
            _matches.Clear();
            _details.Text = string.Empty;
            Close();
            return;
        }
        _contentReady = _batch.ContentReady;
        if (!_contentReady) _run?.Cancel();
        BooruMd5Match? selected = _results.SelectedItem as BooruMd5Match;
        BooruMd5Match? replacement = null;
        for (int i = _matches.Count - 1; i >= 0; i--)
        {
            var match = _matches[i];
            var current = _contentReady ? _batch.Current(match.Post) : null;
            if (current is null) _matches.RemoveAt(i);
            else if (!ReferenceEquals(current, match.Post))
            {
                var updated = match with { Post = current };
                _matches[i] = updated;
                if (ReferenceEquals(match, selected)) replacement = updated;
            }
        }
        if (replacement is not null) _results.SelectedItem = replacement;
        UpdateDetails();
        Render();
    }

    private void UpdateDetails() =>
        _details.Text = _contentReady && _results.SelectedItem is BooruMd5Match match
            && _batch.Current(match.Post) is { } current && BooruPostLinks.TryCanonical(current, out string url)
                ? url + Environment.NewLine + MediaSourceMenu.TagText(current.Tags.Select(tag => tag.Name)) : string.Empty;

    private async Task SaveOptInAsync(bool enabled)
    {
        if (_saving || _run is not null || _closed) return;
        _saving = true;
        Render();
        _close.Focus();
        try
        {
            await _saveOptIn(enabled);
            _enabled = enabled;
            _statusKey = null;
            _retryAt = null;
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _optIn.IsChecked = _enabled;
            _statusKey = Key + "saveFailed";
            _retryAt = null;
        }
        finally { _saving = false; Render(); }
    }

    private async Task RunBatchAsync()
    {
        if (!_runButton.IsEnabled || _run is not null || _closed) return;
        using CancellationTokenSource run = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        _run = run;
        _started = true;
        _statusKey = null;
        _retryAt = null;
        Render();
        _stopButton.Focus();
        try
        {
            BooruCallStatus outcome = await _batch.RunAsync(ShowProgress, run.Token);
            _retryAt = outcome == BooruCallStatus.Ok ? null : _batch.RetryAt;
            _statusKey = outcome switch
            {
                BooruCallStatus.Ok => Key + "finished",
                _ when _retryAt.HasValue => "booru.ui.status.cooldown",
                _ => Key + "interrupted"
            };
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
            _statusKey = Key + "paused";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Warning(error, "Booru MD5 batch lookup failed");
            _statusKey = Key + "interrupted";
        }
        finally
        {
            _run = null;
            if (!_closed)
            {
                bool restore = _stopButton.IsFocused;
                if (_contentReady && !_batch.ContentReady) RefreshContentBoundary();
                else Render();
                if (restore && !_closed) (_runButton.IsEnabled ? _runButton : _close).Focus();
            }
        }
    }

    private void ShowProgress(IEnumerable<BooruMd5Match> matches)
    {
        if (_closed) return;
        bool first = _matches.Count == 0;
        foreach (BooruMd5Match match in matches) _matches.Add(match);
        if (first && _matches.Count > 0) _results.SelectedIndex = 0;
        Render();
    }

    private void Render()
    {
        bool running = _run is not null;
        bool failed = _statusKey == Key + "saveFailed";
        _optIn.IsEnabled = !running && !_saving;
        _runButton.Content = Texts.T(Key + (_started ? "resume" : "start"));
        _runButton.IsEnabled = _enabled && _contentReady && !running && !_saving && _batch.Completed < _batch.Total;
        _stopButton.IsEnabled = running;
        // A failure is the local error strip; the footer status keeps the neutral progress and outcome lines.
        _error.Text = failed ? Texts.T(Key + "saveFailed") : null;
        _status.Text = !_contentReady && !failed ? Texts.T(Key + "contentRequired")
            : _statusKey == null || failed ? string.Empty
            : _retryAt is { } until ? Texts.T(_statusKey, BooruText.Time(until), Texts.T("booru.ui.title")) : Texts.T(_statusKey);
        _progress.Text = Texts.T(Key + "progress", _batch.Completed, _batch.Total, _matches.Count, _batch.MissingHash);
    }
}
