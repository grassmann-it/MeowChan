using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.WorkViews;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

/// <summary>WV3 (plan AP5 §1.5): the reader rows of <see cref="WorkViewPolicy"/> and their registration in ArchivePage.axaml.</summary>
[Collection("Localization")]
public sealed class ReaderWorkViewTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string Wv = "using:MeowChan.Desktop.WorkViews";
    private static readonly string[] ReaderBars = ["ReaderToolbar", "ReaderMediaTools", "ReaderMediaActions"];

    private static WorkViewEntry[] ReaderRows() => WorkViewPolicy.Entries.Where(entry => entry.Page == WorkViewPage.Reader).ToArray();

    private static XElement Page() => XDocument.Load(Root("Desktop/Views/Archive/ArchivePage.axaml")).Root!;

    private static XElement Bar(string name) => Page().Descendants().Single(element => (string?)element.Attribute(X + "Name") == name);

    private static string? Id(XElement element) => (string?)element.Attribute(XName.Get("WorkViewElement.Id", Wv));

    private static XElement[] Items(XElement bar) => bar.Elements().Where(element => !element.Name.LocalName.EndsWith(".Styles", StringComparison.Ordinal)).ToArray();

    [Fact]
    public void EveryReaderBarItemIsRegisteredAndTheViewGroupDocksToTheRight()
    {
        foreach (string name in ReaderBars)
        {
            XElement bar = Bar(name);
            Assert.Equal("True", (string?)bar.Attribute("PrioritizedOverflow"));
            XElement[] items = Items(bar);
            Assert.NotEmpty(items);
            foreach (XElement item in items.SelectMany(item => item.Name.LocalName == "SidebarToggleGroup" ? item.Elements() : [item]))
            {
                string label = name + "/" + (string?)item.Attribute(X + "Name");
                string id = Id(item) ?? throw new Xunit.Sdk.XunitException(label + " has no wv:WorkViewElement.Id.");
                Assert.Equal(id.StartsWith("archive.header.", StringComparison.Ordinal) ? WorkViewPage.Archive : WorkViewPage.Reader,
                    WorkViewPolicy.Get(id).Page);
                XAttribute? overflow = item.Attributes().SingleOrDefault(attribute => attribute.Name.LocalName == "ToolBar.OverflowMode");
                if (id == "reader.toolbar.fullscreen") Assert.Equal("Never", overflow?.Value);
                else Assert.Null(overflow);
