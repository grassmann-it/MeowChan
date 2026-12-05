using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

// Describe and its source declaration from v1.1.3 plugins/Examples/Endchan/Endchan.cs.
// Freeze the released SDK constant so a future SDK change cannot update the predecessor.
internal static class Endchan113
{
    public const string SourceId = "endchan";
    private const string Host = "endchan.net";
    private static readonly Uri Origin = new Uri("https://" + Host + "/");
    private static readonly SettingsSchema EmptySchema = new SettingsSchema("1", Array.Empty<SettingDefinition>());

    internal static PluginDescription Describe() => new PluginDescription("meowchan.source.endchan", "Endchan",
        "1.0.0", "1.1.0",
        "Reads Endchan threads and board catalogs, including post text and original-file links.",
        [Description()], Array.Empty<FilterDescription>(), EmptySchema,
        [new InformationEntry("support", "Accepted links", InformationKind.Text,
            "Accepts endchan.net board and thread links. Matching endchan.org links use endchan.net."),
         new InformationEntry("limitations", "Limitations", InformationKind.Text, "No automatic board list or previews. Catalogs may be incomplete. Archived threads are not detected.")],
        Author: "MeowChan contributors", DocumentationUrl: new Uri("https://endchan.net/"));

    private static SourceDescription Description() => new SourceDescription(SourceId, "Endchan", Origin,
        SourceCapabilities.ThreadRead | SourceCapabilities.BoardCatalog | SourceCapabilities.PostCapture | SourceCapabilities.OriginalMedia,
        [new UrlRoute(SourceResourceKind.Board, Host, "/{board}/", IsCanonical: true)
            { BoardIdentifierKind = RouteIdentifierKind.AsciiWord },
         new UrlRoute(SourceResourceKind.Thread, Host, "/{board}/res/{thread}.html", IsCanonical: true, AllowTrailingSlash: false)
            { BoardIdentifierKind = RouteIdentifierKind.AsciiWord, ThreadIdentifierKind = RouteIdentifierKind.Decimal },
         new UrlRoute(SourceResourceKind.Board, "endchan.org", "/{board}/")
            { BoardIdentifierKind = RouteIdentifierKind.AsciiWord },
         new UrlRoute(SourceResourceKind.Thread, "endchan.org", "/{board}/res/{thread}.html", AllowTrailingSlash: false)
            { BoardIdentifierKind = RouteIdentifierKind.AsciiWord, ThreadIdentifierKind = RouteIdentifierKind.Decimal }],
        [new HttpHostDeclaration(Host, HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia)],
        EmptySchema, PostOrderKind.DecimalPostId) { Maturity = SourceMaturity.Experimental };
}
