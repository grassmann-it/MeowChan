namespace MeowChan.Tests;

using System;

internal static class ChanImageFixture
{
    // Complete 1x1 images, not just the signature or the format header.
    internal static readonly byte[] Jpeg = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/wAALCAABAAEBAREA/8QAFAABAAAAAAAAAAAAAAAAAAAAAf/EABQQAQAAAAAAAAAAAAAAAAAAAAD/2gAIAQEAAD8AH//Z");
    internal static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAAAAAA6fptVAAAACklEQVR42mOoBwAAgQCAfhwpxwAAAABJRU5ErkJggg==");
    internal static readonly byte[] PngLandscape = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAIAAAB7QOjdAAAAD0lEQVR4nGP8z8DAwMAAAAYIAQHLR3Z1AAAAAElFTkSuQmCC");
    internal static readonly byte[] PngPortrait = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAACCAAAAAC86un7AAAADElEQVR4nGPQYmIAAACGAC27oE2RAAAAAElFTkSuQmCC");
    internal static readonly byte[] Gif = Convert.FromBase64String("R0lGODdhAQABAIEAAH9/fwAAAAAAAAAAACwAAAAAAQABAAAIBAABBAQAOw==");

    internal static byte[] AlternateJpeg(byte density = 2)
    {
        byte[] bytes = (byte[])Jpeg.Clone();
        bytes[15] = density; // JFIF density metadata; keeps a valid JPEG of the same length.
        return bytes;
    }
}
