using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    public sealed record BooruTabSourceChoice(string SourceId, string InstanceId, string Name)
    {
        internal string Key => BooruTabTitles.SourceKey(SourceId, InstanceId);
        public override string ToString() => InstanceId == BooruPostKey.DefaultInstance ? Name : $"{Name} ({InstanceId})";
    }

    private static readonly BooruTabSourceChoice[] BuiltInTabSources =
    [
        new(DanbooruPostReference.ProviderId, BooruPostKey.DefaultInstance, "Danbooru"),
        new(BooruTabTitles.SafeSource, BooruPostKey.DefaultInstance, "Safebooru (donmai)"),
        new(AIBooruSource.Id, BooruPostKey.DefaultInstance, AIBooruSource.Name),
        new("e621", BooruPostKey.DefaultInstance, "e621"),
        new("e926", BooruPostKey.DefaultInstance, "e926"),
        new("safebooruorg", BooruPostKey.DefaultInstance, "Safebooru (safebooru.org)"),
        new("gelbooru", BooruPostKey.DefaultInstance, "Gelbooru (gelbooru.com)"),
        new("konachan", BooruPostKey.DefaultInstance, "Konachan (konachan.com)"),
        new("yandere", BooruPostKey.DefaultInstance, "yande.re"),
        new(DerpibooruRules.SourceId, BooruPostKey.DefaultInstance, "Derpibooru")
    ];

    private string _booruTabTitleFormat = Config.BooruTabTitleFormatDefault;
    private Dictionary<string, string> _booruTabSourcePrefixes = new(StringComparer.Ordinal);
    private BooruTabSourceChoice _booruTabSourceChoice = BuiltInTabSources[0];

    public string BooruTabTitleFormat
    {
        get => _booruTabTitleFormat;
        set
        {
            SetField(ref _booruTabTitleFormat, value ?? string.Empty, nameof(BooruTabTitleFormat));
            Raise([nameof(BooruTabTitlePreview)]);
        }
    }

    public IReadOnlyList<BooruTabSourceChoice> BooruTabSourceChoices { get; private set; } = BuiltInTabSources;
    public BooruTabSourceChoice BooruTabSourceSelection
    {
        get => _booruTabSourceChoice;
        set
        {
            if (value is null || value == _booruTabSourceChoice) return;
            _booruTabSourceChoice = value;
            Raise([nameof(BooruTabSourceSelection), nameof(BooruTabSourcePrefix), nameof(BooruTabSourcePrefixDefault), nameof(BooruTabTitlePreview)]);
        }
    }

    public string BooruTabSourcePrefix
    {
        get => _booruTabSourcePrefixes.GetValueOrDefault(_booruTabSourceChoice.Key, string.Empty);
        set
        {
            value ??= string.Empty;
            if (value == BooruTabSourcePrefix) return;
            Dictionary<string, string> prefixes = new(_booruTabSourcePrefixes, StringComparer.Ordinal);
            if (value.Length == 0) prefixes.Remove(_booruTabSourceChoice.Key);
            else prefixes[_booruTabSourceChoice.Key] = value;
            SetField(ref _booruTabSourcePrefixes, prefixes, nameof(BooruTabSourcePrefix));
            Raise([nameof(BooruTabTitlePreview)]);
        }
    }

    public string BooruTabSourcePrefixDefault =>
        BooruTabTitles.Prefix(_booruTabSourceChoice.SourceId, _booruTabSourceChoice.InstanceId, _booruTabSourceChoice.Name, null);
    public string BooruTabTitlePreview => Texts.T("settings.booru.tabTitlePreview", BooruTabTitles.Format(BooruTabTitleFormat,
        string.IsNullOrWhiteSpace(BooruTabSourcePrefix) ? BooruTabSourcePrefixDefault : BooruTabSourcePrefix.Trim(), "wolf", 24, markUnknown: true));

    public string BooruTabTitleFormatLabel => Texts.T("settings.booru.tabTitleFormat");
    public string BooruTabTitleFormatHint => Texts.T("settings.booru.tabTitleFormat.hint", "{source}", "{query}", "{count}", BooruTabTitleFormatMaximum);
    public int BooruTabTitleFormatMaximum => Config.BooruTabTitleFormatMaximum;
    public string BooruTabSourcePrefixLabel => Texts.T("settings.booru.tabSourcePrefix");
    public string BooruTabSourcePrefixHint => (CanEditDraft && !CanApplySettings && !_pluginsReady
            ? SettingsStatusEarlyCatalog.T("settings.early.booruTabSourcesLoading") + " "
            : string.Empty)
        + Texts.T("settings.booru.tabSourcePrefix.hint", BooruTabSourcePrefixMaximum);
    public int BooruTabSourcePrefixMaximum => Config.BooruTabSourcePrefixMaximum;
    public string BooruTabSourceLabel => Texts.T("booru.tabs.source");

    private decimal? _booruActiveTabPreviewKiB = Config.BooruActiveTabPreviewKiBDefault;
    public decimal? BooruActiveTabPreviewKiB
    {
        get => _booruActiveTabPreviewKiB;
        set => SetField(ref _booruActiveTabPreviewKiB, value, nameof(BooruActiveTabPreviewKiB));
    }
    public int BooruActiveTabPreviewKiBMinimum => Config.BooruActiveTabPreviewKiBMinimum;
    public int BooruActiveTabPreviewKiBMaximum => Config.BooruActiveTabPreviewKiBMaximum;
    public string BooruActiveTabPreviewKiBLabel => Texts.T("settings.limits.booruActiveTabPreviewKiB");
    public string BooruActiveTabPreviewKiBHint => Texts.T("settings.limits.booruTabPreviewKiB.hint",
        Config.BooruActiveTabPreviewKiBDefault, BooruActiveTabPreviewKiBMinimum, BooruActiveTabPreviewKiBMaximum);
    public string BooruActiveTabPreviewKiBHelp => FieldHelp(nameof(BooruActiveTabPreviewKiBInput), BooruActiveTabPreviewKiBHint);

    private decimal? _booruOtherTabPreviewKiB = Config.BooruOtherTabPreviewKiBDefault;
    public decimal? BooruOtherTabPreviewKiB
    {
        get => _booruOtherTabPreviewKiB;
        set => SetField(ref _booruOtherTabPreviewKiB, value, nameof(BooruOtherTabPreviewKiB));
    }
    public int BooruOtherTabPreviewKiBMinimum => Config.BooruOtherTabPreviewKiBMinimum;
    public int BooruOtherTabPreviewKiBMaximum => Config.BooruOtherTabPreviewKiBMaximum;
    public string BooruOtherTabPreviewKiBLabel => Texts.T("settings.limits.booruOtherTabPreviewKiB");
    public string BooruOtherTabPreviewKiBHint => Texts.T("settings.limits.booruTabPreviewKiB.hint",
        Config.BooruOtherTabPreviewKiBDefault, BooruOtherTabPreviewKiBMinimum, BooruOtherTabPreviewKiBMaximum);
    public string BooruOtherTabPreviewKiBHelp => FieldHelp(nameof(BooruOtherTabPreviewKiBInput), BooruOtherTabPreviewKiBHint);

    internal void SetBooruTabSources(IEnumerable<IBooruSearchPort> sources)
    {
        BooruTabSourceChoice[] installed = sources.Select(source => new BooruTabSourceChoice(
            source.ProviderId, source.InstanceId, source.ProviderName)).ToArray();
        BooruTabSourceChoices = BuiltInTabSources.Concat(installed)
            .Concat(installed.Where(source => source.SourceId == DanbooruPostReference.ProviderId)
                .Select(source => source with { SourceId = BooruTabTitles.SafeSource, Name = BuiltInTabSources[1].Name }))
            .DistinctBy(source => source.Key).ToArray();
        _booruTabSourceChoice = BooruTabSourceChoices.FirstOrDefault(source => source.Key == _booruTabSourceChoice.Key)
            ?? BooruTabSourceChoices[0];
        Raise([nameof(BooruTabSourceChoices), nameof(BooruTabSourceSelection), nameof(BooruTabSourcePrefix),
            nameof(BooruTabSourcePrefixDefault), nameof(BooruTabTitlePreview)]);
    }

    internal void SelectBooruTabSource(string sourceKey)
    {
        if (BooruTabSourceChoices.FirstOrDefault(source => source.Key == sourceKey) is { } choice)
            BooruTabSourceSelection = choice;
    }

    private void LoadBooruTabTitleDraft(Config config)
    {
        _booruTabSourcePrefixes = new(config.BooruTabSourcePrefixes, StringComparer.Ordinal);
        BooruTabTitleFormat = config.BooruTabTitleFormat;
        Raise([nameof(BooruTabSourcePrefix), nameof(BooruTabTitlePreview)]);
    }

    private void ApplyBooruTabTitleDraft(Config candidate)
    {
        candidate.BooruTabTitleFormat = string.IsNullOrWhiteSpace(BooruTabTitleFormat)
            ? Config.BooruTabTitleFormatDefault : BooruTabTitleFormat.Trim();
        candidate.BooruTabSourcePrefixes = _booruTabSourcePrefixes
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(pair => pair.Key, pair => pair.Value.Trim(), StringComparer.Ordinal);
    }

    private void RefreshBooruTabTitleLabels() => Raise([nameof(BooruTabTitleFormatLabel), nameof(BooruTabTitleFormatHint),
        nameof(BooruTabSourcePrefixLabel), nameof(BooruTabSourcePrefixHint), nameof(BooruTabSourceLabel), nameof(BooruTabTitlePreview)]);
}
