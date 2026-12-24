using CpuSpikeWatcher.Core.Thermal;
using static CpuSpikeWatcher.Core.Tests.Thermal.Sensors;

namespace CpuSpikeWatcher.Core.Tests.Thermal;

[TestClass]
public sealed class ThermalEventDetectorTests
{
    private static readonly ThermalRules Rules = new(85, TimeSpan.FromSeconds(10), 1000, TimeSpan.FromSeconds(5));

    private readonly ThermalEventDetector _detector = new(Rules);
    private readonly ThermalHistory _history = new(TimeSpan.FromMinutes(20));

    private static IEnumerable<double> Every(double from, double to, double step = 2)
    {
        for (var t = from; t <= to + 1e-9; t += step)
        {
            yield return t;
        }
    }

    private List<ThermalTrackEvent> Feed(ThermalSummary summary)
    {
        var events = _detector.Process(summary, _history).ToList();
        _history.Add(summary);
        return events;
    }

    private List<ThermalTrackEvent> Heat(IEnumerable<double> times, double? celsius) => times.SelectMany(t => Feed(Summary(t, cpu: celsius))).ToList();

    private List<ThermalTrackEvent> Fans(IEnumerable<double> times, double rpm) => times.SelectMany(t => Feed(Summary(t, fans: rpm))).ToList();

    /// <summary>The first of <paramref name="times"/> at which feeding <paramref name="celsius"/> ends an event.</summary>
    private double? HeatEndsAt(IEnumerable<double> times, double? celsius)
    {
        foreach (var t in times)
        {
            if (Feed(Summary(t, cpu: celsius)).Any(e => e.Phase == ThermalPhase.Ended))
            {
                return t;
            }
        }

        return null;
    }

    private void ConfirmHeat() => Heat(Every(0, 10), 90);

    [TestMethod]
    public void HotForTenSeconds_Fed_ConfirmsFromTheFirstHotReading()
    {
        var events = Heat(Every(0, 10), 90);

        var confirmed = events.Single();
        Assert.AreEqual(
            (ThermalPhase.Confirmed, ThermalEventKind.HighTemperature, TestTime.At(0), (DateTimeOffset?)TestTime.At(10)),
            (confirmed.Phase, confirmed.Track.Kind, confirmed.Track.Start, confirmed.Track.ConfirmedAt));
    }

    [TestMethod]
    public void ExactlyAtTheLimit_Fed_CountsAsHot()
    {
        var events = Heat(Every(0, 10), 85);

        Assert.AreEqual(ThermalPhase.Confirmed, events.Single().Phase);
    }

    [TestMethod]
    public void HotForEightSecondsThenCool_Fed_DroppedWithoutConfirming()
    {
        var events = Heat(Every(0, 8), 90).Concat(Heat([12], 60)).ToList();

        CollectionAssert.AreEqual(new[] { ThermalPhase.Dropped }, events.Select(e => e.Phase).ToArray());
    }

    [TestMethod]
    public void DipOfThreeSecondsBeforeConfirming_Fed_ForgivenAndConfirmedFromFirstStart()
    {
        var events = Heat([0, 2], 90).Concat(Heat([5], 70)).Concat(Heat([6, 8, 10], 90)).ToList();

        var confirmed = events.Single();
        Assert.AreEqual((ThermalPhase.Confirmed, TestTime.At(0)), (confirmed.Phase, confirmed.Track.Start));
    }

    [TestMethod]
    public void DipLongerThanGraceBeforeConfirming_Fed_Dropped()
    {
        var events = Heat([0, 2], 90).Concat(Heat([6], 70)).ToList();

        Assert.AreEqual(ThermalPhase.Dropped, events.Single().Phase);
    }

    [TestMethod]
    public void ConfirmedHeatSettlesJustUnderTheLimit_FedForAMinute_KeepsGoingWithoutExtending()
    {
        ConfirmHeat();

        var events = Heat(Every(12, 70), 83);

        var track = _detector.Active.Single();
        Assert.AreEqual((0, TimeSpan.FromSeconds(10)), (events.Count, track.Duration));
    }

    [TestMethod]
    public void ConfirmedHeatClearlyBelow_Fed_EndsAfterTenSecondsOfCoolDown()
    {
        ConfirmHeat();

        var endedAt = HeatEndsAt(Every(12, 40), 70);

        Assert.AreEqual(22.0, endedAt);
    }

    [TestMethod]
    public void CoolDownInterruptedByHotReading_Fed_CoolDownStartsAgain()
    {
        ConfirmHeat();
        Heat(Every(12, 18), 70);
        Heat([20], 90);

        var endedAt = HeatEndsAt(Every(22, 50), 70);

        Assert.AreEqual(32.0, endedAt);
    }

    [TestMethod]
    public void CoolDownInterruptedByReadingWithinHysteresis_Fed_CoolDownStartsAgain()
    {
        ConfirmHeat();
        Heat(Every(12, 18), 70);
        Heat([20], 83);

        var endedAt = HeatEndsAt(Every(22, 50), 70);

        Assert.AreEqual(32.0, endedAt);
    }

    [TestMethod]
    public void TemperatureStopsBeingReadAfterConfirming_Fed_EndsAfterCoolDown()
    {
        ConfirmHeat();

        var endedAt = HeatEndsAt(Every(12, 40), null);

        Assert.AreEqual(22.0, endedAt);
    }

    [TestMethod]
    public void HeatWithAPeak_Ended_TrackCarriesPeakAndDurationToLastHotReading()
    {
        Heat(Every(0, 4), 90);
        Heat([6], 97);
        Heat(Every(8, 12), 88);

        var ended = Heat(Every(14, 40), 60).Single(e => e.Phase == ThermalPhase.Ended).Track;

        Assert.AreEqual((97.0, TimeSpan.FromSeconds(12), TestTime.At(12)), (ended.PeakC, ended.Duration, ended.LastAbove));
    }

    [TestMethod]
    public void FansRiseByTheRuleForFiveSeconds_Fed_ConfirmsFanRampUpWithBaseline()
    {
        Fans(Every(0, 10), 1_000);

        var events = Fans(Every(12, 17, 1), 2_000);

        var confirmed = events.Single();
        Assert.AreEqual(
            (ThermalPhase.Confirmed, ThermalEventKind.FanRampUp, TestTime.At(12), (double?)1_000, (DateTimeOffset?)TestTime.At(17)),
            (confirmed.Phase, confirmed.Track.Kind, confirmed.Track.Start, confirmed.Track.BaselineFanRpm, confirmed.Track.ConfirmedAt));
    }

    [TestMethod]
    public void FansRiseByLessThanTheRule_Fed_NothingHappens()
    {
        Fans(Every(0, 10), 1_000);

        var events = Fans(Every(12, 30, 1), 1_999);

        Assert.AreEqual((0, 0), (events.Count, _detector.Active.Count()));
    }

    [TestMethod]
    public void FirstReadingAlreadyFast_Fed_NoBaselineSoNothingStarts()
    {
        var events = Fans(Every(0, 10, 1), 4_000);

        Assert.AreEqual((0, 0), (events.Count, _detector.Active.Count()));
    }

    [TestMethod]
    public void SlowFanOverAMinuteAgo_Fed_LeftOutOfTheBaseline()
    {
        Fans([0], 1_200);
        Fans(Every(20, 70, 10), 1_500);

        var events = Fans(Every(71, 80, 1), 2_400);

        Assert.AreEqual((0, 0), (events.Count, _detector.Active.Count()));
    }

    [TestMethod]
    public void StoppedFanStartsSpinning_Fed_RampUpFromZero()
    {
        Fans(Every(0, 10), 0);

        var confirmed = Fans(Every(12, 17, 1), 1_000).Single();

        Assert.AreEqual((ThermalPhase.Confirmed, (double?)0), (confirmed.Phase, confirmed.Track.BaselineFanRpm));
    }

    [TestMethod]
    public void RampedFansSettleAboveHalfTheRise_Fed_KeepsGoing()
    {
        Fans(Every(0, 10), 1_000);
        Fans(Every(12, 17, 1), 2_000);

        var events = Fans(Every(18, 60, 1), 1_600);

        Assert.AreEqual((0, 1), (events.Count, _detector.Active.Count()));
    }

    [TestMethod]
    public void RampedFansBackNearBaseline_FedForTenSeconds_Ends()
    {
        Fans(Every(0, 10), 1_000);
        Fans(Every(12, 17, 1), 2_500);
        var beforeCoolDown = Fans(Every(18, 27, 1), 1_400);

        var ended = Fans([28], 1_400).Single();

        Assert.AreEqual(
            (0, ThermalPhase.Ended, (double?)2_500, TestTime.At(17)),
            (beforeCoolDown.Count, ended.Phase, ended.Track.PeakFanRpm, ended.Track.LastAbove));
    }

    [TestMethod]
    public void ConfirmedHeatAndUnconfirmedFans_EndAll_EndsOneDropsTheOtherAndClears()
    {
        Fans(Every(-10, 0), 1_000);
        ConfirmHeat();
        Feed(Summary(11, cpu: 90, fans: 2_500));

        var events = _detector.EndAll();

        CollectionAssert.AreEquivalent(
            new[] { (ThermalEventKind.HighTemperature, ThermalPhase.Ended), (ThermalEventKind.FanRampUp, ThermalPhase.Dropped) },
            events.Select(e => (e.Track.Kind, e.Phase)).ToArray());
        Assert.IsFalse(_detector.Active.Any());
    }

    [TestMethod]
    public void TemperatureClimbsFifteenDegreesAndHolds_Fed_ConfirmsQuickWarmingWithBaseline()
    {
        Heat(Every(0, 20), 50);

        var events = Heat(Every(22, 28), 66);

        var confirmed = events.Single(e => e.Track.Kind == ThermalEventKind.TemperatureRise);
        Assert.AreEqual(
            (ThermalPhase.Confirmed, TestTime.At(22), (double?)50, (double?)66),
            (confirmed.Phase, confirmed.Track.Start, confirmed.Track.BaselineC, confirmed.Track.PeakC));
    }

    [TestMethod]
    public void TemperatureClimbsLessThanTheRise_Fed_NothingHappens()
    {
        Heat(Every(0, 20), 50);

        var events = Heat(Every(22, 40), 64);

        Assert.AreEqual(0, events.Count);
    }

    [TestMethod]
    public void WarmingFromColdAfterAMinuteOrMore_Fed_BaselineIsOnlyTheLastMinute()
    {
        Heat(Every(0, 10), 40);
        Heat(Every(12, 80), 55);

        var events = Heat(Every(82, 90), 66);

        Assert.AreEqual(0, events.Count(e => e.Track.Kind == ThermalEventKind.TemperatureRise));
    }

    [TestMethod]
    public void QuickWarmingConfirmed_CoolsBelowHalfTheRiseForTenSeconds_Ends()
    {
        Heat(Every(0, 20), 50);
        Heat(Every(22, 28), 66);
        Heat(Every(30, 34), 60);

        var events = Heat(Every(36, 50), 57);

        Assert.AreEqual(ThermalPhase.Ended, events.Single(e => e.Track.Kind == ThermalEventKind.TemperatureRise).Phase);
    }
}
