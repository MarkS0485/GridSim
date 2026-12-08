using System.Runtime.Versioning;
using GridSim.Web.Site;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// R5 security fixes (November 2026), the web host half: #422 the key-ring folder is created owner-only off Windows and
/// an unencrypted ring readable by others is named at start-up. (The #419 sign-on landing and #420 sign-out tests went
/// with the estate single sign-on, retired and removed 2026-12-06.) No real host, person or secret appears.
/// </summary>
public sealed class WebSecurityR5Tests
{
    // ------------------------------------------------------------------------------------------------------------
    // #422: the key-ring folder off Windows.
    // ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, false)]
    [InlineData(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute, true)]
    [InlineData(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute, true)]
    public void R5_422_an_unencrypted_ring_in_a_folder_others_can_read_is_named(UnixFileMode mode, bool named)
    {
        string? warning = KeyRingProtection.FolderAccessWarning("/srv/keys", mode, KeyRingProtection.Protector.None);
        Assert.Equal(named, warning is not null);
        if (warning is not null)
        {
            Assert.Contains("/srv/keys", warning, StringComparison.Ordinal);
            Assert.Contains("chmod 700", warning, StringComparison.Ordinal);
            Assert.Contains(KeyRingProtection.CertificatePathSetting, warning, StringComparison.Ordinal);
        }
        // An encrypted ring is not named, whoever can read the folder: the keys in it are useless without the protector.
        Assert.Null(KeyRingProtection.FolderAccessWarning("/srv/keys", mode, KeyRingProtection.Protector.Certificate));
    }

    [UnixFact("owner-only folder modes exist only on Linux and macOS")]
    [UnsupportedOSPlatform("windows")]
    public void R5_422_a_key_folder_the_host_creates_is_owner_only()
    {
        string keys = TestTemp.Under("gridsim-r5-newkeys-" + Guid.NewGuid().ToString("N"));
        Assert.False(Directory.Exists(keys));
        KeyRingProtection.EnsureKeysDirectory(keys);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(keys));
    }

    [UnixFact("existing folder modes are a Linux and macOS concern")]
    [UnsupportedOSPlatform("windows")]
    public void R5_422_an_existing_key_folder_keeps_its_mode()
    {
        // A shared estate ring that other accounts read must keep working: the host never tightens a folder it did not
        // create (it names it at start-up instead).
        string keys = TestTemp.Under("gridsim-r5-oldkeys-" + Guid.NewGuid().ToString("N"));
        UnixFileMode shared = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute;
        Directory.CreateDirectory(keys, shared);
        File.SetUnixFileMode(keys, shared);
        KeyRingProtection.EnsureKeysDirectory(keys);
        Assert.Equal(shared, File.GetUnixFileMode(keys));
    }

    [Fact]
    public void R5_422_ensure_keys_directory_creates_the_folder_on_every_platform()
    {
        string keys = TestTemp.Under("gridsim-r5-anykeys-" + Guid.NewGuid().ToString("N"));
        KeyRingProtection.EnsureKeysDirectory(keys);
        Assert.True(Directory.Exists(keys));
        KeyRingProtection.EnsureKeysDirectory(keys);   // idempotent
        Assert.True(Directory.Exists(keys));
    }
}
