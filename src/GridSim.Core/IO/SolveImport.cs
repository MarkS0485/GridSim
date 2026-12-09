using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;

namespace GridSim.Core.IO;

/// <summary>A grid state reconstructed from a solve-export: the network and its solved result.</summary>
public sealed record SolveSnapshot(GridModel Model, PowerFlowResult Result, string Case, string TimestampUtc);

/// <summary>
/// The inverse of <see cref="SolveExport"/>: rebuilds a <see cref="GridModel"/> + <see cref="PowerFlowResult"/>
/// from a <c>gridsim-solve-export/1</c> JSON document, so a pre-solved run can be loaded and rendered by the same
/// views that drive the live solve. Deserialisation is case-insensitive (the export writes <c>meta</c> in
/// PascalCase but <c>model</c>/<c>result</c> in camelCase) and tolerant of named float literals (Infinity limits).
/// The model block is read by <see cref="BridgeProtocol.BuildModel"/>, the same reader the bridge topology uses, so
/// every bus, generator (in service or not) and branch field the export writes round-trips, with the OLTCs and
/// boundaries (R031, D-DOC-067). What the export does not carry (the asset dynamics model and the protection bundle)
/// is absent from the re-imported model.
///
/// <para>The <c>solve</c> block (D-DOC-180, D-DOC-071): <c>status</c>, when present, is the solve's
/// <see cref="PowerFlowStatus"/> and is restored (an older document without it reads Converged when it converged and
/// MaxIterations when not). The block itself and its <c>converged</c> flag are required (GR-180): a document without
/// them is refused rather than read as a converged solve. A
/// document written for an ESTIMATE (<c>estimated-solve-export.json</c>) carries <c>maxStateUpdate</c> and no
/// <c>maxMismatch</c>; the imported result then holds that state update in <see cref="PowerFlowResult.MaxMismatch"/>,
/// exactly as the in-memory projection <c>EstimationResult.ToPowerFlowResult</c> does, so the round trip is exact.</para>
/// </summary>
public static class SolveImport
{
    // Phase 0.1 (source-generated JSON, so the core can run under NativeAOT): exactly the options this file has always
    // used, now bound to the source-generated SolveImportJsonContext (below) so no runtime reflection is needed.
    // Internal, not private, so JsonSourceGenEquivalenceTests reads and writes through this very instance.
    internal static readonly SolveImportJsonContext Json = new(new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals, // tolerate Infinity Qmin/Qmax
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        // IO-16: a key given twice (also in another case, "converged": false, "Converged": true) is refused; it was read
        // last-one-wins, so a document could present an unsolved state as solved (GR-180 hardened the same flag).
        AllowDuplicateProperties = false,
    });

    public static SolveSnapshot ReadFile(string path) => Read(GridSim.Core.IO.InputFileLimits.ReadAllText(path));

    public static SolveSnapshot Read(string json)
    {
        RootDto root;
        // IO-16: malformed JSON (or a repeated key) is the reader's InvalidDataException, as the case loaders report it.
        try
        {
            root = JsonSerializer.Deserialize(json, Json.RootDto)
                ?? throw new InvalidDataException("Empty or invalid solve-export JSON.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Solve-export JSON is not valid: {ex.Message}", ex);
        }
        // Defect sweep 2026-10-29, finding 40: the tag is matched exactly, as every other reader in this folder matches its
        // own. A prefix match read a future "/2" document (or any "gridsim-solve-export/..." text) with /1 semantics and
        // defaults; it is refused, naming the tag this reader knows.
        if (root.Schema is null || !string.Equals(root.Schema, "gridsim-solve-export/1", StringComparison.Ordinal))
            throw new InvalidDataException($"Not a gridsim solve-export this version reads (schema={root.Schema ?? "null"}; expected gridsim-solve-export/1).");
        if (root.Model is null || root.Result is null)
            throw new InvalidDataException("Solve-export is missing its model or result.");

        // One model reader for both the bridge topology and the solve-export (R031): the branch state, ZIP,
        // pmin, zero-sequence/winding data, OLTCs and boundaries all round-trip.
        GridModel model = BridgeProtocol.BuildModel(root.Model, defaultName: "replay");
        PowerFlowResult result = BuildResult(root.Result, root.Solve, model);
        return new SolveSnapshot(model, result, root.Meta?.Case ?? model.Name, root.Meta?.TimestampUtc ?? "");
    }

    private static PowerFlowResult BuildResult(ResultDto r, SolveDto? solve, GridModel model)
    {
        var rb = r.Buses ?? new();
        var flows = (r.LineFlows ?? new()).Select(l => new LineFlow(
            l.From, l.To, l.PFromMw, l.QFromMvar, l.PToMw, l.QToMvar, l.PLossMw, l.QLossMvar,
            l.Name ?? "", l.RatingMva, l.LoadingPercent)).ToList();

        // D-DOC-180: restore the solve status when the document states it. A power-flow status name that is not a
        // PowerFlowStatus is invalid data (fail loud). An estimate document's status is the ESTIMATOR's
        // (EstimationStatus, e.g. "Converged"); the projection it came from never set a power-flow status, so it is not
        // read here and the result keeps the default, as the projection does.
        // GR-180: a document with no solve block, or a solve block with no converged flag, is refused. Before, either
        // read as a converged solve with zero iterations and mismatch, so a truncated or hand-written document could
        // present an unsolved state as solved. GridSim's SolveExport and GDA's to_solve_export always write both.
        if (solve is null)
            throw new InvalidDataException(
                "Solve export has no solve block, so whether the state converged is unknown; refusing to read it as converged.");
        if (solve.Converged is null)
            throw new InvalidDataException(
                "Solve export solve block has no 'converged' flag, so whether the state converged is unknown; refusing to read it as converged.");

        bool isEstimate = solve.MaxStateUpdate is not null && solve.MaxMismatch is null;
        // GR-180: with no status written, a non-converged document reads MaxIterations (not Converged).
        PowerFlowStatus status = solve.Converged.Value ? PowerFlowStatus.Converged : PowerFlowStatus.MaxIterations;
        if (!isEstimate && solve.Status is string st)
        {
            if (!EnumNames.TryParse(st, ignoreCase: false, out status))   // a name only: not a number or a comma list (#163)
                throw new InvalidDataException(
                    $"Solve-export solve.status '{st}' is not a power-flow status (expected one of {string.Join(", ", Enum.GetNames<PowerFlowStatus>())}).");
            // io-008 (#155): the status and the flag were restored separately, so "converged": false with "status":
            // "Converged" (or the reverse) gave a result whose Status said solved while Converged said not, and a consumer
            // that branches on the status read an unsolved state as solved. Every GridSim engine keeps the two in step
            // (PowerFlowResult.Status follows Converged when an engine sets none), so only a hand-made document differs.
            if ((status == PowerFlowStatus.Converged) != solve.Converged.Value)
                throw new InvalidDataException(
                    $"Solve-export solve.status '{st}' contradicts \"converged\": {(solve.Converged.Value ? "true" : "false")}; refusing a state whose status and convergence flag disagree.");
        }

        // io-008 (#155): the line-flow rows are index-aligned with the model's branches (every engine writes one row per
        // branch, an out-of-service one included), as the bus rows are with its buses (IO-03). Rows of another count or
        // with other ends were taken as written, so a view indexing flows by branch read the wrong branch or ran past
        // the end. An empty list is read as before.
        List<FlowDto> rf = r.LineFlows ?? new();
        if (rf.Count > 0)
        {
            if (rf.Count != model.Branches.Count)
                throw new InvalidDataException($"Solve export result has {rf.Count.ToString(CultureInfo.InvariantCulture)} line-flow row(s) but its model has {model.Branches.Count.ToString(CultureInfo.InvariantCulture)} branch(es).");
            for (int i = 0; i < rf.Count; i++)
                if (rf[i].From != model.Branches[i].From || rf[i].To != model.Branches[i].To)
                    throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture,
                        $"Solve export result line-flow row {i} runs {rf[i].From}-{rf[i].To}, but the model's branch {i} runs {model.Branches[i].From}-{model.Branches[i].To}; the line-flow rows must follow the model's branch order."));
        }

        // IO-03: the result block must hold a row for every bus of the model it came with, in the model's order, each
        // with a voltage magnitude and angle; a converged document must not carry non-finite values there.
        if (r.Buses is null)
            throw new InvalidDataException("Solve export result has no 'buses' list, so there is no state to read.");
        // An empty list is read as before, converged or not (SolveImportTests GR180, Doc8 D067 and Regression1029 BH40 pin it);
        // any rows given must match the model.
        if (rb.Count > 0 && rb.Count != model.Buses.Count)
            throw new InvalidDataException($"Solve export result has {rb.Count.ToString(CultureInfo.InvariantCulture)} bus row(s) but its model has {model.Buses.Count.ToString(CultureInfo.InvariantCulture)} bus(es).");
        for (int i = 0; i < rb.Count; i++)
        {
            if (rb[i].Id != model.Buses[i].Id)
                throw new InvalidDataException($"Solve export result bus row {i.ToString(CultureInfo.InvariantCulture)} is bus {rb[i].Id.ToString(CultureInfo.InvariantCulture)}, but the model's bus {i.ToString(CultureInfo.InvariantCulture)} is {model.Buses[i].Id.ToString(CultureInfo.InvariantCulture)}; the result rows must follow the model's bus order.");
            if (rb[i].Vm is null || rb[i].VaDeg is null)
                throw new InvalidDataException($"Solve export result bus {rb[i].Id.ToString(CultureInfo.InvariantCulture)} has no '{(rb[i].Vm is null ? "vm" : "vaDeg")}'; a missing value is not read as a default.");
        }
        if (solve.Converged.Value)
        {
            foreach (ResBusDto row in rb)
                if (!double.IsFinite(row.Vm!.Value) || !double.IsFinite(row.VaDeg!.Value))
                    throw new InvalidDataException($"Solve export is marked converged but result bus {row.Id.ToString(CultureInfo.InvariantCulture)} has a non-finite voltage.");
            // #595: the rest of a converged state must be finite too (the reader accepts the NaN / Infinity literals):
            // the bus injections, the total losses and every line-flow row's flows, losses and loading.
            foreach (ResBusDto row in rb)
                if (!double.IsFinite(row.PInjMw) || !double.IsFinite(row.QInjMvar))
                    throw new InvalidDataException($"Solve export is marked converged but result bus {row.Id.ToString(CultureInfo.InvariantCulture)} has a non-finite injection.");
            if (!double.IsFinite(r.TotalLossMw) || !double.IsFinite(r.TotalLossMvar))
                throw new InvalidDataException("Solve export is marked converged but its total losses are not finite.");
            for (int i = 0; i < rf.Count; i++)
            {
                FlowDto f = rf[i];
                if (!double.IsFinite(f.PFromMw) || !double.IsFinite(f.QFromMvar) || !double.IsFinite(f.PToMw) || !double.IsFinite(f.QToMvar)
                    || !double.IsFinite(f.PLossMw) || !double.IsFinite(f.QLossMvar) || !double.IsFinite(f.LoadingPercent))
                    throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture,
                        $"Solve export is marked converged but result line-flow row {i} ({f.From}-{f.To}) has a non-finite flow, loss or loading."));
            }
        }

        return new PowerFlowResult
        {
            Converged = solve.Converged.Value,
            Iterations = solve.Iterations,
            // D-DOC-071: an estimate document names its convergence measure maxStateUpdate; it goes back into the slot
            // the projection put it in. A power-flow document (or an older estimate one) keeps maxMismatch, as before.
            MaxMismatch = isEstimate ? solve.MaxStateUpdate!.Value : solve.MaxMismatch ?? 0,
            Status = status,
            BusIds = rb.Select(x => x.Id).ToArray(),
            Vm = rb.Select(x => x.Vm!.Value).ToArray(),
            VaDeg = rb.Select(x => x.VaDeg!.Value).ToArray(),
            PInjMw = rb.Select(x => x.PInjMw).ToArray(),
            QInjMvar = rb.Select(x => x.QInjMvar).ToArray(),
            TotalLossMw = r.TotalLossMw,
            TotalLossMvar = r.TotalLossMvar,
            LineFlows = flows,
        };
    }

    // ---- DTOs mirroring the SolveExport document shape (case-insensitive, so PascalCase meta + camelCase body both bind) ----
    // Phase 0.1: the wire DTOs below are internal rather than private only so the source-generated JSON context, a
    // separate class, can reach them; nothing else changes.
    internal sealed class RootDto
    {
        public string? Schema { get; set; }
        public MetaDto? Meta { get; set; }
        public BridgeProtocol.ModelBlock? Model { get; set; }
        public SolveDto? Solve { get; set; }
        public ResultDto? Result { get; set; }
    }

    internal sealed class MetaDto { public string? Case { get; set; } public string? TimestampUtc { get; set; } }

    internal sealed class SolveDto
    {
        public bool? Converged { get; set; }             // GR-180: required; absent is refused, never read as true
        public int Iterations { get; set; }
        public double? MaxMismatch { get; set; }       // absent in an estimate document (D-DOC-071)
        public double? MaxStateUpdate { get; set; }    // only in an estimate document (D-DOC-071)
        public string? Status { get; set; }            // D-DOC-180; absent in older documents (read as the default)
    }

    internal sealed class ResultDto
    {
        public double TotalLossMw { get; set; }
        public double TotalLossMvar { get; set; }
        public List<ResBusDto>? Buses { get; set; }
        public List<FlowDto>? LineFlows { get; set; }
    }

    internal sealed class ResBusDto
    {
        public int Id { get; set; }
        public double? Vm { get; set; }       // IO-03: required (a missing one is refused, not read as 1.0 pu)
        public double? VaDeg { get; set; }    // IO-03: required
        public double PInjMw { get; set; }
        public double QInjMvar { get; set; }
    }

    internal sealed class FlowDto
    {
        public int From { get; set; }
        public int To { get; set; }
        public double PFromMw { get; set; }
        public double QFromMvar { get; set; }
        public double PToMw { get; set; }
        public double QToMvar { get; set; }
        public double PLossMw { get; set; }
        public double QLossMvar { get; set; }
        public string? Name { get; set; }
        public double RatingMva { get; set; }
        public double LoadingPercent { get; set; }
    }
}

/// <summary>
/// Phase 0.1: the source-generated JSON metadata for a solve-export document read back and every type it reaches, so it is read and
/// written without runtime reflection (NativeAOT). Metadata mode only: the bytes come from the same converters the
/// reflection path used, never from a separately generated fast path.
/// The runtime options (naming, key case, null and number handling, indentation) are passed in by the call site.
/// </summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(SolveImport.RootDto))]
internal sealed partial class SolveImportJsonContext : JsonSerializerContext;
