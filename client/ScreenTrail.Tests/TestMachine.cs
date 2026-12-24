namespace ScreenTrail.Tests;

/// <summary>
/// What kind of machine a test run is on, read from what its firmware calls itself (ST-168). Linked into
/// the Windows suite, which hands it the two names Windows keeps from the firmware.
///
/// The Windows tests hold budgets that were set on a technician's kind of laptop. A virtual machine keeps
/// most of them honestly: its processor time is its own, and a thread of the service's is the service's
/// wherever it runs. What it does not keep is written at the one place each test asks
/// (<c>Hardware</c> in the Windows suite), and this is the rule those places ask by, here so that it is
/// checked on any machine.
///
/// A name is taken for a virtual machine's only when a hypervisor's own name is in it. A laptop with
/// Hyper-V or virtualization-based security switched on still carries its maker's names, and a maker's
/// name that is unknown here is a real machine: every budget is then enforced, which is the safe way to
/// be wrong.
/// </summary>
internal static class TestMachine
{
    private static readonly string[] HypervisorMakers =
    [
        "VMware", "innotek", "QEMU", "Xen", "Parallels", "Bochs", "Amazon EC2", "Google", "OpenStack", "Red Hat", "oVirt", "Nutanix", "DigitalOcean",
    ];

    private static readonly string[] HypervisorProducts =
    [
        "Virtual Machine", "VirtualBox", "VMware", "KVM", "HVM domU", "Virtual Platform", "Google Compute Engine", "Standard PC",
    ];

    /// <param name="maker">The firmware's system manufacturer, or null when Windows has none.</param>
    /// <param name="product">The firmware's system product name, or null when Windows has none.</param>
    public static bool IsVirtual(string? maker, string? product) =>
        HypervisorMakers.Any(name => Has(maker, name)) || HypervisorProducts.Any(name => Has(product, name));

    private static bool Has(string? value, string name) =>
        value is not null && value.Contains(name, StringComparison.OrdinalIgnoreCase);
}
