using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.Styling;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Storage;
using MeowChan.Tags;
using Path = System.IO.Path;

namespace MeowChan.Desktop;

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
    private readonly Func<string> _targetFolder;
    private readonly TextBlock _targetLabel = new() { Classes = { "workspace-meta" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly SelectableTextBlock _target = new()
    {
        Name = "ManualImportTarget", TextTrimming = TextTrimming.LeadingCharacterEllipsis,
        MaxLines = 1, VerticalAlignment = VerticalAlignment.Center, Focusable = true
    };
    private readonly Button _changeTarget = new() { Name = "ManualImportChangeTarget", Classes = { "subtle", "ghost" } };
    private readonly HelpButton _help = new();
    private readonly Border _dropZone = new() { Name = "ManualImportDropZone", Classes = { "dialog-drop-zone" } };
    private readonly WorkspaceEmptyState _dropEmpty = WorkspaceEmptyState.Create("ManualImportDropEmpty", "");
    private readonly Expander _batchSection = new() { Name = "ManualImportBatchSection" };
    private readonly TextBlock _batchHeading = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _batchSummary = new()
    {
        Name = "ManualImportBatchSummary", Classes = { "workspace-meta" }, TextTrimming = TextTrimming.CharacterEllipsis
    };
    private readonly Grid _dropContent = new();
    private readonly StackPanel _emptyDropBody = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _selectedDropBody = new() { Spacing = WorkspaceMetrics.Space8 };
    private readonly Grid _selectionHeader = new()
    {
        ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8,
        RowDefinitions = new RowDefinitions("Auto,Auto")
    };
    private readonly EqualWidthWrapPanel _pick = new() { FillLine = false };
    private readonly WrapPanel _switches = new() { ItemSpacing = WorkspaceMetrics.Space12, LineSpacing = WorkspaceMetrics.Space4 };
    private readonly ImportBody _body = new()
    {
        RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"), RowSpacing = WorkspaceMetrics.Space8
    };
    private readonly TextBlock _rootsLabel = new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-field-label" } };
    private readonly ListBox _roots = new()
    {
        Name = "ManualImportRoots", MaxHeight = 5 * WorkspaceMetrics.InputHeight + 4 * WorkspaceMetrics.Space4
    };
    private readonly Button _addFiles = new() { Name = "ManualImportAddFiles" };
    private readonly Button _addFolder = new() { Name = "ManualImportAddFolder" };
    private readonly CheckBox _subfolders = new() { Name = "ManualImportSubfolders" };
    private readonly CheckBox _otherFiles = new() { Name = "ManualImportOtherFiles" };
    private readonly ProgressBar _progress = new() { Name = "ManualImportProgress", Minimum = 0, Maximum = 1, IsVisible = false, Height = 4 };
    private readonly TextBlock _progressText = new() { Name = "ManualImportProgressText", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _counts = new() { Name = "ManualImportCounts", TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold, Classes = { "tnum" } };
    private readonly TextBlock _duplicateHint = new() { Name = "ManualImportDuplicateHint", TextWrapping = TextWrapping.Wrap, Classes = { "workspace-help" } };
    private readonly InspectorMediaGrid _list = new() { Name = "ManualImportList", MinHeight = 120 };
    private readonly DialogMediaStage _stage;
    private readonly IDisposable? _previewPrivacy;
    private readonly string? _profileDirectory;
    private ManualImportPlan? _renderedPlan;
    private string? _renderedLanguage;
    private readonly TextBlock _nameLabel;
    private readonly TextBox _name = new() { Name = "ManualImportBatchName", MaxLength = ManualImportCatalogStore.MaximumBatchNameLength };
    private readonly TextBlock _tagsLabel;
    private readonly WrapPanel _tagChips = new() { Name = "ManualImportTagChips", ItemSpacing = WorkspaceMetrics.Space8, LineSpacing = WorkspaceMetrics.Space8 };
    private readonly IdentitySuggestionBox _tagInput = new() { Name = "ManualImportTagInput", ReleaseEscape = true };
    private readonly Button _tagAdd = new() { Name = "ManualImportTagAdd", Classes = { "subtle", "ghost" } };
    private readonly TextBlock _error = new() { Name = "ManualImportError" };
    private readonly TextBlock _status = new() { Name = "ManualImportStatus", TextWrapping = TextWrapping.Wrap };
    private readonly Button _import = new() { Name = "ManualImportStart", Classes = { "primary" } };
    private readonly Button _cancel = new() { Name = "ManualImportCancel" };
    private readonly Button _showBatch = new() { Name = "ManualImportShowBatch", IsVisible = false };
    private readonly Button _close = new() { Name = "ManualImportClose" };
    private readonly SourceTagSuggestions _sources = new();
    private readonly TaskCompletionSource _lifetimeEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _closed;
    private bool _syncing;
    private bool _picking;
    private bool _hasRoots;
    private bool _hadTags;
    private string? _pickerErrorKey;
    private string? _selectionTarget;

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
    internal Action? ChangeTarget { get; }
    internal int MaximumDropRoots { get; set; } = ManualImportLimits.DefaultMaximumFiles;
    /// <summary>Test seams for the pickers; the defaults use this window's storage provider.</summary>
    internal Func<Task<IReadOnlyList<string>>>? ChooseFiles { get; set; }
    internal Func<Task<string?>>? ChooseFolder { get; set; }

    internal ManualImportDialog(ManualImportSession session, Func<string> targetFolder, Func<PrivateTagStoreSnapshot?> tagSnapshot,
        Func<MeowChan.Archive.BooruCatalogSnapshot?>? readSourceTags = null, Action? changeTarget = null,
        LocalPreviewPolicy? privacy = null, GalleryFitPreferences? fit = null, string? profileDirectory = null,
        ReaderInlineVideoController? video = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _tagSnapshot = tagSnapshot ?? throw new ArgumentNullException(nameof(tagSnapshot));
        _sources.Read = readSourceTags;
        ChangeTarget = changeTarget;
        _targetFolder = targetFolder ?? throw new ArgumentNullException(nameof(targetFolder));
        Name = "ManualImportDialog";
        _profileDirectory = profileDirectory;
        _previewPrivacy = privacy?.AttachTo(this);
        ThumbnailDecodeGate gate = new(ThumbnailDecodeGate.ArchiveSlots);
        _list.ConfigureDialogItems(gate);
        _list.PreviewAllowed = _ => IsVisible && _session.Stage == ManualImportStage.Ready;
        _stage = new("ManualImportStage", _list, gate, fit ?? new(), "media", video);
        PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty) RefreshPreviewVisibility();
        };
        _list.DialogActivate = () =>
        {
            if (_import.IsEnabled) _import.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        // Modals plan MD2: a modeless assistant on the list step (it keeps minimize and its taskbar entry), fitted to the
        // screen; the title stands in the title bar only.
        DialogWindow.Configure(this, DialogSize.L, modal: false);
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_progressText, AutomationLiveSetting.Polite);
        _status.Classes.Add("workspace-meta");
        AutomationProperties.SetLabeledBy(_target, _targetLabel);
        ToolTip.SetShowOnDisabled(_import, true);
        ScrollViewer.SetHorizontalScrollBarVisibility(_roots, ScrollBarVisibility.Disabled);
        _roots.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
        {
            Setters = { new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) }
        });
        _roots.ItemTemplate = new FuncDataTemplate<string>((root, _) =>
        {
            if (root == null) return new Panel();
            Grid row = new() { ColumnDefinitions = new("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8 };
            TextBlock text = new()
            {
                Text = root, TextTrimming = TextTrimming.LeadingCharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(text, root);
            Button remove = new() { Classes = { "ghost" } };
            WorkspaceIcons.MakeSquare(remove, WorkspaceIcons.Close, Texts.T("import.roots.remove", Path.GetFileName(root)));
            remove.Click += (_, _) =>
            {
                IReadOnlyList<string> roots = _session.Roots;
                for (int index = 0; index < roots.Count; index++)
                {
                    if (roots[index] != root) continue;
                    SetPickerError(null);
                    _session.RemoveRoot(index);
                    _addFiles.Focus();
                    break;
                }
            };
            Grid.SetColumn(remove, 1);
            row.Children.Add(text);
            row.Children.Add(remove);
            return row;
        });

        Grid header = (Grid)DialogSections.Header(null, _help, _changeTarget);
        Grid facts = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = WorkspaceMetrics.Space8,
            Children = { _targetLabel, _target } };
        Grid.SetColumn(_target, 1);
        header.Children.Insert(0, facts);
        _help.Source = () => new HelpContent(Texts.T("import.title"), [Texts.T("import.intro")], []);
        _changeTarget.Click += (_, _) =>
        {
            if (_session.Stage != ManualImportStage.Importing) ChangeTarget?.Invoke();
        };

        _pick.Children.Add(_addFiles);
        _pick.Children.Add(_addFolder);
        _switches.Children.Add(_subfolders);
        _switches.Children.Add(_otherFiles);
        _dropEmpty.NarrowWidth = 560;
        _dropEmpty.HostHorizontalInset = 2 * (WorkspaceMetrics.Space16 + WorkspaceMetrics.Space12);
        _emptyDropBody.Children.Add(_dropEmpty);
        _emptyDropBody.Children.Add(_pick);
        _pick.HorizontalAlignment = HorizontalAlignment.Center;
        _rootsLabel.VerticalAlignment = VerticalAlignment.Center;
        _selectionHeader.Children.Add(_rootsLabel);
        _selectedDropBody.Children.Add(_selectionHeader);
        _dropZone.SizeChanged += (_, e) => ArrangeSelectionHeader(e.NewSize.Width);
        _selectedDropBody.Children.Add(_roots);
        Rectangle outline = new() { Classes = { "dialog-drop-outline" }, IsHitTestVisible = false };
        Thickness inset = new(WorkspaceMetrics.Space12);
        _emptyDropBody.Margin = _selectedDropBody.Margin = inset;
        _dropContent.Children.Add(new Rectangle { Classes = { "dialog-drop-tint" }, IsHitTestVisible = false });
        _dropContent.Children.Add(outline);
        _dropContent.Children.Add(_emptyDropBody);
        _dropZone.Child = _dropContent;

        Grid previewBody = new() { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,0,*"), RowSpacing = WorkspaceMetrics.Space4 };
        previewBody.RowDefinitions[5].MinHeight = _list.MinHeight;
        Control[] previewParts = [_progress, _progressText, _counts, _duplicateHint, _list];
        for (int i = 0; i < previewParts.Length; i++)
        {
            Grid.SetRow(previewParts[i], previewParts[i] == _list ? 5 : i);
            previewBody.Children.Add(previewParts[i]);
        }
        _stage.HostAbove(previewBody, 4);
        Border previewCard = new() { Child = previewBody, Classes = { "dialog-section-card" }, ClipToBounds = true };
        void RefreshPreviewCard()
        {
            previewCard.IsVisible = previewParts.Any(part => part.IsVisible);
            _body.RowDefinitions[1].MinHeight = _list.IsVisible ? _list.MinHeight : 0;
        }
        foreach (Control part in previewParts)
            part.PropertyChanged += (_, e) => { if (e.Property == Visual.IsVisibleProperty) RefreshPreviewCard(); };

        Grid tagRow = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8,
            Children = { _tagInput, _tagAdd }
        };
        Grid.SetColumn(_tagAdd, 1);
        StackPanel nameField = DialogSections.Field("", _name);
        _nameLabel = (TextBlock)nameField.Children[0];
        StackPanel tagField = DialogSections.Field("", tagRow);
        _tagsLabel = (TextBlock)tagField.Children[0];
        AutomationProperties.SetLabeledBy(_tagInput, _tagsLabel);
        _nameLabel.TextWrapping = _tagsLabel.TextWrapping = TextWrapping.Wrap;
        tagField.Children.Insert(1, new ScrollViewer
        {
            Content = _tagChips, MaxHeight = 96, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        Grid batchHeader = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = WorkspaceMetrics.Space8,
            Children = { _batchHeading, _batchSummary } };
        Grid.SetColumn(_batchSummary, 1);
        _batchSummary.VerticalAlignment = VerticalAlignment.Center;
        _batchSection.Header = batchHeader;
        _batchSection.Content = new StackPanel { Spacing = WorkspaceMetrics.Space8, Children = { nameField, tagField } };

        Grid.SetRow(_dropZone, 1);
        Grid.SetRow(previewCard, 1);
        Grid.SetRow(_switches, 2);
        Grid.SetRow(_batchSection, 3);
        _body.Children.Add(_dropZone);
        _body.Children.Add(previewCard);
        _body.Children.Add(_switches);
        _body.Children.Add(_batchSection);
        Border footer = DialogFooter.Build(_import, [_cancel, _close], _status, statusAbove: true, leading: [_showBatch], order: DialogButtonOrder.PrimaryRight);
        Border bodyInset = DialogFrame.Body(_body);
        Grid frame = DialogFrame.Build(header, bodyInset, footer, DialogFrame.ErrorStrip(_error), fillBody: true);
        // Keep the preview bounded when the outer scroll is needed at small heights or for a long batch section.
        ScrollViewer bodyScroll = frame.Children.OfType<ScrollViewer>().Single();
        bodyScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        bodyScroll.SizeChanged += (_, e) => _body.FitHeight(e.NewSize.Height - bodyInset.Padding.Top - bodyInset.Padding.Bottom);
        bodyInset.PropertyChanged += (_, e) =>
        {
            if (e.Property == Border.PaddingProperty)
                _body.FitHeight(bodyScroll.Bounds.Height - bodyInset.Padding.Top - bodyInset.Padding.Bottom);
        };
        DialogWindow.Frame(this, frame, modal: false, captionName: "ManualImportChrome");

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
            _import.IsDefault = _import.IsEnabled = _session.CanImport;
            RefreshBatchSection();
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
            if (_stage.Dismiss()) return true;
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
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);
        Opened += OnOpened; Activated += OnActivated; Closed += OnClosed;
        _session.Updated += OnSessionUpdated;
        _session.ProgressUpdated += OnSessionProgressUpdated;
        Texts.Changed += OnLanguageChanged;
        Refresh();
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        _sources.Load();
        _addFiles.Focus();
    }

    private void OnActivated(object? sender, EventArgs e) => RefreshTarget();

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
        SetDragOver(e.DragEffects != DragDropEffects.None);
        e.Handled = true;
    }

    private void OnDragLeave(object? sender, DragEventArgs e) => SetDragOver(false);

    private void OnDrop(object? sender, DragEventArgs e)
    {
        SetDragOver(false);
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
        _targetLabel.Text = Texts.T("import.target.label");
        _changeTarget.Content = Texts.T("import.target.change");
        string changeTip = Texts.T("import.target.change.tip");
        ToolTip.SetTip(_changeTarget, changeTip);
        AutomationProperties.SetHelpText(_changeTarget, changeTip);
        _changeTarget.IsVisible = ChangeTarget != null;
        _changeTarget.IsEnabled = _session.Stage != ManualImportStage.Importing;
        RefreshTarget();
        _help.Refresh();
        RefreshDropZone();
        _rootsLabel.Text = Texts.T("import.roots", _session.Roots.Count);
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
        if (_roots.ItemsSource is not string[] shownRoots || !shownRoots.SequenceEqual(_session.Roots) || _renderedLanguage != Texts.Language)
            _roots.ItemsSource = _session.Roots.ToArray();
        _roots.IsEnabled = editable;
        AutomationProperties.SetName(_roots, _rootsLabel.Text);
        _addFiles.IsEnabled = _addFolder.IsEnabled = _subfolders.IsEnabled = _otherFiles.IsEnabled = editable;
        _name.IsEnabled = _tagInput.IsEnabled = _tagAdd.IsEnabled = editable;
        RefreshBatchSection();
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
        _tagChips.IsVisible = _tagChips.Children.Count > 0;

        RefreshProgress();
        ManualImportPlan? plan = _session.Plan;
        _counts.IsVisible = plan != null;
        _counts.Text = plan == null ? string.Empty : Texts.T("import.counts", _session.NewCount, _session.LinkedCount,
            _session.UnsupportedCount, _session.UnreadableCount);
        AutomationProperties.SetName(_counts, _counts.Text);
        _duplicateHint.IsVisible = plan != null && (!plan.DuplicateCheckComplete || _session.LinkedCount > 0);
        _duplicateHint.Text = plan == null ? string.Empty : !plan.DuplicateCheckComplete ? Texts.T("import.dedupe.incomplete") : Texts.T("import.dedupe.linked");
        if (!ReferenceEquals(plan, _renderedPlan) || _renderedLanguage != Texts.Language)
        {
            bool samePlan = ReferenceEquals(plan, _renderedPlan);
            _renderedPlan = plan;
            _renderedLanguage = Texts.Language;
            InspectorDialogMediaItem[] rows = plan?.Items.OrderBy(item => item.Disposition)
                .Select(item => new InspectorDialogMediaItem(item, item.Name,
                    string.Join(" · ", ManualImportSession.KindText(item.Kind), ManualImportSession.Size(item.Length)),
                    ManualImportSession.StatusText(item), () => ImportPreview(item, _profileDirectory))).ToArray() ?? [];
            _list.SetDialogItems(rows, samePlan ? _list.SelectedIndex : -1);
        }
        RefreshPreviewVisibility();
        _stage.Localize();
        _list.IsVisible = plan is { Items.Count: > 0 };
        AutomationProperties.SetName(_list, Texts.T("import.list"));

        bool done = _session.Stage == ManualImportStage.Done;
        _import.IsVisible = !done;
        _import.IsEnabled = _session.CanImport;
        _import.IsDefault = _import.IsEnabled && !done;
        _import.Content = plan == null ? Texts.T("import.start.idle")
            : _session.NewCount > 0 ? Texts.Count("import.start", _session.NewCount) : Texts.T("import.start.linkOnly");
        string? importTip = plan == null ? Texts.T("import.start.idle.tip") : null;
        ToolTip.SetTip(_import, importTip);
        AutomationProperties.SetHelpText(_import, importTip);
        AutomationProperties.SetName(_import, _import.Content as string ?? string.Empty);
        _cancel.IsVisible = _session.Busy;
        _close.Classes.Set("primary", done);
        _showBatch.IsVisible = done && _session.Outcome is { Batch: var batch } && batch.Count(ManualImportItemState.Committed) > 0 && ShowBatch != null;

        RefreshStatus();
    }

    internal static GalleryEntry? ImportPreview(ManualImportCandidate item, string? profileDirectory)
    {
        if (!item.Importable || item.Sha256 is not { Length: 64 } sha
            || item.Kind is not (SavedMediaKind.Image or SavedMediaKind.Video)) return null;
        string directory = Path.GetDirectoryName(item.SourcePath)!;
        MediaAssetReference asset = new(sha, sha, "original", item.Name, item.SourcePath, item.Length, sha, string.Empty, null, true);
        var manifest = new MediaAssetSnapshot(directory, MediaManifestStatus.Available, null, null, [asset]).ForProfile(profileDirectory);
        return new GalleryEntry(new(new ResourceId("manual-import", "local", "selection"), directory, sha),
            manifest, asset, null, null, false, true);
    }

    private void RefreshPreviewVisibility()
    {
        bool canPreview = IsVisible && _session.Stage == ManualImportStage.Ready;
        _list.SetDecodePaused(!canPreview);
        if (canPreview) _stage.Refresh();
        else _stage.Clear();
    }

    private void RefreshTarget()
    {
        if (_closed) return;
        string folder = _targetFolder();
        _target.Text = folder;
        ToolTip.SetTip(_target, folder);
        if (_session.Stage is ManualImportStage.Importing or ManualImportStage.Done) return;
        bool changed = _selectionTarget != null && !string.Equals(_selectionTarget, folder, StringComparison.Ordinal);
        _selectionTarget = folder;
        // The planner checks selected paths against the download folder, so an old preview cannot be reused for a new target.
        if (changed && _session.Roots.Count > 0)
        {
            _session.Recheck();
            _import.IsEnabled = _session.CanImport;
        }
    }

    private void RefreshDropZone()
    {
        bool selected = _session.Roots.Count > 0;
        if (_hasRoots != selected)
        {
            bool filesFocused = _addFiles.IsFocused, folderFocused = _addFolder.IsFocused;
            _hasRoots = selected;
            ((Panel)_pick.Parent!).Children.Remove(_pick);
            ((Panel)_switches.Parent!).Children.Remove(_switches);
            _dropContent.Children.Remove(selected ? _emptyDropBody : _selectedDropBody);
            if (selected)
            {
                _selectionHeader.Children.Add(_pick);
                _selectedDropBody.Children.Add(_switches);
                _dropContent.Children.Add(_selectedDropBody);
            }
            else
            {
                _emptyDropBody.Children.Add(_pick);
                _body.Children.Add(_switches);
                _dropContent.Children.Add(_emptyDropBody);
            }
            ArrangeSelectionHeader(_dropZone.Bounds.Width);
            Grid.SetRow(_dropZone, selected ? 0 : 1);
            _dropZone.Classes.Set("has-roots", selected);
            if (filesFocused) _addFiles.Focus();
            if (folderFocused) _addFolder.Focus();
        }
        if (_session.Busy || _session.Stage == ManualImportStage.Done) SetDragOver(false);
        _dropEmpty.Show(Texts.T("import.drop.text"), title: Texts.T(_dropZone.Classes.Contains("dragover") ? "import.drop.active" : "import.drop.title"));
        ToolTip.SetTip(_dropZone, selected ? Texts.T("import.drop.more") : null);
    }

    private void ArrangeSelectionHeader(double width)
    {
        bool narrow = width < 560 - 2 * WorkspaceMetrics.Space16;
        Grid.SetRow(_pick, _hasRoots && narrow ? 1 : 0);
        Grid.SetColumn(_pick, _hasRoots && !narrow ? 1 : 0);
        Grid.SetColumnSpan(_pick, _hasRoots && narrow ? 2 : 1);
        _pick.HorizontalAlignment = !_hasRoots ? HorizontalAlignment.Center
            : narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    private void SetDragOver(bool accepted)
    {
        _dropZone.Classes.Set("dragover", accepted);
        _dropEmpty.Title = Texts.T(accepted ? "import.drop.active" : "import.drop.title");
    }

    private void RefreshBatchSection()
    {
        _batchSection.IsVisible = _session.Stage != ManualImportStage.Done;
        _batchHeading.Text = Texts.T("import.batch.section");
        bool hasTags = _session.Tags.Count > 0;
        _batchSummary.Text = _session.BatchName + " · " + (hasTags ? string.Join(", ", _session.Tags) : Texts.T("import.tags.none"));
        ToolTip.SetTip(_batchSummary, _batchSummary.Text);
        if (!_session.BatchNameValid || hasTags && !_hadTags) _batchSection.IsExpanded = true;
        _hadTags = hasTags;
    }

    // The scroll presenter measures vertically without a limit. Give the grid the viewport so the list can
    // virtualize, and let its desired height exceed that viewport when the other rows need more space.
    private sealed class ImportBody : Grid
    {
        private double _viewport;

        internal void FitHeight(double viewport)
        {
            viewport = Math.Max(0, viewport);
            if (_viewport == viewport) return;
            _viewport = viewport;
            InvalidateMeasure();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double height = double.IsFinite(availableSize.Height) ? availableSize.Height : _viewport;
            Size desired = base.MeasureOverride(new Size(availableSize.Width, height));
            return new Size(desired.Width, Math.Max(desired.Height, height));
        }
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
        SetDragOver(false);
        try
        {
            // A running check stops; a running copy stops at once (finished files stay, the file in progress is not kept).
            _session.Cancel();
            _list.SetDecodePaused(true);
            _stage.Dispose();
            _previewPrivacy?.Dispose();
            _session.Updated -= OnSessionUpdated;
            _session.ProgressUpdated -= OnSessionProgressUpdated;
            Texts.Changed -= OnLanguageChanged;
            _tagInput.Dispose(); _sources.End();
            _addFiles.Click -= OnAddFiles; _addFolder.Click -= OnAddFolder;
            _import.Click -= OnImport; _cancel.Click -= OnCancel; _close.Click -= OnClose; _showBatch.Click -= OnShowBatch; _tagAdd.Click -= OnTagAdd;
            _tagInput.RemoveHandler(KeyDownEvent, OnTagKey); RemoveHandler(KeyDownEvent, OnKey);
            RemoveHandler(DragDrop.DragOverEvent, OnDragOver); RemoveHandler(DragDrop.DragLeaveEvent, OnDragLeave);
            RemoveHandler(DragDrop.DropEvent, OnDrop);
            Opened -= OnOpened; Activated -= OnActivated; Closed -= OnClosed;
        }
        finally { _lifetimeEnded.TrySetResult(); }
    }

    public void Dispose() => OnClosed(this, EventArgs.Empty);
}
