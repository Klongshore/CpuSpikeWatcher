using CpuSpikeWatcher.Core.Investigation;

namespace CpuSpikeWatcher.Core.Tests.Investigation;

[TestClass]
public sealed class ModuleMapTests
{
    private static readonly KernelModule Acpi = new("ACPI.sys", null, 0x1000, 0x100);
    private static readonly KernelModule Ndis = new("ndis.sys", null, 0x3000, 0x200);
    private static readonly ModuleMap Map = new([Ndis, Acpi]);

    [TestMethod]
    [DataRow(0x1000UL, "ACPI.sys")]
    [DataRow(0x1080UL, "ACPI.sys")]
    [DataRow(0x10FFUL, "ACPI.sys")]
    [DataRow(0x3000UL, "ndis.sys")]
    [DataRow(0x31FFUL, "ndis.sys")]
    public void AddressInsideModule_Found_ReturnsThatModule(ulong address, string expected)
    {
        var module = Map.Find(address);

        Assert.AreEqual(expected, module?.Name);
    }

    [TestMethod]
    [DataRow(0x0FFFUL)]
    [DataRow(0x1100UL)]
    [DataRow(0x2000UL)]
    [DataRow(0x3200UL)]
    [DataRow(0UL)]
    public void AddressOutsideEveryModule_Found_ReturnsNull(ulong address)
    {
        var module = Map.Find(address);

        Assert.IsNull(module);
    }

    [TestMethod]
    public void EmptyMap_Found_ReturnsNull()
    {
        var module = ModuleMap.Empty.Find(0x1000);

        Assert.IsNull(module);
    }

    [TestMethod]
    public void ModulesWithoutBaseOrSize_Mapped_AreLeftOut()
    {
        var map = new ModuleMap([Acpi, new KernelModule("nobase.sys", null, 0, 0x100), new KernelModule("nosize.sys", null, 0x5000, 0)]);

        Assert.AreEqual(1, map.Count);
    }

    [TestMethod]
    public void UnsortedModules_Mapped_ListedByBaseAddress()
    {
        CollectionAssert.AreEqual(new[] { "ACPI.sys", "ndis.sys" }, Map.Modules.Select(m => m.Name).ToArray());
    }

    [TestMethod]
    public void ModulesWithoutSizes_SizesFilled_EachRunsToTheNext()
    {
        var filled = ModuleMap.FillSizes([new KernelModule("b.sys", null, 0x5000, 0), new KernelModule("a.sys", null, 0x1000, 0)], maxSize: 0x10_0000);

        CollectionAssert.AreEqual(new[] { ("a.sys", 0x4000u), ("b.sys", 0x10_0000u) }, filled.Select(m => (m.Name, m.Size)).ToArray());
    }

    [TestMethod]
    public void GapBiggerThanMaximum_SizesFilled_CappedAtMaximum()
    {
        var filled = ModuleMap.FillSizes([new KernelModule("a.sys", null, 0x1000, 0), new KernelModule("b.sys", null, 0x9000, 0)], maxSize: 0x2000);

        Assert.AreEqual(0x2000u, filled[0].Size);
    }

    [TestMethod]
    public void ModuleWithKnownSize_SizesFilled_KeepsItsSize()
    {
        var filled = ModuleMap.FillSizes([new KernelModule("a.sys", null, 0x1000, 0x10), new KernelModule("b.sys", null, 0x9000, 0)]);

        Assert.AreEqual(0x10u, filled[0].Size);
    }

    [TestMethod]
    public void ModuleWithoutBase_SizesFilled_IsLeftOut()
    {
        var filled = ModuleMap.FillSizes([new KernelModule("a.sys", null, 0, 0), new KernelModule("b.sys", null, 0x9000, 0)]);

        Assert.AreEqual("b.sys", filled.Single().Name);
    }

    [TestMethod]
    public void FilledSizes_Mapped_FindsAddressesInTheGap()
    {
        var map = new ModuleMap(ModuleMap.FillSizes([new KernelModule("a.sys", null, 0x1000, 0), new KernelModule("b.sys", null, 0x5000, 0)]));

        Assert.AreEqual("a.sys", map.Find(0x4FFF)?.Name);
    }
}
