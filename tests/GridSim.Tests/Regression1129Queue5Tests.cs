using System.Reflection;
using System.Security.Cryptography;
using GridSim.Core.Analysis.CableRating.Sizing;
using GridSim.Core.Diagnostics;
using GridSim.Core.Dynamics;
using GridSim.Core.Dynamics.Emt;
using GridSim.Core.Dynamics.Emt.Hvdc;
using GridSim.Core.Dynamics.Emt.Nodal;
using GridSim.Core.Dynamics.Models;
using GridSim.Core.Dynamics.SmallSignal.Full;
using GridSim.Core.Dynamics.UserModels;
using GridSim.Core.Estimation;
using GridSim.Core.Frequency;
using GridSim.Core.Harmonics.Planning.Flicker;
using GridSim.Core.IO;
using GridSim.Core.IO.Cim.Shacl;
using GridSim.Core.IO.Psse;
using GridSim.Core.IO.Telemetry;
using GridSim.Core.Interpose;
using GridSim.Core.Interpose.Protocols;
using GridSim.Core.Licensing;
using GridSim.Core.Model;
using GridSim.Core.Net;
using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Library fixes from the ranked bug queue of the 2026-11-28/29 sweep (bug job, pass 5). Each test fails without its fix.
/// </summary>
public sealed class Regression1129Queue5Tests
{
    // #433 (numerics-004 follow-up): the opt-in state covariance factors the DECLARED-weight gain with the whole-matrix
    // pivot floor. Behind a 1e-5 pu branch the virtual zero-injection rows (weight 1e8) make max|G| about 1e18 against a
    // Vm row weight of 1e4, so the factorisation threw out of Estimate although the constrained estimate converged.
    [Theory]
    [InlineData(EstimationMethod.Constrained)]
    [InlineData(EstimationMethod.Feasible)]
    public void Numerics433_the_state_covariance_behind_a_short_branch_does_not_throw(EstimationMethod method)
    {
        var model = new GridModel
        {
            BaseMva = 100,
            Buses = [new Bus(1, BusType.Slack), new Bus(2, BusType.Pq)],
            Generators = [],
            Branches = [new Branch(1, 2, 0, 1e-5)],
        };
        var set = new MeasurementSet
        {
            BaseMva = 100,
            Measurements =
            [
                new Measurement(MeasurementKind.VmPu, 1.01, .01, Bus: 1),
                new Measurement(MeasurementKind.PInjMw, 0, .01, Bus: 2, Source: "virtual-zero-injection"),
                new Measurement(MeasurementKind.QInjMvar, 0, .01, Bus: 2, Source: "virtual-zero-injection"),
                new Measurement(MeasurementKind.VmPu, 1.01, .01, Bus: 2),
            ],
        };
        set.Validate(model);

        EstimationResult r = new WlsStateEstimator().Estimate(
            model, set, new EstimationOptions { Method = method, ComputeStateCovariance = true });

        Assert.True(r.Status == EstimationStatus.Converged, $"{r.Status}");
        Assert.Equal(1.01, r.Vm[1], 9);
        Assert.NotNull(r.StateVmSigma);
        Assert.NotNull(r.StateVaSigmaDeg);
        Assert.Equal(2, r.StateVmSigma!.Length);
        // Each sigma is a variance-derived bound or NaN (no meaning): never negative, never infinite.
        foreach (double v in r.StateVmSigma) Assert.True(double.IsNaN(v) || (double.IsFinite(v) && v >= 0), $"{v}");
        foreach (double v in r.StateVaSigmaDeg!) Assert.True(double.IsNaN(v) || (double.IsFinite(v) && v >= 0), $"{v}");
    }

    // #321 dynamics3-005: an 'expr' block (a combinational catalogue block) was refused as "not a combinational block".
    [Fact]
    public void Dynamics3_005_an_expr_block_is_refused_by_name_for_linearisation()
    {
        const string doc = """
        {
          "format": "gridsim-model/1", "id": "EXP", "role": "generic", "source": "test fixture",
          "ports": { "inputs": [ { "name": "u", "unit": "pu" } ], "outputs": [ { "name": "y", "unit": "pu", "from": "x" } ] },
          "blocks": [ { "id": "x", "type": "expr", "inputs": ["u"], "expr": "in0 * 2", "unit": "pu" } ],
          "initialisation": { "inputs": [], "steps": [] }
        }
        """;
        UserModel m = UserModel.FromDocument(ModelDocument.Parse(doc));
        var ex = Assert.Throws<NotLinearisableException>(() => BlockLinearisation.Linearise(m, ReadOnlySpan<double>.Empty, new[] { 0.5 }));
        Assert.Equal("unknown-block", ex.Code);
        Assert.Contains("block x", ex.Message, StringComparison.Ordinal);
        Assert.Contains("'expr' block", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("is not a combinational block", ex.Message, StringComparison.Ordinal);
    }

    // #229 dynamics2-001: M x N was multiplied as int, so M = N = 65536 wrapped to 0 and passed the "at most 8" check.
    [Fact]
    public void Dynamics2_001_pss2_refuses_an_m_times_n_that_overflows_an_int()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Pss2.Pss2a(1, 3, 65536, 65536, 2.0, 2.0, 0.0, 2.0, 0.0, 2.0, 0.4, 1.0,
            0.5, 0.1, 10.0, 0.15, 0.03, 0.15, 0.03, 0.1, -0.1));
        Assert.NotNull(Pss2.Pss2a(1, 3, 5, 1, 2.0, 2.0, 0.0, 2.0, 0.0, 2.0, 0.4, 1.0, 0.5, 0.1, 10.0, 0.15, 0.03, 0.15, 0.03, 0.1, -0.1));
    }

    // #250 dynamics2-005: a fault bus that is not in the model escaped as a raw KeyNotFoundException.
    [Fact]
    public void Dynamics2_005_subtransient_init_refuses_a_fault_bus_outside_the_model_by_name()
    {
        GridModel m = IeeeCases.Case9();
        PowerFlowResult pf = new NewtonRaphsonPowerFlow().Solve(m);
        Assert.True(pf.Converged);
        var data = m.Generators.Select(g => new SubtransientInit.MachineData(Math.Max(g.H, 3.0), 0.0, 0.6, 0.2, 0.16, 0.5, 0.3,
            0.16, 8.0, 0.03, 0.4, 0.05)).ToList();
        var ex = Assert.Throws<ArgumentException>(() => SubtransientInit.FromSolvedCase(m, pf, data, 999));
        Assert.Contains("999", ex.Message, StringComparison.Ordinal);
        Assert.NotNull(SubtransientInit.FromSolvedCase(m, pf, data, m.Buses[4].Id));
    }

    // #341 io3-013: a revision in the case comment beyond int (PSS/E-99999999999) threw a raw OverflowException.
    [Fact]
    public void Io3_013_an_oversized_raw_comment_revision_is_refused_by_the_reader()
    {
        const string raw = "0, 100, 0, 0, 0, 50     / PSS/E-99999999999 RAW\nline two\nline three\n0 / END OF BUS DATA\n";
        var ex = Assert.Throws<InvalidDataException>(() => PsseRawParser.Parse(raw, "big-rev.raw"));
        Assert.Contains("99999999999", ex.Message, StringComparison.Ordinal);
    }

    // #357 io3-022: a \u escape naming a surrogate (not a code point) threw ArgumentOutOfRangeException out of the reader.
    [Theory]
    [InlineData(@"\uD800")]
    [InlineData(@"\U0000DFFF")]
    public void Io3_022_a_turtle_escape_naming_a_surrogate_is_refused_as_invalid_data(string escape)
    {
        string ttl = "@prefix ex: <http://e/> .\nex:a ex:p \"" + escape + "\" .\n";
        Assert.Throws<InvalidDataException>(() => TurtleReader.Read(new RdfGraph(), ttl, "surrogate.ttl"));
        TurtleReader.Read(new RdfGraph(), "@prefix ex: <http://e/> .\nex:a ex:p \"" + @"\u00E9" + "\" .\n", "ok.ttl");
    }

    // #339 dynamics3-012: an all-NaN trace reported the scan's seeds (double.MaxValue / MinValue) as its extremes.
    [Fact]
    public void Dynamics3_012_an_all_nan_frequency_trace_has_no_extremes()
    {
        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        FrequencyTraceReport r = FrequencyLimits.AssessTrace(new[]
        {
            new FrequencySample(t0, double.NaN), new FrequencySample(t0.AddSeconds(1), double.NaN),
        });
        Assert.True(double.IsNaN(r.MinHz), $"{r.MinHz}");
        Assert.True(double.IsNaN(r.MaxHz), $"{r.MaxHz}");
        Assert.Equal(2, r.SamplesNonFinite);
        FrequencyTraceReport ok = FrequencyLimits.AssessTrace(new[]
        {
            new FrequencySample(t0, double.NaN), new FrequencySample(t0.AddSeconds(1), 49.9),
        });
        Assert.Equal(49.9, ok.MinHz);
        Assert.Equal(49.9, ok.MaxHz);
    }

    // #144 corerest-014: a mix of Interpolated and Synthetic inputs is CuratedPlaceholder (Weakest), so neither tag may be
    // claimed for the result.
    [Fact]
    public void Corerest014_a_mix_of_interpolated_and_synthetic_cannot_claim_either()
    {
        ProvenanceTag[] mix = [ProvenanceTag.Interpolated, ProvenanceTag.Synthetic];
        Assert.Throws<InvalidDataException>(() => ProvenanceTrust.RequireNotRaised(mix, ProvenanceTag.Interpolated, "x"));
        Assert.Throws<InvalidDataException>(() => ProvenanceTrust.RequireNotRaised(mix, ProvenanceTag.Synthetic, "x"));
        ProvenanceTrust.RequireNotRaised(mix, ProvenanceTag.CuratedPlaceholder, "x");
        Assert.Equal(ProvenanceTag.CuratedPlaceholder, ProvenanceTrust.Weakest(mix, "x"));
        ProvenanceTrust.RequireNotRaised([ProvenanceTag.Interpolated, ProvenanceTag.Interpolated], ProvenanceTag.Interpolated, "x");
        ProvenanceTrust.RequireNotRaised([ProvenanceTag.Recorded, ProvenanceTag.DerivedFromRecorded], ProvenanceTag.DerivedFromRecorded, "x");
    }

    // #64 corerest-001: a key whose GSK1 word is followed by a tab or a line break (not the one space) was decoded with
    // GSK1 as three extra blob bytes and refused as "not a GridSim licence key".
    [Fact]
    public void Corerest001_a_licence_key_wrapped_or_tabbed_after_gsk1_is_read()
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
        using ECDsa signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string token = LicenceKey.Encode(
            new Entitlement("a@example.com", "Example Ltd", LicenceTier.CommercialDeployment, 0, today, today.AddDays(30), "q5"), signer);
        Assert.StartsWith(LicenceKey.Prefix, token, StringComparison.Ordinal);
        string blob = token[LicenceKey.Prefix.Length..];
        foreach (string pasted in new[] { "GSK1\t" + blob, "GSK1\n" + blob, "GSK1\r\n" + blob[..10] + "\n" + blob[10..] })
            Assert.True(LicenceKey.TryParse(pasted, signer, out _, out string why), why);
        // A licence file wrapped at the space after GSK1.
        Assert.True(LicenceKey.TryParse(LicenceGate.ExtractToken("# key\nGSK1\n" + blob + "\n"), signer, out _, out string why2), why2);
        Assert.Equal(token, LicenceGate.ExtractToken("GSK1\n" + blob));
        Assert.Equal(token, LicenceGate.ExtractToken(token));
    }

    // #389 final-002: an out-of-range QueryTimeout threw after the in-flight slot and pending entry were taken, leaking
    // both; after MaxInFlightQueries such calls every query was refused as "already in flight".
    [Fact]
    public async Task Final002_an_out_of_range_query_timeout_does_not_leak_an_in_flight_slot()
    {
        await using var client = new GridBridgeClient { QueryTimeout = TimeSpan.FromMilliseconds(-5), MaxInFlightQueries = 3 };
        for (int i = 0; i < client.MaxInFlightQueries + 2; i++)
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.QueryPropagation(DateTime.UtcNow.AddDays(-30)));
        var slots = (int)typeof(GridBridgeClient).GetField("_queriesInFlight", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(client)!;
        Assert.Equal(0, slots);
    }

    // #391 final-004: an exception from a Faulted subscriber was counted as a rejected server message (GR-228 not applied).
    [Fact]
    public async Task Final004_a_faulted_subscriber_that_throws_is_a_subscriber_failure_not_a_rejected_message()
    {
        await using var client = new GridBridgeClient();
        BridgeSubscriberException? failed = null;
        client.SubscriberFailed += e => failed = e;
        client.Faulted += _ => throw new InvalidOperationException("view bug");
        client.DispatchGuarded("""{ "type": "error", "message": "no settled data" }""");
        Assert.NotNull(failed);
        Assert.Equal(0, client.RejectedMessages);
    }

    private static byte[] MbRequest(int txn, int unit, byte fc, int start, int qty) => new byte[]
    {
        (byte)(txn >> 8), (byte)txn, 0, 0, 0, 6, (byte)unit, fc,
        (byte)(start >> 8), (byte)start, (byte)(qty >> 8), (byte)qty,
    };

    private static byte[] MbResponse(int txn, int unit, byte fc, params ushort[] regs)
    {
        var pdu = new List<byte> { fc, (byte)(regs.Length * 2) };
        foreach (ushort r in regs) { pdu.Add((byte)(r >> 8)); pdu.Add((byte)(r & 0xFF)); }
        int length = 1 + pdu.Count;
        var f = new List<byte> { (byte)(txn >> 8), (byte)txn, 0, 0, (byte)(length >> 8), (byte)length, (byte)unit };
        f.AddRange(pdu);
        return f.ToArray();
    }

    // #395 final-008: a request frame with trailing bytes was accepted as one request (the rest silently lost), and a
    // request for 0 or more than 125 registers was remembered.
    [Fact]
    public void Final008_a_modbus_request_must_be_exactly_its_length_and_ask_for_1_to_125_registers()
    {
        byte[] two = MbRequest(1, 1, 3, 0, 2).Concat(MbRequest(2, 1, 3, 100, 2)).ToArray();
        Assert.False(ModbusFrame.TryParseReadRequest(two, out _));
        Assert.Throws<ArgumentException>(() => new ModbusProtocol().Decode(two, QualityFold.Default));
        Assert.Throws<InvalidDataException>(() => new ModbusProtocol().Decode(MbRequest(3, 1, 3, 0, 0), QualityFold.Default));
        Assert.Throws<InvalidDataException>(() => new ModbusProtocol().Decode(MbRequest(4, 1, 3, 0, 126), QualityFold.Default));
        Assert.Empty(new ModbusProtocol().Decode(MbRequest(5, 1, 3, 0, 125), QualityFold.Default));
    }

    // #396 final-009: a response from another unit under the same transaction id consumed the pending request.
    [Fact]
    public void Final009_a_response_from_another_unit_leaves_the_pending_request_for_its_own_response()
    {
        var proto = new ModbusProtocol();
        Assert.Empty(proto.Decode(MbRequest(5, 1, 3, 100, 2), QualityFold.Default));
        // #1356: unit 2 under the pending unit-1 id is not that request's response (Modbus: a response carries its request's
        // unit identifier and function code), so it is refused, not decoded by position.
        Assert.Throws<InvalidDataException>(() => proto.Decode(MbResponse(5, 2, 3, 7, 8), QualityFold.Default));
        IReadOnlyList<RtuPoint> own = proto.Decode(MbResponse(5, 1, 3, 1030, 1020), QualityFold.Default);
        Assert.Equal(new[] { "MB:U1:3:@100", "MB:U1:3:@101" }, own.Select(p => p.Address).ToArray());
    }

    // #344 io3-016: an S-format APDU's N(R) outside 0..32767 was masked silently into the frame.
    [Theory]
    [InlineData(40000)]
    [InlineData(-1)]
    public void Io3_016_an_s_frame_receive_sequence_outside_15_bits_is_refused(int nr)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Iec104Frame.ToBytes(new Iec104Apdu(Iec104Format.S, 0, nr, Array.Empty<byte>())));
        Assert.Equal(6, Iec104Frame.ToBytes(new Iec104Apdu(Iec104Format.S, 0, 32767, Array.Empty<byte>())).Length);
    }

    // #388 final-001: a stray STARTDT con after this station's STOPDT con restarted data transfer.
    [Fact]
    public void Final001_an_unsolicited_startdt_con_does_not_restart_a_stopped_link()
    {
        byte[] startDtCon = { 0x68, 0x04, 0x0B, 0x00, 0x00, 0x00 };
        byte[] stopDtCon = { 0x68, 0x04, 0x23, 0x00, 0x00, 0x00 };
        var st = new Iec104ControllingStation();
        st.Connected(0);
        Assert.Null(st.FrameReceived(startDtCon, 1));
        Assert.True(st.DataTransferStarted);
        st.StopDataTransfer(2);
        st.FrameReceived(stopDtCon, 3);
        Assert.True(st.DataTransferStopped);
        Assert.Null(st.FrameReceived(startDtCon, 4));   // not an answer to a STARTDT act of this station
        Assert.True(st.DataTransferStopped);
        Assert.False(st.DataTransferStarted);
    }

    // #175 analysis-010: an infinite named correction factor passed (Value > 0 only) and made the required current 0 A.
    [Fact]
    public void Analysis010_an_infinite_cable_correction_factor_is_refused()
    {
        var c = new SizingCircuit(20, null, 230, 1, 40, 0.8, "copper", "pvc", "X1", 2,
            ExtraFactors: [new NamedFactor("soil", double.PositiveInfinity, "survey")]);
        Assert.Contains(CableSizing.Validate(c), s => s.Contains("factor 'soil'", StringComparison.Ordinal));
        var ok = c with { ExtraFactors = [new NamedFactor("soil", 0.9, "survey")] };
        Assert.DoesNotContain(CableSizing.Validate(ok), s => s.Contains("factor 'soil'", StringComparison.Ordinal));
    }

    // #174 analysis-009: a fractional loadedConductors was truncated by an (int) cast.
    [Fact]
    public void Analysis009_a_fractional_loaded_conductor_count_is_refused()
    {
        const string tables = """
        {
          "schema": "gridsim-cable-tables/1", "id": "t",
          "provenance": {"source": "SYNTHETIC", "edition": "none", "filledBy": "test", "date": "2026-11-29"},
          "ampacity": [{"method": "X1", "conductor": "copper", "insulation": "pvc", "loadedConductors": LC,
                        "sizesMm2": [1.5, 2.5], "amps": [10, 14]}]
        }
        """;
        var ex = Assert.Throws<FormatException>(() => CableTables.Parse(tables.Replace("LC", "2.5", StringComparison.Ordinal)));
        Assert.Contains("loadedConductors", ex.Message, StringComparison.Ordinal);
        Assert.NotNull(CableTables.Parse(tables.Replace("LC", "2", StringComparison.Ordinal)));
    }

    // #181 dynamics-020: the classical multi-machine run cast round(duration / step) to int with no check on the duration.
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-1.0)]
    [InlineData(1e300)]
    public void Dynamics020_the_classical_multi_machine_run_refuses_a_bad_duration(double duration)
    {
        var y = new System.Numerics.Complex[,] { { new(0, -5), new(0, 5) }, { new(0, 5), new(0, -5) } };
        Assert.Throws<ArgumentOutOfRangeException>(() => GridSim.Core.Dynamics.Distributed.ClassicalMultiMachine.Simulate(
            [5.0, 5.0], [0.0, 0.0], [0.5, -0.5], [1.05, 1.0], [0.1, 0.0], y, 50.0, 0.01, duration));
    }

    // #157 dynamics-016: SourceROhm = 0 passed the bridge check ("not negative") and failed later as an unmarked
    // ArgumentException from the floating source.
    [Fact]
    public void Dynamics016_an_lcc_bridge_with_zero_source_resistance_is_refused_by_the_bridge()
    {
        var spec = new LccBridgeSpec { LineToLineRmsVolts = 10000.0, FrequencyHz = 50.0, CommutationLHenry = 5e-3, SourceROhm = 0.0, Pulses = 6 };
        var net = new NodalNetwork();
        int p = net.Node("dcp"), n = net.Node("dcn");
        var ex = Assert.Throws<ArgumentException>(() => LccBridgeEmt.Add(net, "G", "", p, n, spec, _ => 0.3));
        Assert.Contains("G: ", ex.Message, StringComparison.Ordinal);
        Assert.Contains("source resistance", ex.Message, StringComparison.Ordinal);
    }

    // #98 dynamics-009: after the first line with any problem, no later line's travel-time quantisation was checked.
    [Fact]
    public void Dynamics009_lossy_line_expansion_lists_every_lines_problems()
    {
        // tau = 1000 m x sqrt(1e-6 x 1e-11) = 3.162 us; tau/2 = 1.58 steps of 1 us: not a whole number.
        var p = new LossyLineParameters(1000.0, 0.0, 1e-6, 1e-11);
        var ex = Assert.Throws<ArgumentException>(() => LossyLineExpansion.Expand(3, [],
            [new LossyBergeronLine(1, 0, 0, p), new LossyBergeronLine(2, 1, 2, p)], 1e-6));
        Assert.Contains("lossy line 1 (0->0)", ex.Message, StringComparison.Ordinal);
        Assert.Contains("lossy line 2 (1->2): the half-section travel time", ex.Message, StringComparison.Ordinal);
    }

    // #264 protection-027: a NaN voltage fell into the 400 kV level (0.70 from NaN to 11 kV) and 0 or below read as LV.
    [Theory]
    [InlineData(double.NaN, 11.0)]
    [InlineData(0.0, 0.4)]
    [InlineData(-11.0, 0.4)]
    [InlineData(132.0, double.NaN)]
    [InlineData(132.0, 0.0)]
    public void Protection027_a_p28_transfer_voltage_must_be_finite_and_above_0(double fromKv, double toKv)
        => Assert.Throws<ArgumentOutOfRangeException>(() => P28Assessment.TransferCoefficient(fromKv, toKv));

    // #101 corerest-005: a store that cannot be written (here its folder sits under a file) let an IOException escape
    // instead of returning "write-failed".
    [Fact]
    public void Corerest005_a_snapshot_store_that_cannot_be_written_reports_write_failed()
    {
        string dir = TestTemp.Under("gridsim-q5-snap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string blocker = Path.Combine(dir, "not-a-folder");
            File.WriteAllText(blocker, "x");
            byte[] bytes = "{}"u8.ToArray();
            string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
            Assert.Equal("write-failed", GridSim.Core.Journal.JournalSnapshot.Put(Path.Combine(blocker, "objects"), sha, bytes));
        }
        finally { Directory.Delete(dir, true); }
    }
}
