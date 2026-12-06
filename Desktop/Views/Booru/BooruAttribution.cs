using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

/// <summary>Provider-specific attribution for Booru results.</summary>
internal sealed class BooruAttribution : WrapPanel
{
    private readonly TextBlock _artist = new()
    {
        Classes = { "workspace-meta" },
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Button _source = new()
    {
        Name = "BooruAttributionSource",
        Classes = { "subtle" },
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center
    };
    private string? _url;

    internal BooruAttribution()
    {
        Name = "BooruAttribution";
        Orientation = Orientation.Horizontal;
        ItemSpacing = WorkspaceMetrics.Space8;
        LineSpacing = WorkspaceMetrics.Space4;
        IsVisible = false;
        CommandBindings.EnsureIconBeforeText(_source, "external-link", wrapLabel: true);
        Children.Add(_artist);
        Children.Add(_source);
        _source.Click += (_, _) => { if (_url is { } url) OpenSource?.Invoke(url); };
    }

    internal Action<string>? OpenSource { get; set; }
    internal string? ArtistCredit => _artist.Text;
    internal string? SourceUrl => _url;

    internal void Present(BooruPostView? post)
    {
        var (artist, sourceLink) = ProjectDerpibooru(post);
        bool szurubooru = post is { IsDeleted: false, IsBanned: false } && SzurubooruSource.Host(post.SourceId) is not null;
        _artist.Text = szurubooru && post!.Post.SourceClaim is { Length: > 0 } claim
            ? Texts.T("booru.media.provider.source", claim) : artist;
        _artist.IsVisible = _artist.Text is not null;
        _url = sourceLink;
        _source.IsVisible = _url is not null;
        _source.Content = Texts.T("booru.ui.attribution.source");
        ToolTip.SetTip(_source, _url);
        AutomationProperties.SetHelpText(_source, _url);
        IsVisible = _artist.IsVisible || _source.IsVisible;
    }

    internal static string? Citation(BooruPostView post, string? postLink)
    {
        if (postLink is null) return null;
        var (artist, source) = ProjectDerpibooru(post);
        if (artist is null && source is null) return null;

        List<string> lines = [];
        if (artist is not null) lines.Add(artist);
        if (source is not null) lines.Add(Texts.T("booru.media.provider.source", source));
        lines.Add(Texts.T("booru.media.detail.title", post.PostId, BooruText.ProviderDisplayName(post.Identity)));
        lines.Add(postLink);
        return string.Join(Environment.NewLine, lines);
    }

    private static (string? Artist, string? SourceLink) ProjectDerpibooru(BooruPostView? post)
    {
        if (post is not { SourceId: DerpibooruRules.SourceId, IsDeleted: false, IsBanned: false }) return default;

        string artists = string.Join(", ", post.Tags
            .Where(tag => tag.Category == BooruTagCategory.Artist && tag.Name.StartsWith("artist:", StringComparison.OrdinalIgnoreCase))
            .Select(tag => tag.Name["artist:".Length..].Replace('_', ' ')));
        string? source = post.Post.SourceClaim is { } url && url.StartsWith("https://", StringComparison.Ordinal)
            ? MediaSourceMenu.PublicUrl(url) : null;
        return (artists.Length > 0 ? Texts.T("booru.ui.attribution.artist", artists) : null, source);
    }
}
