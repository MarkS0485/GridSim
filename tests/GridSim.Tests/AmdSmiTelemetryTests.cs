using System;
using GridSim.Drivers;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// The AMD device telemetry readers (<see cref="AmdSmiTelemetry"/>, used by AccelBench <c>--backend rocm</c>), hardware-free:
/// the JSON of <c>amd-smi metric --json</c> in the shapes its releases print (value objects, numeric strings, an array or a
/// <c>gpu_data</c> wrapper, "N/A") and of <c>rocm-smi ... --json</c>. No tool is run.
/// </summary>
public class AmdSmiTelemetryTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Amd_smi_value_objects_are_read()
    {
        const string json = """
        [
          {
            "gpu": 0,
            "usage": { "gfx_activity": { "value": 97, "unit": "%" }, "umc_activity": { "value": 41, "unit": "%" } },
            "power": { "socket_power": { "value": 612, "unit": "W" } },
            "clock": { "gfx_0": { "clk": { "value": 2100, "unit": "MHz" } }, "mem_0": { "clk": { "value": 1300, "unit": "MHz" } } },
            "temperature": { "edge": { "value": 50, "unit": "C" }, "hotspot": { "value": 71, "unit": "C" } },
            "mem_usage": { "total_vram": { "value": 196592, "unit": "MB" }, "used_vram": { "value": 2048, "unit": "MB" } }
          },
          { "gpu": 1, "usage": { "gfx_activity": "N/A" }, "power": { "socket_power": "N/A" } }
        ]
        """;
        var t = AmdSmiTelemetry.ParseAmdSmiJson(json, At);
        Assert.Equal(2, t.Count);
        DeviceTelemetry d = t[0];
        Assert.Equal("gpu0", d.PciBusId);
        Assert.Equal(97u, d.GpuUtilPct);
        Assert.Equal(41u, d.MemoryUtilPct);
        Assert.Equal(612.0, d.PowerW);
        Assert.Equal(2100u, d.SmClockMHz);
        Assert.Equal(1300u, d.MemoryClockMHz);
        Assert.Equal(71u, d.TemperatureC);   // hotspot before edge
        Assert.Equal(2048UL * 1048576, d.MemoryUsedBytes);
        Assert.Equal(196592UL * 1048576, d.MemoryTotalBytes);
        Assert.Equal("gpu1", t[1].PciBusId);
        Assert.Null(t[1].GpuUtilPct);
        Assert.Null(t[1].PowerW);
        Assert.Null(t[1].TemperatureC);
    }

    [Fact]
    public void Amd_smi_numeric_strings_and_a_wrapper_object_are_read()
    {
        const string json = """
        { "gpu_data": [ { "gpu": 3,
            "usage": { "gfx_activity": "12 %" },
            "power": { "current_socket_power": "139 W" },
            "temperature": { "edge": "44 C" },
            "mem_usage": { "used_vram": { "value": 1, "unit": "GB" } } } ] }
        """;
        DeviceTelemetry d = Assert.Single(AmdSmiTelemetry.ParseAmdSmiJson(json, At));
        Assert.Equal("gpu3", d.PciBusId);
        Assert.Equal(12u, d.GpuUtilPct);
        Assert.Equal(139.0, d.PowerW);
        Assert.Equal(44u, d.TemperatureC);
        Assert.Equal(1073741824UL, d.MemoryUsedBytes);
        Assert.Null(d.SmClockMHz);
    }

    [Fact]
    public void Rocm_smi_cards_are_read()
    {
        const string json = """
        {
          "card0": {
            "GPU use (%)": "88",
            "GPU Memory Allocated (VRAM%)": "3",
            "Current Socket Graphics Package Power (W)": "540.0",
            "Temperature (Sensor edge) (C)": "48.0",
            "Temperature (Sensor junction) (C)": "66.0",
            "sclk clock speed:": "(2100Mhz)",
            "mclk clock speed:": "(1300Mhz)",
            "VRAM Total Memory (B)": "206141652992",
            "VRAM Total Used Memory (B)": "293601280"
          },
          "system": { "Driver version": "6.8.5" }
        }
        """;
        DeviceTelemetry d = Assert.Single(AmdSmiTelemetry.ParseRocmSmiJson(json, At));
        Assert.Equal("card0", d.PciBusId);
        Assert.Equal(88u, d.GpuUtilPct);
        Assert.Equal(3u, d.MemoryUtilPct);
        Assert.Equal(540.0, d.PowerW);
        Assert.Equal(66u, d.TemperatureC);   // junction before edge
        Assert.Equal(2100u, d.SmClockMHz);
        Assert.Equal(1300u, d.MemoryClockMHz);
        Assert.Equal(293601280UL, d.MemoryUsedBytes);
        Assert.Equal(206141652992UL, d.MemoryTotalBytes);
        Assert.Contains("util 88%", d.Format(), StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_or_unrelated_json_gives_no_device_and_bad_json_throws_json_exception()
    {
        Assert.Empty(AmdSmiTelemetry.ParseAmdSmiJson("[]", At));
        Assert.Empty(AmdSmiTelemetry.ParseAmdSmiJson("{\"system\": {\"version\": 1}}", At));
        Assert.Empty(AmdSmiTelemetry.ParseRocmSmiJson("[]", At));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => AmdSmiTelemetry.ParseAmdSmiJson("{", At));
    }
}
