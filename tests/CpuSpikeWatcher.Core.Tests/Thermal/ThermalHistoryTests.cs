using CpuSpikeWatcher.Core.Thermal;
using static CpuSpikeWatcher.Core.Tests.Thermal.Sensors;

namespace CpuSpikeWatcher.Core.Tests.Thermal;

[TestClass]
public sealed class ThermalHistoryTests
{
    [TestMethod]
    public void SummariesOlderThanKeep_Added_AreDropped()
    {
        var history = new ThermalHistory(TimeSpan.FromSeconds(10));
        foreach (var s in new[] { 0, 5, 10, 15 })
        {
            history.Add(Summary(s, cpu: 50));
        }

        CollectionAssert.AreEqual(new[] { TestTime.At(5), TestTime.At(10), TestTime.At(15) }, history.Items.Select(s => s.Timestamp).ToArray());
    }

    [TestMethod]
    public void ClockWentBackwards_Added_StartsAgainWithTheNewSummary()
    {
        var history = new ThermalHistory(TimeSpan.FromMinutes(5));
        history.Add(Summary(10, cpu: 50));
        history.Add(Summary(20, cpu: 50));

        history.Add(Summary(15, cpu: 50));

        Assert.AreEqual((1, TestTime.At(15)), (history.Count, history.Latest!.Timestamp));
    }

    [TestMethod]
    public void FanReadingsAroundRange_MinFanRpmAsked_IncludesFromAndExcludesBefore()
    {
        var history = new ThermalHistory(TimeSpan.FromMinutes(5));
        history.Add(Summary(0, fans: 500));
        history.Add(Summary(10, fans: 1_200));
        history.Add(Summary(20, cpu: 50));
        history.Add(Summary(30, fans: 900));
        history.Add(Summary(40, fans: 100));

        var min = history.MinFanRpm(TestTime.At(10), TestTime.At(40));

        Assert.AreEqual(900.0, min);
    }

    [TestMethod]
    public void NoFanReadingsInRange_MinFanRpmAsked_ReturnsNull()
    {
        var history = new ThermalHistory(TimeSpan.FromMinutes(5));
        history.Add(Summary(0, cpu: 50));

        Assert.IsNull(history.MinFanRpm(TestTime.At(-60), TestTime.At(1)));
    }
}
