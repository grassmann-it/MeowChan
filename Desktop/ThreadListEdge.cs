using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MeowChan;

/// <summary>Where the Archive's thread list stands: beside the reader (left/right) or as a strip above or below it.</summary>
public enum ThreadListEdge { Left, Right, Top, Bottom }

/// <summary>
/// Keeps the existing profile value <c>ArchiveThreadListRight</c>: left and right stay <c>false</c>/<c>true</c>, so older
/// profiles read unchanged; a strip is written as <c>"Top"</c> or <c>"Bottom"</c>. Anything unknown reads as left.
/// </summary>
public sealed class ThreadListEdgeJsonConverter : JsonConverter<ThreadListEdge>
{
    public override ThreadListEdge Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.True => ThreadListEdge.Right,
        JsonTokenType.String => reader.GetString() switch
        {
            string text when text.Equals("Top", StringComparison.OrdinalIgnoreCase) => ThreadListEdge.Top,
            string text when text.Equals("Bottom", StringComparison.OrdinalIgnoreCase) => ThreadListEdge.Bottom,
            string text when text.Equals("Right", StringComparison.OrdinalIgnoreCase)
                || text.Equals("true", StringComparison.OrdinalIgnoreCase) => ThreadListEdge.Right,
            _ => ThreadListEdge.Left
        },
        _ => ThreadListEdge.Left
    };

    public override void Write(Utf8JsonWriter writer, ThreadListEdge value, JsonSerializerOptions options)
    {
        switch (value)
        {
            case ThreadListEdge.Top: writer.WriteStringValue("Top"); break;
            case ThreadListEdge.Bottom: writer.WriteStringValue("Bottom"); break;
            default: writer.WriteBooleanValue(value == ThreadListEdge.Right); break;
        }
    }
}
