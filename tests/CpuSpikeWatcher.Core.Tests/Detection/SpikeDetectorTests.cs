using CpuSpikeWatcher.Core.Detection;
using CpuSpikeWatcher.Core.Sampling;

namespace CpuSpikeWatcher.Core.Tests.Detection;

[TestClass]
public sealed class SpikeDetectorTests
{
    private static readonly SpikeRules Rules = new(25, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1));
    private static readonly ProcessKey Chrome = new(1234, 1_000);

    private static UsageSample At(int second, double percent) => Raw.Sample(second, processes: Raw.Usage(1234, "chrome.exe", percent));

    /// <summary>Feeds one sample per second, starting at second 1, and returns every event raised.</summary>
    private static List<SpikeEvent> Feed(SpikeDetector detector, params double[] percents)
    {
        var events = new List<SpikeEvent>();
        for (var i = 0; i < percents.Length; i++)
        {
            events.AddRange(detector.Process(At(i + 1, percents[i])));
        }

        return events;
    }

    private static SpikePhase[] Phases(IEnumerable<SpikeEvent> events) => events.Select(e => e.Phase).ToArray();

    [TestMethod]
    public void FirstSampleAboveThreshold_Processed_RaisesCandidate()
    {
        var detector = new SpikeDetector(Rules);

        var events = detector.Process(At(1, 40));

        Assert.AreEqual((SpikePhase.Candidate, Chrome), (events.Single().Phase, events.Single().Track.Key));
    }

    [TestMethod]
    public void FirstSampleAboveThreshold_Processed_TrackStartsAtBeginningOfInterval()
    {
        var detector = new SpikeDetector(Rules);

        var track = detector.Process(At(1, 40)).Single().Track;

        Assert.AreEqual(TestTime.At(0), track.Start);
    }

    [TestMethod]
    public void SampleExactlyAtThreshold_Processed_IsNotBusy()
    {
        var detector = new SpikeDetector(Rules);

        var events = detector.Process(At(1, 25));

        Assert.IsEmpty(events);
    }

    [TestMethod]
    public void BusyForExactlyMinimumDuration_Processed_IsNotConfirmed()
    {
        var detector = new SpikeDetector(Rules);

        var events = Feed(detector, 40, 40, 40, 40, 40);

        CollectionAssert.AreEqual(new[] { SpikePhase.Candidate }, Phases(events));
    }

    [TestMethod]
    public void BusyForSixSeconds_Processed_ConfirmedOnSixthSample()
    {
        var detector = new SpikeDetector(Rules);
        Feed(detector, 40, 40, 40, 40, 40);

        var events = detector.Process(At(6, 40));

        Assert.AreEqual((SpikePhase.Confirmed, TestTime.At(6)), (events.Single().Phase, events.Single().Track.ConfirmedAt));
    }

    [TestMethod]
    public void AlreadyConfirmedSpike_ProcessedAgain_RaisesNothingNew()
    {
        var detector = new SpikeDetector(Rules);
        Feed(detector, 40, 40, 40, 40, 40, 40);

        var events = detector.Process(At(7, 40));

        Assert.IsEmpty(events);
    }

    [TestMethod]
    public void OneSampleDipWithinGrace_Processed_KeepsTheSpikeGoing()
    {
        var detector = new SpikeDetector(Rules);

        var events = Feed(detector, 40, 40, 40, 10, 40, 40, 40);

        CollectionAssert.AreEqual(new[] { SpikePhase.Candidate, SpikePhase.Confirmed }, Phases(events));
    }

    [TestMethod]
    public void TwoSampleDipBeforeConfirmation_Processed_DropsTheSpike()
    {
        var detector = new SpikeDetector(Rules);

        var events = Feed(detector, 40, 40, 40, 10, 10);

        CollectionAssert.AreEqual(new[] { SpikePhase.Candidate, SpikePhase.Dropped }, Phases(events));
    }

    [TestMethod]
    public void TwoSampleDipAfterConfirmation_Processed_EndsTheSpike()
    {
        var detector = new SpikeDetector(Rules);

        var events = Feed(detector, 40, 40, 40, 40, 40, 40, 10, 10);

        CollectionAssert.AreEqual(new[] { SpikePhase.Candidate, SpikePhase.Confirmed, SpikePhase.Ended }, Phases(events));
    }

    [TestMethod]
    public void EndedSpike_Processed_DurationStopsAtLastBusySample()
    {
        var detector = new SpikeDetector(Rules);

        var ended = Feed(detector, 40, 40, 40, 40, 40, 40, 10, 10).Last().Track;

        Assert.AreEqual((TimeSpan.FromSeconds(6), TestTime.At(6)), (ended.Duration, ended.LastAbove));
    }

    [TestMethod]
    public void ProcessDisappears_Processed_EndsAfterGrace()
    {
        var detector = new SpikeDetector(Rules);
        Feed(detector, 40, 40, 40, 40, 40, 40);

        var events = new List<SpikeEvent>();
        events.AddRange(detector.Process(Raw.Sample(7)));
        events.AddRange(detector.Process(Raw.Sample(8)));

        CollectionAssert.AreEqual(new[] { SpikePhase.Ended }, Phases(events));
    }

    [TestMethod]
    public void SamplesOfDifferentLengths_Processed_AverageIsTimeWeighted()
    {
        var detector = new SpikeDetector(Rules);
        detector.Process(Raw.Sample(1, intervalSeconds: 1, processes: Raw.Usage(1234, "chrome.exe", 30)));

        detector.Process(Raw.Sample(4, intervalSeconds: 3, processes: Raw.Usage(1234, "chrome.exe", 70)));

        var track = detector.Active.Single();
        Assert.AreEqual((70.0, 60.0, 70.0), (track.PeakPercent, Math.Round(track.AveragePercent, 9), track.LatestPercent));
    }

    [TestMethod]
    public void PeakEarlierThanLatest_Processed_KeepsThePeak()
    {
        var detector = new SpikeDetector(Rules);

        Feed(detector, 90, 40);

        Assert.AreEqual((90.0, 40.0), (detector.Active.Single().PeakPercent, detector.Active.Single().LatestPercent));
    }

    [TestMethod]
    public void ConfirmedAndUnconfirmedTracks_EndedAll_EndsOneAndDropsTheOther()
    {
        var detector = new SpikeDetector(Rules);
        Feed(detector, 40, 40, 40, 40, 40, 40);
        detector.Process(Raw.Sample(7, processes: [Raw.Usage(1234, "chrome.exe", 40), Raw.Usage(55, "other.exe", 50)]));

        var events = detector.EndAll();

        CollectionAssert.AreEquivalent(
            new[] { (SpikePhase.Ended, 1234), (SpikePhase.Dropped, 55) },
            events.Select(e => (e.Phase, e.Track.Key.ProcessId)).ToArray());
    }

    [TestMethod]
    public void OpenTracks_EndedAll_LeavesNothingActive()
    {
        var detector = new SpikeDetector(Rules);
        Feed(detector, 40, 40);

        detector.EndAll();

        Assert.IsEmpty(detector.Active);
    }

    [TestMethod]
    public void ThresholdRaisedAboveUsage_Processed_NoLongerCountsAsBusy()
    {
        var detector = new SpikeDetector(Rules);
        detector.Rules = Rules with { ThresholdPercent = 60 };

        var events = detector.Process(At(1, 50));

        Assert.IsEmpty(events);
    }

    [TestMethod]
    public void MinimumDurationShortened_Processed_ConfirmsSooner()
    {
        var detector = new SpikeDetector(Rules) { Rules = Rules with { MinimumDuration = TimeSpan.FromSeconds(2) } };

        var events = Feed(detector, 40, 40, 40);

        CollectionAssert.AreEqual(new[] { SpikePhase.Candidate, SpikePhase.Confirmed }, Phases(events));
    }

    [TestMethod]
    public void InterruptsRowAboveThreshold_Processed_TracksItLikeAProcess()
    {
        var detector = new SpikeDetector(Rules);

        var events = detector.Process(Raw.Sample(1, processes: Raw.Interrupts(80)));

        Assert.AreEqual((SpecialProcesses.Interrupts, "System interrupts"), (events.Single().Track.Key, events.Single().Track.Name));
    }
}
