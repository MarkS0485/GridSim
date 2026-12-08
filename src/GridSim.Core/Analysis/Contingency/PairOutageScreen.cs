using System.Diagnostics;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;

namespace GridSim.Core.Analysis.Contingency;

/// <summary>Which double-outage screen a <see cref="PairScreenProblem"/> describes.</summary>
public enum PairScreenMode
{
    /// <summary>Simultaneous loss of two branches. Unordered pairs (i &lt; j over the candidate list).</summary>
    NMinus2,

    /// <summary>Loss of one branch, the first-state flows (corrective action applied by the caller), then a second branch.
    /// Ordered pairs (i != j).</summary>
    NMinus1Minus1,
}

/// <summary>The verdict for one pair. Byte-sized so a device writes it directly.</summary>
public enum PairStatus : byte
{
    /// <summary>Every monitored branch is within its post-fault rating (with the round-off guard).</summary>
    Secure = 0,

    /// <summary>At least one monitored branch is over its rating, or within the round-off guard of it. Needs AC verification.</summary>
    Flagged = 1,

    /// <summary>The two outages together island the DC network although neither does alone (|1 - L[k,m] L[m,k]| below the
    /// islanding tolerance): no LODF answer. Needs AC treatment.</summary>
    Islanded = 2,

    /// <summary>Not a pair of this mode (the diagonal, and j &lt;= i for N-2). Never reported.</summary>
    NotApplicable = 3,

    /// <summary>One member's single outage already islands the network (a radial branch): the N-1 screen reports it, so the
    /// pair is counted, not listed. On a case with many radial branches these are most of the pairs.</summary>
    MemberIslands = 4,
}

/// <summary>
/// The immutable input of one pair screen: everything a device needs, flattened into plain arrays so one upload serves
/// every chunk (the device-frame pattern). Built from a solved model by <see cref="Build"/>.
/// <para>
/// <b>Layout.</b> <see cref="Lodf"/> holds one LODF column per candidate, row-major by candidate:
/// <c>Lodf[i * B + l] = L[l, Candidates[i]]</c> (the flow change on branch l per MW of pre-outage flow on candidate i). So
/// <c>L[k, m]</c> for two candidates is <c>Lodf[j * B + Candidates[i]]</c>. <see cref="Limit"/> is the post-fault rating
/// (MW, DC), +infinity for a branch that is not monitored (out of service, or no RateA).
/// </para>
/// </summary>
public sealed class PairScreenProblem
{
    /// <summary>Which screen this is.</summary>
    public required PairScreenMode Mode { get; init; }

    /// <summary>The post-fault rating the limits were taken from.</summary>
    public PostFaultRating Rating { get; init; } = PostFaultRating.RateA;

    /// <summary>
    /// The N-1-1 first state with the operator's corrective action, as the AC N-1-1 screen forms it
    /// (<see cref="ContingencyAnalysis.ScreenNMinus1Minus1Report"/>, default action): remove the first branch, plan the
    /// minimum-MW redispatch of the post-outage network (<see cref="ContingencyAnalysis.PlanCorrectiveRedispatch(GridModel)"/>,
    /// DC, a no-op when nothing is over its limit), carry that dispatch back onto the full topology, and return the DC flows
    /// of that corrected network with the first branch out (model branch order; the outaged entry is zero). Pure and
    /// deterministic, so <see cref="Build"/> may call it from several threads.
    /// </summary>
    public static Func<int, double[]> CorrectiveFirstState(GridModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return k =>
        {
            GridModel postFirst = OutageModels.Without(model, k);
            GridModel redispatched = ContingencyAnalysis.PlanCorrectiveRedispatch(postFirst).Model;
            GridModel corrected = Dispatch.Dispatcher.Clone(model, generators: redispatched.Generators);
            var br = corrected.Branches.ToList();
            br[k] = br[k] with { InService = false };
            GridModel withKOut = corrected.CopyWith(branches: br);
            DistributionFactors df = DistributionFactors.Build(withKOut);
            var injection = new Dictionary<int, double>();
            foreach (Generator g in withKOut.Generators) if (g.InService) injection[g.Bus] = injection.GetValueOrDefault(g.Bus) + g.Pg;
            foreach (Bus bus in withKOut.Buses) injection[bus.Id] = injection.GetValueOrDefault(bus.Id) - bus.Pd;
            double[] flows = df.DcFlows(injection, withKOut.BaseMva);
            flows[k] = 0.0;
            return flows;
        };
    }

    /// <summary>B: the number of branches (model order, out-of-service ones included).</summary>
    public required int BranchCount { get; init; }

    /// <summary>The K candidate outage branches (model indices).</summary>
    public required int[] Candidates { get; init; }

    /// <summary>K x B LODF columns (see the type remarks). A candidate whose single outage islands has an all-NaN column.</summary>
    public required double[] Lodf { get; init; }

    /// <summary>1 where the candidate's own single outage islands the DC network (its column is NaN), else 0.</summary>
    public required byte[] CandidateIslands { get; init; }

    /// <summary>The intact DC flows, MW, model branch order (length B).</summary>
    public required double[] BaseFlow { get; init; }

    /// <summary>N-1-1 only: K x B first-state flows (after candidate i's outage and the corrective action), MW. Null for N-2.</summary>
    public double[]? FirstFlow { get; init; }

    /// <summary>Post-fault rating per branch, MW (+infinity = not monitored).</summary>
    public required double[] Limit { get; init; }

    /// <summary>K, the candidate count.</summary>
    public int CandidateCount => Candidates.Length;

    /// <summary>How many pairs this mode screens: K(K-1)/2 for N-2, K(K-1) for N-1-1.</summary>
    public long PairCount => Mode == PairScreenMode.NMinus2
        ? (long)CandidateCount * (CandidateCount - 1) / 2
        : (long)CandidateCount * (CandidateCount - 1);

    /// <summary>
    /// Build the screen input for <paramref name="model"/>. The base flows are the DC flows of in-service generation minus
    /// demand (as <see cref="DcContingencyScreen"/>). <paramref name="candidates"/> null means every in-service branch.
    /// For N-1-1, <paramref name="firstState"/> gives the first-state flows of candidate branch k (length B, entry k zero);
    /// null means no corrective action (the flows after the single outage), which makes N-1-1 mathematically equal to N-2
    /// and is a consistency check, not a study; <see cref="CorrectiveFirstState"/> is the study. When given, it is called
    /// for every candidate in parallel, so it must be thread-safe (pure).
    /// </summary>
    public static PairScreenProblem Build(
        GridModel model, PairScreenMode mode, PostFaultRating rating = PostFaultRating.RateA,
        IReadOnlyList<int>? candidates = null, Func<int, double[]>? firstState = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        // GPT #915: an undefined mode built no first-state flows and was then evaluated as N-1-1.
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown pair screen mode.");
        int[] set = OutageModels.Resolve(model, candidates);
        if (set.Length < 2) throw new ArgumentException("A pair screen needs at least two candidate branches.", nameof(candidates));
        int b = model.Branches.Count;
        long cells = (long)set.Length * b;
        if (cells > int.MaxValue) throw new ArgumentException($"{set.Length} candidates x {b} branches is too large for one problem.", nameof(candidates));

        DistributionFactors df = DistributionFactors.Build(model);
        var injection = new Dictionary<int, double>();
        foreach (Generator g in model.Generators) if (g.InService) injection[g.Bus] = injection.GetValueOrDefault(g.Bus) + g.Pg;
        foreach (Bus bus in model.Buses) injection[bus.Id] = injection.GetValueOrDefault(bus.Id) - bus.Pd;
        double[] flow = df.DcFlows(injection, model.BaseMva);

        var limit = new double[b];
        for (int l = 0; l < b; l++)
        {
            Branch br = model.Branches[l];
            limit[l] = br.InService && br.RateAMva > 0 ? DcScopf.PostRating(br, rating) : double.PositiveInfinity;
        }

        var lodf = new double[cells];
        var islands = new byte[set.Length];
        for (int i = 0; i < set.Length; i++)
        {
            double[] col = df.LodfColumn(set[i]);
            if (double.IsNaN(col[set[i]]) || df.OutageIslands(set[i])) islands[i] = 1;
            Array.Copy(col, 0, lodf, (long)i * b, b);
        }

        double[]? first = null;
        if (mode == PairScreenMode.NMinus1Minus1)
        {
            first = new double[cells];
            double[] firstArr = first;
            // The first states are independent (each writes its own row), so they run in parallel: this is where the CPU
            // generates the bulk work (one redispatch LP and one DC solve per first outage for the corrective study).
            Parallel.For(0, set.Length, i =>
            {
                int k = set[i];
                long o = (long)i * b;
                if (islands[i] != 0) return;   // every pair of an islanding first outage is MemberIslands; no state needed
                if (firstState is not null)
                {
                    double[] g = firstState(k);
                    if (g.Length != b) throw new InvalidOperationException($"firstState({k}) returned {g.Length} flows; the model has {b} branches.");
                    Array.Copy(g, 0, firstArr, o, b);
                }
                else
                {
                    for (int l = 0; l < b; l++) firstArr[o + l] = l == k ? 0.0 : flow[l] + lodf[o + l] * flow[k];
                }
                firstArr[o + k] = 0.0;
            });
        }

        return new PairScreenProblem
        {
            Rating = rating,
            Mode = mode, BranchCount = b, Candidates = set, Lodf = lodf, CandidateIslands = islands,
            BaseFlow = flow, FirstFlow = first, Limit = limit,
        };
    }
}

/// <summary>
/// The per-pair output of one chunk: rows <see cref="RowStart"/> .. +<see cref="RowCount"/> of the K x K pair grid, row-major
/// (<c>index = (i - RowStart) * K + j</c>). Plain arrays so a device copies straight into them.
/// </summary>
public sealed class PairScreenChunk
{
    /// <summary>Make the buffers for up to <paramref name="maxRows"/> rows of a K-candidate grid.</summary>
    public PairScreenChunk(int maxRows, int candidateCount)
    {
        long n = (long)maxRows * candidateCount;
        if (maxRows < 1 || candidateCount < 1 || n > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(maxRows));
        MaxRows = maxRows;
        CandidateCount = candidateCount;
        Status = new byte[n];
        Violations = new int[n];
        WorstBranch = new int[n];
        WorstLoadingPct = new double[n];
    }

    /// <summary>
    /// experiment/accel-tier: a chunk over caller-owned arrays (each at least <c>maxRows * candidateCount</c> long), so a
    /// device backend can hand back its pinned host buffers directly instead of copying them into fresh ones.
    /// </summary>
    public PairScreenChunk(int maxRows, int candidateCount, byte[] status, int[] violations, int[] worstBranch, double[] worstLoadingPct)
    {
        long n = (long)maxRows * candidateCount;
        if (maxRows < 1 || candidateCount < 1 || n > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(maxRows));
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(violations);
        ArgumentNullException.ThrowIfNull(worstBranch);
        ArgumentNullException.ThrowIfNull(worstLoadingPct);
        if (status.Length < n || violations.Length < n || worstBranch.Length < n || worstLoadingPct.Length < n)
            throw new ArgumentException("Every buffer must hold maxRows x candidateCount entries.");
        MaxRows = maxRows;
        CandidateCount = candidateCount;
        Status = status;
        Violations = violations;
        WorstBranch = worstBranch;
        WorstLoadingPct = worstLoadingPct;
    }

    /// <summary>Capacity in rows.</summary>
    public int MaxRows { get; }

    /// <summary>K.</summary>
    public int CandidateCount { get; }

    /// <summary>First row of the current contents.</summary>
    public int RowStart { get; set; }

    /// <summary>Rows in the current contents.</summary>
    public int RowCount { get; set; }

    /// <summary><see cref="PairStatus"/> per pair.</summary>
    public byte[] Status { get; }

    /// <summary>Monitored branches over (or within the guard of) their rating.</summary>
    public int[] Violations { get; }

    /// <summary>The most heavily loaded monitored branch (lowest index on a tie), -1 if none.</summary>
    public int[] WorstBranch { get; }

    /// <summary>Its loading, percent of the post-fault rating.</summary>
    public double[] WorstLoadingPct { get; }
}

/// <summary>
/// Where the pair-screen arithmetic runs. The CPU reference (<see cref="CpuPairScreenBackend"/>) is canonical; a device
/// backend (GridSim.Gpu) must agree with it within the machine-epsilon bound of <see cref="PairScreenMath"/>. A backend is
/// bound to one problem (uploaded once, the device frame) and then runs any number of chunks against it.
/// </summary>
public interface IPairScreenBackend : IDisposable
{
    /// <summary>Short name for reports ("cpu", "cuda", ...).</summary>
    string Name { get; }

    /// <summary>Upload <paramref name="problem"/> (replaces any earlier one).</summary>
    void Bind(PairScreenProblem problem);

    /// <summary>Screen rows <paramref name="rowStart"/> .. +<paramref name="rowCount"/> into <paramref name="output"/>.</summary>
    void RunChunk(int rowStart, int rowCount, PairScreenChunk output);
}

/// <summary>
/// experiment/accel-tier: a backend that keeps several chunks in flight (plan: pinned staging and overlap). The driver loop
/// submits chunk n+1 into one slot, then completes and compacts chunk n from another, so the device computes while the host
/// compacts. Chunks are completed in submission order, so the findings come out in the same order as the one-chunk loop.
/// </summary>
public interface IPipelinedPairScreenBackend : IPairScreenBackend
{
    /// <summary>How many chunks may be in flight (2 = double buffering). At least 1.</summary>
    int Depth { get; }

    /// <summary>Queue rows <paramref name="rowStart"/> .. +<paramref name="rowCount"/> into slot <paramref name="slot"/>
    /// (0 .. <see cref="Depth"/> - 1), sized for chunks of up to <paramref name="maxRows"/> rows. Returns without waiting.
    /// The slot must have been completed (or never used) since its last submit.</summary>
    void Submit(int slot, int rowStart, int rowCount, int maxRows);

    /// <summary>Wait for slot <paramref name="slot"/> and return its chunk. The chunk's buffers belong to the backend and stay
    /// valid until the slot is submitted again.</summary>
    PairScreenChunk Complete(int slot);
}

/// <summary>
/// The pair-screen arithmetic and its round-off bound, shared by every backend (a device kernel mirrors it line for line).
/// <para>
/// <b>N-2.</b> Candidates k, m with pre-outage flows f. Writing <c>L</c> for the LODF matrix, the flows the two outages
/// transfer solve <c>x_k - L[k,m] x_m = f_k</c>, <c>x_m - L[m,k] x_k = f_m</c>, so with <c>d = 1 - L[k,m] L[m,k]</c>:
/// <c>x_k = (f_k + L[k,m] f_m) / d</c>, <c>x_m = (f_m + L[m,k] f_k) / d</c>, and every other branch carries
/// <c>post_l = f_l + L[l,k] x_k + L[l,m] x_m</c> (the outaged pair's own entries come out exactly zero in exact
/// arithmetic). <c>|d|</c> below <see cref="DistributionFactors.IslandingSensitivityTolerance"/> means the pair islands.
/// </para>
/// <para>
/// <b>N-1-1.</b> First-state flows g (after k and the corrective action). The LODF of the network without k is
/// <c>L'[l,m] = (L[l,m] + L[l,k] L[k,m]) / d</c>, and <c>post_l = g_l + L'[l,m] g_m</c>. With no corrective action
/// (<c>g = f + L[:,k] f_k</c>) this equals the N-2 formula exactly in real arithmetic.
/// </para>
/// <para>
/// <b>Round-off bound (machine epsilon, not bit identity).</b> With unit round-off <c>u = 2^-53</c>, every product, sum and
/// quotient above carries relative error at most u, and at most <see cref="OpCount"/> of them stand between the inputs and
/// <c>post_l</c>. Standard forward analysis (Higham, Accuracy and Stability, ch. 3: |fl(sum) - sum| &lt;= gamma_n * sum of
/// |terms|, gamma_n = n u / (1 - n u)) bounds the error of <c>post_l</c> by <c>gamma_n * S_l * A</c>, where <c>S_l</c> is
/// the same expression with every term replaced by its absolute value (<see cref="Magnitude"/>), and
/// <c>A = 1 + |L[k,m] L[m,k]| / |d|</c> is the amplification of the error in d through the division (the cancellation in
/// <c>1 - L[k,m] L[m,k]</c>). FMA contraction on a device only removes roundings, so the bound covers it. Two
/// implementations therefore differ by at most twice the bound; an exact violation is flagged by every backend because
/// each compares <c>|post| + bound</c> against the limit.
/// </para>
/// </summary>
public static class PairScreenMath
{
    /// <summary>Unit round-off of IEEE binary64.</summary>
    public const double UnitRoundoff = 1.1102230246251565e-16; // 2^-53

    /// <summary>Upper bound on the floating-point operations between the inputs and one post-outage flow (d: 2, x: 3, post: 4,
    /// N-1-1 L': 4, post: 2), rounded up to leave margin.</summary>
    public const int OpCount = 16;

    /// <summary>gamma_n for <see cref="OpCount"/>: n u / (1 - n u).</summary>
    public static readonly double Gamma = OpCount * UnitRoundoff / (1.0 - OpCount * UnitRoundoff);

    /// <summary>Relative tolerance on a limit, as <see cref="DcContingencyScreen.LimitTolerance"/> (a flow at its rating to
    /// rounding is not a violation).</summary>
    public const double LimitTolerance = DcContingencyScreen.LimitTolerance;

    /// <summary>The magnitude sum S of an N-2 post flow (see the type remarks).</summary>
    public static double Magnitude(double fl, double lk, double xkAbs, double lm, double xmAbs)
        => Math.Abs(fl) + Math.Abs(lk) * xkAbs + Math.Abs(lm) * xmAbs;

    /// <summary>Evaluate one pair (i, j) of <paramref name="p"/> into slot <paramref name="slot"/> of <paramref name="o"/>.
    /// The canonical CPU implementation; a device kernel mirrors it.</summary>
    public static void EvaluatePair(PairScreenProblem p, int i, int j, PairScreenChunk o, int slot)
    {
        bool applicable = i != j && (p.Mode == PairScreenMode.NMinus1Minus1 || j > i);
        o.Violations[slot] = 0;
        o.WorstBranch[slot] = -1;
        o.WorstLoadingPct[slot] = 0.0;
        if (!applicable) { o.Status[slot] = (byte)PairStatus.NotApplicable; return; }

        int b = p.BranchCount;
        int k = p.Candidates[i], m = p.Candidates[j];
        long ci = (long)i * b, cj = (long)j * b;
        double lkm = p.Lodf[cj + k];   // L[k, m]
        double lmk = p.Lodf[ci + m];   // L[m, k]
        double d = 1.0 - lkm * lmk;
        if (p.CandidateIslands[i] != 0 || p.CandidateIslands[j] != 0)
        {
            o.Status[slot] = (byte)PairStatus.MemberIslands;
            return;
        }
        if (!(Math.Abs(d) >= DistributionFactors.IslandingSensitivityTolerance))
        {
            o.Status[slot] = (byte)PairStatus.Islanded;
            return;
        }
        double ad = Math.Abs(d);
        double amp = 1.0 + Math.Abs(lkm * lmk) / ad;

        int count = 0, worst = -1;
        double worstLoading = 0.0;
        double[] lodf = p.Lodf, lim = p.Limit;
        if (p.Mode == PairScreenMode.NMinus2)
        {
            double[] f = p.BaseFlow;
            double fk = f[k], fm = f[m];
            double xk = (fk + lkm * fm) / d;
            double xm = (fm + lmk * fk) / d;
            double xkAbs = (Math.Abs(fk) + Math.Abs(lkm) * Math.Abs(fm)) / ad;
            double xmAbs = (Math.Abs(fm) + Math.Abs(lmk) * Math.Abs(fk)) / ad;
            for (int l = 0; l < b; l++)
            {
                double limit = lim[l];
                if (l == k || l == m || !double.IsFinite(limit)) continue;
                double lk = lodf[ci + l], lm = lodf[cj + l];
                double post = f[l] + lk * xk + lm * xm;
                double bound = Gamma * Magnitude(f[l], lk, xkAbs, lm, xmAbs) * amp;
                Judge(post, bound, limit, l, ref count, ref worst, ref worstLoading);
            }
        }
        else
        {
            double[] g = p.FirstFlow!;
            double gm = g[ci + m];
            double gmAbs = Math.Abs(gm);
            for (int l = 0; l < b; l++)
            {
                double limit = lim[l];
                if (l == k || l == m || !double.IsFinite(limit)) continue;
                double lk = lodf[ci + l], lm = lodf[cj + l];
                double lPrime = (lm + lk * lkm) / d;
                double post = g[ci + l] + lPrime * gm;
                double bound = Gamma * (Math.Abs(g[ci + l]) + (Math.Abs(lm) + Math.Abs(lk) * Math.Abs(lkm)) / ad * gmAbs) * amp;
                Judge(post, bound, limit, l, ref count, ref worst, ref worstLoading);
            }
        }
        o.Status[slot] = (byte)(count > 0 ? PairStatus.Flagged : PairStatus.Secure);
        o.Violations[slot] = count;
        o.WorstBranch[slot] = worst;
        o.WorstLoadingPct[slot] = worstLoading;
    }

    private static void Judge(double post, double bound, double limit, int l, ref int count, ref int worst, ref double worstLoading)
    {
        double a = Math.Abs(post);
        double loading = a / limit * 100.0;
        if (worst < 0 || loading > worstLoading) { worst = l; worstLoading = loading; }
        if (a + bound > limit * (1.0 + LimitTolerance)) count++;
    }
}

/// <summary>The canonical CPU backend: <see cref="PairScreenMath.EvaluatePair"/> over the chunk, rows in parallel (pairs are
/// independent, so the result does not depend on the thread count).</summary>
public sealed class CpuPairScreenBackend : IPairScreenBackend, GridSim.Core.Abstractions.IPrecisionTiered
{
    /// <summary>Tier A: the canonical FP64 screen.</summary>
    public GridSim.Core.Abstractions.PrecisionTier Tier => GridSim.Core.Abstractions.PrecisionTier.A;

    private readonly int _maxDegreeOfParallelism;
    private PairScreenProblem? _p;

    /// <param name="maxDegreeOfParallelism">-1 = the runtime default.</param>
    public CpuPairScreenBackend(int maxDegreeOfParallelism = -1) => _maxDegreeOfParallelism = maxDegreeOfParallelism;

    /// <inheritdoc/>
    public string Name => "cpu";

    /// <inheritdoc/>
    public void Bind(PairScreenProblem problem) => _p = problem ?? throw new ArgumentNullException(nameof(problem));

    /// <inheritdoc/>
    public void RunChunk(int rowStart, int rowCount, PairScreenChunk output)
    {
        PairScreenProblem p = _p ?? throw new InvalidOperationException("Bind a problem first.");
        int kc = p.CandidateCount;
        Parallel.For(0, rowCount, new ParallelOptions { MaxDegreeOfParallelism = _maxDegreeOfParallelism }, r =>
        {
            int i = rowStart + r;
            for (int j = 0; j < kc; j++) PairScreenMath.EvaluatePair(p, i, j, output, r * kc + j);
        });
        output.RowStart = rowStart;
        output.RowCount = rowCount;
    }

    /// <inheritdoc/>
    public void Dispose() => _p = null;
}

/// <summary>One pair that needs AC follow-up.</summary>
/// <param name="First">Candidate index i.</param>
/// <param name="Second">Candidate index j.</param>
/// <param name="FirstBranch">Model branch of i.</param>
/// <param name="SecondBranch">Model branch of j.</param>
/// <param name="Status">Flagged or Islanded.</param>
/// <param name="Violations">Monitored branches over (or within the guard of) their rating.</param>
/// <param name="WorstBranch">The most loaded monitored branch, -1 if none.</param>
/// <param name="WorstLoadingPct">Its loading, percent.</param>
public sealed record PairFinding(int First, int Second, int FirstBranch, int SecondBranch, PairStatus Status, int Violations, int WorstBranch, double WorstLoadingPct);

/// <summary>A pair screen's outcome: the pairs that need AC follow-up (row-major pair order), and the counts.
/// <see cref="PairsScreened"/> = Secure + Flagged + Islanded + MemberIslanded.</summary>
public sealed record PairScreenResult(
    PairScreenMode Mode, string Backend, int Candidates, long PairsScreened, long Secure, long Flagged, long Islanded,
    long MemberIslanded, IReadOnlyList<PairFinding> Findings, double ElapsedMs, bool Cancelled)
{
    /// <summary>The precision tier of the backend that screened (<see cref="GridSim.Core.Abstractions.PrecisionTiers.Of"/>): A for the
    /// canonical CPU backend. Not part of any serialised output.</summary>
    public GridSim.Core.Abstractions.PrecisionTier Tier { get; init; } = GridSim.Core.Abstractions.PrecisionTier.A;
}

/// <summary>
/// Runs a pair screen chunk by chunk on a backend. Chunks are the cancellation and yield points (the accelerator tier is
/// low priority: it must stop cleanly between chunks). Only flagged and islanded pairs are kept; secure pairs and pairs with a radial member are counted.
/// </summary>
public static class PairOutageScreen
{
    /// <summary>Default rows per chunk: 64 rows of a 5,900-candidate grid is about 380,000 pairs per dispatch.</summary>
    public const int DefaultChunkRows = 64;

    /// <summary>Screen every pair of <paramref name="problem"/> on <paramref name="backend"/> (CPU when null).</summary>
    public static PairScreenResult Run(PairScreenProblem problem, IPairScreenBackend? backend = null, int chunkRows = DefaultChunkRows, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(problem);
        if (chunkRows < 1) throw new ArgumentOutOfRangeException(nameof(chunkRows));
        // GPT #915: a directly built problem with an undefined mode, or an N-1-1 problem without its first-state flows.
        if (!Enum.IsDefined(problem.Mode)) throw new ArgumentOutOfRangeException(nameof(problem), problem.Mode, "Unknown pair screen mode.");
        if (problem.Mode == PairScreenMode.NMinus1Minus1 && problem.FirstFlow is null)
            throw new ArgumentException("An N-1-1 pair screen problem needs its first-state flows (FirstFlow).", nameof(problem));
        using var owned = backend is null ? new CpuPairScreenBackend() : null;
        IPairScreenBackend be = backend ?? owned!;
        var sw = Stopwatch.StartNew();
        be.Bind(problem);
        int kc = problem.CandidateCount;
        int rows = Math.Min(chunkRows, kc);
        var findings = new List<PairFinding>();
        long screened = 0, secure = 0, flagged = 0, islanded = 0, memberIslanded = 0;
        bool cancelled = false;

        void Compact(PairScreenChunk chunk)
        {
            int start = chunk.RowStart, n = chunk.RowCount;
            for (int r = 0; r < n; r++)
            for (int j = 0; j < kc; j++)
            {
                int s = r * kc + j;
                var st = (PairStatus)chunk.Status[s];
                if (st == PairStatus.NotApplicable) continue;
                screened++;
                if (st == PairStatus.Secure) { secure++; continue; }
                if (st == PairStatus.MemberIslands) { memberIslanded++; continue; }
                if (st == PairStatus.Flagged) flagged++; else islanded++;
                int i = start + r;
                findings.Add(new PairFinding(i, j, problem.Candidates[i], problem.Candidates[j], st,
                    chunk.Violations[s], chunk.WorstBranch[s], chunk.WorstLoadingPct[s]));
            }
        }

        if (be is IPipelinedPairScreenBackend pb && pb.Depth >= 2)
        {
            // experiment/accel-tier: keep Depth chunks in flight; complete them in submission order (same findings order as
            // the loop below). On cancellation, nothing new is submitted, but the slots already in flight are still completed
            // so no device copy is left writing into buffers the backend may free.
            var inFlight = new Queue<int>(pb.Depth);
            int next = 0;
            for (int slot = 0; slot < pb.Depth && next < kc; slot++)
            {
                if (ct.IsCancellationRequested) { cancelled = true; break; }
                pb.Submit(slot, next, Math.Min(rows, kc - next), rows);
                inFlight.Enqueue(slot);
                next += rows;
            }
            while (inFlight.Count > 0)
            {
                int slot = inFlight.Dequeue();
                PairScreenChunk done = pb.Complete(slot);
                if (!cancelled) Compact(done);
                if (next < kc && !cancelled)
                {
                    if (ct.IsCancellationRequested) { cancelled = true; continue; }
                    pb.Submit(slot, next, Math.Min(rows, kc - next), rows);
                    inFlight.Enqueue(slot);
                    next += rows;
                }
            }
        }
        else
        {
            var chunk = new PairScreenChunk(rows, kc);
            for (int start = 0; start < kc; start += rows)
            {
                if (ct.IsCancellationRequested) { cancelled = true; break; }
                be.RunChunk(start, Math.Min(rows, kc - start), chunk);
                Compact(chunk);
            }
        }
        sw.Stop();
        return new PairScreenResult(problem.Mode, be.Name, kc, screened, secure, flagged, islanded, memberIslanded, findings, sw.Elapsed.TotalMilliseconds, cancelled)
        {
            Tier = GridSim.Core.Abstractions.PrecisionTiers.Of(be),
        };
    }
}
