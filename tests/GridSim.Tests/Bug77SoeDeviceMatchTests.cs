using GridSim.Core.Protection;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #77 (B193): <see cref="SequenceOfEvents.CrossReference"/> matched a predicted trip to the earliest alarm on its
/// branch whatever device either named. It now prefers an alarm whose device agrees loosely with the prediction (the
/// same function number, any zone or stage suffix after '-' ignored), and falls back to the branch-only match, naming
/// both devices, when the branch has no such alarm.
/// </summary>
public sealed class Bug77SoeDeviceMatchTests
{
    private static CascadeResult One(string device, int from = 1, int to = 2) => new(
        new[] { new CascadeStep(1, device, "relay", "L12", From: from, To: to, TripTimeS: 2.4, Reason: "r", ResolveConverged: true, OverloadedBranchesAfter: 0) },
        FinalConverged: true, StopReason: "settled");

    [Fact]
    public void The_alarm_with_the_predicted_device_is_matched_before_an_earlier_one_of_another_device()
    {
        var observed = new List<AlarmEvent>
        {
            new(AtSeconds: 1.0, Device: "87", From: 1, To: 2),
            new(AtSeconds: 2.0, Device: "51", From: 2, To: 1),
        };
        SoeCrossReference x = SequenceOfEvents.CrossReference(One("51"), observed);
        SoeEntry agree = Assert.Single(x.Entries, e => e.Kind == SoeMatchKind.Agreement);
        Assert.Equal(2.0, agree.ObservedAtSeconds);
        Assert.DoesNotContain("matched by branch only", agree.Detail, StringComparison.Ordinal);
        SoeEntry missed = Assert.Single(x.Entries, e => e.Kind == SoeMatchKind.ObservedNotPredicted);
        Assert.Equal("87", missed.Device);
        Assert.Equal(1.0, missed.ObservedAtSeconds);
    }

    [Theory]
    [InlineData("21", "21-Z2")]
    [InlineData("21-Z1", "21")]
    [InlineData("51", " 51 ")]
    [InlineData("49", "49")]
    [InlineData("50n", "50N")]
    public void Devices_agree_loosely_by_function_number(string predicted, string alarm)
    {
        SoeCrossReference x = SequenceOfEvents.CrossReference(One(predicted), new[] { new AlarmEvent(2.4, alarm, 1, 2) });
        Assert.True(x.FullyConsistent);
        Assert.DoesNotContain("matched by branch only", Assert.Single(x.Entries).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void With_no_alarm_of_the_predicted_device_the_branch_match_stays_and_names_both_devices()
    {
        // "51N" is a neutral element, another function than "51": no loose agreement, so the branch-only fallback.
        SoeCrossReference x = SequenceOfEvents.CrossReference(One("51"), new[] { new AlarmEvent(2.4, "51N", 1, 2) });
        Assert.Equal(1, x.Agreements);
        Assert.True(x.FullyConsistent);
        Assert.Contains("(matched by branch only: the alarm names device 51N, the prediction 51)", Assert.Single(x.Entries).Detail, StringComparison.Ordinal);
    }
}
