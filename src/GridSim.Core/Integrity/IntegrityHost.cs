using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using GridSim.Core.Numerics;

namespace GridSim.Core.Integrity;

/// <summary>
/// What the operating system says about this machine, for the integrity journal's <c>host.json</c> (technical ch. 51).
/// A field the OS does not report is the string <c>unknown</c>, never a guess. The processor's brand string is recorded
/// as text and never parsed: family, model and stepping come only from the fields the OS gives for them (the Windows
/// registry's processor identifier, Linux's /proc/cpuinfo).
/// </summary>
public sealed record IntegrityHost(string Os, string OsVersion, string Arch, string Runtime, string CpuVendor, string CpuFamily,
    string CpuModel, string CpuStepping, string CpuMicrocode, string CpuBrand, string Virtualised, int LogicalCores,
    string SimdTier, string Fma, string KnownException)
{
    private const string Unknown = "unknown";

    /// <summary>This machine.</summary>
    public static IntegrityHost Current()
    {
        (string vendor, string family, string model, string stepping, string microcode, string brand, string virt) = Cpu();
        string fma = System.Runtime.Intrinsics.X86.Fma.IsSupported || System.Runtime.Intrinsics.Arm.AdvSimd.IsSupported ? "true" : "false";
        return new IntegrityHost(
            OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "macos" : Unknown,
            Environment.OSVersion.VersionString, RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
            RuntimeInformation.FrameworkDescription, vendor, family, model, stepping, microcode, brand, virt,
            Environment.ProcessorCount, SimdCapabilities.Tier.ToString(), fma, KnownExceptionOf(vendor, family, model));
    }

    /// <summary>The contract's known exception the CPU falls under, <c>none</c>, or <c>unidentified</c> when the OS did
    /// not identify it. The one stated exception: first-generation AMD Zen (vendor AuthenticAMD, family 23, model 1, 17
    /// or 32), deterministic but not bit-identical to other machines (manual ch. 36).</summary>
    public static string KnownExceptionOf(string vendor, string family, string model)
    {
        if (vendor == Unknown || family == Unknown || model == Unknown) return "unidentified";
        return vendor == "AuthenticAMD" && family == "23" && model is "1" or "17" or "32" ? "amd-zen1" : "none";
    }

    private static (string, string, string, string, string, string, string) Cpu()
    {
        string vendor = Unknown, family = Unknown, model = Unknown, stepping = Unknown, microcode = Unknown, brand = Unknown, virt = Unknown;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                if (key is not null)
                {
                    if (key.GetValue("VendorIdentifier") is string v) vendor = v.Trim();
                    if (key.GetValue("ProcessorNameString") is string b) brand = b.Trim();
                    // "AMD64 Family 23 Model 1 Stepping 1": the OS's own numeric fields, not the brand string.
                    if (key.GetValue("Identifier") is string id)
                    {
                        string[] t = id.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        for (int i = 0; i + 1 < t.Length; i++)
                            switch (t[i])
                            {
                                case "Family": family = Number(t[i + 1]); break;
                                case "Model": model = Number(t[i + 1]); break;
                                case "Stepping": stepping = Number(t[i + 1]); break;
                            }
                    }
                    if (key.GetValue("Update Revision") is byte[] rev && rev.Length >= 8)
                        microcode = "0x" + BitConverter.ToUInt32(rev, 4).ToString("x", CultureInfo.InvariantCulture);
                }
            }
            else if (OperatingSystem.IsLinux() && File.Exists("/proc/cpuinfo"))
            {
                var fields = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string line in File.ReadLines("/proc/cpuinfo"))
                {
                    if (line.Length == 0) break;   // the first processor's block only
                    int colon = line.IndexOf(':');
                    if (colon > 0) fields.TryAdd(line[..colon].Trim(), line[(colon + 1)..].Trim());
                }
                vendor = fields.GetValueOrDefault("vendor_id", Unknown);
                family = fields.TryGetValue("cpu family", out string? f) ? Number(f) : Unknown;
                model = fields.TryGetValue("model", out string? m) ? Number(m) : Unknown;
                stepping = fields.TryGetValue("stepping", out string? s) ? Number(s) : Unknown;
                microcode = fields.GetValueOrDefault("microcode", Unknown);
                brand = fields.GetValueOrDefault("model name", Unknown);
                virt = fields.TryGetValue("flags", out string? flags) ? (flags.Split(' ').Contains("hypervisor") ? "yes" : "no") : Unknown;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return (vendor, family, model, stepping, microcode, brand, virt);
    }

    private static string Number(string s) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int n)
        ? n.ToString(CultureInfo.InvariantCulture) : Unknown;

    /// <summary>The record as the journal writes it (snake_case members).</summary>
    public JsonObject ToJson(string pseudonym, string? hostLabel) => new()
    {
        ["host_pseudonym"] = pseudonym,
        ["host_label"] = hostLabel,
        ["os"] = Os, ["os_version"] = OsVersion, ["arch"] = Arch, ["runtime"] = Runtime,
        ["cpu"] = new JsonObject
        {
            ["vendor"] = CpuVendor, ["family"] = CpuFamily, ["model"] = CpuModel, ["stepping"] = CpuStepping,
            ["microcode"] = CpuMicrocode, ["brand"] = CpuBrand
        },
        ["virtualised"] = Virtualised, ["logical_cores"] = LogicalCores, ["simd"] = SimdTier, ["fma"] = Fma,
        ["memory_gib"] = Unknown, ["ecc"] = Unknown, ["bios"] = Unknown,
        ["known_exception"] = KnownException
    };

    /// <summary>The host pseudonym: <c>h-</c> and the first 12 hex digits of SHA-256 over a local salt and the machine
    /// name. The salt is made on first use in the user's configuration folder and can be deleted; two operators' salts
    /// differ, so they cannot match each other's hosts.</summary>
    public static string Pseudonym()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GridSim");
        string path = Path.Combine(dir, "integrity.salt");
        string salt;
        try
        {
            if (File.Exists(path)) salt = File.ReadAllText(path).Trim();
            else
            {
                Directory.CreateDirectory(dir);
                salt = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
                File.WriteAllText(path, salt);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            salt = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));   // a pseudonym for this run only
        }
        return "h-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(salt + "\n" + Environment.MachineName)))[..12];
    }
}
