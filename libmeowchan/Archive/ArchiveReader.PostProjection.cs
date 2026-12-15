using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Archive;

public sealed partial class ArchiveReader
{
    /// <summary>
    /// P-056: reads the opening post and the latest <paramref name="recent"/> other posts with their attachments in one
    /// transaction, without the rest of the thread. Each returned post is identical to the post at the same position of
    /// <see cref="ReadThreadAsync"/> in the same catalog state.
    /// </summary>
    internal Task<ArchivedThreadExcerpt?> ReadThreadExcerptAsync(ResourceId id, int recent, CancellationToken cancellationToken = default)
    {
        ArchiveValidation.ValidateId(id);
        ArgumentOutOfRangeException.ThrowIfNegative(recent);
        return ReadAsync((connection, transaction) => ArchiveSql.ReadThreadExcerpt(connection, transaction, id, recent, cancellationToken),
            cancellationToken);
    }
}

/// <summary>
/// An immutable point projection of one thread: the opening post and the latest posts, each with its position in the
/// complete ordered read. It is not a thread: consumers that need every post (the reader, the gallery, filters) read one.
/// </summary>
internal sealed class ArchivedThreadExcerpt
{
    internal ArchivedThreadExcerpt(ArchiveThreadSummary summary, IReadOnlyList<string> mediaDirectories, bool? decimalPostOrder,
        bool usesDecimalOrder, string? profileDirectory, int postCount, string? openingPostId, int[] indexes, CapturedPost[] posts)
    {
        if (indexes.Length != posts.Length) throw new ArgumentException("Every excerpt post needs its position.", nameof(posts));
        Summary = summary;
        MediaDirectories = mediaDirectories;
        DecimalPostOrder = decimalPostOrder;
        UsesDecimalOrder = usesDecimalOrder;
        ProfileDirectory = profileDirectory;
        PostCount = postCount;
        OpeningPostId = openingPostId;
        Indexes = Array.AsReadOnly(indexes);
        Posts = Array.AsReadOnly(posts);
    }

    internal ArchiveThreadSummary Summary { get; }
    internal IReadOnlyList<string> MediaDirectories { get; }
    /// <summary>The stored source contract, as <see cref="ArchivedThreadView.DecimalPostOrder"/> holds it.</summary>
    internal bool? DecimalPostOrder { get; }
    /// <summary>Whether the complete thread sorts by decimal identity (the contract and every post id being decimal).</summary>
    internal bool UsesDecimalOrder { get; }
    internal string? ProfileDirectory { get; }
    /// <summary>The number of posts of the complete thread in this transaction.</summary>
    internal int PostCount { get; }
    internal string? OpeningPostId { get; }
    /// <summary>Ascending positions of <see cref="Posts"/> in the complete ordered read.</summary>
    internal IReadOnlyList<int> Indexes { get; }
    internal IReadOnlyList<CapturedPost> Posts { get; }

    /// <summary>
    /// A view of only the excerpt's posts, for code that projects the opening and latest posts from a view. The order is
    /// forced to the complete thread's decision, so a decimal-only subset of a non-decimal thread keeps its relative order.
    /// </summary>
    internal ArchivedThreadView ToView() => new(Summary, Posts, MediaDirectories, UsesDecimalOrder, ProfileDirectory);
}
