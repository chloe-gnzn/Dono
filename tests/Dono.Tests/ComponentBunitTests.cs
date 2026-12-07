using BloodMatch.Web.Components.UI;
using BloodMatch.Web.Models;
using BloodMatch.Web.Services;
using Bunit;
using Xunit;

namespace BloodMatch.Tests;

public sealed class ComponentBunitTests : TestContext
{
    public ComponentBunitTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public void RequestStatusBadge_RendersExpectedStatusLabel()
    {
        var cut = RenderComponent<RequestStatusBadge>(p =>
            p.Add(x => x.Status, RequestStatus.PendingVerification));

        Assert.Contains("Pending verification", cut.Markup);
    }

    [Fact]
    public void AppAlert_DismissButtonHidesAlertAndInvokesCallback()
    {
        var dismissed = false;
        var cut = RenderComponent<AppAlert>(p => p
            .Add(x => x.Variant, AlertVariant.Warning)
            .Add(x => x.Title, "Notice")
            .Add(x => x.Dismissible, true)
            .Add(x => x.OnDismiss, () => dismissed = true)
            .AddChildContent("Check details."));

        Assert.Contains("role=\"alert\"", cut.Markup);
        cut.Find("button[aria-label='Dismiss']").Click();

        Assert.True(dismissed);
        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void Modal_HasDialogAriaAttributesAndClosesOnCloseButton()
    {
        var isOpen = true;
        var cut = RenderComponent<Modal>(p => p
            .Add(x => x.IsOpen, isOpen)
            .Add(x => x.IsOpenChanged, val => isOpen = val)
            .Add(x => x.Title, "Confirm action")
            .AddChildContent("Are you sure?"));

        var dialog = cut.Find("[role='dialog']");
        Assert.Equal("true", dialog.GetAttribute("aria-modal"));
        Assert.Contains("Confirm action", cut.Markup);

        cut.Find("button[aria-label='Close dialog']").Click();
        Assert.False(isOpen);
    }

    [Fact]
    public void RequestTimeline_HighlightsSubmittedAndApprovedSteps()
    {
        var cut = RenderComponent<RequestTimeline>(p => p
            .Add(x => x.Status, RequestStatus.Matching)
            .Add(x => x.DonorsNotifiedCount, 4));

        Assert.Contains("Submitted", cut.Markup);
        Assert.Contains("Under review", cut.Markup);
        Assert.Contains("Approved", cut.Markup);
        Assert.Contains("Donors notified", cut.Markup);
        Assert.Contains("Fulfilled", cut.Markup);
        Assert.Contains("aria-label=\"Request progress timeline\"", cut.Markup);
    }

    [Fact]
    public void AppLocalizationService_SwitchesBetweenEnglishAndFilipino()
    {
        var loc = new AppLocalizationService();

        Assert.Equal("I need blood", loc["CtaNeedBlood"]);
        loc.SetLanguage("fil");
        Assert.Equal("FIL", loc.CurrentCode);
        Assert.Equal("Kailangan ko ng dugo", loc["CtaNeedBlood"]);
    }
}
