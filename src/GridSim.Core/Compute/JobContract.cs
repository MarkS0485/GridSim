using System.Security.Cryptography;
using System.Text.Json.Nodes;
using GridSim.Core.Diagnostics.SupplyChain;

namespace GridSim.Core.Compute;

/// <summary>
/// A job contract, <c>gridsim-job/1</c> (technical ch. 50): everything that can change a bit of a batch's results, each
/// input named by the SHA-256 of its bytes. Its <see cref="Id"/> is the SHA-256 of its <see cref="CanonicalJson"/> form,
/// so two runs under one contract id must give the same per-job result hashes and the same batch hash, whichever
/// machines run them. The machine, the time, the output folder and how many jobs run at once are deliberately not in it.
///
/// <para>Phase 0 of the compute service: only the <c>study-case</c> verb has a contract, precision tier <c>A</c> only, and
/// the verification policy is <c>none</c>, <c>sample-2pc</c> (a keyed sample re-run on a second host, with
/// <see cref="SamplePerMille"/>) or <c>full</c> (every job re-run on a second host), technical ch. 50 phase 4.</para>
/// </summary>
public sealed record JobContract
{
    /// <summary>The schema tag.</summary>
    public const string Schema = "gridsim-job/1";

    /// <summary>The one verb with a contract in this version.</summary>
    public const string StudyCaseVerb = "study-case";

    /// <summary>The verb the contract runs.</summary>
    public required string Verb { get; init; }

    /// <summary>Lower-case hex SHA-256 of the study-case document's bytes.</summary>
    public required string StudyCaseSha256 { get; init; }

    /// <summary>Lower-case hex SHA-256 bundle digest of the master case (as the study case's <c>master.case.sha256</c>).</summary>
    public required string MasterBundleSha256 { get; init; }

    /// <summary>Lower-case hex SHA-256 of the groups document's bytes, or null when the study case names none.</summary>
    public string? GroupsSha256 { get; init; }

    /// <summary>The build's informational version (<c>2.1.178+&lt;commit&gt;</c>).</summary>
    public required string BuildVersion { get; init; }

    /// <summary><see cref="BuildStatus.Release"/> or <see cref="BuildStatus.Unsupported"/>.</summary>
    public required string BuildStatusText { get; init; }

    /// <summary>The .NET major version (bit-identity holds for one build on one .NET major).</summary>
    public required int DotnetMajor { get; init; }

    /// <summary>Jobs per partition; part of the contract so the cut does not depend on how many machines run it.</summary>
    public int JobsPerPartition { get; init; } = JobPartitions.DefaultJobsPerPartition;

    /// <summary>The precision tier: <c>A</c> (FP64, bit-identical) only in this version.</summary>
    public string PrecisionTier { get; init; } = "A";

    /// <summary>The verification policy: <c>none</c>, <c>sample-2pc</c> or <c>full</c>.</summary>
    public string VerificationPolicy { get; init; } = "none";

    /// <summary>For <c>sample-2pc</c>: how many jobs in a thousand are re-run on a second host (1 to 999; null means
    /// <see cref="DefaultSamplePerMille"/>); null for every other policy.</summary>
    public int? SamplePerMille { get; init; }

    /// <summary>The <c>sample-2pc</c> default: 20 in a thousand (2 per cent).</summary>
    public const int DefaultSamplePerMille = 20;

    /// <summary>The sample this contract asks for, in jobs per thousand: 0 for none, 1000 for full.</summary>
    public int EffectivePerMille => VerificationPolicy switch { "full" => 1000, "sample-2pc" => SamplePerMille ?? DefaultSamplePerMille, _ => 0 };

    /// <summary>A study-case contract for the running build and runtime.</summary>
    public static JobContract ForStudyCase(string studyCaseSha256, string masterBundleSha256, string? groupsSha256,
        int jobsPerPartition = JobPartitions.DefaultJobsPerPartition, string verificationPolicy = "none", int? samplePerMille = null) => new()
    {
        VerificationPolicy = verificationPolicy,
        SamplePerMille = samplePerMille,
        Verb = StudyCaseVerb,
        StudyCaseSha256 = studyCaseSha256.ToLowerInvariant(),
        MasterBundleSha256 = masterBundleSha256.ToLowerInvariant(),
        GroupsSha256 = groupsSha256?.ToLowerInvariant(),
        BuildVersion = BuildInfo.InformationalVersion,
        BuildStatusText = BuildStatus.Current,
        DotnetMajor = Environment.Version.Major,
        JobsPerPartition = jobsPerPartition
    };

    /// <summary>The contract as a JSON object (members in any order; <see cref="CanonicalJson"/> sorts them).</summary>
    /// <exception cref="ArgumentException">A digest is not 64 lower-case hex digits, or the partition size is out of range.</exception>
    public JsonObject ToJson()
    {
        Check(StudyCaseSha256, "model.studyCase");
        Check(MasterBundleSha256, "model.masterBundle");
        if (GroupsSha256 is not null) Check(GroupsSha256, "model.groups");
        if (VerificationPolicy is not ("none" or "sample-2pc" or "full"))
            throw new ArgumentException($"verification.policy must be none, sample-2pc or full, not {VerificationPolicy}.");
        if ((VerificationPolicy != "sample-2pc" && SamplePerMille.HasValue) || SamplePerMille is < 1 or > 999)
            throw new ArgumentException("verification.samplePerMille (1 to 999) goes with policy sample-2pc, and only with it.");
        if (JobsPerPartition is < 1 or > JobPartitions.MaxJobsPerPartition)
            throw new ArgumentException($"partitioning.jobsPerPartition must be 1 to {JobPartitions.MaxJobsPerPartition}, not {JobsPerPartition}.");
        return new JsonObject
        {
            ["schema"] = Schema,
            ["method"] = new JsonObject { ["verb"] = Verb },
            ["model"] = new JsonObject
            {
                ["studyCase"] = "sha256:" + StudyCaseSha256,
                ["masterBundle"] = "sha256:" + MasterBundleSha256,
                ["groups"] = GroupsSha256 is null ? null : "sha256:" + GroupsSha256
            },
            ["build"] = new JsonObject { ["version"] = BuildVersion, ["status"] = BuildStatusText },
            ["runtime"] = new JsonObject { ["dotnet"] = DotnetMajor },
            ["precisionTier"] = PrecisionTier,
            ["partitioning"] = new JsonObject { ["jobsPerPartition"] = JobsPerPartition },
            ["verification"] = VerificationPolicy == "sample-2pc"
                ? new JsonObject { ["policy"] = VerificationPolicy, ["samplePerMille"] = SamplePerMille ?? DefaultSamplePerMille }
                : new JsonObject { ["policy"] = VerificationPolicy }
        };
    }

    /// <summary>The canonical bytes the contract id is the hash of.</summary>
    public byte[] CanonicalBytes() => CanonicalJson.Encode(ToJson());

    /// <summary>The contract id: <c>sha256:</c> and the lower-case hex SHA-256 of <see cref="CanonicalBytes"/>.</summary>
    public string Id => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(CanonicalBytes()));

    /// <summary>Read a contract written by <see cref="ToJson"/> (members in any order). Every member must be present with
    /// its type and nothing else may be, and the result must survive <see cref="ToJson"/>'s checks.</summary>
    /// <exception cref="ArgumentException">The object is not a <c>gridsim-job/1</c> contract.</exception>
    public static JobContract FromJson(JsonObject json)
    {
        ArgumentNullException.ThrowIfNull(json);
        Members(json, "contract", "schema", "method", "model", "build", "runtime", "precisionTier", "partitioning", "verification");
        if (Str(json, "schema", "contract") != Schema) throw new ArgumentException($"contract.schema must be \"{Schema}\".");
        JsonObject method = Obj(json, "method", "contract"), model = Obj(json, "model", "contract"), build = Obj(json, "build", "contract"),
            runtime = Obj(json, "runtime", "contract"), parts = Obj(json, "partitioning", "contract"), verification = Obj(json, "verification", "contract");
        Members(method, "contract.method", "verb");
        Members(model, "contract.model", "studyCase", "masterBundle", "groups");
        Members(build, "contract.build", "version", "status");
        Members(runtime, "contract.runtime", "dotnet");
        Members(parts, "contract.partitioning", "jobsPerPartition");
        bool sampled = verification["policy"] is JsonValue pv && pv.ToJsonString() == "\"sample-2pc\"";
        if (sampled) Members(verification, "contract.verification", "policy", "samplePerMille");
        else Members(verification, "contract.verification", "policy");
        string? groups = model["groups"] is null ? null : Digest(Str(model, "groups", "contract.model"), "contract.model.groups");
        var contract = new JobContract
        {
            Verb = Str(method, "verb", "contract.method"),
            StudyCaseSha256 = Digest(Str(model, "studyCase", "contract.model"), "contract.model.studyCase"),
            MasterBundleSha256 = Digest(Str(model, "masterBundle", "contract.model"), "contract.model.masterBundle"),
            GroupsSha256 = groups,
            BuildVersion = Str(build, "version", "contract.build"),
            BuildStatusText = Str(build, "status", "contract.build"),
            DotnetMajor = Int(runtime, "dotnet", "contract.runtime"),
            JobsPerPartition = Int(parts, "jobsPerPartition", "contract.partitioning"),
            PrecisionTier = Str(json, "precisionTier", "contract"),
            VerificationPolicy = Str(verification, "policy", "contract.verification"),
            SamplePerMille = sampled ? Int(verification, "samplePerMille", "contract.verification") : null
        };
        _ = contract.ToJson();
        return contract;
    }

    private static void Members(JsonObject o, string at, params string[] names)
    {
        foreach (KeyValuePair<string, JsonNode?> m in o)
            if (Array.IndexOf(names, m.Key) < 0) throw new ArgumentException($"{at} has an unknown member \"{m.Key}\".");
        foreach (string n in names)
            if (!o.ContainsKey(n)) throw new ArgumentException($"{at} has no member \"{n}\".");
    }

    private static JsonObject Obj(JsonObject o, string name, string at) =>
        o[name] as JsonObject ?? throw new ArgumentException($"{at}.{name} must be an object.");

    private static string Str(JsonObject o, string name, string at) =>
        o[name] is JsonValue v && v.TryGetValue(out string? s) && s is not null ? s
        : o[name] is JsonValue e && e.TryGetValue(out System.Text.Json.JsonElement el) && el.ValueKind == System.Text.Json.JsonValueKind.String ? el.GetString()!
        : throw new ArgumentException($"{at}.{name} must be a string.");

    private static int Int(JsonObject o, string name, string at) =>
        o[name] is JsonValue v && (v.TryGetValue(out int i) ||
            (v.TryGetValue(out System.Text.Json.JsonElement el) && el.ValueKind == System.Text.Json.JsonValueKind.Number && el.TryGetInt32(out i))) ? i
        : throw new ArgumentException($"{at}.{name} must be a whole number.");

    private static string Digest(string prefixed, string what) =>
        prefixed.StartsWith("sha256:", StringComparison.Ordinal) && BatchHash.IsDigest(prefixed[7..]) ? prefixed[7..]
        : throw new ArgumentException($"{what} must be sha256: and 64 lower-case hexadecimal digits.");

    private static void Check(string digest, string what)
    {
        if (!BatchHash.IsDigest(digest)) throw new ArgumentException($"{what} must be 64 lower-case hexadecimal digits.");
    }
}
