using System.Runtime.CompilerServices;
using MeowChan.Desktop;
using MeowChan.PluginHost.Runtime;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MeowChan.DesktopTests;

public sealed class PluginRecoveryNoticeTests
{
    private const string PluginId = "fixture.recovery";
    private const string Name = "Fixture plugin";

    [Fact]
    public void SuccessfulRecoveryIsReportedOnceInEachRegistration()
    {
        Dictionary<string, PluginWorkerRecoveryOutcome> seen = new();
        var first = Outcome(registration: 1, count: 2);
        var shown = MainWindow.SamplePluginRecovery([first], seen);
        Assert.Equal(Name, Assert.Single(shown.Restarted));
        Assert.Empty(shown.Blocked);
        Assert.Empty(MainWindow.SamplePluginRecovery([first], shown.Seen).Restarted);

        var second = Outcome(registration: 2, count: 1);
        var reenabled = MainWindow.SamplePluginRecovery([second], shown.Seen);
        Assert.Equal(Name, Assert.Single(reenabled.Restarted));
        Assert.Empty(reenabled.Blocked);
        Assert.Empty(MainWindow.SamplePluginRecovery([second], reenabled.Seen).Restarted);
    }

    [Fact]
    public void InterventionSupersedesAnUnreportedRestartAndWarnsOncePerRegistration()
    {
        Dictionary<string, PluginWorkerRecoveryOutcome> seen = new();
        var blocked = Outcome(registration: 1, count: 1, blocked: true);
        var intervention = MainWindow.SamplePluginRecovery([blocked], seen);
        Assert.Equal(Name, Assert.Single(intervention.Blocked));
        Assert.Empty(intervention.Restarted);
        Assert.Empty(MainWindow.SamplePluginRecovery([blocked], intervention.Seen).Blocked);
        Assert.Empty(MainWindow.SamplePluginRecovery([Outcome(registration: 1, count: 1)], intervention.Seen).Restarted);
        var reenabled = MainWindow.SamplePluginRecovery([Outcome(registration: 2, count: 0, blocked: true)], intervention.Seen);
        Assert.Equal(Name, Assert.Single(reenabled.Blocked));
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

    private static (string, string, PluginWorkerRecoveryOutcome) Outcome(long registration, long count, bool blocked = false) =>
        (PluginId, Name, new(registration, count, blocked));

    private static Microsoft.CodeAnalysis.SyntaxNode Source(string relative, [CallerFilePath] string path = "") =>
        CSharpSource.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!, "..", "..", relative)));
}
