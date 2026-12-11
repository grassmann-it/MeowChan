using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal sealed partial class ReaderMediaSidebar
{
    private MediaStageLayout? _sectionLayout;
    private MediaInfoSections? _sections;
    private MediaInfoSection? _tagsSection, _fileSection;
    private MediaSectionPreferences _sectionPreferences = new();
    private Action<MediaSectionPreferences>? _saveSections;
    private bool _sectionsObscured, _sectionRefreshQueued;
    private Func<Control>? _buildSectionTags;
    private Func<bool>? _sectionTagsCurrent;
    private Action<bool>? _sectionExposure;
    private HashSet<TagId> _sectionSeenTags = new();
    private int _sectionTagPresentationRevision = -1;
    private string? _sectionTagAnnouncement;
    private (string Dimensions, long? Bytes, TimeSpan? Duration, long? SourceBytes)? _sectionFacts;
    private bool _sectionWasExposed;
    private LocalPreviewScope? _sectionPrivacy;

    internal MediaInfoSection CreatePostSection() => new(MediaInfoSectionKind.Post, "media.sections.post");

    private MediaInfoSections CreateStageSections(MediaInfoSection? post)
    {
        _tagsSection = new(MediaInfoSectionKind.Tags, "media.sections.tags");
        _fileSection = new(MediaInfoSectionKind.File, "media.fact.file");
        _sections = post == null ? new(_tagsSection, _fileSection) : new(_tagsSection, post, _fileSection);
        foreach (MediaInfoSection section in _sections.Sections)
        {
            section.ExpandedChanged = expanded =>
            {
                _sectionPreferences = section.Kind switch
                {
                    MediaInfoSectionKind.Tags => _sectionPreferences with { TagsExpanded = expanded },
                    MediaInfoSectionKind.Post => _sectionPreferences with { PostExpanded = expanded },
                    _ => _sectionPreferences with { FileExpanded = expanded }
                };
                _saveSections?.Invoke(_sectionPreferences);
            };
        }
        ApplySectionPreferences();
        return _sections;
    }

    internal MediaStageLayout PlaceStageSections(Control picture, MediaStageBar bar, MediaInfoSection? post = null)
    {
        _sectionLayout = new MediaStageLayout(picture, bar, CreateStageSections(post)) { Horizontal = _isBottomDock };
        _sectionLayout.PictureWidthChanged = width =>
        {
            _sectionPreferences = _sectionPreferences with { PictureWidth = width };
            _saveSections?.Invoke(_sectionPreferences);
        };
        _sectionLayout.PictureWidth = _sectionPreferences.PictureWidth;
        AttachedToVisualTree += (_, _) => WatchSectionPrivacy();
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) RefreshStageSections(); };
        EffectiveViewportChanged += (_, _) =>
        {
            if (_sectionWasExposed != CanExposeStageSections) RefreshStageSections();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (_sectionPrivacy != null) _sectionPrivacy.Changed -= RefreshStageSections;
            _sectionPrivacy = null;
            ClearStageSectionContent();
        };
        return _sectionLayout;
    }

    private void WatchSectionPrivacy()
    {
        if (_sections == null || !this.IsAttachedToVisualTree()) return;
        LocalPreviewScope? scope = LocalPreviewPolicy.Get(this)?.Scope;
        if (!ReferenceEquals(scope, _sectionPrivacy))
        {
            if (_sectionPrivacy != null) _sectionPrivacy.Changed -= RefreshStageSections;
            _sectionPrivacy = scope;
            if (scope != null) scope.Changed += RefreshStageSections;
        }
        RefreshStageSections();
    }

    internal void ConfigureStageSections(MediaSectionPreferences? preferences, Action<MediaSectionPreferences>? save = null)
    {
        _sectionPreferences = preferences ?? new();
        if (save != null) _saveSections = save;
        ApplySectionPreferences();
    }

    private void ApplySectionPreferences()
    {
        if (_sectionLayout != null) _sectionLayout.PictureWidth = _sectionPreferences.PictureWidth;
        if (_sections == null) return;
        foreach (MediaInfoSection section in _sections.Sections)
            section.Restore(section.Kind switch
            {
                MediaInfoSectionKind.Tags => _sectionPreferences.TagsExpanded,
                MediaInfoSectionKind.Post => _sectionPreferences.PostExpanded,
                _ => _sectionPreferences.FileExpanded
            });
    }

    internal Control? SectionFocusTarget => _sections?.Sections.FirstOrDefault(section => section.IsEffectivelyVisible)?.Header;
    internal Control? SectionFocusScope => _sections;

    internal bool IsStageSectionSource(object? source) =>
        _sections is { } sections && source is Visual visual && sections.IsVisualAncestorOf(visual);

    internal bool CanExposeStageSections => _sections is not null && !_sectionsObscured && IsEffectivelyVisible
        && this.IsAttachedToVisualTree() && CanUseMediaActions && IsPictureVisiblyExposed
        && (!PictureIsStale && _bitmap != null
            || _localVideo is { Player: { } playing } video && video.IsPlayerFor(playing, _mediumKey))
        && _booruPicturePresentation?.Treatment is not (BooruPreviewTreatment.Hide or BooruPreviewTreatment.Blur)
        && LocalPreviewPolicy.Get(this)?.IsActive != true && !_postWithoutMedia && _fileName.Length > 0;

    internal void SetSectionExposureCallback(Action<bool> changed)
    {
        _sectionExposure = changed;
        if (_sectionWasExposed && CanExposeStageSections) changed(true);
    }

    internal void SetSectionsObscured(bool obscured)
    {
        _sectionsObscured = obscured;
        RefreshStageSections();
    }

    internal void SetSectionTagTarget(MediaTagSubject? subject, MediaSelectionTagServices? services = null,
        Func<bool>? current = null, Func<Control?>? label = null)
    {
        if (_tagsSection == null) return;
        _sectionTagsCurrent = current;
        _sectionTagPresentationRevision = _mediumRevision;
        _buildSectionTags = null;
        if (subject != null && services?.Load() is { State: PrivateTagLoadState.Ready, Snapshot: { } snapshot })
        {
            int revision = _mediumRevision;
            _buildSectionTags = () =>
            {
                SectionTagEditor editor = new();
                bool Current() => revision == _mediumRevision && CanExposeStageSections
                    && current?.Invoke() != false && editor.IsEffectivelyVisible && editor.IsAttachedToVisualTree();
                editor.Initialize(MediaTagSession.Prepare(subject, snapshot), services, Current,
                    token => Current() ? VerifyImageActionAsync(token) : Task.FromResult(false), _decision.KeyContext, label?.Invoke(),
                    TopLevel.GetTopLevel(this) is MainWindow window ? window.FilterFromOwnedTag : null, _sectionSeenTags);
                return editor;
            };
        }
        else if (label != null)
        {
            _buildSectionTags = () => new StackPanel
            {
                Spacing = WorkspaceMetrics.Space4,
                Children = { label()!, ReadOnlySectionTags(_tags, _tagsBlocked) }
            };
        }
        RefreshStageSections();
    }

    private void InvalidateSectionTagTarget()
    {
        _buildSectionTags = null;
        _sectionTagsCurrent = null;
        _sectionSeenTags = new();
        ClearStageSectionContent();
    }

    private Func<Control>? _buildReadOnlyTags;
    private IReadOnlyList<string>? _sectionTagNames;
    private string? _sectionTagsBlocked;

    private void RefreshStageSections()
    {
        if (_sections == null) return;
        if (!CanExposeStageSections)
        {
            ClearStageSectionContent();
            return;
        }
        if (_sectionRefreshQueued) return;
        _sectionRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _sectionRefreshQueued = false;
            if (!CanExposeStageSections)
            {
                ClearStageSectionContent();
                return;
            }
            bool tagsCurrent = _sectionTagPresentationRevision == _mediumRevision && _sectionTagsCurrent?.Invoke() != false;
            IReadOnlyList<string>? currentNames = tagsCurrent ? _tags : null;
            string? currentBlock = tagsCurrent ? _tagsBlocked : null;
            if (!ReferenceEquals(currentNames, _sectionTagNames) || currentBlock != _sectionTagsBlocked || _buildReadOnlyTags == null)
            {
                var names = _sectionTagNames = currentNames;
                string? blocked = _sectionTagsBlocked = currentBlock;
                _buildReadOnlyTags = () => ReadOnlySectionTags(names, blocked);
            }
            if (tagsCurrent)
                _tagsSection!.Present(_buildSectionTags ?? _buildReadOnlyTags, currentNames?.Count.ToString("N0", Texts.Culture));
            else
                _tagsSection!.Clear();
            TimeSpan? duration = _videoDuration;
            if (duration == null && _bottomVideoEntry is { } video && VideoPosterCache.TryGetInfo(video.Asset, out var cached)
                && cached.DurationMs > 0 && cached.DurationMs <= TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerMillisecond)
                duration = TimeSpan.FromMilliseconds(cached.DurationMs);
            var facts = (Dimensions: CurrentDimensions, Bytes: _savedBytes, Duration: duration, SourceBytes: _sourceBytes);
            if (_sectionFacts != facts)
            {
                _sectionFacts = facts;
                _fileSection!.Present(() => BuildFileFacts(facts.Dimensions, facts.Bytes, facts.Duration, facts.SourceBytes));
            }
            if (!_sectionWasExposed)
            {
                _sectionWasExposed = true;
                _sectionExposure?.Invoke(true);
            }
        }, DispatcherPriority.Background);
    }

    private void ClearStageSectionContent()
    {
        if (_sections == null) return;
        foreach (MediaInfoSection section in _sections.Sections) section.Clear();
        if (_sectionTagAnnouncement != null && _live.Text == _sectionTagAnnouncement) _live.Text = null;
        _sectionTagAnnouncement = null;
        _sectionFacts = null;
        _sectionTagNames = null;
        _sectionTagsBlocked = null;
        _buildReadOnlyTags = null;
        if (_sectionWasExposed)
        {
            _sectionWasExposed = false;
            _sectionExposure?.Invoke(false);
        }
    }

    private Control ReadOnlySectionTags(IReadOnlyList<string>? names, string? blocked)
    {
        if (names is not { Count: > 0 })
            return new TextBlock { Text = blocked ?? Texts.T("tags.quick.assigned.empty"), Classes = { "workspace-meta" },
                TextWrapping = TextWrapping.Wrap };
        WrapPanel row = new() { ItemSpacing = 6, LineSpacing = 6 };
        foreach (string name in names)
            row.Children.Add(WorkspaceChips.CreateBadge("MediaSectionTagBadge", name, compact: true));
        return row;
    }

    internal Control CreateSectionLabels(string? selected, Func<bool> current, Func<string?, Task> write)
    {
        int revision = _mediumRevision;
        return SectionLabels.Create(this, selected, () => revision == _mediumRevision && CanExposeStageSections && current(),
            VerifyImageActionAsync, write);
    }

    internal static MediaFactGrid BuildFileFacts(string dimensions, long? bytes, TimeSpan? duration, long? sourceBytes)
    {
        MediaFactGrid facts = new("MediaSectionFileFacts");
        if ((sourceBytes ?? bytes) is long length) facts.Add(Texts.T("archive.size"), SizeText.Format(length));
        facts.Add(Texts.T("media.fact.dimensions"), dimensions);
        if (duration is { } time) facts.Add(Texts.T("media.fact.duration"), GalleryVideoPlayer.FormatVideoTime((long)time.TotalMilliseconds));
        if (bytes is long saved && sourceBytes.HasValue && sourceBytes != bytes)
            facts.Add(Texts.T("media.fact.saved"), SizeText.Format(saved));
        return facts;
    }
}

internal sealed class SectionTagEditor : StackPanel, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private QuickTagSession? _session;
    private QuickTagSurface? _surface;
    private bool _disposed;

    internal void Initialize(MediaTagSession.PreparedTags prepared, MediaSelectionTagServices services,
        Func<bool> current, Func<CancellationToken, Task<bool>> verify, string? context, Control? label,
        Action<TagId>? filter, HashSet<TagId>? seenTags = null)
    {
        CancellationToken token = _lifetime.Token;
        bool Current() => !token.IsCancellationRequested && current() && services.AllowsWrite?.Invoke([prepared.Subject]) != false;
        QuickTagPopoverOptions options = QuickTagPopoverOptions.Defaults(TagContext.Empty);
        MediaTagSession target = new(prepared.Subject, services.Load,
            (name, subject, ct) => Current() ? services.DefineAndSetMany(name, [subject], null, ct) : throw new OperationCanceledException(token),
            (tag, subject, assigned, ct) => Current() ? services.SetMany(tag, [subject], assigned, null, ct) : throw new OperationCanceledException(token),
            prepared);
        _session = options.NewSession(QuickTagTarget.For(target));
        _surface = new QuickTagSurface(_session, options.Quick, "MediaSectionTag", inline: true)
        {
            FocusOnAttach = false, ShortcutContext = context ?? "gallery", WriteToken = token,
            CanEditTarget = Current, CanUndoTarget = Current, VerifyBeforeWriteAsync = verify, FilterMediaByTag = filter
        };
        _surface.UseMediaSectionLayout(seenTags);
        Spacing = WorkspaceMetrics.Space4;
        if (label != null) Children.Add(label);
        Children.Add(_surface);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _surface?.Dispose();
        _session?.Dispose();
        Children.Clear();
        _lifetime.Dispose();
    }
}
