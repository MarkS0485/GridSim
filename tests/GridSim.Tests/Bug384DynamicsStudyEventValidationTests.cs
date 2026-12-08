using GridSim.Core.Analysis.DynamicsStudy;
using Xunit;
using static GridSim.Tests.DynamicsStudyTestSupport;

namespace GridSim.Tests;

/// <summary>
/// Bug #384: an events row whose events break a rule the request decides by itself (a lineFault fraction outside (0, 1), a
/// negative fault resistance, a clearance with no fault in place, a second fault on a faulted bus) is an input error
/// (<see cref="InvalidDataException"/>, exit 1 from the CLI) before any work, naming the row, the event and the field or
/// rule. It used to pass resolution, run the power flow and the no-event interval, and then report the row FAILED, making
/// the study INCOMPLETE (exit 3). Valid rows are untouched (the batch tests in <see cref="DynamicsStudyTests"/>).
/// </summary>
public class Bug384DynamicsStudyEventValidationTests
{
    private static DynamicsEventRequest LineFault(double fraction, double rPu = 0.0) =>
        new(DynamicsEventKind.LineFault, 0.1, Branch: Br(4, 5))
        {
            FaultType = GridSim.Core.Protection.FaultType.ThreePhase,
            Fraction = fraction,
            FaultRPu = rPu,
        };

    private static DynamicsEventRequest[] Row(string which) => which switch
    {
        "fraction" => new[] { LineFault(1.5) },
        "fraction-zero" => new[] { LineFault(0.0) },
        "rPu" => new[] { LineFault(0.5, rPu: -0.1) },
        "clear-without-fault" => new[] { new DynamicsEventRequest(DynamicsEventKind.FaultClear, 0.1, Bus: 4) },
        "fault-twice" => new[]
        {
            new DynamicsEventRequest(DynamicsEventKind.BusFault, 0.1, Bus: 4),
            new DynamicsEventRequest(DynamicsEventKind.BusFault, 0.12, Bus: 4),
        },
        "clear-before-fault" => new[]
        {
            new DynamicsEventRequest(DynamicsEventKind.FaultClear, 0.1, Bus: 4),
            new DynamicsEventRequest(DynamicsEventKind.BusFault, 0.2, Bus: 4),
        },
        _ => throw new ArgumentOutOfRangeException(nameof(which)),
    };

    [Theory]
    [InlineData("fraction", "case 'bad' event 1 (lineFault): fraction 1.5 must lie strictly between 0 and 1")]
    [InlineData("fraction-zero", "case 'bad' event 1 (lineFault): fraction 0 must lie strictly between 0 and 1")]
    [InlineData("rPu", "case 'bad' event 1 (lineFault): rPu -0.1 must be a finite fault resistance, 0 or above")]
    [InlineData("clear-without-fault", "case 'bad': events[0] (")]
    [InlineData("fault-twice", "bus 4 is already faulted at that time")]
    [InlineData("clear-before-fault", "there is no fault in place at bus 4")]
    public void An_invalid_event_is_an_input_error_before_any_work(string which, string expected)
    {
        DynamicsStudyRequest request = Case14(new[]
        {
            Fault4("fault-4"),
            new DynamicsCaseRequest("bad", DynamicsCaseKind.Events, Row(which)),
        });
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => DynamicsStudyRunner.Run(request));
        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
        Assert.Contains("case 'bad'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_sequence_rules_name_the_event_by_its_place_in_the_row()
    {
        DynamicsStudyRequest request = Case14(new[] { new DynamicsCaseRequest("bad", DynamicsCaseKind.Events, Row("fault-twice")) });
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => DynamicsStudyRunner.Run(request));
        Assert.StartsWith("case 'bad': events[1] (", ex.Message, StringComparison.Ordinal);
    }
}
