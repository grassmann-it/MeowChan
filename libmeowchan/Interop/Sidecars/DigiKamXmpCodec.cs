using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using MeowChan.Ratings;

namespace MeowChan.Interop.Sidecars;

internal enum DigiKamXmpFieldState { Missing, Clear, Value, Rejected, Unsupported }

internal sealed record DigiKamXmpParseResult(SidecarError Error, ImmutableArray<string> Tags,
    int? Rating, DigiKamXmpFieldState RatingState, string? Color, DigiKamXmpFieldState ColorState,
    bool UnsupportedMetadata, bool HasTags, bool PickRejected = false)
{
    internal bool Success => Error == SidecarError.None;
}

/// <summary>Reads or renders a UTF-8 XMP sidecar for one explicitly paired original. No file access.</summary>
internal static class DigiKamXmpCodec
{
    internal const int MaxPayloadBytes = PassiveSidecarCodec.MaxPayloadBytes;
    private const int MaxXmlDepth = 16;
    private const int MaxTags = PassiveSidecarCodec.MaxTags;
    private const int MaxTagBytes = PassiveSidecarCodec.MaxTagBytes;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Xmp = "http://ns.adobe.com/xap/1.0/";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace DigiKam = "http://www.digikam.org/ns/1.0/";
    private static readonly XNamespace Meta = "adobe:ns:meta/";
    private static readonly XName Subject = Dc + "subject";
    private static readonly XName Rating = Xmp + "Rating";
    private static readonly XName ColorLabel = DigiKam + "ColorLabel";
    private static readonly XName PickLabel = DigiKam + "PickLabel";

    internal static DigiKamXmpParseResult Parse(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length > MaxPayloadBytes) return Failed(SidecarError.PayloadTooLarge);
        try
        {
            string xml = Utf8.GetString(bytes.ToArray());
            if (xml.StartsWith('\uFEFF')) xml = xml[1..];
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxPayloadBytes,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true
            };
            // Check depth before allocating the tree, including inside skipped properties.
            using (var probe = XmlReader.Create(new StringReader(xml), settings))
                while (probe.Read())
                    if (probe.Depth > MaxXmlDepth) return Failed(SidecarError.InvalidSchema);

            // Preserve leading/trailing whitespace within tag literals, including whitespace-only tags.
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            XDocument document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            if (document.Declaration?.Encoding is { } encoding && !encoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
                return Failed(SidecarError.InvalidUtf8);
            return ReadPacket(document.Root!);
        }
        catch (DecoderFallbackException) { return Failed(SidecarError.InvalidUtf8); }
        catch (XmlException) { return Failed(SidecarError.InvalidXml); }
    }

    private static DigiKamXmpParseResult ReadPacket(XElement root)
    {
        XElement rdf = root;
        if (root.Name == Meta + "xmpmeta")
        {
            if (!Container(root) || root.Elements().Take(2).Count() != 1
                || root.Attributes().Any(a => a.Name.Namespace == XNamespace.Xml))
                return Failed(SidecarError.InvalidSchema);
            rdf = root.Elements().First();
        }
        if (rdf.Name != Rdf + "RDF" || !Container(rdf) || rdf.Attributes().Any(a => !a.IsNamespaceDeclaration))
            return Failed(SidecarError.InvalidSchema);

        var fields = new Dictionary<XName, object>();
        bool unsupportedMetadata = false;
        bool pickRejected = false;
        bool singleDescription = rdf.Elements().Take(2).Count() == 1;
        foreach (XElement description in rdf.Elements())
        {
            // XMP for one sidecar uses the blank document subject. Never merge different RDF resources.
            string? about = (string?)description.Attribute(Rdf + "about");
            if (description.Name != Rdf + "Description" || !Container(description)
                || (about is null ? !singleDescription : about.Length > 0))
                return Failed(SidecarError.InvalidSchema);

            foreach (XAttribute attribute in description.Attributes())
            {
                if (attribute.IsNamespaceDeclaration || attribute.Name == Rdf + "about") continue;
                if (attribute.Name.Namespace == Rdf || attribute.Name.Namespace == XNamespace.Xml)
                    return Failed(SidecarError.InvalidSchema);
                if (attribute.Name == Subject) return Failed(SidecarError.InvalidSchema);
                if (attribute.Name == Rating || attribute.Name == ColorLabel)
                {
                    if (!fields.TryAdd(attribute.Name, attribute.Value)) return Failed(SidecarError.DuplicateProperty);
                }
                else if (attribute.Name == PickLabel && attribute.Value.Trim() == "1") pickRejected = true;
                else unsupportedMetadata = true;
            }

            foreach (XElement element in description.Elements())
            {
                if (element.Name == Subject || element.Name == Rating || element.Name == ColorLabel)
                {
                    if (!fields.TryAdd(element.Name, element)) return Failed(SidecarError.DuplicateProperty);
                }
                else if (element.Name == PickLabel && IsLiteral(element) && element.Value.Trim() == "1") pickRejected = true;
                else unsupportedMetadata = true;
            }
        }

        var tags = ImmutableArray.CreateBuilder<string>();
        bool hasTags = fields.TryGetValue(Subject, out object? subject);
        if (hasTags)
        {
            var element = (XElement)subject!;
            XElement? bag = element.Element(Rdf + "Bag");
            if (bag is null || !PlainContainer(element) || element.Elements().Take(2).Count() != 1 || !PlainContainer(bag))
                return Failed(SidecarError.InvalidSchema);
            foreach (XElement item in bag.Elements())
            {
                if (item.Name != Rdf + "li" || !IsLiteral(item)) return Failed(SidecarError.InvalidSchema);
                if (tags.Count == MaxTags) return Failed(SidecarError.TooManyTags);
                if (Utf8.GetByteCount(item.Value) > MaxTagBytes) return Failed(SidecarError.TagTooLarge);
                tags.Add(item.Value);
            }
        }

        if (!TryReadScalar(fields, Rating, out string? ratingText) || !TryReadScalar(fields, ColorLabel, out string? colorText))
            return Failed(SidecarError.InvalidSchema);
        var (rating, ratingState) = ReadRating(ratingText);
        var (color, colorState) = ReadColor(colorText);
        return new(SidecarError.None, tags.ToImmutable(), rating, ratingState, color, colorState, unsupportedMetadata, hasTags, pickRejected);
    }

    private static bool TryReadScalar(Dictionary<XName, object> fields, XName name, out string? value)
    {
        value = null;
        if (!fields.TryGetValue(name, out object? field)) return true;
        if (field is string attribute)
        {
            value = attribute;
            return true;
        }
        var element = (XElement)field;
        if (!IsLiteral(element)) return false;
        value = element.Value;
        return true;
    }

    private static bool Container(XElement element) =>
        element.Nodes().All(n => n is XElement || n is XText text && string.IsNullOrWhiteSpace(text.Value));

    private static bool PlainContainer(XElement element) =>
        Container(element) && element.Attributes().All(a => a.IsNamespaceDeclaration);

    private static bool IsLiteral(XElement element) =>
        element.Nodes().All(n => n is XText) && element.Attributes().All(a => a.IsNamespaceDeclaration);

    private static (int?, DigiKamXmpFieldState) ReadRating(string? text)
    {
        if (text is null) return (null, DigiKamXmpFieldState.Missing);
        string number = text.Trim();
        int dot = number.IndexOf('.');
        // XMP permits reals. Accept an exact integral value such as 4.0 without rounding a fractional rating.
        if (dot >= 0)
        {
            if (number.AsSpan(dot + 1).ContainsAnyExcept('0')) return (null, DigiKamXmpFieldState.Unsupported);
            string integral = number[..dot];
            if (integral is "" or "+" or "-")
            {
                if (dot + 1 == number.Length) return (null, DigiKamXmpFieldState.Unsupported);
                integral += "0";
            }
            number = integral;
        }
        if (!int.TryParse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int rating))
            return (null, DigiKamXmpFieldState.Unsupported);
        return rating switch
        {
            -1 => (null, DigiKamXmpFieldState.Rejected),
            0 => (null, DigiKamXmpFieldState.Clear),
            >= 1 and <= 5 => (rating, DigiKamXmpFieldState.Value),
            _ => (null, DigiKamXmpFieldState.Unsupported)
        };
    }

    private static (string?, DigiKamXmpFieldState) ReadColor(string? text) => text?.Trim() switch
    {
        null => (null, DigiKamXmpFieldState.Missing),
        "0" => (null, DigiKamXmpFieldState.Clear),
        "1" => (MediaLabelColors.Red, DigiKamXmpFieldState.Value),
        "3" => (MediaLabelColors.Yellow, DigiKamXmpFieldState.Value),
        "4" => (MediaLabelColors.Green, DigiKamXmpFieldState.Value),
        "5" => (MediaLabelColors.Blue, DigiKamXmpFieldState.Value),
        _ => (null, DigiKamXmpFieldState.Unsupported)
    };

    internal static SidecarExportResult Serialize(IReadOnlyList<string>? chosenTags, int? rating, string? color)
    {
        if (rating is < 0 or > 5 || color is not null && !MediaLabelColors.IsValid(color))
            return ExportFailed(SidecarError.InvalidSchema);
        if (chosenTags?.Count > MaxTags) return ExportFailed(SidecarError.TooManyTags);

        try
        {
            using var output = new MemoryStream();
            using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = Utf8, NewLineHandling = NewLineHandling.Entitize }))
            {
                writer.WriteStartElement("x", "xmpmeta", Meta.NamespaceName);
                writer.WriteStartElement("rdf", "RDF", Rdf.NamespaceName);
                writer.WriteStartElement("rdf", "Description", Rdf.NamespaceName);
                writer.WriteAttributeString("rdf", "about", Rdf.NamespaceName, "");
                // A null selection omits the property. An explicitly empty selection writes an empty Bag.
                if (chosenTags is not null)
                {
                    writer.WriteStartElement("dc", "subject", Dc.NamespaceName);
                    writer.WriteStartElement("rdf", "Bag", Rdf.NamespaceName);
                    int count = 0;
                    foreach (string tag in chosenTags)
                    {
                        if (++count > MaxTags) return ExportFailed(SidecarError.TooManyTags);
                        if (tag is null) return ExportFailed(SidecarError.InvalidSchema);
                        if (Utf8.GetByteCount(tag) > MaxTagBytes) return ExportFailed(SidecarError.TagTooLarge);
                        writer.WriteElementString("rdf", "li", Rdf.NamespaceName, tag);
                        writer.Flush();
                        if (output.Length > MaxPayloadBytes) return ExportFailed(SidecarError.PayloadTooLarge);
                    }
                    writer.WriteEndElement();
                    writer.WriteEndElement();
                }
                if (rating is int stars)
                    writer.WriteElementString("xmp", "Rating", Xmp.NamespaceName, stars.ToString(CultureInfo.InvariantCulture));
                if (color is not null)
                    writer.WriteElementString("digiKam", "ColorLabel", DigiKam.NamespaceName, color switch
                    {
                        MediaLabelColors.Red => "1",
                        MediaLabelColors.Yellow => "3",
                        MediaLabelColors.Green => "4",
                        MediaLabelColors.Blue => "5",
                        _ => throw new InvalidOperationException()
                    });
                writer.WriteEndDocument();
            }
            return output.Length <= MaxPayloadBytes
                ? new(SidecarError.None, ImmutableArray.CreateRange(output.ToArray()))
                : ExportFailed(SidecarError.PayloadTooLarge);
        }
        catch (EncoderFallbackException) { return ExportFailed(SidecarError.InvalidUnicode); }
        catch (ArgumentException) { return ExportFailed(SidecarError.InvalidXml); }
        catch (XmlException) { return ExportFailed(SidecarError.InvalidXml); }
    }

    private static DigiKamXmpParseResult Failed(SidecarError error) =>
        new(error, [], null, DigiKamXmpFieldState.Missing, null, DigiKamXmpFieldState.Missing, false, false);

    private static SidecarExportResult ExportFailed(SidecarError error) => new(error, []);
}
