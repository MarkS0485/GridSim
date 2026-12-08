using System.Text.Json;
using System.Text.Json.Nodes;

namespace GridSim.Core.Compute;

// The wire types of the compute service (technical ch. 50, phase 1). The server (GridSim.Compute.Server), the compute
// client (GridSim.Compute.Client) and the CLI verbs (gridsim compute ...) all use these, so the three can never disagree
// about a field. JSON, camelCase member names (ComputeProtocol.Json).

/// <summary>One file of a job's input package: its path relative to the study case's folder and the SHA-256 of its bytes.</summary>
public sealed record PackageFile(string Path, string Sha256);

/// <summary>A file sent with a submission: <see cref="PackageFile"/> and its bytes, base64.</summary>
public sealed record SubmitFile(string Path, string Sha256, string ContentBase64);

/// <summary><c>POST /compute/v1/jobs</c>: a study-case job. The submitter has already expanded and checked the study
/// case (as <c>study-case --dry-run</c> does), so it states the contract and the job count.</summary>
public sealed record SubmitRequest(string Name, JsonObject Contract, string ContractId, int JobCount, string StudyCasePath,
    List<SubmitFile> Files, string? Retention = null, string? Priority = null);

/// <summary>The answer to a submission.</summary>
public sealed record SubmitResponse(string JobId, string ContractId, int JobCount, int Partitions);

/// <summary><c>GET /compute/v1/jobs/{id}</c>: where a job stands. <see cref="State"/> is <c>queued</c>, <c>running</c>,
/// <c>completed</c>, <c>failed</c> or <c>cancelled</c>.</summary>
public sealed record JobStatus(string JobId, string Name, string State, string ContractId, int JobCount, int Partitions,
    int PartitionsDone, int PartitionsLeased, int PartitionsFailed, int JobsDone, int Divergent, string? BatchSha256, string? Reason,
    string Verification = "none", int Sampled = 0, int Verified = 0, int Verifying = 0, int Unresolved = 0, string Retention = "exploratory",
    string Priority = "normal", string? ReplayOf = null);

/// <summary>One job's accepted result: where it goes in a run folder and the SHA-256 of its bytes.</summary>
public sealed record JobResult(int Ordinal, string Id, string State, string ResultPath, string ResultSha256);

/// <summary><c>GET /compute/v1/jobs/{id}/results</c>: everything needed to write the run folder of a completed job.</summary>
public sealed record JobResults(string JobId, JsonObject Contract, string ContractId, int JobCount, string BatchSha256,
    List<JobResult> Jobs);

/// <summary><c>POST /client/v1/claim</c>: a compute client asks for work it can run.</summary>
public sealed record ClaimRequest(string Client, string BuildVersion, int DotnetMajor);

/// <summary>A lease: one partition of one job, for one attempt, until it expires unless renewed.</summary>
public sealed record Lease(string LeaseId, string JobId, int Attempt, int First, int Last, string ContractId, int JobsPerPartition,
    string StudyCasePath, List<PackageFile> Files, int LeaseSeconds, string Verification = "none", int? SamplePerMille = null);

/// <summary>The answer to a lease heartbeat: <c>ok</c>, <c>cancel</c> (the job was cancelled) or <c>expired</c>.</summary>
public sealed record HeartbeatReply(string State);

/// <summary>One job's result as a client returns it.</summary>
public sealed record UploadedResult(int Ordinal, string Id, string State, string ResultPath, string ResultSha256, string ContentBase64);

/// <summary><c>POST /client/v1/leases/{lease}/results</c>: every job of the leased partition.</summary>
public sealed record ResultsRequest(List<UploadedResult> Jobs);

/// <summary>The answer to returned results: how many were new, already held (same digest) or divergent.</summary>
public sealed record ResultsReply(int Accepted, int Identical, int Divergent);

/// <summary><c>POST /client/v1/presence</c> (phase 5): the client's owner is present (<see cref="Away"/>), or it is free to
/// work again. The server only records it for <c>hosts</c>; the client itself decides when to work.</summary>
public sealed record PresenceRequest(bool Away, string? Reason);

/// <summary><c>POST /client/v1/leases/{lease}/fail</c>: the attempt failed; the partition goes back to the queue.</summary>
public sealed record FailRequest(string Reason);

/// <summary><c>POST /compute/v1/enrolments</c>: make a one-use enrolment token, valid for <see cref="Minutes"/> minutes.</summary>
public sealed record EnrolmentRequest(int Minutes);

/// <summary>A one-use enrolment token and when it expires. It is shown once and stored only as its SHA-256.</summary>
public sealed record EnrolmentReply(string Token, string ExpiresUtc);

/// <summary><c>POST /client/v1/enrol</c>: a client exchanges a one-use token and its certificate request (PEM) for a
/// client certificate signed by the site authority. Its private key never leaves it.</summary>
public sealed record EnrolRequest(string Token, string Client, string RequestPem);

/// <summary>The client's certificate and the site authority's certificate, both PEM.</summary>
public sealed record EnrolReply(string CertificatePem, string AuthorityPem);

/// <summary>One compute client in the host register. <see cref="State"/> is <c>ready</c>, <c>draining</c> or
/// <c>removed</c>; <see cref="Fingerprint"/> is the SHA-256 of its certificate, or null for a client that authenticates
/// with the client token on loopback.</summary>
public sealed record HostInfo(string Name, string? Fingerprint, string State, string? EnrolledUtc, string? LastSeenUtc, int Leases,
    string? ClassName = null, string? ClassExpiresUtc = null, string? Commissioning = null);

/// <summary>One host's answer for a verified job: which host, and the SHA-256 of the result it returned.</summary>
public sealed record VoteRecord(string Host, string Sha256);

/// <summary>A job whose verification did not simply agree: every answer, and the decision (<c>majority</c> or
/// <c>unresolved</c>).</summary>
public sealed record VerificationRecord(int Ordinal, List<VoteRecord> Votes, string Decision, string? Accepted);

/// <summary>How many job results each host's answer stands for in the accepted results.</summary>
public sealed record HostShare(string Host, int Jobs);

/// <summary><c>GET /compute/v1/jobs/{id}/evidence</c>: the verification record of a job (phase 4). The seed of the keyed
/// sample is published with it, so the sample can be re-derived.</summary>
public sealed record JobEvidence(string JobId, string ContractId, string Policy, int PerMille, string? Seed, int Sampled, int Verified,
    int Divergent, int Unresolved, List<VerificationRecord> Divergences, List<HostShare> Hosts, List<string> Suspects);

/// <summary>The answer to an uploaded reference set: its id and the SHA-256 of its bytes.</summary>
public sealed record ReferenceSetReply(string Id, string Sha256, string Build);

/// <summary><c>POST /compute/v1/hosts/{name}/commission</c>: ask the host to run <c>gridsim integrity</c> against a reference
/// set the server holds.</summary>
public sealed record CommissionRequest(string ReferenceSetId, string Set, int Repeat, int DurationSeconds);

/// <summary>A commissioning session for a client to run.</summary>
public sealed record CommissionTask(string TaskId, string ReferenceSetId, string ReferenceSetSha256, string Set, int Repeat,
    int DurationSeconds, bool AllowUnsupportedBuild);

/// <summary>An integrity journal returned by a client: its four files, base64.</summary>
public sealed record CommissionJournal(string ManifestBase64, string HostBase64, string RunsBase64, string SummaryBase64);

/// <summary>The server's verdict on a commissioning session, re-derived from the journal's digests.</summary>
public sealed record CommissionReply(bool Passed, string? Reason, int PassedSessions, string? ClassName, string? ClassExpiresUtc);

/// <summary>An error answer: <c>{"error":{"kind","message"}}</c>.</summary>
public sealed record ErrorBody(ErrorDetail Error);

/// <summary>The kind (<c>unauthorised</c>, <c>invalid</c>, <c>not-found</c>, <c>conflict</c>) and a message.</summary>
public sealed record ErrorDetail(string Kind, string Message);

/// <summary>Shared settings and checks of the compute service.</summary>
public static class ComputeProtocol
{
    /// <summary>The default port of the server (loopback).</summary>
    public const int DefaultPort = 8470;

    /// <summary>The largest request body the server accepts, and the largest single file of a package (256 MiB, the
    /// limit GridSim applies to case files).</summary>
    public const long MaxRequestBytes = 256L * 1024 * 1024;

    /// <summary>The JSON options every party uses: camelCase, no indentation.</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    /// <summary>True when <paramref name="path"/> is a safe relative path inside a package: forward slashes, no empty,
    /// <c>.</c> or <c>..</c> segment, no drive, root or colon, at most 260 characters, and only letters, digits and
    /// <c>-_.+ </c> in a segment. A client lays a package out under its own scratch folder with these paths, so nothing
    /// in a package can name a file outside it.</summary>
    public static bool IsSafeRelativePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 260 || path[0] == '/' || path[^1] == '/') return false;
        foreach (string segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..") return false;
            foreach (char c in segment)
                if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '+' or ' ')) return false;
            if (segment[^1] is '.' or ' ') return false;
        }
        return true;
    }

    /// <summary>True when <paramref name="token"/> is 64 lower-case hexadecimal digits, the form of every token the
    /// server makes.</summary>
    public static bool IsToken(string? token) => BatchHash.IsDigest(token);
}
