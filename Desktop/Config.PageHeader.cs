namespace MeowChan;

public partial class Config
{
    /// <summary>UIX-11: default room the page-header title keeps beside the page actions before they stack under it (dip).</summary>
    internal const int PageHeaderTitleMinWidthDefault = 280;
    /// <summary>UIX-11: smallest allowed <see cref="PageHeaderTitleMinWidth"/> (dip).</summary>
    internal const int PageHeaderTitleMinWidthMinimum = 160;
    /// <summary>UIX-11: largest allowed <see cref="PageHeaderTitleMinWidth"/> (dip).</summary>
    internal const int PageHeaderTitleMinWidthMaximum = 480;

    /// <summary>
    /// UIX-11: the least width (dip) the title block of the unified page header (Archive, Media, Plugins, Status) keeps beside the
    /// primary action and the "More" overflow before the actions move under the title. Out-of-range stored values are clamped on use.
    /// </summary>
    public int PageHeaderTitleMinWidth { get; set; } = PageHeaderTitleMinWidthDefault;
}
