using MeowChan.Boards.Base;
using MeowChan.Interfaces;
using Xunit.Abstractions;

namespace MeowChan.Tests;

public sealed class PollingTriggerReuseTests(ITestOutputHelper output)
{
    [Fact]
    public void OneThousandRegularConsumesKeepTheSamePendingSignal()
    {
        PollingTrigger trigger = new();
        Task original = trigger.WaitForRequestAsync(default);
        int newSignals = 0;
        for (int i = 0; i < 1000; i++)
        {
            trigger.Consume();
            if (!ReferenceEquals(original, trigger.WaitForRequestAsync(default))) newSignals++;
        }

        Assert.Equal(0, newSignals);
        Assert.False(original.IsCompleted);
        Assert.Equal(CheckRequestStatus.Scheduled, trigger.Request());
        Assert.True(original.IsCompletedSuccessfully);
        output.WriteLine($"1,000 regular consumes without a request: {newSignals} new signal objects.");
    }

    [Fact]
    public async Task RequestCoalescesBeforeConsumeAndSignalsTheNextWaiterAfterConsume()
    {
        PollingTrigger trigger = new();
        Task first = trigger.WaitForRequestAsync(default);
        Assert.Equal(CheckRequestStatus.Scheduled, trigger.Request());
        Assert.Equal(CheckRequestStatus.AlreadyScheduled, trigger.Request());
        Assert.Equal(CheckRequestStatus.AlreadyScheduled, trigger.Request());
        await first.WaitAsync(TestWait.Timeout);

        trigger.Consume();
        Task second = trigger.WaitForRequestAsync(default);
        Assert.NotSame(first, second);
        Assert.False(second.IsCompleted);
        Assert.Equal(CheckRequestStatus.Scheduled, trigger.Request());
        await second.WaitAsync(TestWait.Timeout);
    }

    [Fact]
    public async Task RequestRacingConsumeIsEitherCoalescedOrAvailableForTheNextPoll()
    {
        for (int i = 0; i < 30; i++)
        {
            PollingTrigger trigger = new();
            Assert.Equal(CheckRequestStatus.Scheduled, trigger.Request());
            TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task consume = Task.Run(async () => { await start.Task; trigger.Consume(); });
            Task<CheckRequestStatus> request = Task.Run(async () => { await start.Task; return trigger.Request(); });
            start.SetResult();
            await consume.WaitAsync(TestWait.Timeout);
            CheckRequestStatus status = await request.WaitAsync(TestWait.Timeout);

            Task next = trigger.WaitForRequestAsync(default);
            if (status == CheckRequestStatus.AlreadyScheduled)
            {
                Assert.False(next.IsCompleted);
                Assert.Equal(CheckRequestStatus.Scheduled, trigger.Request());
            }
            else Assert.Equal(CheckRequestStatus.Scheduled, status);
            await next.WaitAsync(TestWait.Timeout);
        }
    }

    [Fact]
    public async Task RegularConsumeKeepsAnExistingDelayWaiterReachableAndManualRequestDrainsDelay()
    {
        PollingTrigger trigger = new();
        Task delay = Task.CompletedTask;
        Task<bool> waiting = trigger.WaitOrDelayAsync(token => delay = Task.Delay(Timeout.InfiniteTimeSpan, token), default);

        trigger.Consume();
        Assert.False(waiting.IsCompleted);
        Assert.Equal(CheckRequestStatus.Scheduled, trigger.Request());
        Assert.True(await waiting.WaitAsync(TestWait.Timeout));
        Assert.True(delay.IsCanceled);
    }
}
