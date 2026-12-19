using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Desktop;

internal static class UrlCommandProtocol
{
    internal const byte Request = 3;
    internal const byte Supported = 4;
    internal const byte SchemeRequest = 6;
    internal const byte NamedSchemeRequest = 7;

    internal static async Task<string?> ReadSchemeAsync(Stream stream, CancellationToken token)
    {
        byte[] size = new byte[1];
        await stream.ReadExactlyAsync(size, token).ConfigureAwait(false);
        if (size[0] is < 2 or > Config.CustomSchemeLengthMaximum) return null;
        byte[] name = new byte[size[0]];
        await stream.ReadExactlyAsync(name, token).ConfigureAwait(false);
        string scheme = System.Text.Encoding.ASCII.GetString(name);
        return UrlCommandParser.IsSchemeArgument(scheme + ":") ? scheme.ToLowerInvariant() : null;
    }

    private const byte Reply = 5;
    private const byte Version = 1;

    internal static async Task WriteRequestAsync(Stream stream, UrlCommand[] commands, CancellationToken token)
    {
        await stream.WriteAsync(new byte[] { Version, checked((byte)commands.Length) }, token).ConfigureAwait(false);
        byte[] header = new byte[3];
        foreach (UrlCommand command in commands)
        {
            byte[] url = UrlCommandParser.Utf8.GetBytes(command.Url);
            header[0] = (byte)command.Action;
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(1), checked((ushort)url.Length));
            await stream.WriteAsync(header, token).ConfigureAwait(false);
            await stream.WriteAsync(url, token).ConfigureAwait(false);
        }
    }

    // The listener has already consumed the request marker. An empty list is the status query.
    internal static async Task<UrlCommand[]?> ReadRequestAsync(Stream stream, CancellationToken token, bool fromScheme = false, string? scheme = null)
    {
        UrlCommandLimits maximum = UrlCommandLimits.Maximum;
        byte[] metadata = new byte[2];
        await stream.ReadExactlyAsync(metadata, token).ConfigureAwait(false);
        if (metadata[0] != Version || metadata[1] > maximum.Count) return null;
        if (scheme != null && (metadata[1] == 0 || (scheme != UrlCommandParser.LegacyScheme && metadata[1] != 1))) return null;
        var commands = new UrlCommand[metadata[1]];
        byte[] header = new byte[3];
        for (int index = 0; index < commands.Length; index++)
        {
            await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
            UrlAction action = (UrlAction)header[0];
            int length = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(1));
            if (action is not (UrlAction.Add or UrlAction.Open) || length > maximum.UrlBytes) return null;
            byte[] url = new byte[length];
            await stream.ReadExactlyAsync(url, token).ConfigureAwait(false);
            // Invalid UTF-8 is an invalid address; the remaining entries can still be handled.
            string value;
            try { value = UrlCommandParser.Utf8.GetString(url); }
            catch (System.Text.DecoderFallbackException) { value = string.Empty; }
            commands[index] = new(action, value, fromScheme, scheme);
        }
        return commands;
    }

    internal static ValueTask WriteReplyAsync(Stream stream, UrlResult[] results, CancellationToken token)
    {
        byte[] bytes = new byte[3 + results.Length];
        bytes[0] = Reply;
        bytes[1] = Version;
        bytes[2] = checked((byte)results.Length);
        for (int index = 0; index < results.Length; index++) bytes[3 + index] = (byte)results[index];
        return stream.WriteAsync(bytes, token);
    }

    internal static async Task<UrlResult[]?> ReadReplyAsync(Stream stream, int expected, CancellationToken token)
    {
        byte[] header = new byte[3];
        // An older server closes the connection without a reply.
        if (await stream.ReadAsync(header.AsMemory(0, 1), token).ConfigureAwait(false) == 0 || header[0] != Reply) return null;
        await stream.ReadExactlyAsync(header.AsMemory(1), token).ConfigureAwait(false);
        if (header[1] != Version || header[2] != expected) return null;
        byte[] bytes = new byte[expected];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        var results = new UrlResult[expected];
        for (int index = 0; index < results.Length; index++)
        {
            UrlResult code = (UrlResult)bytes[index];
            if (!Enum.IsDefined(code)) return null;
            results[index] = code;
        }
        return results;
    }
}
