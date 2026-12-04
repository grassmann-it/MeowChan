using MeowChan.Boards.Base;
using MeowChan.Interfaces;
using Serilog.Events;

namespace MeowChan.Tests;

public sealed class ThreadActivityLogLevelTests
{
    [Theory]
    [InlineData(ThreadActivity.Finished, ThreadActivity.Checking)]
    [InlineData(ThreadActivity.Checking, ThreadActivity.Finished)]
    [InlineData(ThreadActivity.Checking, ThreadActivity.Downloading)]
    [InlineData(ThreadActivity.Pending, ThreadActivity.Checking)]
    [InlineData(ThreadActivity.Checking, ThreadActivity.NoMedia)]
    [InlineData(ThreadActivity.Checking, ThreadActivity.SourceUnavailable)]
    [InlineData(ThreadActivity.SourceUnavailable, ThreadActivity.Error)]
    public void EveryRecheckFlipIsOnlyADebugDetail(ThreadActivity previous, ThreadActivity value) =>
        Assert.Equal(LogEventLevel.Debug, BaseThread.ActivityLogLevel(previous, value));

    [Theory]
    [InlineData(ThreadActivity.Checking, ThreadActivity.Error)]
    [InlineData(ThreadActivity.Error, ThreadActivity.Finished)]
    [InlineData(ThreadActivity.Checking, ThreadActivity.NotFound)]
    [InlineData(ThreadActivity.Finished, ThreadActivity.Stopped)]
    [InlineData(ThreadActivity.Stopped, ThreadActivity.Checking)]
    public void EnteringOrLeavingAnErrorGoneOrStoppedStateStaysInformation(ThreadActivity previous, ThreadActivity value) =>
        Assert.Equal(LogEventLevel.Information, BaseThread.ActivityLogLevel(previous, value));
}
