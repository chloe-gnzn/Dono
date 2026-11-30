using BloodMatch.Web.Models;
using Xunit;

namespace BloodMatch.Tests;

public sealed class BloodCompatibilityTests
{
    [Theory]
    [InlineData("O-", "O-", "rbc", true)]
    [InlineData("O-", "AB+", "rbc", true)]
    [InlineData("O-", "A-", "whole_blood", true)]
    [InlineData("O+", "O-", "rbc", false)]
    [InlineData("A+", "A-", "rbc", false)]
    [InlineData("AB+", "O-", "rbc", false)]
    public void RbcAndWholeBlood_FollowAboAndRhRules(string donor, string recipient, string component, bool expected)
    {
        Assert.Equal(expected, BloodCompatibility.CanDonate(donor, recipient, component));
    }

    [Theory]
    [InlineData("AB+", "O-", "plasma", true)]
    [InlineData("AB-", "O+", "plasma", true)]
    [InlineData("O-", "AB+", "plasma", false)]
    [InlineData("O-", "A+", "plasma", false)]
    [InlineData("O+", "O-", "plasma", true)]
    [InlineData("A+", "O-", "plasma", true)]
    public void Plasma_ReversesAboAndAllowsAnyRh(string donor, string recipient, string component, bool expected)
    {
        Assert.Equal(expected, BloodCompatibility.CanDonate(donor, recipient, component));
    }

    [Theory]
    [InlineData("AB-", "O-", "platelets", true)]
    [InlineData("AB+", "O-", "platelets", false)]
    [InlineData("O-", "AB+", "platelets", false)]
    [InlineData("AB+", "A+", "platelets", true)]
    public void Platelets_ReversesAboWithRhNegativeProtection(string donor, string recipient, string component, bool expected)
    {
        Assert.Equal(expected, BloodCompatibility.CanDonate(donor, recipient, component));
    }

    [Fact]
    public void CompatibleDonorTypes_ForONegativeRbc_OnlyReturnsONegative()
    {
        var donors = BloodCompatibility.GetCompatibleDonorTypes("O-", "rbc");
        Assert.Equal(["O-"], donors);
    }

    [Fact]
    public void InvalidInputs_ReturnFalse()
    {
        Assert.False(BloodCompatibility.CanDonate("invalid", "O+", "rbc"));
        Assert.False(BloodCompatibility.CanDonate("O-", "O+", "unknown_component"));
        Assert.False(BloodCompatibility.CanDonate(null, "O+", "rbc"));
    }
}
