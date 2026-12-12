using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Transfer;

namespace MeowChan.Tests.Tags;

public sealed class DownloadTagReconciliationTests
{
    [Fact]
    public async Task NextCompletionRetriesFailedTagAndPersonWritesAfterEarlierReconciliation()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        using StubImageBoard board = new();
        var thread = board.GetThread(new Uri("https://stub.test/g/thread/123"));
        ResourceId resource = new(board.Name, thread.Board.BoardCode, thread.ThreadId);
        string directory = Path.Combine(temp.Path, "media");
        DownloadItem first = Item("456", null), revised = Item("456", 3);
        PrivateMediaTagTarget oldTarget = Target(first), newTarget = Target(revised);
        PrivateTagStore tags = new(temp.Path, lease);
        TagId tag = tags.Define("cat").Tag;
        Assert.True(tags.SetMedia(tag, oldTarget, true).Changed);
        MediaPersonStore persons = new(temp.Path, lease);
        Guid person = Guid.NewGuid();
        using (var admission = lease.Admission.EnterStoreWriter())
            persons.SetAdmitted(person, new(person, "Alex", null, []), [new MediaTagSubject.Bound(oldTarget)], true, 0, admission);

        lease.Admission.CompleteStartup();
        using ProfileProducerEpoch epoch = ProfileProducerEpoch.Open(lease.Admission);
        await using DownloadQueue queue = new(1, long.MaxValue);
        queue.BindProfileLease(lease);
        queue.InstallProfileEpoch(epoch);
        try
        {
            await CompleteAsync(first);
            // Both stores refuse to overwrite a damaged backup. Their primary documents stay readable.
            string tagBackup = Path.Combine(temp.Path, PrivateTagStore.FileName + ".bak");
            string personBackup = Path.Combine(temp.Path, MediaPersonStore.FileName + ".bak");
            File.WriteAllText(tagBackup, "{");
            File.WriteAllText(personBackup, "{");
            await CompleteAsync(revised);
            Assert.Empty(tags.ReadSnapshot().TagsOf(newTarget));
            Assert.False(persons.ReadSnapshot().Carries(person, new MediaTagSubject.Bound(newTarget)));

            File.Delete(tagBackup);
            File.Delete(personBackup);
            await CompleteAsync(Item("789", 3));
            foreach (var target in new[] { oldTarget, newTarget })
            {
                Assert.Equal(tag, Assert.Single(tags.ReadSnapshot().TagsOf(target)).Id);
                Assert.True(persons.ReadSnapshot().Carries(person, new MediaTagSubject.Bound(target)));
            }
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
            await epoch.Close().WaitAsync(TestWait.Timeout);
        }

        DownloadItem Item(string id, long? size)
        {
            Uri url = new($"https://stub.test/media/{id}.bin");
            MediaProviderMetadata provider = new(id, "original", url.AbsoluteUri, null, size, null, null);
            return new(url, Path.Combine(directory, id + ".bin"), board, thread, id, size)
            {
                AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(resource, provider),
                AttachmentReferences = [new(resource, id, 0, MediaRevisionKeys.CreateAttachmentKey(resource, id, 0, provider))]
            };
        }

        static PrivateMediaTagTarget Target(DownloadItem item)
        {
            Assert.True(PrivateMediaTagTarget.TryCreate(item.AttachmentReferences[0], item.MediaIdentifier, item.Variant,
                TransferMediaRole.Original, MediaLibraryIndexTests.Sha([1, 2, 3]), out var target, out _));
            return target!;
        }

        async Task CompleteAsync(DownloadItem item)
        {
            Assert.True(queue.TryEnqueue(item));
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            var manifest = await MediaAssetReader.OpenAsync(directory);
            Assert.Contains(item.AttachmentReferences[0].RevisionKey, manifest.AttachmentBindings.Keys);
        }
    }
}
