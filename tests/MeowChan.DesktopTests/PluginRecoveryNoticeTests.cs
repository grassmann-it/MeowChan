using System.Runtime.CompilerServices;
using MeowChan.Desktop;
using MeowChan.Desktop.Plugins;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MeowChan.DesktopTests;

public sealed class PluginRecoveryNoticeTests
{
    private const string PluginId = "fixture.recovery";
    private const string Name = "Fixture plugin";

    [Theory]
    [InlineData("waiting-for-worker", null)]
    [InlineData("idle", null)]
    [InlineData("restart-delay", null)]
    [InlineData("unavailable", 42)]
    public void HiddenRestartRemainsPendingUntilItCanBeReportedOnce(string state, int? pid)
    {
        Dictionary<string, (long Registration, long Restarts, bool Blocked)> seen = new() { [PluginId] = (0, 1, false) };
        var hidden = MainWindow.SamplePluginRecovery([Worker(state, pid, 2)], seen);
        Assert.Empty(hidden.Restarted);
        Assert.Empty(hidden.Blocked);
        Assert.Equal((0L, 1L, false), hidden.Seen[PluginId]);

        var visible = MainWindow.SamplePluginRecovery([Worker("ready", 42, 2)], hidden.Seen);
        Assert.Equal(Name, Assert.Single(visible.Restarted));
        Assert.Equal((0L, 2L, false), visible.Seen[PluginId]);
        Assert.Empty(MainWindow.SamplePluginRecovery([Worker("ready", 42, 2)], visible.Seen).Restarted);
    }

    [Fact]
    public void InterventionSupersedesAnUnreportedRestartAndWarnsOnlyOnce()
    {
        Dictionary<string, (long Registration, long Restarts, bool Blocked)> seen = new();
        var hidden = MainWindow.SamplePluginRecovery([Worker("idle", null, 1)], seen);
        var intervention = MainWindow.SamplePluginRecovery([Worker("intervention-required", null, 1)], hidden.Seen);
        Assert.Equal(Name, Assert.Single(intervention.Blocked));
        Assert.Empty(intervention.Restarted);
        Assert.Empty(MainWindow.SamplePluginRecovery([Worker("intervention-required", null, 1)], intervention.Seen).Blocked);
        Assert.Empty(MainWindow.SamplePluginRecovery([Worker("ready", 42, 1)], intervention.Seen).Restarted);
    }

    [Fact]
    public void SessionRetryDispatchesTheCallOffThreadAndOutsideTheStateLock()
    {
        // The synchronous prefix of RetryAsync must not run on the UI caller or under the session lock.
        var method = Source("Desktop/PluginSession.Presentation.cs").Method(nameof(PluginSession.RetryProductionWorkerAsync));
        var stateLock = Assert.Single(method.DescendantNodes().OfType<LockStatementSyntax>(), node => node.Expression.ToString() == "_state");
        var retry = Assert.Single(method.Calls("RetryAsync"));
        Assert.True(retry.SpanStart >= stateLock.Span.End);
        var dispatch = Assert.Single(method.Calls("Run", "Task"));
        Assert.True(dispatch.Span.Contains(retry.Span));
        Assert.Equal("token", dispatch.ArgumentList.Arguments.Last().Expression.ToString());
    }

    [Fact]
    public void RecoveryCountIsPublishedAfterTheNewSlotAndReadyState()
    {
        var source = Source("MeowChan.PluginHost/Runtime/PluginWorkerClient.cs");
        var start = source.Method("EnsureConnectionAsync");
        var publish = Assert.Single(start.Calls("Increment", "Interlocked"), call =>
            call.ArgumentList.Arguments.Single().Expression.ToString() == "_recoveryCount");
        var assignments = start.DescendantNodes().OfType<AssignmentExpressionSyntax>().ToArray();
        var slot = Assert.Single(assignments, node => node.Left.ToString() == "_slot" && node.Right.ToString() == "_watchedSlot = slot");
        var ready = Assert.Single(assignments, node => node.Left.ToString() == "_state" && node.Right.ToString() == "\"ready\"");
        Assert.True(slot.Span.End <= publish.SpanStart && ready.Span.End <= publish.SpanStart);
    }

    private static PluginProductionWorkerSnapshot Worker(string state, int? pid, long count) =>
        new(PluginId, new(new("instance", "build", "config"), state, pid, null, null, []) { RecoveryCount = count }) { Name = Name };

    private static Microsoft.CodeAnalysis.SyntaxNode Source(string relative, [CallerFilePath] string path = "") =>
        CSharpSource.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!, "..", "..", relative)));
}
