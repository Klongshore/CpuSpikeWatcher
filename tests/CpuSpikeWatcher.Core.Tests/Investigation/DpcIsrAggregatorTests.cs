using CpuSpikeWatcher.Core.Investigation;
using Moq;

namespace CpuSpikeWatcher.Core.Tests.Investigation;

[TestClass]
public sealed class DpcIsrAggregatorTests
{
    private static readonly KernelModule Acpi = new("ACPI.sys", null, 0x1000, 0x1000);
    private static readonly KernelModule Ndis = new("ndis.sys", null, 0x5000, 0x1000);
    private static readonly ModuleMap Modules = new([Acpi, Ndis]);

    // 1 ms traced on 2 processors = 2,000 µs of capacity, so 20 µs is 1%.
    private static readonly TimeSpan Traced = TimeSpan.FromMilliseconds(1);

    private static DpcIsrAggregator Filled()
    {
        var aggregator = new DpcIsrAggregator();
        aggregator.Add(InterruptEventKind.Dpc, 0x1100, 100);
        aggregator.Add(InterruptEventKind.Dpc, 0x1200, 200);
        aggregator.Add(InterruptEventKind.Isr, 0x1300, 50);
        aggregator.Add(InterruptEventKind.Dpc, 0x5100, 30);
        aggregator.Add(InterruptEventKind.Dpc, 0x9999, 20);
        return aggregator;
    }

    private static DriverUsage Driver(InterruptBreakdown b, string module) => b.Drivers.Single(d => d.Module == module);

    [TestMethod]
    public void RoutinesInSameDriver_Built_GroupedIntoOneDriver()
    {
        var breakdown = Filled().Build(Modules, Traced, 2, null);

        Assert.AreEqual(17.5, Driver(breakdown, "ACPI.sys").Percent, 1e-9);
    }

    [TestMethod]
    public void DpcAndIsrEvents_Built_SplitByKind()
    {
        var breakdown = Filled().Build(Modules, Traced, 2, null);

        var acpi = Driver(breakdown, "ACPI.sys");
        Assert.AreEqual((15.0, 2.5, 2L, 1L), (Math.Round(acpi.DpcPercent, 9), Math.Round(acpi.IsrPercent, 9), acpi.DpcCount, acpi.IsrCount));
    }

    [TestMethod]
    public void SeveralEventsInDriver_Built_ReportsLongestOne()
    {
        var breakdown = Filled().Build(Modules, Traced, 2, null);

        Assert.AreEqual(200, Driver(breakdown, "ACPI.sys").LongestMicroseconds);
    }

    [TestMethod]
    public void AddressOutsideKnownDrivers_Built_CountsAsUnknownDriver()
    {
        var breakdown = Filled().Build(Modules, Traced, 2, null);

        Assert.AreEqual(1, Driver(breakdown, DpcIsrAggregator.UnknownModule).Percent, 1e-9);
    }

    [TestMethod]
    public void SeveralDrivers_Built_SortedBusiestFirst()
    {
        var breakdown = Filled().Build(Modules, Traced, 2, null);

        CollectionAssert.AreEqual(new[] { "ACPI.sys", "ndis.sys", "(unknown driver)" }, breakdown.Drivers.Select(d => d.Module).ToArray());
    }

    [TestMethod]
    public void EveryEvent_Built_TracedPercentCoversAllDrivers()
    {
        var breakdown = Filled().Build(Modules, Traced, 2, null);

        Assert.AreEqual((20.0, Traced), (Math.Round(breakdown.TracedPercent, 9), breakdown.Traced));
    }

    [TestMethod]
    public void TopLimitOfTwo_Built_KeepsTwoBusiestButCountsEverything()
    {
        var breakdown = Filled().Build(Modules, Traced, 2, null, top: 2);

        Assert.AreEqual((2, 20.0), (breakdown.Drivers.Count, Math.Round(breakdown.TracedPercent, 9)));
    }

    [TestMethod]
    public void KnownDriverModule_Built_AttachesDescriberDetails()
    {
        var details = new DriverDetails { FileName = "ACPI.sys", Description = "ACPI Driver for NT" };
        var describer = new Mock<IDriverDescriber>();
        describer.Setup(d => d.Describe(Acpi)).Returns(details);

        var breakdown = Filled().Build(Modules, Traced, 2, describer.Object);

        Assert.AreSame(details, Driver(breakdown, "ACPI.sys").Details);
    }

    [TestMethod]
    public void UnknownDriver_Built_DescriberNotAskedAboutIt()
    {
        var describer = new Mock<IDriverDescriber>();

        var breakdown = Filled().Build(Modules, Traced, 2, describer.Object);

        describer.Verify(d => d.Describe(It.IsAny<KernelModule>()), Times.Exactly(2));
        Assert.IsNull(Driver(breakdown, DpcIsrAggregator.UnknownModule).Details);
    }

    [TestMethod]
    public void DescriberThrows_Built_DriverKeptWithoutDetails()
    {
        var describer = new Mock<IDriverDescriber>();
        describer.Setup(d => d.Describe(Ndis)).Throws(new InvalidOperationException("no access"));

        var breakdown = Filled().Build(Modules, Traced, 2, describer.Object);

        Assert.IsNull(Driver(breakdown, "ndis.sys").Details);
    }

    [TestMethod]
    public void WellKnownDriver_Built_AttachesItsNote()
    {
        var breakdown = Filled().Build(Modules, Traced, 2, null);

        StringAssert.StartsWith(Driver(breakdown, "ACPI.sys").Note, "ACPI: firmware power management");
    }

    [TestMethod]
    public void NothingTraced_Built_ReportsProblem()
    {
        var breakdown = Filled().Build(Modules, TimeSpan.Zero, 2, null);

        Assert.AreEqual(("Nothing was traced.", 0), (breakdown.Problem, breakdown.Drivers.Count));
    }

    [TestMethod]
    public void ZeroProcessorsReported_Built_TreatedAsOne()
    {
        var breakdown = Filled().Build(Modules, Traced, 0, null);

        Assert.AreEqual(35, Driver(breakdown, "ACPI.sys").Percent, 1e-9);
    }

    [TestMethod]
    public void NegativeOrNotANumberDuration_Added_CountedWithZeroTime()
    {
        var aggregator = new DpcIsrAggregator();
        aggregator.Add(InterruptEventKind.Dpc, 0x1100, -5);
        aggregator.Add(InterruptEventKind.Isr, 0x1100, double.NaN);

        var acpi = Driver(aggregator.Build(Modules, Traced, 2, null), "ACPI.sys");

        Assert.AreEqual((0.0, 1L, 1L, 2L), (acpi.Percent, acpi.DpcCount, acpi.IsrCount, aggregator.EventCount));
    }

    [TestMethod]
    public void FilledAggregator_Cleared_StartsAgainEmpty()
    {
        var aggregator = Filled();

        aggregator.Clear();

        Assert.AreEqual((0L, 0), (aggregator.EventCount, aggregator.Build(Modules, Traced, 2, null).Drivers.Count));
    }
}
