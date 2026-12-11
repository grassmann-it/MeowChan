using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Tags;
using Ursa.Controls;

namespace MeowChan.Desktop;

internal sealed record BottomMediaActions(Func<Task>? Location = null, Func<Task>? Post = null,
    Func<Task>? Folder = null, Func<Task>? CopyLink = null, Func<Task>? Gallery = null);

internal sealed partial class ReaderMediaSidebar
{
    private readonly StackPanel _metadataBody = new();
    private readonly StackPanel _bottomDetails = new() { Name = "ReaderMediaSidebarBottomDetails", Spacing = WorkspaceMetrics.Space12 };
    private readonly StackPanel _bottomDecisions = new();
    private readonly WrapPanel _bottomRating = new() { ItemSpacing = WorkspaceMetrics.Space4 };
    private readonly BottomMediaColumns _bottomColumns = new();
    private readonly ContentControl _bottomTagSlot = new();
    private readonly ActionToolBar _bottomActions = new() { Name = "ReaderMediaSidebarBottomActions", Padding = default, BorderThickness = default };
    private readonly Button _bottomGallery = new(), _bottomPost = new(), _bottomFolder = new(), _bottomCopyLink = new();
    private BottomMediaActions _bottomHandlers = new();
    private string? _bottomPostNumber;
    private Func<bool>? _bottomTagsCurrent;
    private Func<QuickTagPopoverOptions>? _bottomTagOptions;
    private MediaTagSubject? _bottomTagSubject;
    private MediaSelectionTagServices? _bottomTagServices;
    private Action? _bottomTagsChanged;
    private CancellationTokenSource? _bottomTagLifetime;
    private bool _bottomTagAttempted;
    private GalleryEntry? _bottomVideoEntry;
    private CancellationTokenSource? _bottomVideoRead;
    private bool _bottomVideoAttempted;
    private bool _inlineFocusRequested;
    private readonly bool _stageFacts;
    private readonly bool _keepInlineEditor;
    private readonly bool _bottomColorLabelOnly;
    private Action? _configureBottomColorLabel;

    private MediaPostDock? _mediaPostDock;

    internal void AttachMediaPostDock(Func<Control, Button, Button, Button, MediaPostDock> create)
    {
        UseDockStage();
        UseDockStageHeader(_rateAndTagButton, _headerFavorite, Open, InfoToggle);
        _headerFavorite.SetCaption(null);
        int index = _layout.Children.IndexOf(_bottomColumns);
        _layout.Children.RemoveAt(index);
        Grid.SetRow(_bottomColumns, 0);
        _mediaPostDock = create(_bottomColumns, _rateAndTagButton, _headerFavorite, Open);
        Grid.SetRow(_mediaPostDock, 1);
        _layout.Children.Insert(index, _mediaPostDock);
        _edge.IsVisible = false;
        PositionBars();
    }

    private void UseDockStageHeader(params Button[] stageActions)
    {
        if (_closeFace.Child is ThemeVariantScope scope) scope.Child = null;
        _closeFace.Child = null;
        _header.RestoreClose(Close);
        _header.UseMediaStageHeader(stageActions);
        SettingsButton.Classes.Add("ghost");
        SettingsButton.Content = CommandBindings.NamedIcon("more-horizontal");
        _dockStageHeader = true;
        _headBar[!BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Panel");
        PositionBars();
        UpdateInfoLayout();
    }

    internal void DescribeMediaHeader(string? location)
    {
        _header.DescribeMediaLocation(location);
    }

    internal void SetBottomActions(BottomMediaActions actions, string? postNumber = null)
    {
        _bottomHandlers = actions;
        _bottomPostNumber = postNumber;
        if (!_presentingMetadata && !_readingMetadata) RefreshAdditionalFacts();
        UpdateBottomActions();
    }

    internal void SetBottomTagTarget(MediaTagSubject? subject, MediaSelectionTagServices? services = null,
        Func<QuickTagPopoverOptions>? options = null, Func<bool>? current = null, Action? changed = null)
    {
        if (_bottomTagSubject != subject || !ReferenceEquals(_bottomTagServices, services)) ClearBottomTagEditor();
        _bottomTagSubject = subject;
        _bottomTagServices = services;
        _bottomTagOptions = options;
        _bottomTagsCurrent = current;
        _bottomTagsChanged = changed;
        UpdateBottomTags();
    }

    private void InitializeBottomDetails()
    {
        _bottomColumns.Configure(_card, _details, BottomPictureAspect, () => _videoRow.DesiredSize.Height + _stripRow.DesiredSize.Height);
        _bottomDetails.Margin = new Thickness(WorkspaceMetrics.Space4, WorkspaceMetrics.Space8, WorkspaceMetrics.Space12, WorkspaceMetrics.Space8);
        _bottomDecisions.Children.Add(_bottomRating);
        _bottomDetails.Children.AddRange([_bottomDecisions, _bottomTagSlot, _bottomActions]);
        _bottomTagSlot.IsVisible = false;
        Grid.SetRow(_bottomColumns, 1);
        _layout.Children.Remove(_card);
        _bottomColumns.Children.Add(_card);
        _layout.Children.Insert(0, _bottomColumns);
        _bottomActions.Items.Add(_bottomGallery);
        _bottomActions.Items.Add(_bottomPost);
        _bottomActions.Items.Add(_bottomFolder);
        _bottomActions.Items.Add(_bottomCopyLink);
        Bind(_bottomGallery, "ReaderMediaSidebarBottomGallery", "gallery.open", () => _bottomHandlers.Gallery ?? (() =>
        {
            Open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return Task.CompletedTask;
        }));
        Bind(_bottomPost, "ReaderMediaSidebarBottomPost", "gallery.show-in-thread", () => _bottomHandlers.Post);
        Bind(_bottomFolder, "ReaderMediaSidebarBottomFolder", "media.show-in-folder", () => _bottomHandlers.Folder);
        Bind(_bottomCopyLink, "ReaderMediaSidebarBottomCopyLink", "post.copy-link", () => _bottomHandlers.CopyLink);
        _bottomActions.UseLabelPlan(new("media.bottom.details", [], ["gallery.open", "gallery.show-in-thread", "media.show-in-folder", "post.copy-link"], []));
        Open.PropertyChanged += (_, e) => { if (e.Property == IsEnabledProperty || e.Property == IsVisibleProperty) UpdateBottomActions(); };

        void Bind(Button button, string name, string id, Func<Func<Task>?> action)
        {
            button.Name = name;
            AutomationProperties.SetAutomationId(button, name);
            button.Classes.Add("panel-action");
            WorkViewElement.SetId(button, id);
            ToolBar.SetOverflowMode(button, OverflowMode.AsNeeded);
            button.Click += (_, _) => RunBottomAction(action(), id);
            TrackDecisionPress(button);
        }
    }

    private void LocalizeBottomActions()
    {
        CommandBindings.ApplyClickOnlyLabel(_bottomGallery, "gallery.open", Texts.T("workview.overview.page.gallery"));
        CommandBindings.ApplyClickOnlyLabel(_bottomPost, "gallery.show-in-thread", Texts.T("media.fact.goToPost"));
        CommandBindings.ApplyClickOnlyLabel(_bottomFolder, "media.show-in-folder", Texts.T("folderSource.add.folder"));
        CommandBindings.ApplyClickOnlyLabel(_bottomCopyLink, "post.copy-link", Texts.T("reader.thread.copyLink"));
    }

    private void UpdateBottomActions()
    {
        _bottomGallery.IsVisible = _bottomHandlers.Gallery != null || !_frameOnly && Open.IsVisible;
        _bottomGallery.IsEnabled = _bottomHandlers.Gallery != null || Open.IsEnabled;
        _bottomPost.IsVisible = _bottomHandlers.Post != null;
        _bottomFolder.IsVisible = _bottomHandlers.Folder != null;
        _bottomCopyLink.IsVisible = _bottomHandlers.CopyLink != null;
    }

    private void RunBottomAction(Func<Task>? action, string id)
    {
        if ((!_horizontalContentApplied && !FactsFlyout.IsOpen) || !IsEffectivelyVisible || action == null) return;
        OpenActions.Start(action, id);
    }

    private Button BottomFactLink(string name, string text, Func<Task> action)
    {
        Button link = new()
        {
            Name = name, Classes = { "link" }, Padding = default, MinHeight = 0, MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Left,
            Content = new TrimTipTextBlock { Text = text, Classes = { "workspace-body-text" },
                TextWrapping = TextWrapping.Wrap, MaxLines = 2 }
        };
        link.Click += (_, _) => RunBottomAction(action, name);
        return link;
    }

    private void AddBottomPostFact()
    {
        string? number = _bottomPostNumber;
        if (string.IsNullOrWhiteSpace(number)) return;
        string label = Texts.T("media.fact.post");
        if (_bottomHandlers.Post is { } post)
            _extraGrid.AddControl(label, BottomFactLink("ReaderMediaSidebarPostLink", number, post));
        else _extraGrid.Add(label, number);
    }

    private void AddBottomHash(string hash)
    {
        string label = Texts.T("media.fact.sha256");
        Control value = MediaFactGrid.CreateValue(label, hash.Length > 16 ? hash[..12] + "…" + hash[^4..] : hash,
            "ReaderMediaSidebarHash", fullValue: hash);
        string copyLabel = Texts.T("media.fact.copyHash");
        Button copy = new()
        {
            Name = "ReaderMediaSidebarCopyHash",
            Classes = { "panel-action", "command-icon" },
            Content = CommandBindings.NamedIcon("copy"),
            Command = new DelegateCommand(() => RunBottomAction(() => MenuClipboard.CopyAsync(this, hash), "panel.copy-value"))
        };
        AutomationProperties.SetName(copy, copyLabel);
        AutomationProperties.SetHelpText(copy, copyLabel);
        ToolTip.SetTip(copy, copyLabel);
        Grid.SetColumn(copy, 1);
        _extraGrid.AddControl(label, new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space4, Children = { value, copy } });
    }

    private double? BottomPictureAspect() => _videoSize is { } video && video.Height > 0 ? (double)video.Width / video.Height
        : _videoFrame?.Aspect ?? (Load.ShownSource is { Height: > 0 } source ? (double)source.Width / source.Height
        : _bitmap is { PixelSize.Height: > 0 } picture ? (double)picture.PixelSize.Width / picture.PixelSize.Height : null);

    private void UpdateBottomTags()
    {
        if (!_horizontalContentApplied || _readingMetadata || _presentingMetadata || !IsEffectivelyVisible || !this.IsAttachedToVisualTree()) return;
        if (_adaptiveDock != null && _cancelTagEditor != null) return;
        if (!CanUseMediaActions || _bottomTagSubject == null || _bottomTagServices == null || _bottomTagsCurrent?.Invoke() == false)
        {
            ClearBottomTagEditor();
            return;
        }
        if (!_bottomTagAttempted && _bottomTagLifetime == null)
            OpenActions.Start(LoadBottomTagEditorAsync, "media.sidebar.inline-tags");
    }

    private async Task LoadBottomTagEditorAsync()
    {
        if (_bottomTagSubject is not { } subject || _bottomTagServices is not { } services) return;
        _bottomTagAttempted = true;
        using CancellationTokenSource lifetime = new();
        _bottomTagLifetime = lifetime;
        CancellationToken token = lifetime.Token;
        bool Current() => !token.IsCancellationRequested && (_horizontalContentApplied
                || _adaptiveDock != null && _bottomTagSlot.Content is QuickTagSurface)
            && IsEffectivelyVisible
            && CanUseMediaActions && _bottomTagsCurrent?.Invoke() != false;
        Action? refreshHost = _bottomTagsChanged;
        bool changed = false;
        GalleryTagPanelSuggestions? ranking = null;
        QuickTagSurface? surface = null;
        Action? ready = null;
        try
        {
            QuickTagPopoverOptions options = _bottomTagOptions?.Invoke() ?? QuickTagPopoverOptions.Defaults(TagContext.Empty);
            ranking = options.Suggestions as GalleryTagPanelSuggestions;
            IQuickTagTarget target = await Task.Run(() => QuickTagTarget.For(new MediaTagSession(subject, services.Load,
                (name, medium, ct) => services.DefineAndSetMany(name, [medium], null, ct),
                (tag, medium, assigned, ct) => services.SetMany(tag, [medium], assigned, null, ct))), token);
            if (!Current() || target.Snapshot == null) return;
            using QuickTagSession session = options.NewSession(target);
            using QuickTagSurface editor = new(session, options.Quick, "ReaderMediaSidebarInlineTags", inline: true)
            {
                FocusOnAttach = false, ShortcutContext = _decision.KeyContext ?? "gallery", ReadSourceTags = options.ReadSourceTags,
                CanEditTarget = () => !_readingMetadata && Current(), CanUndoTarget = Current, WriteToken = token,
                VerifyBeforeWriteAsync = async ct => Current() && await VerifyImageActionAsync(ct) && Current()
            };
            surface = editor;
            if (TopLevel.GetTopLevel(this) is MainWindow window) editor.FilterMediaByTag = window.FilterFromOwnedTag;
            if (options.Suggestions is { } suggestions) editor.Suggestions = suggestions;
            if (ranking != null)
            {
                ready = () => Dispatcher.UIThread.Post(() => { if (Current()) editor.Refresh(); }, DispatcherPriority.Background);
                ranking.Ready += ready;
                ranking.Warm(target.Snapshot);
            }
            session.Applied += change =>
            {
                changed = true;
                if (change.Assigned) options.Recent?.Touch(change.Tag);
            };
            session.Updated += () => changed |= target.Undone;
            _bottomTagSlot.Content = editor;
            _bottomTagSlot.IsVisible = true;
            _allTags.IsVisible = false;
            if (_inlineFocusRequested) editor.FocusField();
            _inlineFocusRequested = false;
            TaskCompletionSource dismissed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = token.Register(() => dismissed.TrySetResult());
            await dismissed.Task;
            if (changed) refreshHost?.Invoke();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ranking != null && ready != null) ranking.Ready -= ready;
            ranking?.Dispose();
            if (surface != null && ReferenceEquals(_bottomTagSlot.Content, surface)) RemoveBottomTagSurface();
            if (ReferenceEquals(_bottomTagLifetime, lifetime)) _bottomTagLifetime = null;
        }
    }

    private void ClearBottomTagEditor()
    {
        CancellationTokenSource? lifetime = _bottomTagLifetime;
        _bottomTagLifetime = null;
        _bottomTagAttempted = false;
        _inlineFocusRequested = false;
        lifetime?.Cancel();
        RemoveBottomTagSurface();
    }

    private void RemoveBottomTagSurface()
    {
        _bottomTagSlot.Content = null;
        _bottomTagSlot.IsVisible = false;
        _allTags.IsVisible = _horizontalContentApplied && _allTags.Children.Count > 0;
    }

    internal void SetBottomVideoEntry(string key, GalleryEntry entry, TimeSpan? posterDuration = null)
    {
        if (_mediumKey != key || entry.Kind != SavedMediaKind.Video) return;
        _bottomVideoEntry = entry;
        if (ShowsVideoFacts && posterDuration is { } duration && _videoDuration != duration)
        {
            _videoDuration = duration;
            RefreshFacts();
        }
        UpdateBottomVideoFacts();
    }

    private bool ShowsVideoFacts => FactsFlyout.IsOpen;

    private void UpdateBottomVideoFacts()
    {
        if (!ShowsVideoFacts || !IsEffectivelyVisible || !this.IsAttachedToVisualTree()
            || _bottomVideoEntry is not { } entry) return;
        if (VideoPosterCache.TryGetInfo(entry.Asset, out var cached))
        {
            Present(cached);
            return;
        }
        if (_bottomVideoAttempted || _bottomVideoRead != null || _videoDuration != null || !CanUseMediaActions
            || entry.Asset.Length > Config.MediaDecoderOptions.Current.VideoBytes) return;
        _bottomVideoAttempted = true;
        OpenActions.Start(ReadAsync, "media.sidebar.video-facts");

        async Task ReadAsync()
        {
            using CancellationTokenSource read = new();
            _bottomVideoRead = read;
            try
            {
                ReaderHoverVideoInfo info = await Task.Run(() => ReaderHoverVideoFrames.ReadInfoAsync(entry, read.Token), read.Token);
                if (!read.IsCancellationRequested && ShowsVideoFacts && IsEffectivelyVisible && CanUseMediaActions)
                    Present(info);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
            {
                Serilog.Log.Debug(error, "Could not read bottom media video facts");
            }
            finally
            {
                if (ReferenceEquals(_bottomVideoRead, read)) _bottomVideoRead = null;
            }
        }

        void Present(ReaderHoverVideoInfo info)
        {
            if (info.DurationMs <= 0 || info.DurationMs > TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerMillisecond
                || info.Width > int.MaxValue || info.Height > int.MaxValue) return;
            TimeSpan duration = TimeSpan.FromTicks(info.DurationMs * TimeSpan.TicksPerMillisecond);
            (int Width, int Height)? size = info.Width > 0 && info.Height > 0 ? ((int)info.Width, (int)info.Height) : null;
            if (_videoDuration == duration && (_videoSize == size || size == null)) return;
            _videoDuration = duration;
            _videoSize = size ?? _videoSize;
            RefreshFacts();
        }
    }

    private void CancelBottomVideoRead()
    {
        _bottomVideoRead?.Cancel();
        _bottomVideoRead = null;
        _bottomVideoAttempted = false;
    }

    internal bool IsInlineTagSource(object? source) => source is Visual visual && InBar(_bottomTagSlot, visual);

    private sealed class BottomMediaColumns : Panel
    {
        private Control _picture = null!, _details = null!;
        private Func<double?> _aspect = null!;
        private Func<double> _controlsHeight = null!;
        internal bool HasDetails { get; set; }

        internal void Configure(Control picture, Control details, Func<double?> aspect, Func<double> controlsHeight)
        {
            _picture = picture;
            _details = details;
            _aspect = aspect;
            _controlsHeight = controlsHeight;
        }

        internal static double PictureWidth(Size size, double? aspect, double controlsHeight)
        {
            double usable = Math.Max(0, size.Width - WorkspaceMetrics.Space12);
            double cap = usable * 0.55;
            return aspect is > 0 && double.IsFinite(size.Height)
                ? Math.Clamp(Math.Max(0, size.Height - controlsHeight) * aspect.Value, Math.Min(96, cap), cap)
                : usable * 0.45;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            if (!HasDetails)
            {
                _picture.Measure(availableSize);
                return _picture.DesiredSize;
            }
            double width = double.IsFinite(availableSize.Width) ? availableSize.Width : AdaptiveMediaDockRules.HorizontalContentMinimumWidth;
            Size space = new(width, availableSize.Height);
            double picture = PictureWidth(space, _aspect(), 0);
            _picture.Measure(new Size(picture, space.Height));
            double fitted = PictureWidth(space, _aspect(), _controlsHeight() + _picture.Margin.Top + _picture.Margin.Bottom);
            if (fitted != picture) _picture.Measure(new Size(fitted, space.Height));
            _details.Measure(new Size(Math.Max(0, width - fitted - WorkspaceMetrics.Space12), space.Height));
            return new Size(width, double.IsFinite(space.Height) ? space.Height : Math.Max(_picture.DesiredSize.Height, _details.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (!HasDetails)
            {
                _picture.Arrange(new Rect(finalSize));
                return finalSize;
            }
            double picture = PictureWidth(finalSize, _aspect(), _controlsHeight() + _picture.Margin.Top + _picture.Margin.Bottom);
            _picture.Arrange(new Rect(0, 0, picture, finalSize.Height));
            double detailsStart = picture + WorkspaceMetrics.Space12;
            _details.Arrange(new Rect(detailsStart, 0, Math.Max(0, finalSize.Width - detailsStart), finalSize.Height));
            return finalSize;
        }
    }
}
