using System.Text;
using MeowChan.Interop.Sidecars;

namespace MeowChan.Tests.Interop.Sidecars;

public sealed class DigiKamXmpCodecTests
{
    private const string OpenRdf = """
        <r:RDF xmlns:r="http://www.w3.org/1999/02/22-rdf-syntax-ns#"
               xmlns:x="http://ns.adobe.com/xap/1.0/"
               xmlns:d="http://purl.org/dc/elements/1.1/"
               xmlns:k="http://www.digikam.org/ns/1.0/"
               xmlns:lookalike="urn:unrelated">
        """;

    [Fact]
    public void ReadsExternallyVerifiedExifToolFixtureWithoutChangingItsBytes()
    {
        using var fixture = typeof(DigiKamXmpCodecTests).Assembly.GetManifestResourceStream("digikam-exiftool.xmp")!;
        using var payload = new MemoryStream();
        fixture.CopyTo(payload);
        byte[] bytes = payload.ToArray();
        byte[] original = bytes.ToArray();

        var parsed = DigiKamXmpCodec.Parse(bytes);

        Assert.True(parsed.Success);
        Assert.Equal(new[] { "Abendlicht", "Küste" }, parsed.Tags);
        Assert.Equal(4, parsed.Rating);
        Assert.Equal("blue", parsed.Color);
        Assert.True(parsed.UnsupportedMetadata);
        Assert.True(parsed.HasTags);
        Assert.Equal(original, bytes);
    }

    [Theory]
    [InlineData(null, "Missing", null)]
    [InlineData("0", "Clear", null)]
    [InlineData("-1", "Rejected", null)]
    [InlineData("1", "Value", 1)]
    [InlineData("5", "Value", 5)]
    [InlineData("4.000", "Value", 4)]
    [InlineData("3.500", "Unsupported", null)]
    [InlineData("5.00000000000000000000000000000001", "Unsupported", null)]
    [InlineData("6", "Unsupported", null)]
    [InlineData(".", "Unsupported", null)]
    [InlineData("n/a", "Unsupported", null)]
    public void DistinguishesExactRatingStates(string? text, string state, int? rating)
    {
        string attribute = text is null ? "" : $" x:Rating='{text}'";
        var parsed = Parse($"<r:Description{attribute}/>");
        Assert.True(parsed.Success);
        Assert.Equal(state, parsed.RatingState.ToString());
        Assert.Equal(rating, parsed.Rating);
    }

    [Theory]
    [InlineData(null, "Missing", null)]
    [InlineData("0", "Clear", null)]
    [InlineData("1", "Value", "red")]
    [InlineData("3", "Value", "yellow")]
    [InlineData("4", "Value", "green")]
    [InlineData("5", "Value", "blue")]
    [InlineData("2", "Unsupported", null)]
    [InlineData("6", "Unsupported", null)]
    [InlineData("7", "Unsupported", null)]
    [InlineData("8", "Unsupported", null)]
    [InlineData("9", "Unsupported", null)]
    [InlineData("99", "Unsupported", null)]
    public void DistinguishesDigiKamColorStates(string? text, string state, string? color)
    {
        string element = text is null ? "" : $"<k:ColorLabel>{text}</k:ColorLabel>";
        var parsed = Parse($"<r:Description>{element}</r:Description>");
        Assert.True(parsed.Success);
        Assert.Equal(state, parsed.ColorState.ToString());
        Assert.Equal(color, parsed.Color);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(0, null, null)]
    [InlineData(1, "red", "1")]
    [InlineData(2, "yellow", "3")]
    [InlineData(3, "green", "4")]
    [InlineData(5, "blue", "5")]
    public void WritesExactRdfFieldsAndRoundTrips(int? rating, string? color, string? colorCode)
    {
        string[] tags = ["study:coast", "Küste 🐈", "A < B & C", "  ", "a\rb\nc"];
        var exported = DigiKamXmpCodec.Serialize(tags, rating, color);
        Assert.Equal(SidecarError.None, exported.Error);
        string xml = Encoding.UTF8.GetString(exported.Utf8.AsSpan());
        Assert.Contains("<rdf:Bag>", xml);
        Assert.DoesNotContain("digiKam:TagsList", xml);
        Assert.DoesNotContain("xmp:Label", xml);
        if (colorCode is not null) Assert.Contains($">{colorCode}</digiKam:ColorLabel>", xml);
        Assert.Equal(exported.Utf8.ToArray(), DigiKamXmpCodec.Serialize(tags, rating, color).Utf8.ToArray());

        var imported = DigiKamXmpCodec.Parse(exported.Utf8.ToArray());
        Assert.True(imported.Success);
        Assert.Equal(tags, imported.Tags);
        Assert.Equal(rating == 0 ? null : rating, imported.Rating);
        Assert.Equal(rating switch
        {
            null => DigiKamXmpFieldState.Missing, 0 => DigiKamXmpFieldState.Clear, _ => DigiKamXmpFieldState.Value
        }, imported.RatingState);
        Assert.Equal(color, imported.Color);
        Assert.False(imported.UnsupportedMetadata);
    }

    [Theory]
    [InlineData(4, null)]
    [InlineData(null, "blue")]
    public void DistinguishesOmittedTagsFromAnExplicitlyEmptyBag(int? rating, string? color)
    {
        var omitted = DigiKamXmpCodec.Serialize(null, rating, color);
        var empty = DigiKamXmpCodec.Serialize([], rating, color);
        Assert.Equal(SidecarError.None, omitted.Error);
        Assert.Equal(SidecarError.None, empty.Error);
        Assert.DoesNotContain("dc:subject", Encoding.UTF8.GetString(omitted.Utf8.AsSpan()));
        Assert.Contains("dc:subject", Encoding.UTF8.GetString(empty.Utf8.AsSpan()));

        var parsedOmitted = DigiKamXmpCodec.Parse(omitted.Utf8.ToArray());
        var parsedEmpty = DigiKamXmpCodec.Parse(empty.Utf8.ToArray());
        Assert.True(parsedOmitted.Success);
        Assert.True(parsedEmpty.Success);
        Assert.False(parsedOmitted.HasTags);
        Assert.True(parsedEmpty.HasTags);
        Assert.Empty(parsedOmitted.Tags);
        Assert.Empty(parsedEmpty.Tags);
        Assert.Equal(rating, parsedOmitted.Rating);
        Assert.Equal(color, parsedOmitted.Color);
    }

    [Fact]
    public void UsesNamespaceUrisAndIgnoresUnmappedMetadata()
    {
        var parsed = Parse("""
            <r:Description r:about="" lookalike:Rating="5">
                <lookalike:ColorLabel>3</lookalike:ColorLabel>
                <x:Label>Blue</x:Label>
                <k:PickLabel>1</k:PickLabel>
                <k:TagsList><r:Seq><r:li>folder/tag</r:li></r:Seq></k:TagsList>
                <d:subject><r:Bag><r:li>tag</r:li></r:Bag></d:subject>
            </r:Description>
            <r:Description r:about="" k:ColorLabel="5"/>
            """);
        Assert.True(parsed.Success);
        Assert.Equal(new[] { "tag" }, parsed.Tags);
        Assert.Equal(DigiKamXmpFieldState.Missing, parsed.RatingState);
        Assert.Equal("blue", parsed.Color);
        Assert.True(parsed.UnsupportedMetadata);
    }

    [Theory]
    [InlineData("<r:Description x:Rating='4' k:PickLabel='1'/>", true)]
    [InlineData("<r:Description x:Rating='4'><k:PickLabel>1</k:PickLabel></r:Description>", true)]
    [InlineData("<r:Description x:Rating='4' lookalike:PickLabel='1'/>", false)]
    [InlineData("<r:Description x:Rating='4' k:PickLabel='2'/>", false)]
    public void RejectedPickLabelIsASeparateLossFromFourStars(string description, bool rejectedPick)
    {
        var parsed = Parse(description);
        Assert.True(parsed.Success);
        Assert.Equal(4, parsed.Rating);
        Assert.Equal(DigiKamXmpFieldState.Value, parsed.RatingState);
        Assert.Equal(rejectedPick, parsed.PickRejected);
    }

    [Theory]
    [InlineData("<r:Description x:Rating='4'><x:Rating>5</x:Rating></r:Description>", "DuplicateProperty")]
    [InlineData("<r:Description r:about='' x:Rating='4'/><r:Description r:about='' x:Rating='4'/>", "DuplicateProperty")]
    [InlineData("<r:Description x:Rating='4'/><r:Description k:ColorLabel='5'/>", "InvalidSchema")]
    [InlineData("<r:Description r:about='other.jpg' x:Rating='4'/>", "InvalidSchema")]
    [InlineData("<r:Description r:nodeID='other' x:Rating='4'/>", "InvalidSchema")]
    [InlineData("<r:Description><x:Rating r:resource='file:///tmp/other'/></r:Description>", "InvalidSchema")]
    [InlineData("<r:Description><d:subject><r:Seq><r:li>a</r:li></r:Seq></d:subject></r:Description>", "InvalidSchema")]
    [InlineData("<r:Description><d:subject><r:Bag><r:li r:resource='http://invalid/'/></r:Bag></d:subject></r:Description>", "InvalidSchema")]
    [InlineData("<r:Description><d:subject><r:Bag><r:li><k:value>a</k:value></r:li></r:Bag></d:subject></r:Description>", "InvalidSchema")]
    public void RejectsAmbiguousAndNonliteralRdf(string rdf, string error)
    {
        var parsed = Parse(rdf);
        Assert.Equal(error, parsed.Error.ToString());
        Assert.Empty(parsed.Tags);
        Assert.Null(parsed.Rating);
        Assert.Null(parsed.Color);
    }

    [Theory]
    [InlineData("<!DOCTYPE RDF SYSTEM 'file:///etc/passwd'>")]
    [InlineData("<!DOCTYPE RDF [<!ENTITY x SYSTEM 'file:///etc/passwd'>]>")]
    [InlineData("<!DOCTYPE RDF [<!ENTITY x 'expanded'>]>")]
    public void RejectsDtdWithoutResolvingIt(string dtd) =>
        Assert.Equal(SidecarError.InvalidXml, DigiKamXmpCodec.Parse(Encoding.UTF8.GetBytes(dtd + OpenRdf + "</r:RDF>")).Error);

    [Fact]
    public void EnforcesByteDepthAndTagLimitsWithoutPartialValues()
    {
        Assert.Equal(SidecarError.InvalidUtf8, DigiKamXmpCodec.Parse(new byte[] { 0xC0, 0x80 }).Error);
        Assert.Equal(SidecarError.InvalidXml, DigiKamXmpCodec.Parse("<broken"u8.ToArray()).Error);
        Assert.Equal(SidecarError.PayloadTooLarge, DigiKamXmpCodec.Parse(new byte[DigiKamXmpCodec.MaxPayloadBytes + 1]).Error);
        Assert.Equal(SidecarError.InvalidSchema,
            Parse("<r:Description>" + string.Concat(Enumerable.Repeat("<a>", 17)) + "hidden" +
                  string.Concat(Enumerable.Repeat("</a>", 17)) + "</r:Description>").Error);
        Assert.Equal(SidecarError.TooManyTags, DigiKamXmpCodec.Serialize(
            Enumerable.Repeat("x", PassiveSidecarCodec.MaxTags + 1).ToArray(), null, null).Error);
        Assert.Equal(SidecarError.TagTooLarge, DigiKamXmpCodec.Serialize(
            [new string('é', PassiveSidecarCodec.MaxTagBytes / 2 + 1)], null, null).Error);
        Assert.Equal(SidecarError.PayloadTooLarge, DigiKamXmpCodec.Serialize(
            Enumerable.Repeat(new string('&', PassiveSidecarCodec.MaxTagBytes), 100).ToArray(), null, null).Error);
        Assert.Equal(SidecarError.InvalidXml, DigiKamXmpCodec.Serialize(["a\0b"], null, null).Error);
        Assert.Equal(SidecarError.InvalidUnicode, DigiKamXmpCodec.Serialize(["\ud800"], null, null).Error);
        Assert.Equal(SidecarError.InvalidSchema, DigiKamXmpCodec.Serialize([], -1, null).Error);
        Assert.Equal(SidecarError.InvalidSchema, DigiKamXmpCodec.Serialize([], null, "orange").Error);
    }

    private static DigiKamXmpParseResult Parse(string inner) =>
        DigiKamXmpCodec.Parse(Encoding.UTF8.GetBytes(OpenRdf + inner + "</r:RDF>"));
}
