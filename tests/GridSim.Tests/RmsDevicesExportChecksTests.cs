using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using GridSim.Core.Dynamics.Models;
using GridSim.Core.IO;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #199: the WP6 device-states CSV skipped the samples past the end of a short device trace without a word (and threw an
/// internal IndexOutOfRange for a sample shorter than its state names), was not named in the summary's files block, and
/// wrote its model and state cells without the CSV guard. Short or ragged traces are now refused like machine and
/// converter traces, the summary names rms-devices.csv, and every text cell goes through CsvName.
/// </summary>
public class RmsDevicesExportChecksTests
{
    private static MultiMachineSubtransient.Result Run(params RmsDeviceTrace[] devices)
    {
        double[] t = { 0.0, 0.005, 0.01 };
        var m = new MultiMachineSubtransient.MachineTrace(t, t, t, t, t, t, t);
        return new MultiMachineSubtransient.Result(new[] { m }, true) { Devices = devices };
    }

    private static readonly IReadOnlyList<RmsEvent> Events = new RmsEvent[] { new RmsBusFault(0.1, 7) };

    [Fact]
    public void A_device_trace_shorter_than_the_time_axis_is_refused()
    {
        var shortTrace = new RmsDeviceTrace("svc", "SVC1", new[] { "b" }, new[] { new[] { 1.0 }, new[] { 2.0 } });
        var e = Assert.Throws<ArgumentException>(() => RmsEventsExport.DevicesCsvText(Run(shortTrace), Array.Empty<string>(), "n"));
        Assert.Contains("2 samples for 3 time steps", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_sample_with_fewer_values_than_state_names_is_refused_by_name()
    {
        var ragged = new RmsDeviceTrace("svc", "SVC1", new[] { "b", "v" }, new[] { new[] { 1.0, 2.0 }, new[] { 1.0 }, new[] { 1.0, 2.0 } });
        var e = Assert.Throws<ArgumentException>(() => RmsEventsExport.DevicesCsvText(Run(ragged), Array.Empty<string>(), "n"));
        Assert.Contains("sample 1", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Model_and_state_cells_are_guarded_and_quoted_like_the_name()
    {
        var x = new RmsDeviceTrace("svc", "=cmd,x", new[] { "a,b" }, new[] { new[] { 1.0 }, new[] { 1.0 }, new[] { 1.0 } });
        string csv = RmsEventsExport.DevicesCsvText(Run(x), Array.Empty<string>(), "n")!;
        string row = csv.Split('\n').First(l => l.StartsWith("0,", StringComparison.Ordinal));
        Assert.Equal("0,0,svc," + RmsEventsExport.CsvName("=cmd,x") + ",\"a,b\",1", row);
        Assert.DoesNotContain(",=cmd", row, StringComparison.Ordinal);
    }

    [Fact]
    public void The_summary_names_the_devices_csv_only_when_one_is_written()
    {
        var x = new RmsDeviceTrace("svc", "SVC1", new[] { "b" }, new[] { new[] { 1.0 }, new[] { 1.0 }, new[] { 1.0 } });
        using (JsonDocument with = JsonDocument.Parse(RmsEventsExport.SummaryJsonText(Run(x), new[] { 1 }, 0, Events, "c", 50, 0.005, 0.01, true, "n")))
            Assert.Equal(RmsEventsExport.DevicesCsv, with.RootElement.GetProperty("files").GetProperty("devices").GetString());
        using JsonDocument without = JsonDocument.Parse(RmsEventsExport.SummaryJsonText(Run(), new[] { 1 }, 0, Events, "c", 50, 0.005, 0.01, true, "n"));
        Assert.False(without.RootElement.GetProperty("files").TryGetProperty("devices", out _));
    }
}
