using Microsoft.EntityFrameworkCore;
using ScreenTrail.Api.Data;

namespace ScreenTrail.Api.Vault;

/// <summary>
/// The operator's <c>--rotate-vault-keys</c> and <c>--upgrade-vault-rows</c>, out of <c>Program.cs</c> so
/// what they print and the exit code they end with can be tested. Each writes what it did to
/// <c>output</c> and returns the exit code: 0 when every row is where it should be, 1 while any row is
/// left behind. docs/security/key-rotation.md says when to run each and what to do after.
/// </summary>
public static class VaultCommands
{
    /// <summary>Rewraps every credential still under <c>Vault:PreviousMasterKey</c> under the current key.</summary>
    public static async Task<int> RotateKeysAsync(ScreenTrailContext db, VaultOptions options, TimeProvider time, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        var rotated = await KeyRotation.RotateAsync(db, options, time).ConfigureAwait(false);

        // Counted, not worked out (E-07): a row under a third key is never rewrapped, so "rotated 0" alone
        // does not show that the previous key can go. Zero here does.
        return await ReportAsync(
            output,
            rotated,
            $"rotated {rotated.Changed} credential(s) to master key {Envelope.KeyIdOf(options.CurrentKey())}",
            "row",
            "rows not under the current key",
            rotated.NotUnderCurrentKey).ConfigureAwait(false);
    }

    /// <summary>
    /// Seals every credential stored before secrets were bound to their row again, in the bound form, while
    /// <c>Vault:AllowLegacyRows</c> is on. With it off, the default, each such row is named and left. A
    /// second run prints 0.
    /// </summary>
    public static async Task<int> UpgradeRowsAsync(ScreenTrailContext db, VaultOptions options, TimeProvider time, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        var upgraded = await KeyRotation.UpgradeLegacyAsync(db, options, time).ConfigureAwait(false);

        // Counted, not worked out: a row under a key this deployment does not hold is not opened above.
        var left = await db.Integrations.CountAsync(i => i.BindingVersion < Envelope.BindingVersion).ConfigureAwait(false);
        return await ReportAsync(
            output,
            upgraded,
            $"upgraded {upgraded.Changed} credential(s) to the bound form under master key {Envelope.KeyIdOf(options.CurrentKey())}",
            "legacy row",
            "legacy rows left",
            left).ConfigureAwait(false);
    }

    /// <summary>Prints what a run did, each row it left and why, and how many are left; 1 when any row was left behind.</summary>
    private static async Task<int> ReportAsync(TextWriter output, VaultRewrite rewrite, string done, string unopenedRow, string leftLabel, int left)
    {
        await output.WriteLineAsync(done).ConfigureAwait(false);
        foreach (var refused in rewrite.RefusedLegacy)
        {
            await output.WriteLineAsync($"refused legacy row {refused}: Vault:AllowLegacyRows is off, so it was left as it is").ConfigureAwait(false);
        }

        foreach (var unopened in rewrite.Unopenable)
        {
            await output.WriteLineAsync($"{unopenedRow} {unopened} does not open under the key it names, so it was left as it is: ask the owner to connect that integration again").ConfigureAwait(false);
        }

        await output.WriteLineAsync($"{leftLabel}: {left}").ConfigureAwait(false);
        return rewrite.Unopenable.Count > 0 || left > 0 ? 1 : 0;
    }
}
