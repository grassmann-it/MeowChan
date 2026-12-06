using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

/// <summary>
/// R15 popovers (E4): the one confirmation flyout. Structure, platform order, the calm Cancel and the single danger button run
/// on plain controls; the shown popovers are the settings-reset, statistics-reset and discard runs of DesktopSmoke.
/// </summary>
[Collection("Avalonia global state")]
public sealed class ConfirmPopoverTests
{
    private static ConfirmPopover Build() => new("Reset", "Really reset?", "Reset now", "Cancel", "confirm.id", "cancel.id");

    [Fact]
    public void TheFlyoutUsesTheConfirmFrameAndHoldsHeaderQuestionAndAnswers()
    {
        ConfirmPopover popover = Build();
        Assert.Contains("confirm-popover", popover.Flyout.FlyoutPresenterClasses);
        Assert.IsType<StackPanel>(popover.Flyout.Content);
        Assert.Equal(3, popover.Content.Children.Count);
        Assert.Equal(OverlayFrame.HeaderName, popover.Content.Children[0].Name);
        TextBlock question = Assert.IsType<TextBlock>(popover.Content.Children[1]);
        Assert.Equal("Really reset?", question.Text);
        Assert.Contains("workspace-help", question.Classes);
        // No second inset inside the frame: the popover frame supplies the padding.
        Assert.Null(popover.Content.Parent as Border);
    }

    [Fact]
    public void CancelIsCalmAndConfirmIsTheOneDangerButtonWithTheirIds()
    {
        ConfirmPopover popover = Build();
        Assert.Contains("subtle", popover.CancelButton.Classes);
        Assert.DoesNotContain("ghost", popover.CancelButton.Classes);
        Assert.Contains("danger", popover.ConfirmButton.Classes);
        Assert.DoesNotContain("danger", popover.CancelButton.Classes);
        Assert.Equal("confirm.id", AutomationProperties.GetAutomationId(popover.ConfirmButton));
        Assert.Equal("cancel.id", AutomationProperties.GetAutomationId(popover.CancelButton));
        Assert.Equal("Reset now", AutomationProperties.GetName(popover.ConfirmButton));
    }

    [Fact]
    public void TheAnswersFollowThePlatformOrder()
    {
        ConfirmPopover popover = Build();
        WrapPanel actions = Assert.IsType<WrapPanel>(popover.Content.Children[2]);
        Assert.Equal(new Control[] { popover.CancelButton, popover.ConfirmButton }, actions.Children); // pinned PrimaryRight
        Assert.Equal(new Control[] { popover.ConfirmButton, popover.CancelButton }, popover.Order(DialogButtonOrder.PrimaryLeft));
        Assert.Equal(new Control[] { popover.CancelButton, popover.ConfirmButton }, popover.Order(DialogButtonOrder.PrimaryRight));
    }

    [Fact]
    public void ConfirmRaisesTheEventAndTheCrossAndCancelCloseWithoutConfirming()
    {
        ConfirmPopover popover = Build();
        int confirmed = 0;
        popover.Confirmed += () => confirmed++;
        popover.ConfirmButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, confirmed);
        popover.CancelButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        popover.CloseButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, confirmed);
        Assert.False(popover.IsOpen);
    }

    [Fact]
    public void TrackShowsTheOpenStateWithoutTakingOverTheButtonsFlyoutAndKeepsItFocusable()
    {
        Button trigger = new() { Focusable = true };
        ConfirmPopover popover = Build();
        ConfirmPopover.Track(trigger, popover.Flyout);
        Assert.Null(trigger.Flyout);
        Assert.True(trigger.Focusable);
        Assert.DoesNotContain("popup-open", trigger.Classes);
    }

    [Fact]
    public void SetTextsRenamesEverythingForALanguageChange()
    {
        ConfirmPopover popover = Build();
        popover.SetTexts("Zurücksetzen", "Wirklich?", "Jetzt", "Abbrechen");
        Assert.Equal("Jetzt", popover.ConfirmButton.Content);
        Assert.Equal("Abbrechen", popover.CancelButton.Content);
        Assert.Equal("Wirklich?", Assert.IsType<TextBlock>(popover.Content.Children[1]).Text);
        Assert.Equal("Abbrechen", AutomationProperties.GetName(popover.CancelButton));
    }
}
