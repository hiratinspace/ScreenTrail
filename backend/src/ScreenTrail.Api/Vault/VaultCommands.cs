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
        var exitCode = 0;
        var rotated = await KeyRotation.RotateAsync(db, options, time).ConfigureAwait(false);
        await output.WriteLineAsync($"rotated {rotated.Changed} credential(s) to master key {Envelope.KeyIdOf(options.CurrentKey())}").ConfigureAwait(false);
        foreach (var refused in rotated.RefusedLegacy)
        {
            await output.WriteLineAsync($"refused legacy row {refused}: Vault:AllowLegacyRows is off, so it was left as it is").ConfigureAwait(false);
        }

        foreach (var unopened in rotated.Unopenable)
        {
            await output.WriteLineAsync($"row {unopened} does not open under the key it names, so it was left as it is: ask the owner to connect that integration again").ConfigureAwait(false);
            exitCode = 1;
        }

        // Counted, not worked out (E-07): a row under a third key is never rewrapped, so "rotated 0" alone
        // does not show that the previous key can go. Zero here does.
        await output.WriteLineAsync($"rows not under the current key: {rotated.NotUnderCurrentKey}").ConfigureAwait(false);
        if (rotated.NotUnderCurrentKey > 0)
        {
            exitCode = 1;
        }

        return exitCode;
    }

    /// <summary>
    /// Seals every credential stored before secrets were bound to their row again, in the bound form. Each
    /// such row is also upgraded the first time it is opened; this does the rest at once. A second run
    /// prints 0.
    /// </summary>
    public static async Task<int> UpgradeRowsAsync(ScreenTrailContext db, VaultOptions options, TimeProvider time, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        var exitCode = 0;
        var upgraded = await KeyRotation.UpgradeLegacyAsync(db, options, time).ConfigureAwait(false);
        await output.WriteLineAsync($"upgraded {upgraded.Changed} credential(s) to the bound form under master key {Envelope.KeyIdOf(options.CurrentKey())}").ConfigureAwait(false);
        foreach (var refused in upgraded.RefusedLegacy)
        {
            await output.WriteLineAsync($"refused legacy row {refused}: Vault:AllowLegacyRows is off, so it was left as it is").ConfigureAwait(false);
        }

        foreach (var unopened in upgraded.Unopenable)
        {
            await output.WriteLineAsync($"legacy row {unopened} does not open under the key it names, so it was left as it is: ask the owner to connect that integration again").ConfigureAwait(false);
            exitCode = 1;
        }

        // Counted, not worked out: a row under a key this deployment does not hold is not opened above.
        var left = await db.Integrations.CountAsync(i => i.BindingVersion < Envelope.BindingVersion).ConfigureAwait(false);
        await output.WriteLineAsync($"legacy rows left: {left}").ConfigureAwait(false);
        if (left > 0)
        {
            exitCode = 1;
        }

        return exitCode;
    }
}
