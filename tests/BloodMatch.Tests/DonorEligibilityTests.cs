using BloodMatch.Web.Models;
using Xunit;

namespace BloodMatch.Tests;

public sealed class DonorEligibilityTests
{
    [Fact]
    public void Donor_55DaysAfterLastDonation_IsNotEligibleYet()
    {
        var profile = new DonorProfileModel
        {
            DateOfBirth = DateOnly.FromDateTime(DateTime.Today.AddYears(-25)),
            LastDonationDate = DateOnly.FromDateTime(DateTime.Today.AddDays(-55)),
            WeightOk = true,
            MedicalDeclaration = true,
            IsAvailable = true
        };

        var eval = DonorEligibilityStatus.Evaluate(profile);

        Assert.False(eval.Is56DayEligible);
        Assert.Equal(1, eval.DaysRemaining);
        Assert.False(eval.ReadyForMatching);
    }

    [Fact]
    public void Donor_56DaysAfterLastDonation_IsEligible()
    {
        var profile = new DonorProfileModel
        {
            DateOfBirth = DateOnly.FromDateTime(DateTime.Today.AddYears(-25)),
            LastDonationDate = DateOnly.FromDateTime(DateTime.Today.AddDays(-56)),
            WeightOk = true,
            MedicalDeclaration = true,
            IsAvailable = true
        };

        var eval = DonorEligibilityStatus.Evaluate(profile);

        Assert.True(eval.Is56DayEligible);
        Assert.Equal(0, eval.DaysRemaining);
        Assert.True(eval.ReadyForMatching);
    }

    [Theory]
    [InlineData(15, false)]
    [InlineData(16, true)]
    [InlineData(65, true)]
    [InlineData(66, false)]
    public void Donor_AgeBoundaries_Respect16To65Rule(int ageYears, bool expectedAgeEligible)
    {
        var profile = new DonorProfileModel
        {
            DateOfBirth = DateOnly.FromDateTime(DateTime.Today.AddYears(-ageYears)),
            WeightOk = true,
            MedicalDeclaration = true,
            IsAvailable = true
        };

        var eval = DonorEligibilityStatus.Evaluate(profile);

        Assert.Equal(expectedAgeEligible, eval.IsAgeEligible);
    }
}
