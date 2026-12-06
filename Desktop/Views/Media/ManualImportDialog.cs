using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Import;
using MeowChan.Tags;

namespace MeowChan.Desktop;

/// <summary>One preview row: name, size, kind and status as text.</summary>
internal sealed record ManualImportRow(ManualImportCandidate Item)
{
    internal string Text => string.Join(" · ", new[] { Item.Name, Item.Length > 0 ? ManualImportSession.Size(Item.Length) : string.Empty,
        ManualImportSession.KindText(Item.Kind), ManualImportSession.StatusText(Item) }.Where(part => part.Length > 0));
}

/// <summary>
/// Imports own files into the media library (contract manual-import-v1, phase 1): choose or drop files and folders, the
/// selection is checked right away (SHA-256, duplicates against the library), the preview names what will be copied and
/// what is only linked, optional tags go to the new files, and the summary offers to show the batch on the Media page.
/// Copies only; never moves or deletes a source file. Esc stops a running step first and closes the dialog otherwise.
/// </summary>
internal sealed class ManualImportDialog : Window, IDisposable
{
    private readonly ManualImportSession _session;
    private readonly Func<PrivateTagStoreSnapshot?> _tagSnapshot;
    private readonly TextBlock _intro = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _target = new() { Name = "ManualImportTarget", TextWrapping = TextWrapping.Wrap, Classes = { "workspace-meta" } };
    private readonly TextBlock _rootsLabel = new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-field-label" } };
    private readonly StackPanel _roots = new() { Name = "ManualImportRoots", Spacing = WorkspaceMetrics.Space4 };
    private readonly Button _addFiles = new() { Name = "ManualImportAddFiles" };
    private readonly Button _addFolder = new() { Name = "ManualImportAddFolder" };
    private readonly CheckBox _subfolders = new() { Name = "ManualImportSubfolders" };
    private readonly CheckBox _otherFiles = new() { Name = "ManualImportOtherFiles" };
    private readonly ProgressBar _progress = new() { Name = "ManualImportProgress", Minimum = 0, Maximum = 1, IsVisible = false, Height = 4 };
    private readonly TextBlock _progressText = new() { Name = "ManualImportProgressText", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _counts = new() { Name = "ManualImportCounts", TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold, Classes = { "tnum" } };
    private readonly TextBlock _duplicateHint = new() { Name = "ManualImportDuplicateHint", TextWrapping = TextWrapping.Wrap, Classes = { "workspace-help" } };
    private readonly ListBox _list = new() { Name = "ManualImportList", MaxHeight = 320, MinHeight = 120 };
    private readonly TextBlock _nameLabel = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _name = new() { Name = "ManualImportBatchName", MaxLength = ManualImportCatalogStore.MaximumBatchNameLength };
    private readonly TextBlock _tagsLabel = new() { TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel _tagChips = new() { Name = "ManualImportTagChips", ItemSpacing = WorkspaceMetrics.Space8, LineSpacing = WorkspaceMetrics.Space8 };
    private readonly IdentitySuggestionBox _tagInput = new() { Name = "ManualImportTagInput", ReleaseEscape = true };
    private readonly Button _tagAdd = new() { Name = "ManualImportTagAdd" };
    private readonly TextBlock _error = new() { Name = "ManualImportError" };
    private readonly TextBlock _status = new() { Name = "ManualImportStatus", TextWrapping = TextWrapping.Wrap };
    private readonly Button _import = new() { Name = "ManualImportStart", Classes = { "primary" } };
    private readonly Button _cancel = new() { Name = "ManualImportCancel" };
    private readonly Button _showBatch = new() { Name = "ManualImportShowBatch", IsVisible = false };
    private readonly Button _close = new() { Name = "ManualImportClose" };
    private readonly SourceTagSuggestions _sources = new();
    private readonly Grid _tagRow = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8 };
    private readonly TaskCompletionSource _lifetimeEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _closed;
    private bool _syncing;
    private bool _picking;
    private string? _pickerErrorKey;

    internal ManualImportSession Session => _session;
    internal Task LifetimeEnded => _lifetimeEnded.Task;
    internal Button ImportButton => _import;
    internal Button CancelButton => _cancel;
    internal Button ShowBatchButton => _showBatch;
    internal Button CloseButton => _close;
    internal TextBlock Status => _status;
    internal TextBlock Counts => _counts;
    internal ListBox List => _list;
    internal TextBox BatchNameBox => _name;
    internal IdentitySuggestionBox TagInput => _tagInput;
    internal Button TagAddButton => _tagAdd;
    /// <summary>Set by the owner: "show this batch" on the Media page after a finished import.</summary>
    internal Action<ManualImportBatch>? ShowBatch { get; set; }
    internal int MaximumDropRoots { get; set; } = ManualImportLimits.DefaultMaximumFiles;
    /// <summary>Test seams for the pickers; the defaults use this window's storage provider.</summary>
    internal Func<Task<IReadOnlyList<string>>>? ChooseFiles { get; set; }
    internal Func<Task<string?>>? ChooseFolder { get; set; }

    internal ManualImportDialog(ManualImportSession session, string targetFolder, Func<PrivateTagStoreSnapshot?> tagSnapshot,
        Func<MeowChan.Archive.BooruCatalogSnapshot?>? readSourceTags = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _tagSnapshot = tagSnapshot ?? throw new ArgumentNullException(nameof(tagSnapshot));
        _sources.Read = readSourceTags;
        _target.Tag = targetFolder;
        Name = "ManualImportDialog";
        // Modals plan MD2: a modeless assistant on the list step (it keeps minimize and its taskbar entry), fitted to the
        // screen; the title stands in the title bar only.
        DialogWindow.Configure(this, DialogSize.L, modal: false);
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_progressText, AutomationLiveSetting.Polite);
        _status.Classes.Add("workspace-meta");
        _nameLabel.Classes.Add("workspace-field-label");
        _tagsLabel.Classes.Add("workspace-field-label");
        AutomationProperties.SetLabeledBy(_name, _nameLabel);
        AutomationProperties.SetLabeledBy(_tagInput, _tagsLabel);
        _list.ItemTemplate = new FuncDataTemplate<ManualImportRow>((row, _) =>
        {
            TextBlock text = new() { TextWrapping = TextWrapping.Wrap, Text = row?.Text };
            if (row != null) AutomationProperties.SetName(text, row.Text);
            return text;
        });
        // A long selection is a virtualized list, never one control per file.
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);

        WrapPanel pick = new() { Classes = { "workspace-tool-group" }, Children = { _addFiles, _addFolder } };
        WrapPanel switches = new() { ItemSpacing = WorkspaceMetrics.Space12, LineSpacing = WorkspaceMetrics.Space4, Children = { _subfolders, _otherFiles } };
        Grid tagRow = _tagRow;
        tagRow.Children.Add(_tagInput); tagRow.Children.Add(_tagAdd); Grid.SetColumn(_tagAdd, 1);
        // Three quiet cards instead of sixteen loose controls: files and options; the preview of what will happen; batch name and tags.
        // The intro is the dialog header. The body scrolls as a whole; the preview list keeps a bounded height of its own (120 to 320).
        StackPanel filesBody = new() { Spacing = WorkspaceMetrics.Space8 };
        foreach (Control control in new Control[] { _target, _rootsLabel, _roots, pick, switches }) filesBody.Children.Add(control);
        StackPanel previewBody = new() { Spacing = WorkspaceMetrics.Space8 };
        foreach (Control control in new Control[] { _progress, _progressText, _counts, _duplicateHint, _list }) previewBody.Children.Add(control);
        Control previewCard = DialogSections.Section(null, previewBody);
        // The card stands only while one of its parts shows (nothing is chosen yet: no empty frame).
        void RefreshPreviewCard() => previewCard.IsVisible = previewBody.Children.Any(child => child.IsVisible);
        foreach (Control part in previewBody.Children)
            part.PropertyChanged += (_, e) => { if (e.Property == Visual.IsVisibleProperty) RefreshPreviewCard(); };
        RefreshPreviewCard();
        StackPanel batchBody = new() { Spacing = WorkspaceMetrics.Space8 };
        foreach (Control control in new Control[] { _nameLabel, _name, _tagsLabel, _tagChips, tagRow }) batchBody.Children.Add(control);
        Control batchCard = DialogSections.Section(null, batchBody);
        // After the import the batch and its tags are final: the card goes with the name field.
        _name.PropertyChanged += (_, e) => { if (e.Property == Visual.IsVisibleProperty) batchCard.IsVisible = _name.IsVisible; };
        StackPanel body = new() { Spacing = WorkspaceMetrics.Space12 };
        body.Children.Add(DialogSections.Section(null, filesBody)); body.Children.Add(previewCard); body.Children.Add(batchCard);
        // One loud action: Import (primary) while nothing is imported; afterwards Close takes the primary look and Show batch moves to the left edge.
        Border footer = DialogFooter.Build(_import, [_cancel, _close], _status, statusAbove: true, leading: [_showBatch]);
        DialogWindow.Frame(this, DialogFrame.Build(DialogSections.Subtitle(_intro), DialogFrame.Body(body), footer, DialogFrame.ErrorStrip(_error)), modal: false, captionName: "ManualImportChrome");

        _subfolders.IsCheckedChanged += (_, _) =>
        {
            if (_syncing) return;
            bool include = _subfolders.IsChecked == true;
            if (_session.IncludeSubfolders == include) return;
            SetPickerError(null);
            _session.IncludeSubfolders = include;
        };
        _otherFiles.IsCheckedChanged += (_, _) =>
        {
            if (_syncing) return;
            bool include = _otherFiles.IsChecked == true;
            if (_session.IncludeOtherFiles == include) return;
            SetPickerError(null);
            _session.IncludeOtherFiles = include;
        };
        _name.TextChanged += (_, _) =>
        {
            if (_syncing) return;
            string next = _name.Text ?? string.Empty;
            if (next != _session.BatchName) _pickerErrorKey = null;
            _session.BatchName = next;
            _import.IsEnabled = _session.CanImport;
            RefreshStatus();
        };
        _addFiles.Click += OnAddFiles; _addFolder.Click += OnAddFolder;
        _import.Click += OnImport; _cancel.Click += OnCancel; _close.Click += OnClose; _showBatch.Click += OnShowBatch;
        _tagAdd.Click += OnTagAdd;
        TagSuggestionInput.Attach(_tagInput, () => _session.Busy ? null : _tagSnapshot(), AssignedTags, () => OnTagAdd(null, new RoutedEventArgs()), _sources);
        _tagInput.AddHandler(KeyDownEvent, OnTagKey, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        // Escape stops a running step; otherwise it closes (an open suggestion list takes it first, see OnKey).
        DialogEscape.Attach(this, () =>
        {
            if (!_session.Busy) return false;
            _session.Cancel(); return true;
        });
        Closing += (_, args) =>
        {
            if (args.CloseReason != WindowCloseReason.WindowClosing || _closingForLifetime || !_session.Busy) return;
            args.Cancel = true;
            _session.Cancel();
        };
        // The open dialog is itself a drop target: more dropped files join the selection.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        Opened += OnOpened; Closed += OnClosed;
        _session.Updated += OnSessionUpdated;
        _session.ProgressUpdated += OnSessionProgressUpdated;
        Texts.Changed += OnLanguageChanged;
        Refresh();
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        _sources.Load();
        (_session.Roots.Count == 0 ? _addFiles : (Control)_name).Focus();
    }

    private void OnSessionUpdated() => Dispatcher.UIThread.Post(() =>
    {
        if (_session.MessageKey != null || _session.Stage is ManualImportStage.Importing or ManualImportStage.Done) _pickerErrorKey = null;
        Refresh();
    });
    private void OnSessionProgressUpdated() => Dispatcher.UIThread.Post(RefreshProgress);
    private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Refresh);

    private IReadOnlySet<TagId> AssignedTags()
    {
        HashSet<TagId> chosen = new();
        if (_tagSnapshot() is not { } snapshot) return chosen;
        foreach (string tag in _session.Tags)
            if (PrivateTagName.TryCreate(tag, out PrivateTagName? name, out _) && snapshot.Tags.FirstOrDefault(item => item.Name == name) is { } known)
                chosen.Add(known.Id);
        return chosen;
    }

    private async void OnAddFiles(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (_closed || _session.Stage is ManualImportStage.Importing or ManualImportStage.Done) return;
            SetPickerError(null);
            IReadOnlyList<string> files = ChooseFiles != null ? await ChooseFiles() : await PickFilesAsync();
            if (!_closed && files.Count > 0) _session.AddRoots(files);
        }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "import.pick.files")) { }
    }

    private async void OnAddFolder(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (_closed || _picking || _session.Stage is ManualImportStage.Importing or ManualImportStage.Done) return;
            _picking = true;
            SetPickerError(null);
            try
            {
                LocalFolderPickResult result = ChooseFolder != null
                    ? PickResult(await ChooseFolder())
                    : await LocalFolderPicker.PickAsync(StorageProvider, Texts.T("import.addFolder"));
                if (_closed || _session.Stage is ManualImportStage.Importing or ManualImportStage.Done) return;
                switch (result.Status)
                {
                    case LocalFolderPickStatus.Selected:
                        if (result.Path is { } folder && !string.IsNullOrWhiteSpace(folder)) _session.AddRoots(new[] { folder });
                        break;
                    case LocalFolderPickStatus.NonLocal:
                        SetPickerError("settings.pickerLocalOnly");
                        break;
                    case LocalFolderPickStatus.Unavailable:
                    case LocalFolderPickStatus.Failed:
                        SetPickerError("setup.pickerFailed");
                        break;
                }
            }
            finally { _picking = false; }
        }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "import.pick.folder")) { }
    }

    private static LocalFolderPickResult PickResult(string? path) =>
        string.IsNullOrWhiteSpace(path)
            ? new(LocalFolderPickStatus.Cancelled)
            : new(LocalFolderPickStatus.Selected, path);

    private void SetPickerError(string? key)
    {
        _pickerErrorKey = key;
        RefreshStatus();
    }

    private async Task<IReadOnlyList<string>> PickFilesAsync()
    {
        if (!StorageProvider.CanOpen) return Array.Empty<string>();
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Texts.T("import.addFiles"), AllowMultiple = true
        });
        try { return files.Select(file => file.TryGetLocalPath()).Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => path!).ToArray(); }
        finally { foreach (IStorageFile file in files) file.Dispose(); }
    }

    private async void OnImport(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (!_session.CanImport) return;
            SetPickerError(null);
            Task import = _session.ImportAsync();
            _cancel.IsVisible = _session.Busy;
            if (_cancel.IsVisible) _cancel.Focus();
            await import;
            if (_closed || !_cancel.IsFocused) return;
            Refresh();
            (_showBatch.IsVisible ? _showBatch : _import.IsEnabled ? _import : _close).Focus();
        }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "import.run")) { }
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => _session.Cancel();

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private void OnShowBatch(object? sender, RoutedEventArgs e)
    {
        if (_session.Outcome is { } outcome) ShowBatch?.Invoke(outcome.Batch);
        Close();
    }

    private void OnTagAdd(object? sender, RoutedEventArgs e)
    {
        string text = _tagInput.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text)) return;
        _pickerErrorKey = null;
        // Several tags in one entry (spaces, quotes, commas), each through the alias table to its unified name.
        TagEntry entry = TagEntryParser.Parse(text, _tagSnapshot());
        if (TagEntryParser.IsPlain(entry, text) || entry.Invalid.Count > 0) { if (_session.AddTag(text)) _tagInput.Text = string.Empty; return; }
        bool all = true;
        foreach (TagEntryItem item in entry.Items) all &= _session.AddTag(item.Name.Display);
        if (all) _tagInput.Text = string.Empty;
    }

    private void OnTagKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
        // Added after the field's own handler, so it runs before it: a highlighted suggestion is the field's to accept.
        if (TagSuggestionInput.FieldTakesEnter(_tagInput, e)) return;
        e.Handled = true;
        _tagInput.Dismiss();
        OnTagAdd(null, new RoutedEventArgs());
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        // Escape closes an open suggestion list first; then DialogEscape stops a running step, and only then closes the dialog.
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
        if (TagSuggestionInput.Route(_tagInput, e) != TagFieldKey.CloseList) return;
        e.Handled = true; _tagInput.Dismiss();
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        DroppedContent content = SafeRead(e.DataTransfer);
        bool ready = !_session.Busy && _session.Stage != ManualImportStage.Done;
        if (ready && content.Kind == DroppedContentKind.FileLimit) SetPickerError("drop.files.limit");
        else if (ready && content.Kind == DroppedContentKind.Files && !content.HasCompleteFilePaths) SetPickerError("drop.files.unreadable");
        else if (_pickerErrorKey is "drop.files.limit" or "drop.files.unreadable") SetPickerError(null);
        e.DragEffects = content.HasCompleteFilePaths && ready
            ? DroppedLinks.AcceptedEffect(e.DragEffects) : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        DroppedContent content = SafeRead(e.DataTransfer);
        e.Handled = true;
        if (!content.HasCompleteFilePaths || _session.Busy || _session.Stage == ManualImportStage.Done)
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }
        e.DragEffects = DroppedLinks.AcceptedEffect(e.DragEffects);
        SetPickerError(null);
        _session.AddRoots(content.Paths);
    }

    private DroppedContent SafeRead(IDataTransfer transfer)
    {
        try { return DroppedLinks.Read(transfer, MaximumDropRoots); }
        catch (Exception) { return DroppedContent.Empty; }
    }

    private void Refresh()
    {
        if (_closed) return;
        Title = Texts.T("import.title");
        _intro.Text = Texts.T("import.intro");
        _target.Text = Texts.T("import.target", _target.Tag as string ?? string.Empty);
        _rootsLabel.Text = _session.Roots.Count == 0 ? Texts.T("import.roots.empty") : Texts.T("import.roots", _session.Roots.Count);
        _addFiles.Content = Texts.T("import.addFiles"); AutomationProperties.SetName(_addFiles, Texts.T("import.addFiles"));
        _addFolder.Content = Texts.T("import.addFolder"); AutomationProperties.SetName(_addFolder, Texts.T("import.addFolder"));
        _subfolders.Content = Texts.T("import.subfolders");
        _otherFiles.Content = Texts.T("import.otherFiles"); ToolTip.SetTip(_otherFiles, Texts.T("import.otherFiles.tip"));
        _nameLabel.Text = Texts.T("import.batch.name");
        AutomationProperties.SetName(_name, Texts.T("import.batch.name"));
        _tagsLabel.Text = Texts.T("import.tags");
        TagSuggestionInput.Localize(_tagInput);
        _tagAdd.Content = Texts.T("tags.add"); AutomationProperties.SetName(_tagAdd, Texts.T("tags.add"));
        _cancel.Content = Texts.T(_session.Stage == ManualImportStage.Importing ? "import.cancel.run" : "import.cancel.check");
        ToolTip.SetTip(_cancel, _session.Stage == ManualImportStage.Importing ? Texts.T("import.cancel.run.tip") : null);
        _close.Content = Texts.T("action.close");
        _showBatch.Content = Texts.T("import.showBatch");

        _syncing = true;
        try
        {
            _subfolders.IsChecked = _session.IncludeSubfolders;
            _otherFiles.IsChecked = _session.IncludeOtherFiles;
            if (_name.Text != _session.BatchName) _name.Text = _session.BatchName;
        }
        finally { _syncing = false; }

        bool editable = _session.Stage is not (ManualImportStage.Importing or ManualImportStage.Done);
        _roots.Children.Clear();
        for (int index = 0; index < _session.Roots.Count; index++)
        {
            int at = index;
            string root = _session.Roots[index];
            Grid row = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            TextBlock text = new() { Text = root, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            Button remove = new() { IsEnabled = editable };
            MeowChan.Desktop.Controls.WorkspaceIcons.MakeSquare(remove, MeowChan.Desktop.Controls.WorkspaceIcons.Close, Texts.T("import.roots.remove", System.IO.Path.GetFileName(root)), subtle: false);
            remove.Click += (_, _) => { SetPickerError(null); _session.RemoveRoot(at); };
            row.Children.Add(text); row.Children.Add(remove); Grid.SetColumn(remove, 1);
            _roots.Children.Add(row);
        }
        _addFiles.IsEnabled = _addFolder.IsEnabled = _subfolders.IsEnabled = _otherFiles.IsEnabled = editable;
        _name.IsEnabled = _tagInput.IsEnabled = _tagAdd.IsEnabled = editable;
        // A finished batch has nothing left to edit: the name and tag fields give way so the summary stays in view.
        bool finished = _session.Stage == ManualImportStage.Done;
        _nameLabel.IsVisible = _name.IsVisible = _tagRow.IsVisible = !finished;
        if (!_tagInput.IsEnabled) _tagInput.Dismiss();

        _tagChips.Children.Clear();
        foreach (string tag in _session.Tags)
        {
            string name = tag;
            Button chip = new() { Content = MeowChan.Desktop.Controls.WorkspaceChips.RemovableContent(name), IsEnabled = editable };
            string hint = Texts.T("import.tags.remove", name);
            AutomationProperties.SetName(chip, hint); ToolTip.SetTip(chip, hint);
            chip.Click += (_, _) => { SetPickerError(null); _session.RemoveTag(name); };
            _tagChips.Children.Add(chip);
        }
        if (_tagChips.Children.Count == 0)
            _tagChips.Children.Add(new TextBlock { Text = Texts.T("import.tags.none"), Classes = { "muted" } });

        RefreshProgress();
        ManualImportPlan? plan = _session.Plan;
        _counts.IsVisible = plan != null;
        _counts.Text = plan == null ? string.Empty : Texts.T("import.counts", _session.NewCount, _session.LinkedCount,
            _session.UnsupportedCount, _session.UnreadableCount);
        AutomationProperties.SetName(_counts, _counts.Text);
        _duplicateHint.IsVisible = plan != null && (!plan.DuplicateCheckComplete || _session.LinkedCount > 0);
        _duplicateHint.Text = plan == null ? string.Empty : !plan.DuplicateCheckComplete ? Texts.T("import.dedupe.incomplete") : Texts.T("import.dedupe.linked");
        IEnumerable<ManualImportCandidate> rows = plan?.Items ?? Enumerable.Empty<ManualImportCandidate>();
        // Group by status: new first, then linked, then what is left out.
        _list.ItemsSource = rows.OrderBy(item => (int)item.Disposition).Select(item => new ManualImportRow(item)).ToArray();
        _list.IsVisible = plan is { Items.Count: > 0 };
        AutomationProperties.SetName(_list, Texts.T("import.list"));

        bool done = _session.Stage == ManualImportStage.Done;
        _import.IsVisible = !done;
        _import.IsEnabled = _session.CanImport;
        _import.Content = _session.NewCount > 0 ? Texts.Count("import.start", _session.NewCount) : Texts.T("import.start.linkOnly");
        AutomationProperties.SetName(_import, _import.Content as string ?? string.Empty);
        _cancel.IsVisible = _session.Busy;
        _close.Classes.Set("primary", done);
        _showBatch.IsVisible = done && _session.Outcome is { Batch: var batch } && batch.Count(ManualImportItemState.Committed) > 0 && ShowBatch != null;

        RefreshStatus();
    }

    private void RefreshStatus()
    {
        if (_session.Stage != ManualImportStage.Done && _pickerErrorKey != null)
        {
            _error.Text = Texts.T(_pickerErrorKey, MaximumDropRoots);
            _status.Text = string.Empty;
            _status.IsVisible = false;
            return;
        }
        string? key = _session.MessageKey;
        string message = _session.Stage == ManualImportStage.Done ? Summary(_session.Outcome!) : key != null
            ? ManualImportSession.MessageText(key, _session.MessageArguments) : !_session.BatchNameValid ? Texts.T("import.batch.invalid") : string.Empty;
        bool error = _session.Stage != ManualImportStage.Done && (key == null
            ? !_session.BatchNameValid
            : key is not ("import.nothing" or "import.check.cancelled" or "import.run.cancelled" or "import.busy"));
        _error.Text = error ? message : string.Empty;
        _status.Text = error ? string.Empty : message;
        _status.IsVisible = _status.Text.Length > 0;
    }

    private void RefreshProgress()
    {
        if (_closed) return;
        if (_session.Stage == ManualImportStage.Checking)
        {
            ManualImportCheckProgress? progress = _session.CheckProgress;
            _progress.IsVisible = true;
            _progress.IsIndeterminate = progress == null || progress.BytesTotal == 0;
            _progress.Value = progress is { BytesTotal: > 0 } ? (double)progress.BytesDone / progress.BytesTotal : 0;
            _progressText.Text = progress == null ? Texts.T("import.check.listing")
                : Texts.T("import.check.progress", progress.FilesDone, progress.FilesTotal,
                    ManualImportSession.Size(progress.BytesDone), ManualImportSession.Size(progress.BytesTotal));
        }
        else if (_session.Stage == ManualImportStage.Importing)
        {
            ManualImportCopyProgress? progress = _session.CopyProgress;
            _progress.IsVisible = true;
            _progress.IsIndeterminate = progress == null || progress.FilesTotal == 0;
            _progress.Value = progress is { FilesTotal: > 0 } ? (double)progress.FilesDone / progress.FilesTotal : 0;
            _progressText.Text = progress == null ? Texts.T("import.run.starting")
                : Texts.T("import.run.progress", progress.FilesDone, progress.FilesTotal);
        }
        else
        {
            _progress.IsVisible = false;
            _progressText.Text = string.Empty;
        }
        _progressText.IsVisible = _progressText.Text.Length > 0;
    }

    internal static string Summary(ManualImportOutcome outcome)
    {
        ManualImportBatch batch = outcome.Batch;
        List<string> parts = new()
        {
            Texts.Count("import.done", batch.Count(ManualImportItemState.Committed), batch.Count(ManualImportItemState.Committed), batch.Name)
        };
        if (batch.Count(ManualImportItemState.Duplicate) is > 0 and int linked) parts.Add(Texts.Count("import.done.linked", linked));
        // A refused target (manifest) is not "changed or unreadable": it has its own sentence with the way to retry or repair.
        int notSaved = batch.Items.Count(item => item.State == ManualImportItemState.Failed && item.Failure == ManualImportFailure.Store);
        if (batch.Count(ManualImportItemState.Failed) - notSaved is > 0 and int failed) parts.Add(Texts.Count("import.done.failed", failed));
        if (notSaved > 0) parts.Add(Texts.T("import.done.failedStore", notSaved));
        // Stop interrupts the copy phase only: finished files stay, the file in progress and the rest are not copied.
        if (batch.Cancelled) parts.Add(Texts.T("import.done.cancelled", batch.Count(ManualImportItemState.Committed)));
        if (outcome.TagsRequested && batch.Count(ManualImportItemState.Committed) > 0)
            parts.Add(TagsSummary(outcome));
        return string.Join(" ", parts);
    }

    /// <summary>
    /// The tag sentence. Tags are written one at a time, so a failure can leave the first tags stored: the sentence then names
    /// the added and the missing tags instead of calling the whole batch untagged. The copied files are never affected.
    /// </summary>
    private static string TagsSummary(ManualImportOutcome outcome)
    {
        if (outcome.TagsApplied) return Texts.Count("import.done.tags", outcome.Batch.Tags.Count);
        IReadOnlyList<string> added = outcome.TagsAdded ?? Array.Empty<string>();
        IReadOnlyList<string> missing = outcome.TagsNotAdded ?? Array.Empty<string>();
        if (added.Count == 0) return Texts.T("import.done.tagsFailed");
        if (missing.Count == 0) return Texts.Count("import.done.tags", added.Count);
        return Texts.T("import.done.tagsPartial", string.Join(", ", added), string.Join(", ", missing));
    }

    private bool _closingForLifetime;
    internal void CloseForLifetime()
    {
        if (_closed) return;
        _closingForLifetime = true;
        Close();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_closed) return;
        _closed = true;
        try
        {
            // A running check stops; a running copy stops at once (finished files stay, the file in progress is not kept).
            _session.Cancel();
            _session.Updated -= OnSessionUpdated;
            _session.ProgressUpdated -= OnSessionProgressUpdated;
            Texts.Changed -= OnLanguageChanged;
            _tagInput.Dispose(); _sources.End();
            _addFiles.Click -= OnAddFiles; _addFolder.Click -= OnAddFolder;
            _import.Click -= OnImport; _cancel.Click -= OnCancel; _close.Click -= OnClose; _showBatch.Click -= OnShowBatch; _tagAdd.Click -= OnTagAdd;
            _tagInput.RemoveHandler(KeyDownEvent, OnTagKey); RemoveHandler(KeyDownEvent, OnKey);
            RemoveHandler(DragDrop.DragOverEvent, OnDragOver); RemoveHandler(DragDrop.DropEvent, OnDrop);
            Opened -= OnOpened; Closed -= OnClosed;
        }
        finally { _lifetimeEnded.TrySetResult(); }
    }

    public void Dispose() => OnClosed(this, EventArgs.Empty);
}
