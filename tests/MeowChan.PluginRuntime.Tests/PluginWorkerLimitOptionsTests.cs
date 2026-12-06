using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Runtime;

namespace MeowChan.PluginRuntime.Tests;

public sealed class PluginWorkerLimitOptionsTests
{
    [Fact]
    public void DefaultsKeepTheFormerHardCodedValues()
    {
        PluginWorkerOptions options = new();
        Assert.Equal(3, options.MaximumConsecutiveFailedStarts);
        Assert.Equal(TimeSpan.FromSeconds(2), options.ExitDrainGrace);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(3, true)]
    [InlineData(10, true)]
    [InlineData(0, false)]
    [InlineData(11, false)]
    public async Task ConsecutiveFailedStartsEnforceTheirBounds(int limit, bool valid) =>
        await AssertValidationAsync(new PluginWorkerOptions { MaximumConsecutiveFailedStarts = limit }, valid);

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(30, true)]
    [InlineData(0, false)]
    [InlineData(31, false)]
    public async Task ExitDrainGraceEnforcesItsBounds(int seconds, bool valid) =>
        await AssertValidationAsync(new PluginWorkerOptions { ExitDrainGrace = TimeSpan.FromSeconds(seconds) }, valid);

    private static async Task AssertValidationAsync(PluginWorkerOptions options, bool valid)
    {
        if (!valid)
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            {
                await using PluginWorkerManager invalid = new(options);
            });
            return;
        }
        await using PluginWorkerManager manager = new(options);
    }
}
