using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GridSim.Core.Analysis.PlanningStudies;
using GridSim.Core.Analysis.StudyCases;
using GridSim.Core.Compute;
using GridSim.Core.Model;

namespace GridSim.Cli;

/// <summary>
/// RC4 R4-01: <c>gridsim study-case &lt;study-case.json&gt; --out &lt;dir&gt; [--parallel N] [--max-jobs N]</c>.
/// Parses the strict <c>gridsim-studycase/1</c> document and the groups sidecar it names, resolves the immutable master
/// through the native gated loader (dispatch suppressed), expands variations and scenarios to explicit dated operations
/// through the unchanged RC3 planning expansion, runs one job per (scenario, instant, study) into its own folder and
/// writes one ordered result manifest, a derivation record and a summary. Timings and reuse decisions go to a separate
/// evidence file, so the other outputs are byte-identical between an uninterrupted run and a retried one.
///
/// <para>Compute phase 0 (technical ch. 50): <c>--range FIRST..LAST</c> runs only those jobs (each job's result file is
/// byte-identical to the same job in a full run), <c>batch.json</c> records the <c>gridsim-job/1</c> contract and the
/// batch hash over the jobs run, and <c>--dry-run</c> prints the contract id and the partition cut without running.</para>
/// </summary>
internal static class StudyCaseCommand
{
    private const string Marker = ".gridsim-studycase-run";
    private const string MarkerText = "gridsim-studycase-run/1\n";
    private const string RunManifest = "run-manifest.json";
    private const string Summary = "summary.txt";
    private const string Evidence = "evidence.json";
    private const string Derivation = "derivation.json";
    private const string Batch = "batch.json";

    private const string Usage = "usage: gridsim study-case <study-case.json> --out <dir> [--parallel N] [--max-jobs N] [--range FIRST..LAST] [--partition N] [--verify none|sample-2pc|full] [--sample-per-mille N]\n" +
                                 "       gridsim study-case <study-case.json> --dry-run [--partition N] [--verify none|sample-2pc|full] [--sample-per-mille N]";

    public static int Run(List<string> arguments, string root)
    {
        if (!TryParseArguments(arguments, out string studyArg, out string outArg, out int parallel, out int? maxJobs,
                out JobRange? range, out int partition, out bool dryRun, out string verify, out int? perMille, out string? why))
        {
            Console.Error.WriteLine($"error: study-case: {why}.");
            Console.Error.WriteLine(Usage);
            return CliExit.Usage;
        }
        var clock = Stopwatch.StartNew();
        using var cancel = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; cancel.Cancel(); };
        Console.CancelKeyPress += onCancel;
        try
        {
            string studyPath = Path.GetFullPath(studyArg);
            string outDir = dryRun ? "" : Path.GetFullPath(outArg);
            (string studySha, StudyCaseModel studyCase, string? groupsPath, string casePath, List<PlanningInputFile> inputs,
                string bundle, PlanningMaster master, BoundGroups? groups, StudyCaseExpansionResult expansion) = Prepare(studyPath, root);

            // Compute phase 0 (technical ch. 50): the job contract, and the jobs this run covers. The range is checked
            // against the expanded jobs before anything is written.
            int jobCount = expansion.Jobs.Count;
            JobContract contract = JobContract.ForStudyCase(studySha, bundle, studyCase.Groups?.Sha256, partition, verify, perMille);
            if (range is JobRange r && r.Last > jobCount)
            {
                Console.Error.WriteLine($"error: study-case: --range {r} is outside this study case's jobs (1..{jobCount}).");
                Console.Error.WriteLine(Usage);
                return CliExit.Usage;
            }
            if (dryRun)
            {
                Console.Write(DryRunText(studySha, contract, jobCount));
                return CliExit.Ok;
            }
            IReadOnlyList<PlanningJob> selected = range is JobRange sel
                ? expansion.Jobs.Where(j => sel.Contains(j.Ordinal)).ToList()
                : expansion.Jobs;

            PrepareOutput(outDir);
            string build = PlanningStudyCommand.SeamBuild();
            PlanningStudyCommand.SeamOutcome[] outcomes = PlanningStudyCommand.SeamRunJobs(selected, outDir, master, build,
                parallel, maxJobs, job => StudyCaseModes.RunJob(job, groups), cancel.Token);

            if (!inputs.SequenceEqual(PlanningStudyCommand.SeamInputs(casePath, root)) ||
                PlanningFingerprints.Sha256(File.ReadAllBytes(studyPath)) != studySha)
                throw new IOException("Master inputs or the study case changed during the run; no result manifest was written.");
            // #1466: the groups document is an input too; the manifest below names its SHA-256 and the memberships bound from it.
            if (groupsPath is not null && !string.Equals(PlanningFingerprints.Sha256(GridSim.Core.Security.SideFile.ReadAllBytes(
                    groupsPath, GridSim.Core.Security.SideFile.CaseMaxBytes, "groups.path")), studyCase.Groups!.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The groups document changed during the run; no result manifest was written.");

            string state = outcomes.Any(o => o.State == "WRITE FAILED") ? "INCOMPLETE"
                : outcomes.Any(o => o.State == "NOT ATTEMPTED") ? "CANCELLED" : "COMPLETE";
            bool Passed(PlanningStudyCommand.SeamOutcome o) => o.State == "COMPLETED" && StudyCaseModes.Passed(o.Job.Study.Mode, o.Status);
            bool Verdict(PlanningStudyCommand.SeamOutcome o) => PlanningStudyModes.IsVerdict(o.Status);

            string runManifest = PlanningStudyCommand.SeamJson(new
            {
                schemaVersion = StudyCaseVersions.StudyCaseResult,
                state,
                manifestVersion = StudyCaseVersions.StudyCase,
                manifestSha256 = studySha,
                build,
                master = new
                {
                    path = studyCase.Master.Path,
                    bundleSha256 = bundle,
                    interpretation = studyCase.Master.Interpretation,
                    masterSha256 = expansion.MasterSha256,
                    caseSha256 = expansion.MasterCaseSha256,
                    inputs
                },
                groups = groups is null ? null : new
                {
                    path = studyCase.Groups!.Path,
                    sha256 = studyCase.Groups.Sha256.ToLowerInvariant(),
                    caseBundleSha256 = groups.Set.CaseBundleSha256,
                    groups = groups.Groups.Select(g => new
                    {
                        id = g.Id,
                        kind = ModelGroup.KindName(g.Group.Kind),
                        buses = g.BusIds,
                        generators = g.GeneratorIndices,
                        branches = g.BranchIndices
                    })
                },
                variationOrder = studyCase.Variations.Order,
                cases = expansion.Cases.Select(c => new
                {
                    scenario = c.Scenario,
                    instant = c.InstantId,
                    instantUtc = PlanningTime.Format(c.Case.Snapshot.Instant),
                    caseSha256 = c.Case.CaseSha256,
                    derivationSha256 = c.Case.DerivationSha256,
                    appliedOperations = c.Case.AppliedOperations,
                    valid = c.Case.Validation.Valid
                }),
                jobs = outcomes.Select(o => new
                {
                    ordinal = o.Job.Ordinal,
                    id = o.Job.Id,
                    snapshot = o.Job.Case.Snapshot.Id,
                    study = o.Job.Study.Id,
                    mode = o.Job.Study.Mode,
                    state = o.State,
                    status = o.Status,
                    outcome = o.Outcome,
                    reason = o.Reason,
                    result = o.Result,
                    resultSha256 = o.ResultSha256,
                    caseSha256 = o.Job.Case.CaseSha256,
                    requestFingerprint = o.Job.RequestFingerprint,
                    inputFingerprint = o.Job.InputFingerprint
                }),
                counts = new
                {
                    jobs = outcomes.Length,
                    completed = outcomes.Count(o => o.State == "COMPLETED"),
                    notAttempted = outcomes.Count(o => o.State == "NOT ATTEMPTED"),
                    writeFailed = outcomes.Count(o => o.State == "WRITE FAILED"),
                    passed = outcomes.Count(Passed),
                    notPassed = outcomes.Count(o => Verdict(o) && !Passed(o)),
                    invalidCase = outcomes.Count(o => o.Status == PlanningStudyModes.InvalidCase),
                    failed = outcomes.Count(o => o.Status == PlanningStudyModes.Failed)
                }
            });
            string derivation = PlanningStudyCommand.SeamJson(new
            {
                schemaVersion = "gridsim-studycase-derivation/1",
                note = "Every operation of every resolved case: variations (with their expansion stage) and the explicit element " +
                       "operations of each scenario, with the RC3 dispositions Applied, NotYetEffective and Expired. A refusal stops the run before any output.",
                cases = expansion.Cases.Select(c => new
                {
                    scenario = c.Scenario,
                    instant = c.InstantId,
                    instantUtc = PlanningTime.Format(c.Case.Snapshot.Instant),
                    derivationSha256 = c.Case.DerivationSha256,
                    operations = c.Derivation.Select(d => new
                    {
                        origin = d.Origin,
                        expansionStage = d.ExpansionStage,
                        d.Entry.Project,
                        d.Entry.Operation,
                        d.Entry.Target,
                        d.Entry.Field,
                        disposition = d.Entry.Disposition,
                        sequence = d.Entry.Sequence,
                        expectedPrior = d.Entry.ExpectedPrior,
                        replacement = d.Entry.Replacement,
                        original = d.Entry.Original,
                        prior = d.Entry.Prior,
                        effective = d.Entry.Effective,
                        effectiveFromUtc = d.Entry.EffectiveFromUtc,
                        effectiveToUtc = d.Entry.EffectiveToUtc
                    }),
                    scenarioChanges = c.ScenarioChanges
                })
            });
            string summary = SummaryText(studySha, expansion, studyCase, groups, outcomes, state, Passed, Verdict);
            if (range is JobRange shown)
                summary = summary.Insert(summary.LastIndexOf("run ", StringComparison.Ordinal),
                    "range " + shown + " of " + jobCount.ToString(CultureInfo.InvariantCulture) + " jobs\n");
            string batch = BatchText(contract, jobCount, range ?? new JobRange(1, Math.Max(jobCount, 1)),
                outcomes.Select(o => new BatchEntry(o.Job.Ordinal, o.Job.Id, o.State, o.ResultSha256)).ToList());

            // The evidence file first and the result manifest last: a run manifest present means the run finished.
            PlanningStudyCommand.SeamWriteNew(Path.Combine(outDir, Evidence), PlanningStudyCommand.SeamJson(new
            {
                note = "Execution evidence only: elapsed times and reuse decisions vary between runs and are not study results.",
                parallel,
                maxJobs,
                totalElapsedMs = clock.Elapsed.TotalMilliseconds,
                jobs = outcomes.Select(o => new { id = o.Job.Id, attempted = o.State != "NOT ATTEMPTED", reused = o.Reused, elapsedMs = o.ElapsedMs, reuseRefusal = o.ReuseRefusal })
            }));
            PlanningStudyCommand.SeamWriteNew(Path.Combine(outDir, Derivation), derivation);
            PlanningStudyCommand.SeamWriteNew(Path.Combine(outDir, Summary), summary);
            PlanningStudyCommand.SeamWriteNew(Path.Combine(outDir, Batch), batch);
            PlanningStudyCommand.SeamWriteNew(Path.Combine(outDir, RunManifest), runManifest);
            CliResultFromJson.Fill(runManifest);
            Console.Write(summary);
            if (state == "INCOMPLETE") return CliExit.InputError;
            return state == "COMPLETE" && outcomes.All(Passed) ? CliExit.Ok : CliExit.Verdict;
        }
        catch (GateRefusedException) { throw; }
        catch (Exception ex) when (ex is PlanningManifestException or InvalidDataException or IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            Console.Error.WriteLine("study-case: " + CliExit.UserMessage(ex));
            return CliExit.CaseLoadFailure(ex);
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    /// <summary>A study case read, checked and expanded: everything a run, a dry run or a compute submission needs.</summary>
    internal sealed record Prepared(string StudySha, StudyCaseModel StudyCase, string? GroupsPath, string CasePath,
        List<PlanningInputFile> Inputs, string Bundle, PlanningMaster Master, BoundGroups? Groups, StudyCaseExpansionResult Expansion);

    /// <summary>Steps 1 to 6 of a run: parse and check the study case and its groups, resolve and check the master, bind
    /// the groups and expand every job. Any refusal throws before anything is written.</summary>
    internal static Prepared Prepare(string studyPath, string root)
    {
        string baseDir = Path.GetDirectoryName(studyPath)!;
        byte[] studyBytes = File.ReadAllBytes(studyPath);
        string studySha = PlanningFingerprints.Sha256(studyBytes);

        // 1. Parse and validate the study case and the groups document, before any case is read.
        StudyCaseModel studyCase = Parse(studyBytes);
        ModelGroupSet? groupSet = null;
        string? groupsPath = null;
        if (studyCase.Groups is not null)
        {
            // R1-02: the files the study case names are side files (no network or device path, a size limit).
            groupsPath = GridSim.Core.Security.SideFile.Resolve(studyCase.Groups.Path, baseDir, "groups.path");
            byte[] groupBytes = GridSim.Core.Security.SideFile.ReadAllBytes(groupsPath, GridSim.Core.Security.SideFile.CaseMaxBytes, "groups.path");
            if (!string.Equals(PlanningFingerprints.Sha256(groupBytes), studyCase.Groups.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Groups document SHA256 mismatch. Resolved identity: " + PlanningFingerprints.Sha256(groupBytes));
            groupSet = ModelGroupsDocument.Parse(groupBytes);
            if (!string.Equals(groupSet.CaseBundleSha256, studyCase.Master.BundleSha256, StringComparison.OrdinalIgnoreCase))
                throw new StudyCaseException("The groups document is bound to case " + groupSet.CaseBundleSha256 +
                    ", not to the study case's master " + studyCase.Master.BundleSha256.ToLowerInvariant() + ".");
        }

        // 2. Resolve the master with the approved loader and check the complete input manifest.
        string casePath = GridSim.Core.Security.SideFile.Resolve(studyCase.Master.Path, baseDir, "master.case.path");
        if (!Directory.Exists(casePath) && !(File.Exists(casePath) && casePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("master.case.path must name a native JSON case directory or v2 case manifest: " + casePath);
        List<PlanningInputFile> inputs = PlanningStudyCommand.SeamInputs(casePath, root);
        string bundle = PlanningFingerprints.Bundle(inputs);
        if (!string.Equals(bundle, studyCase.Master.BundleSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Master case SHA256 mismatch. Resolved identity: " + bundle);
        GridModel model = Gated.TransmissionNative(casePath, root);
        if (!inputs.SequenceEqual(PlanningStudyCommand.SeamInputs(casePath, root)))
            throw new IOException("Master inputs changed during loading.");
        var master = new PlanningMaster(model, bundle, inputs, studyCase.Master.Interpretation);

        // 3. Bind groups to identities (unresolved and duplicate members are refused).
        BoundGroups? groups = groupSet is null ? null : BoundGroups.Bind(groupSet, model);

        // 4-6. Expand scenarios, hand the explicit operations to the RC3 expansion, validate each case.
        StudyCaseExpansionResult expansion = StudyCaseExpansion.Expand(master, studyCase, groups, PlanningStudyCommand.SeamCaseSha256);

        return new Prepared(studySha, studyCase, groupsPath, casePath, inputs, bundle, master, groups, expansion);
    }

    private static bool TryParseArguments(List<string> a, out string studyCase, out string outDir, out int parallel, out int? maxJobs,
        out JobRange? range, out int partition, out bool dryRun, out string verify, out int? perMille, out string? why)
    {
        studyCase = outDir = "";
        parallel = 1;
        maxJobs = null;
        range = null;
        partition = JobPartitions.DefaultJobsPerPartition;
        verify = "none";
        perMille = null;
        dryRun = false;
        why = null;
        // #279: every refusal names the flag and the reason (it was the bare usage line).
        if (a.Count < 2 || a[1].StartsWith('-')) { why = a.Count < 2 ? "the study-case file is required" : $"the first argument must be the study-case file, not {a[1]}"; return false; }
        studyCase = a[1];
        string? o = null;
        bool parallelSeen = false;   // #279 cli-c-017: 'parallel == 1' let '--parallel 1' be given again
        bool partitionSeen = false;
        bool verifySeen = false;
        for (int i = 2; i < a.Count; i += 2)
        {
            string flag = a[i];
            // Compute phase 0: --dry-run is the one flag without a value.
            if (flag == "--dry-run")
            {
                if (dryRun) { why = "--dry-run was given twice"; return false; }
                dryRun = true;
                i--;
                continue;
            }
            if (flag is not ("--out" or "--parallel" or "--max-jobs" or "--range" or "--partition" or "--verify" or "--sample-per-mille"))
            {
                why = flag.StartsWith('-')
                    ? $"{flag} is not an option of this verb (it takes --out, --parallel and --max-jobs). It also takes --range, --partition and --dry-run. It also takes --verify and --sample-per-mille"
                    : $"one study-case file only; '{flag}' is extra";
                return false;
            }
            if (i + 1 >= a.Count) { why = $"{flag} expected a value but none was given"; return false; }
            if (a[i + 1].StartsWith('-')) { why = $"{flag} expected a value but got '{a[i + 1]}'"; return false; }
            string value = a[i + 1];
            switch (flag)
            {
                case "--out":
                    if (o is not null) { why = "--out was given twice"; return false; }
                    o = value; break;
                case "--parallel":
                    if (parallelSeen) { why = "--parallel was given twice"; return false; }
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int p) || p is < 1 or > 64)
                    { why = $"--parallel expected a whole number from 1 to 64 but got '{value}'"; return false; }
                    parallel = p; parallelSeen = true; break;
                case "--range":
                    if (range is not null) { why = "--range was given twice"; return false; }
                    if (!JobRange.TryParse(value, out JobRange r))
                    { why = $"--range expected FIRST..LAST, two job numbers of 1 or more with FIRST not above LAST, but got '{value}'"; return false; }
                    range = r; break;
                case "--verify":
                    // Compute phase 4: the verification policy is part of the job contract this run records; it changes no result.
                    if (verifySeen) { why = "--verify was given twice"; return false; }
                    if (value is not ("none" or "sample-2pc" or "full")) { why = $"--verify expected none, sample-2pc or full but got '{value}'"; return false; }
                    verify = value; verifySeen = true; break;
                case "--sample-per-mille":
                    if (perMille is not null) { why = "--sample-per-mille was given twice"; return false; }
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int pm) || pm is < 1 or > 999)
                    { why = $"--sample-per-mille expected a whole number from 1 to 999 but got '{value}'"; return false; }
                    perMille = pm; break;
                case "--partition":
                    if (partitionSeen) { why = "--partition was given twice"; return false; }
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n is < 1 or > JobPartitions.MaxJobsPerPartition)
                    { why = $"--partition expected a whole number from 1 to {JobPartitions.MaxJobsPerPartition} but got '{value}'"; return false; }
                    partition = n; partitionSeen = true; break;
                default:
                    if (maxJobs is not null) { why = "--max-jobs was given twice"; return false; }
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int m))
                    { why = $"--max-jobs expected a whole number of 0 or more but got '{value}'"; return false; }
                    maxJobs = m; break;
            }
        }
        if (perMille is not null && verify != "sample-2pc") { why = "--sample-per-mille goes with --verify sample-2pc"; return false; }
        if (dryRun)
        {
            // A dry run expands the study case and prints its contract; it runs and writes nothing.
            string? runFlag = o is not null ? "--out" : parallelSeen ? "--parallel" : maxJobs is not null ? "--max-jobs" : range is not null ? "--range" : null;
            if (runFlag is not null) { why = $"--dry-run runs and writes nothing, so it does not take {runFlag}"; return false; }
            return true;
        }
        if (o is null) { why = "--out <dir> is required"; return false; }
        outDir = o;
        return true;
    }

    // ---- Compute phase 0: the batch record and the dry run (technical ch. 50) --------------------------------------

    /// <summary>The batch record (<c>gridsim-studycase-batch/1</c>): the job contract, the jobs this run covers with the
    /// SHA-256 of each result file, and the batch hash over them when every one completed. A job that did not complete
    /// has a null digest and the batch hash is null, so a partial run never reads as a whole one.</summary>
    /// <summary>One job's line of the batch record.</summary>
    internal sealed record BatchEntry(int Ordinal, string Id, string State, string? ResultSha256);

    /// <summary>The batch record (<c>gridsim-studycase-batch/1</c>): the job contract, the jobs this run covers with the
    /// SHA-256 of each result file, and the batch hash over them when every one completed. A job that did not complete
    /// has a null digest and the batch hash is null, so a partial run never reads as a whole one. <c>gridsim compute
    /// fetch</c> writes it with this same function, so a fetched batch is byte-identical to a standalone run's.</summary>
    internal static string BatchText(JobContract contract, int jobCount, JobRange covered, IReadOnlyList<BatchEntry> jobs)
    {
        bool complete = jobs.All(o => o.State == "COMPLETED" && o.ResultSha256 is not null);
        string? batchHash = complete
            ? BatchHash.Of(jobs.Select(o => new JobResultHash(o.Ordinal, o.ResultSha256!)))
            : null;
        return PlanningStudyCommand.SeamJson(new
        {
            schemaVersion = "gridsim-studycase-batch/1",
            contractId = contract.Id,
            contract = contract.ToJson(),
            jobCount,
            range = new { first = covered.First, last = covered.Last },
            complete,
            batchSha256 = batchHash,
            jobs = jobs.Select(o => new { ordinal = o.Ordinal, id = o.Id, state = o.State, resultSha256 = o.ResultSha256 })
        });
    }

    private static string DryRunText(string studySha, JobContract contract, int jobCount)
    {
        IReadOnlyList<JobRange> parts = JobPartitions.Cut(jobCount, contract.JobsPerPartition);
        var sb = new StringBuilder();
        sb.Append("study-case dry run: nothing was run or written\n");
        sb.Append("manifest   ").Append(studySha).Append('\n');
        sb.Append("contract   ").Append(contract.Id).Append("  (").Append(JobContract.Schema).Append(")\n");
        sb.Append("build      ").Append(contract.BuildVersion).Append("  (").Append(contract.BuildStatusText).Append(", .NET ")
          .Append(contract.DotnetMajor.ToString(CultureInfo.InvariantCulture)).Append(")\n");
        sb.Append("jobs       ").Append(jobCount.ToString(CultureInfo.InvariantCulture)).Append('\n');
        sb.Append("partitions ").Append(parts.Count.ToString(CultureInfo.InvariantCulture)).Append("  (")
          .Append(contract.JobsPerPartition.ToString(CultureInfo.InvariantCulture)).Append(" jobs each, the last holding the rest)\n");
        foreach (JobRange p in parts) sb.Append("  ").Append(p.ToString()).Append('\n');
        return sb.ToString();
    }

    // ---- Output folder ---------------------------------------------------------------------------------------------

    private static void PrepareOutput(string outDir)
    {
        if (File.Exists(outDir)) throw new IOException("--out names a file; give a folder for the study-case run.");
        if (Directory.Exists(outDir))
        {
            if (Directory.EnumerateFileSystemEntries(outDir).Any() && !File.Exists(Path.Combine(outDir, Marker)))
                throw new IOException("--out is a non-empty folder that is not a study-case run folder; use a new folder.");
        }
        else Directory.CreateDirectory(outDir);
        string marker = Path.Combine(outDir, Marker);
        if (!File.Exists(marker)) File.WriteAllText(marker, MarkerText, new UTF8Encoding(false));
        else if (File.ReadAllText(marker) != MarkerText)
            throw new IOException("--out holds a study-case run marker of another version.");
        foreach (string name in new[] { RunManifest, Summary, Evidence, Derivation, Batch })
        {
            string path = Path.Combine(outDir, name);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static string SummaryText(string studySha, StudyCaseExpansionResult expansion, StudyCaseModel studyCase,
        BoundGroups? groups, PlanningStudyCommand.SeamOutcome[] outcomes, string state,
        Func<PlanningStudyCommand.SeamOutcome, bool> passed, Func<PlanningStudyCommand.SeamOutcome, bool> verdict)
    {
        var sb = new StringBuilder();
        sb.Append("study-case ").Append(StudyCaseVersions.StudyCase).Append('\n');
        sb.Append("manifest  ").Append(studySha).Append('\n');
        sb.Append("master    ").Append(expansion.MasterSha256).Append("  (bundle ").Append(studyCase.Master.BundleSha256.ToLowerInvariant())
          .Append(", ").Append(studyCase.Master.Interpretation.Loader).Append(", dispatch ")
          .Append(studyCase.Master.Interpretation.Dispatch ? "true" : "false").Append(")\n");
        sb.Append("groups    ").Append(groups is null ? "none" : studyCase.Groups!.Sha256.ToLowerInvariant() + "  (" + groups.Groups.Count + " groups)").Append('\n');
        sb.Append("cases\n");
        foreach (StudyCaseCase c in expansion.Cases)
            sb.Append("  ").Append(c.Case.Snapshot.Id).Append("  ").Append(PlanningTime.Format(c.Case.Snapshot.Instant))
              .Append("  case ").Append(c.Case.CaseSha256[..16]).Append("  applied ").Append(c.Case.AppliedOperations)
              .Append(c.Case.Validation.Valid ? "" : "  INVALID").Append('\n');
        sb.Append("jobs\n");
        foreach (PlanningStudyCommand.SeamOutcome o in outcomes)
        {
            sb.Append("  ").Append(o.Job.Ordinal.ToString("D3", CultureInfo.InvariantCulture)).Append("  ").Append(o.Job.Id).Append("  ");
            sb.Append(o.State == "COMPLETED" ? $"{o.Status} ({o.Outcome})" : o.State);
            if (o.Reason is not null) sb.Append("  ").Append(o.Reason);
            sb.Append('\n');
        }
        sb.Append("run ").Append(state).Append(": ")
          .Append(outcomes.Count(o => o.State == "COMPLETED")).Append(" of ").Append(outcomes.Length).Append(" jobs completed, ")
          .Append(outcomes.Count(passed)).Append(" passed, ")
          .Append(outcomes.Count(o => verdict(o) && !passed(o))).Append(" not passed, ")
          .Append(outcomes.Count(o => o.Status is PlanningStudyModes.InvalidCase or PlanningStudyModes.Failed)).Append(" failed\n");
        return sb.ToString();
    }

    // ---- Strict parsing --------------------------------------------------------------------------------------------

    internal static StudyCaseModel Parse(byte[] bytes)
    {
        using JsonDocument document = StudyCaseJson.Parse(bytes, "The study case");
        JsonElement root = document.RootElement;
        StudyCaseJson.Obj(root, "study case",
            ["manifestVersion", "master", "groups", "instants", "variations", "variationOrder", "scenarios", "studies"],
            ["manifestVersion", "master", "instants", "studies"]);
        string version = StudyCaseJson.Str(root.GetProperty("manifestVersion"), "manifestVersion");
        if (version != StudyCaseVersions.StudyCase)
            throw new StudyCaseException($"manifestVersion must be \"{StudyCaseVersions.StudyCase}\", not \"{version}\".");

        JsonElement masterEl = root.GetProperty("master");
        StudyCaseJson.Obj(masterEl, "master", ["case", "interpretation"], ["case", "interpretation"]);
        JsonElement caseEl = masterEl.GetProperty("case");
        StudyCaseJson.Obj(caseEl, "master.case", ["path", "sha256"], ["path", "sha256"]);
        JsonElement interp = masterEl.GetProperty("interpretation");
        StudyCaseJson.Obj(interp, "master.interpretation", ["loader", "dispatch"], ["loader", "dispatch"]);
        string loader = StudyCaseJson.Str(interp.GetProperty("loader"), "master.interpretation.loader");
        if (loader != PlanningInterpretation.NativeJson)
            throw new StudyCaseException($"master.interpretation.loader must be \"{PlanningInterpretation.NativeJson}\" in this version.");
        if (StudyCaseJson.Bool(interp.GetProperty("dispatch"), "master.interpretation.dispatch"))
            throw new StudyCaseException("master.interpretation.dispatch must be false: loader merit-order balancing would change generation outside the declared operations.");
        var masterRef = new PlanningMasterReference(StudyCaseJson.Str(caseEl.GetProperty("path"), "master.case.path"),
            StudyCaseJson.Str(caseEl.GetProperty("sha256"), "master.case.sha256"), new PlanningInterpretation(loader, false));

        StudyCaseGroupsReference? groups = null;
        if (root.TryGetProperty("groups", out JsonElement groupsEl))
        {
            StudyCaseJson.Obj(groupsEl, "groups", ["path", "sha256"], ["path", "sha256"]);
            groups = new StudyCaseGroupsReference(StudyCaseJson.Str(groupsEl.GetProperty("path"), "groups.path"),
                StudyCaseJson.Str(groupsEl.GetProperty("sha256"), "groups.sha256"));
        }

        var instants = new List<StudyCaseInstant>();
        foreach ((JsonElement e, int i) in StudyCaseJson.Arr(root.GetProperty("instants"), "instants"))
        {
            string at = $"instants[{i}]";
            StudyCaseJson.Obj(e, at, ["id", "description", "instant"], ["id", "instant"]);
            if (e.TryGetProperty("description", out JsonElement d)) StudyCaseJson.Str(d, at + ".description");
            instants.Add(new StudyCaseInstant(StudyCaseJson.Id(e.GetProperty("id"), at + ".id"),
                PlanningTime.Parse(StudyCaseJson.Str(e.GetProperty("instant"), at + ".instant"), at + ".instant")));
        }

        var variations = new List<Variation>();
        if (root.TryGetProperty("variations", out JsonElement variationsEl))
            foreach ((JsonElement v, int vi) in StudyCaseJson.Arr(variationsEl, "variations"))
            {
                string at = $"variations[{vi}]";
                StudyCaseJson.Obj(v, at, ["id", "description", "expansionStage", "operations"], ["id", "operations"]);
                if (v.TryGetProperty("description", out JsonElement d)) StudyCaseJson.Str(d, at + ".description");
                string? stage = v.TryGetProperty("expansionStage", out JsonElement st) ? StudyCaseJson.Str(st, at + ".expansionStage") : null;
                var ops = new List<PlanningOperation>();
                foreach ((JsonElement o, int oi) in StudyCaseJson.Arr(v.GetProperty("operations"), at + ".operations"))
                    ops.Add(PlanningStudyCommand.SeamOperation(o, $"{at}.operations[{oi}]"));
                variations.Add(new Variation(StudyCaseJson.Id(v.GetProperty("id"), at + ".id"), null, stage, ops));
            }
        var order = new List<string>();
        if (root.TryGetProperty("variationOrder", out JsonElement orderEl))
            foreach ((JsonElement e, int i) in StudyCaseJson.Arr(orderEl, "variationOrder")) order.Add(StudyCaseJson.Id(e, $"variationOrder[{i}]"));

        var scenarios = new List<OperationScenario>();
        if (root.TryGetProperty("scenarios", out JsonElement scenariosEl))
            foreach ((JsonElement s, int si) in StudyCaseJson.Arr(scenariosEl, "scenarios"))
            {
                string at = $"scenarios[{si}]";
                StudyCaseJson.Obj(s, at, ["id", "description", "instants", "operations"], ["id", "operations"]);
                string? description = s.TryGetProperty("description", out JsonElement d) ? StudyCaseJson.Str(d, at + ".description") : null;
                List<string>? only = null;
                if (s.TryGetProperty("instants", out JsonElement onlyEl))
                {
                    only = [];
                    foreach ((JsonElement e, int i) in StudyCaseJson.Arr(onlyEl, at + ".instants")) only.Add(StudyCaseJson.Id(e, $"{at}.instants[{i}]"));
                }
                var ops = new List<ScenarioOperation>();
                foreach ((JsonElement o, int oi) in StudyCaseJson.Arr(s.GetProperty("operations"), at + ".operations"))
                {
                    string oa = $"{at}.operations[{oi}]";
                    StudyCaseJson.Obj(o, oa, ["id", "description", "group", "field", "action", "value"], ["id", "field", "action", "value"]);
                    if (o.TryGetProperty("description", out JsonElement od)) StudyCaseJson.Str(od, oa + ".description");
                    string fieldText = StudyCaseJson.Str(o.GetProperty("field"), oa + ".field");
                    if (!ScenarioExpander.TryParseQuantity(fieldText, out ScenarioQuantity quantity))
                        throw new StudyCaseException($"{oa}.field \"{fieldText}\" is not supported (load, generation, pdMw, qdMvar, pgMw, qgMvar, inService).");
                    string actionText = StudyCaseJson.Str(o.GetProperty("action"), oa + ".action");
                    ScenarioAction action = actionText switch
                    {
                        "scale" => ScenarioAction.Scale,
                        "set" => ScenarioAction.Set,
                        _ => throw new StudyCaseException($"{oa}.action must be scale or set, not \"{actionText}\".")
                    };
                    JsonElement ve = o.GetProperty("value");
                    PlanningValue value = ve.ValueKind switch
                    {
                        JsonValueKind.True => PlanningValue.Of(true),
                        JsonValueKind.False => PlanningValue.Of(false),
                        JsonValueKind.Number => PlanningValue.Of(StudyCaseJson.Num(ve, oa + ".value")),
                        _ => throw new StudyCaseException(oa + ".value must be a number or true/false.")
                    };
                    ops.Add(new ScenarioOperation(StudyCaseJson.Id(o.GetProperty("id"), oa + ".id"),
                        o.TryGetProperty("group", out JsonElement g) ? StudyCaseJson.Id(g, oa + ".group") : null, quantity, action, value));
                }
                scenarios.Add(new OperationScenario(StudyCaseJson.Id(s.GetProperty("id"), at + ".id"), description, ops, only));
            }

        var studies = new List<StudyCaseStudy>();
        foreach ((JsonElement s, int si) in StudyCaseJson.Arr(root.GetProperty("studies"), "studies"))
        {
            string at = $"studies[{si}]";
            StudyCaseJson.Obj(s, at, ["id", "description", "scenario", "mode", "parameters"], ["id", "mode", "parameters"]);
            string? scenario = s.TryGetProperty("scenario", out JsonElement sc) ? StudyCaseJson.Id(sc, at + ".scenario") : null;
            string mode = StudyCaseJson.Str(s.GetProperty("mode"), at + ".mode");
            if (mode == GroupSummaryStudy.ModeName)
            {
                if (s.TryGetProperty("description", out JsonElement sd)) StudyCaseJson.Str(sd, at + ".description");
                JsonElement p = s.GetProperty("parameters");
                StudyCaseJson.Obj(p, at + ".parameters", ["groups", "solve"], []);
                List<string>? ids = null;
                if (p.TryGetProperty("groups", out JsonElement gl))
                {
                    ids = [];
                    foreach ((JsonElement e, int i) in StudyCaseJson.Arr(gl, at + ".parameters.groups")) ids.Add(StudyCaseJson.Id(e, $"{at}.parameters.groups[{i}]"));
                }
                bool solve = p.TryGetProperty("solve", out JsonElement sv) && StudyCaseJson.Bool(sv, at + ".parameters.solve");
                studies.Add(new StudyCaseStudy(scenario, new GroupSummaryStudy(StudyCaseJson.Id(s.GetProperty("id"), at + ".id"), ids, solve)));
                continue;
            }
            // An RC3 mode: the planning-study parser, handed the study without the study-case-only member.
            JsonNode node = JsonNode.Parse(s.GetRawText())!;
            node.AsObject().Remove("scenario");
            using JsonDocument rc3 = JsonDocument.Parse(node.ToJsonString());
            studies.Add(new StudyCaseStudy(scenario, PlanningStudyCommand.SeamStudy(rc3.RootElement, at)));
        }
        return new StudyCaseModel(masterRef, groups, instants, new VariationSet(variations, order), scenarios, studies);
    }
}
