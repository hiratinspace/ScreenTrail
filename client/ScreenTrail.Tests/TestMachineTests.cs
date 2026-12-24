namespace ScreenTrail.Tests;

/// <summary>
/// ST-168: the rule the Windows suite tells a virtual test machine from a laptop by. It decides which
/// machine a whole-process figure is enforced on, so a laptop must never be taken for a virtual machine.
/// </summary>
public sealed class TestMachineTests
{
    [Theory]
    [InlineData("VMware, Inc.", "VMware20,1")]
    [InlineData("VMware, Inc.", "VMware Virtual Platform")]
    [InlineData("Microsoft Corporation", "Virtual Machine")]
    [InlineData("innotek GmbH", "VirtualBox")]
    [InlineData("QEMU", "Standard PC (Q35 + ICH9, 2009)")]
    [InlineData("Xen", "HVM domU")]
    [InlineData("Parallels International GmbH.", "Parallels ARM Virtual Machine")]
    [InlineData("Amazon EC2", "t3.large")]
    [InlineData("Google", "Google Compute Engine")]
    public void AHypervisorsNameIsAVirtualMachine(string maker, string product) =>
        Assert.True(TestMachine.IsVirtual(maker, product));

    [Theory]
    [InlineData("Dell Inc.", "Latitude 5440")]
    [InlineData("LENOVO", "21HMCTO1WW")]
    [InlineData("HP", "HP EliteBook 840 G10")]
    [InlineData("Microsoft Corporation", "Surface Laptop 5")]
    [InlineData("ASUSTeK COMPUTER INC.", "Zenbook UX3402")]
    [InlineData("Framework", "Laptop 13 (AMD Ryzen 7040Series)")]
    public void AMakersNameIsARealMachine(string maker, string product) =>
        Assert.False(TestMachine.IsVirtual(maker, product));

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("To be filled by O.E.M.", "To be filled by O.E.M.")]
    public void AMachineWithNoNameIsTakenForARealOne(string? maker, string? product) =>
        Assert.False(TestMachine.IsVirtual(maker, product));
}
