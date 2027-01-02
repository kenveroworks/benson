using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>What the page Usage counts. The Mac has the same tests (SettingsSimplificationTests).</summary>
[TestFixture]
public sealed class TimeTogetherTests
{
    [Test]
    public void OnlyTimeTogetherCounts()
    {
        var time = new TimeTogether();
        Assert.Multiple(() =>
        {
            Assert.That(time.Turned(JarvisPhase.Listening, 1_000), Is.EqualTo(0), "it waited");
            Assert.That(time.Turned(JarvisPhase.Thinking, 1_004), Is.EqualTo(4));
            Assert.That(time.Turned(JarvisPhase.Acting, 1_006), Is.EqualTo(2));
            Assert.That(time.Turned(JarvisPhase.Confirming, 1_206), Is.EqualTo(200));
            Assert.That(time.Turned(JarvisPhase.Sleeping, 2_206), Is.EqualTo(TimeTogether.LongestWait), "nobody answered");
            Assert.That(time.Turned(JarvisPhase.Sleeping, 9_000), Is.EqualTo(0));
            Assert.That(new double[] { 0, 20, 95, 3_600, 24_060 }.Select(TimeTogether.Text), Is.EqualTo(new[] { "0 min", "< 1 min", "2 min", "1 h", "6 h 41 min" }));
            foreach (double seconds in new double[] { 0, 20, 95, 24_060 })
                Assert.That(string.Concat(TimeTogether.Parts(seconds).Select(static p => p.Text)), Is.EqualTo(TimeTogether.Text(seconds)));
            Assert.That(TimeTogether.Parts(24_060).Where(static p => p.IsLarge).Select(static p => p.Text), Is.EqualTo(new[] { "6", "41" }));
        });
    }

    [Test]
    public void TheTimeOfEachDayIsKeptBesideWhatItCost()
    {
        var now = new DateTimeOffset(2026, 5, 28, 12, 0, 0, TimeSpan.Zero);
        var buckets = RollingUsageLedger.RecordTime([], 60, 1, now.AddDays(-40));
        buckets = RollingUsageLedger.RecordTime(buckets, 300, now: now.AddDays(-3));
        buckets = RollingUsageLedger.RecordTime(buckets, 30, 1, now);
        buckets = RollingUsageLedger.Record(buckets, 1, 0, 1, 0.5, "OpenRouter", now);
        buckets = RollingUsageLedger.RecordTime(buckets, 30, 1, now);
        buckets = System.Text.Json.JsonSerializer.Deserialize<List<DailyUsageBucket>>(System.Text.Json.JsonSerializer.Serialize(buckets))!;
        Assert.Multiple(() =>
        {
            Assert.That(RollingUsageLedger.Time(buckets, 1, now), Is.EqualTo((60.0, 2)));
            Assert.That(RollingUsageLedger.Time(buckets, 30, now), Is.EqualTo((360.0, 2)));
            Assert.That(RollingUsageLedger.Aggregate(buckets, now).TotalEstimatedUsd, Is.EqualTo(0.5));
            Assert.That(RollingUsageLedger.ByProvider(buckets, now).Single(), Is.EqualTo(("OpenRouter", 0.5)));
        });
        // What an earlier version kept has no time in it.
        var old = System.Text.Json.JsonSerializer.Deserialize<DailyUsageBucket>("{\"DayKey\":\"2026-05-28\",\"Stats\":{}}")!;
        Assert.That(old.Seconds, Is.Null);
        Assert.That(RollingUsageLedger.Time([old], 1, now), Is.EqualTo((0.0, 0)));
    }

    [TestCase(0, "$0.00")]
    [TestCase(0.0002, "<0.1\u00A2")]
    [TestCase(0.0047, "0.5\u00A2")]
    [TestCase(0.0994, "9.9\u00A2")]
    [TestCase(0.0996, "$0.10")]
    [TestCase(14.4651, "$14.47")]
    [TestCase(1204.5, "$1204.50")]
    [TestCase(double.NegativeInfinity, "$0.00")]
    public void ACostReadsLikeAPriceTag(double usd, string text) => Assert.That(CostParts.Of(usd).Text, Is.EqualTo(text));

    [Test]
    public void TheWholeDollarsStandLarge() =>
        Assert.That(CostParts.Of(14.4651), Is.EqualTo(new CostParts("$", "14", ".47")));

    [Test]
    public void WhatBensonDoesIsCounted_AndStillThereAfterARestart()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        int told = 0;
        state.PropertyChanged += (_, e) => told += e.PropertyName == nameof(AppState.TimeWithBenson) ? 1 : 0;
        state.CountCommand();
        state.Phase = JarvisPhase.Thinking;
        Thread.Sleep(30);
        state.Phase = JarvisPhase.Sleeping;
        var (seconds, commands) = folder.NewState(new InMemorySecretStore()).TimeWithBenson(1);
        Assert.That(commands, Is.EqualTo(1));
        Assert.That(seconds, Is.GreaterThan(0.02).And.LessThan(20));
        Assert.That(told, Is.EqualTo(2), "the page follows");
    }
}
