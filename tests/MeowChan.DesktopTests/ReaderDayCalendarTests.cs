using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using SkiaSharp;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

/// <summary>R15 "Jump to day": the pure calendar model (month grid, intensity, cursor moves), the icon, the command and its texts.</summary>
[Collection("Localization")]
public sealed class ReaderDayCalendarTests
{
    private static readonly string[] CalendarKeys =
    [
        "prevMonth", "nextMonth", "month", "first", "current", "last", "prevActive", "nextActive", "summary", "less", "more", "undated", "grid"
    ];

    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    private static ReaderThreadDay Day(DateOnly? date, int count, string id) => new(date, count, id);

    private static ReaderDayCalendarModel Model(DayOfWeek first, DateOnly? active, params ReaderThreadDay[] days) => new(days, active, first);

    // ---- Month grid ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AMondayWeekStartPutsMondayInTheFirstColumnAndPadsWithTheNeighbouringMonths()
    {
        // 1 December 2026 is a Tuesday.
        ReaderCalendarMonth month = Model(DayOfWeek.Monday, null).BuildMonth(2026, 12);

        Assert.Equal(5, month.Weeks.Count);
        Assert.All(month.Weeks, week => Assert.Equal(7, week.Count));
        Assert.Equal(D(2026, 11, 30), month.Weeks[0][0].Date);
        Assert.False(month.Weeks[0][0].InMonth);
        Assert.Equal(D(2026, 12, 1), month.Weeks[0][1].Date);
        Assert.True(month.Weeks[0][1].InMonth);
        Assert.Equal(D(2027, 1, 3), month.Weeks[4][6].Date);
        Assert.Equal(31, month.Weeks.SelectMany(week => week).Count(cell => cell.InMonth));
    }

    [Fact]
    public void ASundayWeekStartShiftsTheGridAndTheRowCount()
    {
        ReaderCalendarMonth december = Model(DayOfWeek.Sunday, null).BuildMonth(2026, 12);
        Assert.Equal(D(2026, 11, 29), december.Weeks[0][0].Date);
        Assert.Equal(5, december.Weeks.Count);

        // February 2026 starts on a Sunday and has 28 days: four rows from Sunday, five from Monday.
        Assert.Equal(4, Model(DayOfWeek.Sunday, null).BuildMonth(2026, 2).Weeks.Count);
        Assert.Equal(5, Model(DayOfWeek.Monday, null).BuildMonth(2026, 2).Weeks.Count);
        // August 2026 starts on a Saturday: six rows from Sunday.
        Assert.Equal(6, Model(DayOfWeek.Sunday, null).BuildMonth(2026, 8).Weeks.Count);
    }

    [Fact]
    public void WeekdayHeadersFollowTheFirstDayOfTheWeek()
    {
        Assert.Equal(
            [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday],
            Model(DayOfWeek.Monday, null).Weekdays());
        Assert.Equal(DayOfWeek.Sunday, Model(DayOfWeek.Sunday, null).Weekdays()[0]);
        Assert.Equal(DayOfWeek.Saturday, Model(DayOfWeek.Sunday, null).Weekdays()[6]);
    }

    [Fact]
    public void CellsCarryCountIntensityFirstPostAndTheActiveDay()
    {
        ReaderDayCalendarModel model = Model(DayOfWeek.Monday, D(2026, 12, 4),
            Day(D(2026, 12, 3), 2, "p3"), Day(D(2026, 12, 4), 8, "p4"), Day(D(2026, 11, 30), 1, "p0"));

        ReaderCalendarCell[] cells = model.BuildMonth(2026, 12).Weeks.SelectMany(week => week).ToArray();
        ReaderCalendarCell third = cells.Single(cell => cell.Date == D(2026, 12, 3));
        ReaderCalendarCell fourth = cells.Single(cell => cell.Date == D(2026, 12, 4));
        ReaderCalendarCell quiet = cells.Single(cell => cell.Date == D(2026, 12, 5));

        Assert.Equal((2, 1, "p3", false), (third.PostCount, third.Intensity, third.FirstPostId, third.IsActiveDay));
        Assert.Equal((8, 4, "p4", true), (fourth.PostCount, fourth.Intensity, fourth.FirstPostId, fourth.IsActiveDay));
        Assert.Equal((0, 0, null, false), (quiet.PostCount, quiet.Intensity, quiet.FirstPostId, quiet.IsActiveDay));
        // A post of the previous month shows in the padding cell too (the grid is date based), but is not "in month".
        ReaderCalendarCell padding = cells.Single(cell => cell.Date == D(2026, 11, 30));
        Assert.False(padding.InMonth);
        Assert.Equal(1, padding.PostCount);
    }

    // ---- Intensity ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ADayWithoutPostsHasIntensityZero()
    {
        Assert.Equal(0, ReaderDayCalendarModel.IntensityOf(0, 10));
        Assert.Equal(0, ReaderDayCalendarModel.IntensityOf(0, 0));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(1000)]
    public void EveryDayOfAFlatThreadIsTheStrongestBandExceptWhenOnePostIsTheMaximum(int each)
    {
        int expected = each == 1 ? 2 : 4;
        Assert.Equal(expected, ReaderDayCalendarModel.IntensityOf(each, each));
    }

    [Fact]
    public void AThreadOfOneDayWithOnePostIsClearlyMarked() =>
        Assert.Equal(2, Model(DayOfWeek.Monday, null, Day(D(2026, 12, 3), 1, "a")).BuildMonth(2026, 12)
            .Weeks.SelectMany(week => week).Single(cell => cell.PostCount == 1).Intensity);

    [Theory]
    [InlineData(1, 8, 1)]
    [InlineData(2, 8, 1)]
    [InlineData(3, 8, 2)]
    [InlineData(4, 8, 2)]
    [InlineData(5, 8, 3)]
    [InlineData(6, 8, 3)]
    [InlineData(7, 8, 4)]
    [InlineData(8, 8, 4)]
    public void FourBandsOfTheBusiestDay(int count, int max, int expected) =>
        Assert.Equal(expected, ReaderDayCalendarModel.IntensityOf(count, max));

    [Theory]
    [InlineData(1, 1000, 1)]
    [InlineData(250, 1000, 1)]
    [InlineData(251, 1000, 2)]
    [InlineData(500, 1000, 2)]
    [InlineData(501, 1000, 3)]
    [InlineData(750, 1000, 3)]
    [InlineData(751, 1000, 4)]
    public void ASkewedThreadKeepsEveryActiveDayVisibleAndTheBandEdgesExact(int count, int max, int expected) =>
        Assert.Equal(expected, ReaderDayCalendarModel.IntensityOf(count, max));

    [Fact]
    public void IntensityNeverOverflowsOnHugeCounts() =>
        Assert.Equal(4, ReaderDayCalendarModel.IntensityOf(int.MaxValue, int.MaxValue));

    [Fact]
    public void SingleKeyPreferenceOnlyDisablesCalendarLetters() => BooruComponentDispatcher.Run(() =>
    {
        var previous = ShortcutService.CurrentSection;
        try
        {
            var view = new ReaderDayCalendarView(Model(DayOfWeek.Monday, D(2026, 12, 3),
                Day(D(2026, 12, 3), 8, "p3"), Day(D(2026, 12, 4), 2, "p4")));
            var host = view.Children.OfType<Avalonia.Controls.Border>().Single(b =>
                Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "ReaderDayCalendarGrid");
            bool Press(Key key)
            {
                var e = new KeyEventArgs { Key = key, Source = host, RoutedEvent = InputElement.KeyDownEvent };
                host.RaiseEvent(e);
                return e.Handled;
            }
            ShortcutService.Publish(previous.WithSingleKeyShortcuts(false));
            Assert.False(Press(Key.N));
            Assert.True(Press(Key.Right));
            Assert.False(Press(Key.P));
            Assert.Equal(D(2026, 12, 4), view.Cursor);
            string? jumped = null;
            view.JumpRequested += id => jumped = id;
            Assert.True(Press(Key.Space));
            Assert.Equal("p4", jumped);
            ShortcutService.Publish(previous.WithSingleKeyShortcuts(true));
            Assert.True(Press(Key.P));
            Assert.Equal(D(2026, 12, 3), view.Cursor);
            Assert.True(Press(Key.N));
            Assert.Equal(D(2026, 12, 4), view.Cursor);
        }
        finally { ShortcutService.Publish(previous); }
    });

    // ---- Cursor moves -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ArrowKeysMoveByDayAndWeek()
    {
        ReaderDayCalendarModel model = Model(DayOfWeek.Monday, null);
        DateOnly wednesday = D(2026, 12, 2);
        Assert.Equal(D(2026, 12, 1), model.MoveDate(wednesday, CalendarMove.Left));
        Assert.Equal(D(2026, 12, 3), model.MoveDate(wednesday, CalendarMove.Right));
        Assert.Equal(D(2026, 11, 25), model.MoveDate(wednesday, CalendarMove.Up));
        Assert.Equal(D(2026, 12, 9), model.MoveDate(wednesday, CalendarMove.Down));
    }

    [Fact]
    public void HomeAndEndGoToTheEdgesOfTheWeekThatTheCultureStartsOn()
    {
        DateOnly wednesday = D(2026, 12, 2);
        ReaderDayCalendarModel monday = Model(DayOfWeek.Monday, null);
        Assert.Equal(D(2026, 11, 30), monday.MoveDate(wednesday, CalendarMove.WeekStart));
        Assert.Equal(D(2026, 12, 6), monday.MoveDate(wednesday, CalendarMove.WeekEnd));
        ReaderDayCalendarModel sunday = Model(DayOfWeek.Sunday, null);
        Assert.Equal(D(2026, 11, 29), sunday.MoveDate(wednesday, CalendarMove.WeekStart));
        Assert.Equal(D(2026, 12, 5), sunday.MoveDate(wednesday, CalendarMove.WeekEnd));
        // Already on the edge: stays.
        Assert.Equal(D(2026, 11, 30), monday.MoveDate(D(2026, 11, 30), CalendarMove.WeekStart));
        Assert.Equal(D(2026, 12, 6), monday.MoveDate(D(2026, 12, 6), CalendarMove.WeekEnd));
    }

    [Fact]
    public void PageKeysMoveByMonthAndByYearAndClampTheDayOfTheMonth()
    {
        ReaderDayCalendarModel model = Model(DayOfWeek.Monday, null);
        Assert.Equal(D(2027, 2, 28), model.MoveDate(D(2027, 3, 31), CalendarMove.PreviousMonth));
        Assert.Equal(D(2027, 1, 31), model.MoveDate(D(2026, 12, 31), CalendarMove.NextMonth));
        Assert.Equal(D(2027, 6, 15), model.MoveDate(D(2026, 6, 15), CalendarMove.NextYear));
        Assert.Equal(D(2027, 2, 28), model.MoveDate(D(2028, 2, 29), CalendarMove.PreviousYear));
    }

    [Fact]
    public void AMoveBeyondTheRangeOfDatesLeavesTheCursorWhereItIs()
    {
        ReaderDayCalendarModel model = Model(DayOfWeek.Monday, null);
        Assert.Equal(DateOnly.MinValue, model.MoveDate(DateOnly.MinValue, CalendarMove.Left));
        Assert.Equal(DateOnly.MaxValue, model.MoveDate(DateOnly.MaxValue, CalendarMove.Down));
        Assert.Equal(DateOnly.MaxValue, model.MoveDate(DateOnly.MaxValue, CalendarMove.NextYear));
    }

    [Fact]
    public void TheNextAndPreviousDayWithPostsSkipTheGaps()
    {
        ReaderDayCalendarModel model = Model(DayOfWeek.Monday, null,
            Day(D(2027, 1, 5), 1, "c"), Day(D(2026, 12, 1), 1, "a"), Day(D(2026, 12, 20), 1, "b"));

        Assert.Equal(D(2026, 12, 20), model.FindAdjacentActiveDay(D(2026, 12, 1), forward: true));
        Assert.Equal(D(2027, 1, 5), model.FindAdjacentActiveDay(D(2026, 12, 20), forward: true));
        Assert.Null(model.FindAdjacentActiveDay(D(2027, 1, 5), forward: true));
        Assert.Null(model.FindAdjacentActiveDay(D(2026, 12, 1), forward: false));
        Assert.Equal(D(2026, 12, 1), model.FindAdjacentActiveDay(D(2026, 12, 10), forward: false));
        Assert.Equal(D(2026, 12, 20), model.FindAdjacentActiveDay(D(2026, 12, 10), forward: true));
    }

    // ---- Thread facts -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void FirstLastMonthsAndTotalsDescribeTheThread()
    {
        ReaderDayCalendarModel model = Model(DayOfWeek.Monday, null,
            Day(D(2026, 12, 20), 3, "b"), Day(D(2026, 12, 1), 2, "a"), Day(D(2027, 3, 5), 7, "c"));

        Assert.Equal(D(2026, 12, 1), model.FirstActiveDay);
        Assert.Equal(D(2027, 3, 5), model.LastActiveDay);
        Assert.Equal([D(2026, 12, 1), D(2027, 3, 1)], model.AvailableMonths);
        Assert.Equal((3, 12, 7), (model.TotalDays, model.TotalPosts, model.MaxCount));
        Assert.True(model.HasPosts(D(2026, 12, 20)));
        Assert.False(model.HasPosts(D(2026, 12, 21)));
        Assert.Equal("a", model.FirstPostId(D(2026, 12, 1)));
        Assert.Null(model.FirstPostId(D(2026, 12, 2)));
    }

    [Fact]
    public void TheCalendarOpensOnTheShownPostsDayElseOnTheLastDayWithPosts()
    {
        ReaderThreadDay[] days = [Day(D(2026, 12, 1), 1, "a"), Day(D(2026, 12, 20), 1, "b")];
        Assert.Equal(D(2026, 12, 1), new ReaderDayCalendarModel(days, D(2026, 12, 1), DayOfWeek.Monday).StartDay);
        Assert.Equal(D(2026, 12, 20), new ReaderDayCalendarModel(days, D(2026, 12, 9), DayOfWeek.Monday).StartDay);
        Assert.Equal(D(2026, 12, 20), new ReaderDayCalendarModel(days, null, DayOfWeek.Monday).StartDay);
        Assert.Null(new ReaderDayCalendarModel([], null, DayOfWeek.Monday).StartDay);
    }

    [Fact]
    public void UndatedPostsAreKeptApartFromTheCalendarDays()
    {
        ReaderDayCalendarModel model = Model(DayOfWeek.Monday, null,
            Day(D(2026, 12, 1), 4, "a"), Day(null, 2, "u1"), Day(null, 1, "u2"));

        Assert.Equal(new ReaderThreadDay(null, 3, "u1"), model.Undated);
        Assert.Equal((1, 4), (model.TotalDays, model.TotalPosts));
        Assert.DoesNotContain(model.BuildMonth(2026, 12).Weeks.SelectMany(week => week), cell => cell.PostCount > 0 && cell.Date.Year != 2026);
        Assert.Null(Model(DayOfWeek.Monday, null, Day(D(2026, 12, 1), 1, "a")).Undated);
    }

    [Fact]
    public void AThreadWithOnlyUndatedPostsHasNoDaysButStillOffersThem()
    {
        ReaderDayCalendarModel model = Model(DayOfWeek.Monday, null, Day(null, 2, "u"));
        Assert.Equal(0, model.TotalDays);
        Assert.Null(model.FirstActiveDay);
        Assert.Null(model.StartDay);
        Assert.Empty(model.AvailableMonths);
        Assert.NotNull(model.Undated);
    }

    // ---- Icon, command, texts -----------------------------------------------------------------------------------------------------

    [Fact]
    public void TheCalendarMaskIsA48By48AlphaMaskInTheFeatherStyle()
    {
        using SKBitmap bitmap = SKBitmap.Decode(Path.Combine(Root("Assets"), "icons", "feather", "masks", "calendar.png"));
        Assert.Equal((48, 48), (bitmap.Width, bitmap.Height));
        Assert.Contains(bitmap.Pixels, pixel => pixel.Alpha == 0);
        Assert.Contains(bitmap.Pixels, pixel => pixel.Alpha == 255);
        string svg = File.ReadAllText(Path.Combine(Root("Assets"), "icons", "feather", "calendar.svg"));
        Assert.Contains("viewBox=\"0 0 24 24\"", svg);
        Assert.Contains("stroke-width=\"2\"", svg);
        Assert.Contains("stroke-linecap=\"round\"", svg);
    }

    [Fact]
    public void JumpToDayIsAReaderCommandWithTheCalendarIconAndNoDefaultKey()
    {
        CommandDefinition command = CommandCatalog.Get("reader.jump-to-day");
        Assert.Equal("calendar", command.Icon);
        Assert.Null(command.Shortcut);
        Assert.Equal(CommandScope.Reader, command.Scope);
        Assert.Contains("reader-thread-menu", command.Contexts);
        Assert.Equal("reader.jump-to-day", WorkViewPolicy.Get("reader.toolbar.thread-day").CommandId);
    }

    [Fact]
    public void TheCalendarTextsExistInEveryLanguageWithTheirPlaceholders()
    {
        foreach (string key in CalendarKeys.Select(name => "readerThreadInfo.cal." + name).Append("command.reader.jump-to-day"))
        {
            Assert.True(BuiltInCatalog.English.ContainsKey(key), "en: " + key);
            Assert.True(BuiltInCatalog.German.ContainsKey(key), "de: " + key);
        }
        Assert.Contains("{0}", BuiltInCatalog.English["readerThreadInfo.cal.summary"]);
        Assert.Contains("{1}", BuiltInCatalog.English["readerThreadInfo.cal.summary"]);
        Assert.Contains("{0}", BuiltInCatalog.English["readerThreadInfo.cal.undated"]);

        foreach (string code in Texts.BundledPackCodes())
        {
            using Stream? stream = Texts.OpenBundledPack(code);
            Assert.NotNull(stream);
            using JsonDocument pack = JsonDocument.Parse(stream);
            JsonElement strings = pack.RootElement.GetProperty("strings");
            foreach (string key in CalendarKeys.Select(name => "readerThreadInfo.cal." + name).Append("command.reader.jump-to-day"))
            {
                Assert.True(strings.TryGetProperty(key, out JsonElement text), code + ": " + key);
                Assert.False(string.IsNullOrWhiteSpace(text.GetString()), code + ": " + key);
                Assert.Equal(BuiltInCatalog.English[key].Contains("{0}"), text.GetString()!.Contains("{0}"));
                Assert.Equal(BuiltInCatalog.English[key].Contains("{1}"), text.GetString()!.Contains("{1}"));
            }
        }
    }

    [Fact]
    public void TheCalendarViewUsesOnlyThemeTokensAndNoLiteralButtonHeights()
    {
        string source = File.ReadAllText(Path.Combine(Root("Desktop"), "Controls", "ReaderDayCalendarView.cs"));
        Assert.Contains("Workspace.Accent", source);
        Assert.Contains("Workspace.OnAccent", source);
        Assert.Contains("Workspace.Card", source);
        Assert.Contains("Workspace.CardEdge", source);
        Assert.Contains("Workspace.FocusRing", source);
        Assert.Contains("Workspace.TextRole.Tertiary", source);
        Assert.Contains("Workspace.Hover", source);
        Assert.Contains("Workspace.Shape.Radius.Card", source);
        Assert.Contains("Workspace.Shape.Radius.Control", source);
        Assert.Contains("Workspace.Shape.Radius.Micro", source);
        Assert.DoesNotContain("#", source.Replace("#region", ""));
        Assert.DoesNotContain("Colors.", source);
        Assert.DoesNotContain("MinHeight", source);
        Assert.DoesNotContain("new CornerRadius(", source);
        Assert.DoesNotContain("_ = ", source);
        Assert.DoesNotContain("async void", source);
        Assert.Equal([0.14, 0.28, 0.42, 1.0], MeowChan.Desktop.Controls.ReaderDayCalendarView.IntensityOpacity);
    }

    [Fact]
    public void ActiveCellsShowHandCursorAndHoverLayerWhileGridUsesCardPaddingAndTwoPxFocusRing() => BooruComponentDispatcher.Run(() =>
    {
        MeowChan.Desktop.Controls.ReaderDayCalendarView view = new(Model(DayOfWeek.Monday, D(2026, 12, 3),
            Day(D(2026, 12, 3), 8, "p3"), Day(D(2026, 12, 4), 2, "p4")));

        Assert.Empty(DeadAffordanceGuard.Offenders(view));

        Avalonia.Controls.Border host = view.Children.OfType<Avalonia.Controls.Border>().Single(border =>
            Avalonia.Automation.AutomationProperties.GetAutomationId(border) == "ReaderDayCalendarGrid");
        Assert.Equal(new Avalonia.Thickness(MeowChan.Desktop.WorkspaceMetrics.Space8), host.Padding);

        Avalonia.Controls.Grid grid = Assert.IsType<Avalonia.Controls.Grid>(host.Child);
        // Header row + 5 week rows for December 2026 (row 0 is weekday headers; row 1 col 0 is 2026-11-30 out-of-month).
        Avalonia.Controls.Grid outOfMonth = grid.Children.OfType<Avalonia.Controls.Grid>()
            .Single(cell => Avalonia.Controls.Grid.GetRow(cell) == 1 && Avalonia.Controls.Grid.GetColumn(cell) == 0);
        Assert.Null(outOfMonth.Cursor);
        Avalonia.Controls.TextBlock outNumber = outOfMonth.Children.OfType<Avalonia.Controls.TextBlock>()
            .Single(text => Avalonia.Controls.Grid.GetRow(text) == 0);
        // Out-of-month days use the semantic tertiary text token at full opacity so WCAG AA (>= 4.5:1) holds in Light and Dark.
        Assert.Equal(1, outNumber.Opacity);

        // 1 December 2026 is Tuesday -> 2026-12-03 is Thursday (row 1 col 3, intensity 4) and 2026-12-05 is Saturday (row 1 col 5, empty).
        Avalonia.Controls.Grid activeCell = grid.Children.OfType<Avalonia.Controls.Grid>()
            .Single(cell => Avalonia.Controls.Grid.GetRow(cell) == 1 && Avalonia.Controls.Grid.GetColumn(cell) == 3);
        Avalonia.Controls.Grid emptyCell = grid.Children.OfType<Avalonia.Controls.Grid>()
            .Single(cell => Avalonia.Controls.Grid.GetRow(cell) == 1 && Avalonia.Controls.Grid.GetColumn(cell) == 5);

        Assert.NotNull(activeCell.Cursor);
        Assert.Same(MeowChan.Desktop.Controls.PointerCursors.Hand, activeCell.Cursor);
        Assert.Null(emptyCell.Cursor);

        Avalonia.Size available = new(360, 500);
        view.Measure(available);
        view.Arrange(new Avalonia.Rect(available));
        Avalonia.Controls.TextBlock[] activeLabels = activeCell.Children.OfType<Avalonia.Controls.TextBlock>().ToArray();
        Assert.Equal(2, activeLabels.Length);
        Assert.All(activeLabels, label => Assert.True(label.Bounds.Width > 0 && label.Bounds.Height > 0));
        Assert.True(activeLabels[0].Bounds.Bottom <= activeLabels[1].Bounds.Top);

        Avalonia.Controls.Border hoverLayer = Assert.IsType<Avalonia.Controls.Border>(activeCell.Children[0]);
        Assert.False(hoverLayer.IsVisible);
        Assert.False(hoverLayer.IsHitTestVisible);

        using Avalonia.Input.Pointer pointer = new(Avalonia.Input.Pointer.GetNextFreeId(), Avalonia.Input.PointerType.Mouse, true);
        activeCell.RaiseEvent(new Avalonia.Input.PointerEventArgs(Avalonia.Input.InputElement.PointerEnteredEvent, activeCell, pointer, activeCell,
            default, 0, Avalonia.Input.PointerPointProperties.None, Avalonia.Input.KeyModifiers.None));
        Assert.True(hoverLayer.IsVisible);
        activeCell.RaiseEvent(new Avalonia.Input.PointerEventArgs(Avalonia.Input.InputElement.PointerExitedEvent, activeCell, pointer, activeCell,
            default, 0, Avalonia.Input.PointerPointProperties.None, Avalonia.Input.KeyModifiers.None));
        Assert.False(hoverLayer.IsVisible);

        Avalonia.Controls.Border focusRing = activeCell.Children.OfType<Avalonia.Controls.Border>().Last();
        Assert.Equal(new Avalonia.Thickness(2), focusRing.BorderThickness);
        Assert.Equal(new Avalonia.Thickness(1), focusRing.Margin);
        Assert.IsType<Avalonia.Controls.Border>(focusRing.Child);
    });

    [Fact]
    public void MonthNavigationUsesTheSharedLeftAndRightChevrons()
    {
        MeowChan.Desktop.Controls.ReaderDayCalendarView view = new(Model(DayOfWeek.Monday, null, Day(D(2026, 12, 1), 1, "a")));

        Avalonia.Controls.Button next = Buttons(view).Single(button =>
            Avalonia.Automation.AutomationProperties.GetAutomationId(button) == "ReaderDayCalendarNextMonth");
        Avalonia.Controls.Button previous = Buttons(view).Single(button =>
            Avalonia.Automation.AutomationProperties.GetAutomationId(button) == "ReaderDayCalendarPreviousMonth");
        IconGlyph right = Assert.IsType<IconGlyph>(next.Content);
        IconGlyph left = Assert.IsType<IconGlyph>(previous.Content);
        Assert.Equal(WorkspaceIcons.ChevronRight, right.Role);
        Assert.Equal(WorkspaceIcons.ChevronLeft, left.Role);
        Assert.Null(right.RenderTransform);
        Assert.Null(left.RenderTransform);

    }

    /// <summary>The buttons of a freshly built, never shown view: every panel owns its children before any layout.</summary>
    private static IEnumerable<Avalonia.Controls.Button> Buttons(Avalonia.Controls.Control control)
    {
        if (control is Avalonia.Controls.Button button) yield return button;
        if (control is not Avalonia.Controls.Panel panel) yield break;
        foreach (Avalonia.Controls.Control? child in panel.Children)
            if (child is not null)
                foreach (Avalonia.Controls.Button found in Buttons(child)) yield return found;
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
