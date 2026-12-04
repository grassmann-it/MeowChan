using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MeowChan.Interfaces;
using MeowChan.Storage;

namespace MeowChan.Tests;

/// <summary>P53-PERF-V4 regressions: watch restore, selection deltas, decision batches and revision keys.</summary>
public sealed partial class WatchRestoreAndSelectionDeltaTests
{
    private static readonly ResourceId GoldenThread = new("4chan", "g", "123");

    // P-030 golden vectors. Computed independently from the documented canonical form
    // (prefix, length-prefixed UTF-8 components, -1 for null) and cross-checked against
    // the pre-1.2.0 vectors already pinned in SourceMediaIntegrityTests.
    public static TheoryData<string, string> GoldenKeys() => new()
    {
        { "acq_nulls", "acq-v1:aeef1c951e4e66d0cf84504bb8234be7a82ce06d9ea4049757912247f3775384" },
        { "acq_empty_name", "acq-v1:a7c9fb722cfb412732ff91456f59320220d0f16c4f517213368349855cfabdec" },
        { "acq_unicode", "acq-v1:7b1b3531fd73ab2f8b2080651c1ffeb500a95d762de20d65025ad8178b9004ea" },
        { "acq_null_thread", "acq-v1:3a6ce68955a9f88b6e502e26546e75b5f38e22d05cc16bc65987e0f6c6d29f24" },
        { "acq_ext", "acq-v2:e60b4310d369f40503550dce4dac412f6d5ecbb5e81381b1e7d77bd1cffc5502" },
        { "acq_ext_hint_only", "acq-v2:5758fb0f39cf08cf0000aa1c2892b514032391959da4cf3c13e0290d3502e656" },
        { "att_basic", "att-v1:6e1e1744e307dcd2825067dbcc32063fd348aee121650740cb8734ec9d14e129" },
        { "att_order", "att-v1:a328322de00fb3f71fddc62d9dd72bf2754a8b7ba55e47d4caa26f956b67997c" },
        { "att_ext", "att-v2:64e18c18c68cbacaf0c9fb52fde4d16f19bdc4bac7848f9b67429dbf42f0ce20" },
    };

    [Theory]
    [MemberData(nameof(GoldenKeys))]
    public void RevisionKeysStayByteIdenticalToLegacyProfiles(string name, string expected)
    {
        Assert.Equal(expected, GoldenKey(name));
        Assert.Equal(expected, LegacyKey(name));
    }

    [Fact]
    public void PooledRevisionHashMatchesLegacyIncrementalHashForVariedInputs()
    {
        Random random = new(53_030);
        string[] texts = ["", "a", "ä", "\U0001F431", new string('x', 4096), "日本語", "%C3%A4", "0"];
        for (int index = 0; index < 500; index++)
        {
            string? Pick(bool allowNull = true) => allowNull && random.Next(4) == 0 ? null : texts[random.Next(texts.Length)] + index;
            ResourceId resource = new(Pick(false)!, Pick(false)!, random.Next(5) == 0 ? null : Pick(false));
            MediaProviderSizeHint? hint = random.Next(3) == 0
                ? new MediaProviderSizeHint(random.Next(10_000).ToString(CultureInfo.InvariantCulture), "MiB", (MediaSizePrecision)random.Next(3)) : null;
            MediaProviderMetadata provider = new(Pick(false)!, Pick(false)!, "https://e.test/" + index + Pick(false), Pick(),
                random.Next(3) == 0 ? null : random.NextInt64(0, long.MaxValue), Pick(), Pick())
                { ExpectedSha1 = random.Next(3) == 0 ? Pick(false) : null, ProviderSizeHint = hint };
            Assert.Equal(Legacy("acq", resource, provider, null, null), MediaRevisionKeys.CreateAcquisitionKey(resource, provider));
            string post = Pick(false)!;
            int position = random.Next(0, int.MaxValue);
            Assert.Equal(Legacy("att", resource, provider, post, position),
                MediaRevisionKeys.CreateAttachmentKey(resource, post, position, provider));
        }
    }

    [Fact]
    public void PooledRevisionHashStillRejectsInvalidUtf16AndNullArguments()
    {
        MediaProviderMetadata raw = new("m", "original", "https://stub.test/m", "\uD800", 4, null, null);
        Assert.Throws<EncoderFallbackException>(() => MediaRevisionKeys.CreateAcquisitionKey(GoldenThread, raw));
        Assert.Throws<ArgumentNullException>(() => MediaRevisionKeys.CreateAcquisitionKey(null!, raw with { OriginalFileName = null }));
        Assert.Throws<ArgumentNullException>(() => MediaRevisionKeys.CreateAcquisitionKey(GoldenThread, null!));
    }

    private static string GoldenKey(string name)
    {
        (string kind, ResourceId resource, MediaProviderMetadata provider, string? post, int? position) = GoldenCase(name);
        return kind == "acq" ? MediaRevisionKeys.CreateAcquisitionKey(resource, provider)
            : MediaRevisionKeys.CreateAttachmentKey(resource, post!, position!.Value, provider);
    }

    private static string LegacyKey(string name)
    {
        (string kind, ResourceId resource, MediaProviderMetadata provider, string? post, int? position) = GoldenCase(name);
        return Legacy(kind, resource, provider, post, position);
    }

    private static (string Kind, ResourceId Resource, MediaProviderMetadata Provider, string? Post, int? Position) GoldenCase(string name)
    {
        const string Sha1 = "AAAAAAAAAAAAAAAAAAAAAAAAAAA=";
        MediaProviderMetadata basic = new("1", "original", "https://i.example/1.jpg", null, null, null, null);
        return name switch
        {
            "acq_nulls" => ("acq", GoldenThread, basic, null, null),
            "acq_empty_name" => ("acq", GoldenThread, basic with { OriginalFileName = "" }, null, null),
            "acq_unicode" => ("acq", new ResourceId("8kun", "b", "äö"), new MediaProviderMetadata("mü", "thumb",
                "https://i.example/%C3%A4.png", "Kätzchen \U0001F431.png", 1234, "AAAAAAAAAAAAAAAAAAAAAA==", null), null, null),
            "acq_null_thread" => ("acq", new ResourceId("booru", "posts"), new MediaProviderMetadata("9", "original",
                "https://b.example/9.webm", null, 0, null, null), null, null),
            "acq_ext" => ("acq", GoldenThread, basic with { ExpectedSize = 5, ExpectedSha256 = new string('a', 64), ExpectedSha1 = Sha1,
                ProviderSizeHint = new MediaProviderSizeHint("1.5", "MiB", MediaSizePrecision.Rounded) }, null, null),
            "acq_ext_hint_only" => ("acq", GoldenThread, basic with { ProviderSizeHint = new MediaProviderSizeHint("12", "KB") }, null, null),
            "att_basic" => ("att", GoldenThread, basic with { OriginalFileName = "a.jpg", ExpectedSize = 42 }, "123", 0),
            "att_order" => ("att", GoldenThread, basic with { OriginalFileName = "a.jpg", ExpectedSize = 42 }, "0", 123),
            "att_ext" => ("att", GoldenThread, new MediaProviderMetadata("2", "original", "https://i.example/2.jpg", null, null, null, null)
                { ExpectedSha1 = Sha1, ProviderSizeHint = new MediaProviderSizeHint("3", "MB", MediaSizePrecision.Truncated) }, "456", 7),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
    }

    // Verbatim pre-P-030 algorithm (per-field arrays and IncrementalHash), kept as the oracle.
    private static string Legacy(string kind, ResourceId resource, MediaProviderMetadata provider, string? post, int? position)
    {
        Encoding encoding = new UTF8Encoding(false, true);
        bool extended = provider.ExpectedSha1 != null || provider.ProviderSizeHint != null;
        string prefix = kind + (extended ? "-v2:" : "-v1:");
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string? value)
        {
            byte[]? bytes = value == null ? null : encoding.GetBytes(value);
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, bytes?.Length ?? -1);
            hash.AppendData(length);
            if (bytes != null) hash.AppendData(bytes);
        }
        Add(prefix); Add(resource.Source); Add(resource.Board); Add(resource.Thread);
        Add(provider.MediaId); Add(provider.Variant); Add(provider.Url); Add(provider.OriginalFileName);
        Add(provider.ExpectedSize?.ToString(CultureInfo.InvariantCulture)); Add(provider.ExpectedMd5); Add(provider.ExpectedSha256);
        if (extended)
        {
            Add(provider.ExpectedSha1);
            Add(provider.ProviderSizeHint?.RawValue); Add(provider.ProviderSizeHint?.UnitLabel);
            Add(provider.ProviderSizeHint == null ? null : ((int)provider.ProviderSizeHint.Precision).ToString(CultureInfo.InvariantCulture));
        }
        if (position.HasValue) { Add(post); Add(position.Value.ToString(CultureInfo.InvariantCulture)); }
        return prefix + Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
}
