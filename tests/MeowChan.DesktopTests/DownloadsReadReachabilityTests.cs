using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MeowChan.DesktopTests;

/// <summary>
/// Regression coverage for the Downloads list's primary Read action. The row handler runs in
/// Avalonia's tunnel phase, before DataGrid has committed a pointer selection; composing the
/// menu synchronously therefore used to make Read look unavailable on a right-click.
/// </summary>
public sealed class DownloadsReadReachabilityTests
{
    private static string Source(string relative, [CallerFilePath] string sourcePath = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative)));

    [Fact]
    public void PointerContextMenuIsComposedAfterTheDataGridSelectionRoute()
    {
        var source = CSharpSource.Parse(Source("Desktop/Shell/MainWindow.Selection.cs"));
        var pointerHandler = source.Method("SelectDownloadContextRow");
        var openDeferred = Assert.Single(pointerHandler.Calls("OpenDownloadContextMenuAsync"));
        var callback = Assert.IsAssignableFrom<AnonymousFunctionExpressionSyntax>(
            openDeferred.Ancestors().FirstOrDefault(node => node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax));
        Assert.IsType<AwaitExpressionSyntax>(openDeferred.Parent);
        var callbackArgument = Assert.IsType<ArgumentSyntax>(callback.Parent);
        var arguments = Assert.IsType<ArgumentListSyntax>(callbackArgument.Parent);
        var post = Assert.IsType<InvocationExpressionSyntax>(arguments.Parent);
        Assert.True(post.Expression.IsEquivalentTo(SyntaxFactory.ParseExpression("Dispatcher.UIThread.Post")));
        Assert.Collection(arguments.Arguments,
            argument => Assert.Equal(callbackArgument.Span, argument.Span),
            argument => Assert.True(argument.Expression.IsEquivalentTo(SyntaxFactory.ParseExpression("DispatcherPriority.Background")),
                "the menu must wait until DataGrid's pointer selection handling has completed"));
        Assert.Empty(pointerHandler.Calls("BuildDownloadMenu"));
        Assert.Empty(pointerHandler.Calls("Open"));
        Assert.DoesNotContain(pointerHandler.DescendantNodes().OfType<MemberBindingExpressionSyntax>(),
            member => member.Name.Identifier.ValueText == "Open" && member.Parent is InvocationExpressionSyntax);

        var helper = source.Method("OpenDownloadContextMenuAsync");
        var build = Assert.Single(helper.Calls("BuildDownloadMenu"));
        var open = Assert.Single(helper.Calls("Open"));
        Assert.True(build.SpanStart < open.SpanStart, "the deferred callback must compose the menu before opening it");
    }

    [Fact]
    public void AThreadDoubleClickUsesTheReaderAndTheThreadReadMenuIsItsFirstPrimaryAction()
    {
        string xaml = Source("Desktop/Shell/MainWindow.axaml");
        int threads = xaml.IndexOf("x:Name=\"ThreadsDataGrid\"", StringComparison.Ordinal);
        int boards = xaml.IndexOf("x:Name=\"BoardsDataGrid\"", StringComparison.Ordinal);
        Assert.True(threads >= 0 && boards > threads);
        string threadGrid = xaml[threads..boards];
        Assert.Contains("DoubleTapped=\"OnThreadDoubleTapped\"", threadGrid, StringComparison.Ordinal);

        string window = Source("Desktop/Shell/MainWindow.axaml.cs");
        int handler = window.IndexOf("private async void OnThreadDoubleTapped", StringComparison.Ordinal);
        int boardHandler = window.IndexOf("private void OnBoardDoubleTapped", handler, StringComparison.Ordinal);
        Assert.True(handler >= 0 && boardHandler > handler);
        string doubleClick = window[handler..boardHandler];
        Assert.Contains("OpenDownloadReaderAsync(row.Snapshot.Id, target)", doubleClick, StringComparison.Ordinal);
        Assert.Contains("SelectedThreads().Length != 1", doubleClick, StringComparison.Ordinal);
        Assert.Contains("target?.DataContext is not ThreadRow", doubleClick, StringComparison.Ordinal);

        string menu = Source("Desktop/Shell/MainWindow.Menus.cs");
        int read = menu.IndexOf("Add(\"thread.read\"", StringComparison.Ordinal);
        int gallery = menu.IndexOf("Add(\"gallery.open\"", read, StringComparison.Ordinal);
        Assert.True(read >= 0 && gallery > read, "Read must precede Gallery in the thread context menu.");
    }

    [Fact]
    public void ReadUsesTheValidatedThreadSelectionInsteadOfAStaleRawDataGridCount()
    {
        string menu = Source("Desktop/Shell/MainWindow.Menus.cs");
        int read = menu.IndexOf("Add(\"thread.read\"", StringComparison.Ordinal);
        Assert.True(read >= 0);
        string gate = menu[read..menu.IndexOf("Add(\"gallery.open\"", read, StringComparison.Ordinal)];
        Assert.Contains("frozen.Threads.Length == 1", gate, StringComparison.Ordinal);
        Assert.DoesNotContain("grid.SelectedItems.Count == 1", gate, StringComparison.Ordinal);

        string selection = Source("Desktop/Shell/MainWindow.Selection.cs");
        int key = selection.IndexOf("else if (SelectedThreads().Length == 1)", StringComparison.Ordinal);
        Assert.True(key >= 0, "Enter must use the same validated selection as the menu");
    }
}
