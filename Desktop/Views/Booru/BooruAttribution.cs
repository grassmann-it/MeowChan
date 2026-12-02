using System;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

/// <summary>Provider-specific attribution for Booru results.</summary>
internal sealed class BooruAttribution : StackPanel
{
    private readonly TextBlock _artist = new() { Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap };
    private readonly Button _source = new() { Name = "BooruAttributionSource", HorizontalAlignment = HorizontalAlignment.Left };
    private string? _url;

    internal BooruAttribution()
    {
        Name = "BooruAttribution";
        IsVisible = false;
        Children.Add(_artist);
        Children.Add(_source);
        _source.Click += (_, _) => { if (_url is { } url) OpenSource?.Invoke(url); };
    }

    internal Action<string>? OpenSource { get; set; }
    internal string? ArtistCredit => _artist.Text;
    internal string? SourceUrl => _url;

    internal void Present(BooruPostView? post)
    {
        bool credited = post is { SourceId: DerpibooruRules.SourceId, IsDeleted: false, IsBanned: false };
        bool szurubooru = post is { IsDeleted: false, IsBanned: false } && SzurubooruSource.Host(post.SourceId) is not null;
        string artists = credited ? string.Join(", ", post!.Tags
            .Where(tag => tag.Category == BooruTagCategory.Artist && tag.Name.StartsWith("artist:", StringComparison.OrdinalIgnoreCase))
            .Select(tag => tag.Name["artist:".Length..].Replace('_', ' '))) : string.Empty;
        _artist.Text = szurubooru && post!.Post.SourceClaim is { Length: > 0 } claim
            ? Texts.T("booru.media.provider.source", claim)
            : artists.Length > 0 ? Texts.T("booru.ui.attribution.artist", artists) : null;
        _artist.IsVisible = _artist.Text is not null;
        _url = credited && post!.Post.SourceClaim is { } source && source.StartsWith("https://", StringComparison.Ordinal)
            ? MediaSourceMenu.PublicUrl(source) : null;
        _source.IsVisible = _url is not null;
        _source.Content = Texts.T("booru.ui.attribution.source");
        ToolTip.SetTip(_source, _url);
        AutomationProperties.SetHelpText(_source, _url);
        IsVisible = _artist.IsVisible || _source.IsVisible;
    }
}
