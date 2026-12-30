using System.Text.Json;
using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Watching;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Turning Benson on and off, and muting it. The Mac has the same tests (OnOffTests).</summary>
[TestFixture]
[NonParallelizable]
public sealed class OnOffTests
{
    private const string Slow = """{"say":"","actions":[{"op":"pause","seconds":30,"text":"wait thirty seconds"}],"more_steps":true}""";
    private const string Finished = """{"say":"Done.","actions":[],"more_steps":false}""";

    private sealed class Bench : IDisposable
    {
        public Bench(Func<int, string> plan, bool hasMicrophone = true)
        {
            Rig = new NameCheckTests.Rig(plan, judge: null);
            Switch = new OnOff(Rig.State, Rig.Voice, Rig.Brain, new OnOff.Surroundings
            {
                HasMicrophone = () => hasMicrophone,
                IsSpeaking = () => false,
                IsTyping = () => IsTyping,
                ShowTyping = show => IsTyping = show,
                SetMuteKeyActive = active => IsMuteKeyActive = active
            });
            Rig.Voice.CommandCommitted += (text, _) => { lock (Heard) Heard.Add(text); };
        }

        public NameCheckTests.Rig Rig { get; }
        public OnOff Switch { get; }
        public AppState State => Rig.State;
        public bool IsTyping { get; private set; }
        public bool IsMuteKeyActive { get; private set; }
        public List<string> Heard { get; } = [];
        public string[] Commands { get { lock (Heard) return [.. Heard]; } }

        public async Task RunATask()
        {
            Rig.Brain.HandleUserCommand("wait thirty seconds, then tidy up here", fromOpenSession: false);
            await NameCheckTests.Until(() => Rig.Brain.HasRunningTask && State.Phase == JarvisPhase.Acting, "a task runs");
        }

        public void Dispose() => Rig.Dispose();
    }

    [Test]
    public void WhatCountsAsOn()
    {
        Assert.That(OnOff.IsOnIn(new(IsListeningOn: true)), Is.False, "waiting for its name: the key starts it");
        Assert.That(OnOff.IsOnIn(new(IsListeningOn: false, IsAwake: true)), Is.False, "listening is off");
        Assert.That(OnOff.IsOnIn(new(IsListeningOn: true, IsAwake: true)), Is.True);
        Assert.That(OnOff.IsOnIn(new(IsListeningOn: false, IsBusy: true)), Is.True, "a typed command is running");
        Assert.That(OnOff.IsOnIn(new(IsListeningOn: false, IsMuted: true)), Is.True);
    }

    [Test]
    public void WithoutAMicrophoneTheKeyOpensAndClosesTheBarToTypeIn()
    {
        var waiting = new OnOff.Situation(IsListeningOn: true);
        Assert.That(OnOff.TurnsOff(waiting, isTyping: false, hasMicrophone: false), Is.False);
        Assert.That(OnOff.TurnsOff(waiting, isTyping: true, hasMicrophone: false), Is.True);
        Assert.That(OnOff.TurnsOff(waiting, isTyping: true, hasMicrophone: true), Is.False, "typing with a microphone there: the key starts it listening");
        Assert.That(OnOff.TurnsOff(waiting with { IsAwake = true }, isTyping: false, hasMicrophone: true), Is.True);

        using var bench = new Bench(_ => Finished, hasMicrophone: false);
        bench.Switch.OnOffPressed();
        Assert.That(bench.IsTyping, Is.True);
        bench.Switch.OnOffPressed();
        Assert.That(bench.IsTyping, Is.False);
        Assert.That(bench.State.IsWakeListeningEnabled, Is.False);
    }

    [Test]
    public async Task OffStopsEverything()
    {
        using var bench = new Bench(_ => Slow);
        await bench.RunATask();
        Assert.That(bench.IsMuteKeyActive, Is.True);
        var window = new OpenWindow("Downloads", new RunningAppInfo(1, "Firefox", "firefox", 7));
        bench.Rig.Brain.Desk.Start(WatchOrder.Of("the download is done", null, "tell me when the download is done", window)!, null, null);

        bench.Switch.OnOffPressed();
        Assert.That(bench.Rig.Brain.HasRunningTask, Is.False);
        Assert.That(bench.Rig.Brain.Desk.Orders, Is.Empty, "nothing is watched any more");
        Assert.That(bench.State.IsWakeListeningEnabled, Is.False, "the switch in Settings");
        Assert.That(bench.State.IsSessionAwake, Is.False);
        Assert.That(bench.Rig.Microphone.IsRunning, Is.False, "not for its name either");
        Assert.That(bench.State.BarNote, Is.EqualTo($"Off. Press {bench.State.OnOffKeys!.Name} to turn on"));
        Assert.That(bench.Switch.IsOn, Is.False);
        Assert.That(() => bench.State.BarNote, Is.Null.After(4000, 50));
        Assert.That(() => bench.IsMuteKeyActive, Is.False.After(2000, 20), "other apps get the key");

        bench.Switch.OnOffPressed();
        Assert.That(bench.State.IsWakeListeningEnabled, Is.True);
        Assert.That(bench.State.IsSessionAwake, Is.True);
        Assert.That(bench.State.StaysOn, Is.True);
        Assert.That(bench.Rig.Microphone.IsRunning, Is.True);
    }

    [Test]
    public async Task MuteLeavesTheTaskRunning()
    {
        using var bench = new Bench(_ => Slow);
        await bench.RunATask();
        bench.Switch.MutePressed();
        Assert.That(bench.State.IsMuted, Is.True);
        Assert.That(bench.Rig.Brain.HasRunningTask, Is.True);
        Assert.That(bench.Rig.Microphone.IsRunning, Is.False);
        bench.Rig.Voice.Start();
        bench.Rig.Voice.BeginPushToTalkCapture();
        Assert.That(bench.Rig.Microphone.IsRunning, Is.False, "nothing else opens the microphone");
        Assert.That(bench.Switch.IsOn, Is.True, "muted is on");

        bench.Switch.MutePressed();
        Assert.That(bench.State.IsMuted, Is.False);
        Assert.That(bench.Rig.Microphone.IsRunning, Is.True);
        bench.Switch.MutePressed();
        bench.State.IsWakeListeningEnabled = false;
        Assert.That(bench.State.IsMuted, Is.False, "the switch in Settings starts anew");
    }

    /// <summary>An update restarted Benson while it was muted, and it listened again.</summary>
    [Test]
    public void ItIsStillMutedAfterARestart()
    {
        string folder = Directory.CreateTempSubdirectory("benson-mute-").FullName;
        try
        {
            AppState Started() => new(new InMemorySecretStore(), settingsPath: Path.Combine(folder, "settings.json"), eventsLogPath: Path.Combine(folder, "events.log"));
            Assert.That(Started().IsMuted, Is.False);
            Started().IsMuted = true;
            AppState again = Started();
            Assert.That(again.IsMuted, Is.True);
            Assert.That(again.HearsAnswers, Is.False);
            again.IsMuted = false;
            Assert.That(Started().IsMuted, Is.False);
            again.IsMuted = true;
            again.IsWakeListeningEnabled = false;
            Assert.That(Started().IsMuted, Is.False, "the switch starts anew");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    /// <summary>The on/off key leaves alone whether the microphone is muted.</summary>
    [Test]
    public async Task TurnedOffMutedItComesBackMuted()
    {
        using var bench = new Bench(_ => Slow);
        await bench.RunATask();
        bench.Switch.MutePressed();
        bench.Switch.OnOffPressed();
        Assert.That(bench.Switch.IsOn, Is.False);
        Assert.That(bench.State.IsMuted, Is.False, "off is off");

        bench.Switch.OnOffPressed();
        Assert.That(bench.Switch.IsOn, Is.True);
        Assert.That((bench.State.IsMuted, bench.State.IsWakeListeningEnabled, bench.State.IsSessionAwake, bench.State.StaysOn), Is.EqualTo((true, true, true, true)));
        Assert.That(bench.Rig.Microphone.IsRunning, Is.False);
        bench.Switch.MutePressed();
        Assert.That(bench.Rig.Microphone.IsRunning, Is.True, "the mute key opens it again");
        Assert.That(bench.State.StaysOn, Is.True);

        // Turned off muted, and on with the switch in Settings: that starts anew, also for the key.
        bench.Switch.MutePressed();
        bench.Switch.OnOffPressed();
        bench.State.IsWakeListeningEnabled = true;
        bench.Switch.OnOffPressed();
        Assert.That(bench.State.IsMuted, Is.False);
        Assert.That(bench.Rig.Microphone.IsRunning, Is.True);
    }

    [Test]
    public void MuteDoesNothingWhileBensonIsOff()
    {
        using var bench = new Bench(_ => Finished);
        bench.Switch.MutePressed();
        Assert.That(bench.State.IsMuted, Is.False);
    }

    [Test]
    public void TurnedOnItStaysOn()
    {
        using var bench = new Bench(_ => Finished);
        bench.State.IsSessionAwake = true;
        bench.State.StaysOn = true;
        double much = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency + 100_000;
        Assert.That(bench.Rig.Voice.CloseOpenMicIfUnused(much), Is.False);
        Assert.That(bench.State.IsSessionAwake, Is.True);
        bench.State.IsSessionAwake = false;
        Assert.That(bench.State.StaysOn, Is.False, "asleep, the next time is for as long as Settings says");
    }

    // ---------------- a command that was just said ----------------

    [Test]
    public async Task MutedRightAfterACommandItIsStillDone()
    {
        using var bench = new Bench(_ => Finished);
        bench.Rig.Partial("benson what is the time in");
        Assert.That(bench.State.Phase, Is.EqualTo(JarvisPhase.Listening));
        bench.Switch.Mute();
        Assert.That(bench.State.IsMuted, Is.True, "at once");
        // The last word was said before, and is written down a moment later.
        bench.Rig.Partial("benson what is the time in Lisbon");
        await NameCheckTests.Until(() => bench.Commands.Length > 0 && !bench.Rig.Microphone.IsRunning, "the command is taken and the microphone closes");
        Assert.That(bench.Commands, Is.EqualTo(new[] { "what is the time in Lisbon" }));
        await NameCheckTests.Until(() => bench.Rig.Replies.Contains("Done."), "it is carried out");
        Assert.That(bench.State.IsMuted, Is.True);
    }

    [Test]
    public async Task UnmutedBeforeThatTheMicrophoneStaysOpen()
    {
        using var bench = new Bench(_ => Finished);
        bench.Rig.Partial("benson what is the time");
        bench.Switch.Mute();
        bench.Switch.Unmute();
        await Task.Delay(500);
        Assert.That(bench.Rig.Microphone.IsRunning, Is.True);
        Assert.That(bench.State.IsMuted, Is.False);
    }

    // ---------------- asked for in any words ----------------

    /// <summary>The same words as "mute" while it is being said, only typed or heard at the end of the sentence. See MuteOrderTests.</summary>
    [Test]
    public async Task MuteAndUnmuteNeedNoModel()
    {
        using var bench = new Bench(_ => Slow);
        await bench.RunATask();
        bench.Rig.Brain.InjectSteeringNote("Benson, mute yourself");
        Assert.That(bench.State.IsMuted, Is.True);
        Assert.That(bench.Rig.Brain.HasRunningTask, Is.True, "the task goes on");
        bench.Rig.Brain.InjectSteeringNote("unmute");
        Assert.That(bench.State.IsMuted, Is.False);
        Assert.That(bench.Rig.Brain.HasRunningTask, Is.True);
    }

    [Test]
    public async Task MuteAloneIsTheSoundOfTheComputerWhenItDoesNotListen()
    {
        using var bench = new Bench(_ => Finished);
        bench.Rig.Brain.HandleUserCommand("mute", fromOpenSession: false);
        await NameCheckTests.Until(() => bench.Rig.Input.MediaKeys.Contains(MediaKeyKind.VolumeMute), "the sound is off");
        Assert.That(bench.State.IsMuted, Is.False);
        await bench.Rig.Resting();
        bench.State.IsSessionAwake = true;
        bench.Rig.Brain.HandleUserCommand("mute", fromOpenSession: false);
        Assert.That(bench.State.IsMuted, Is.True);
    }

    [Test]
    public async Task ToldToMuteItselfItTurnsOffItsMicrophone()
    {
        using var bench = new Bench(turn => turn == 1 ? """{"say":"","actions":[{"op":"mute_self"}],"more_steps":false}""" : Finished);
        bench.Rig.Say("benson switch your microphone off");
        await NameCheckTests.Until(() => bench.State.IsMuted && !bench.Rig.Microphone.IsRunning, "it is muted");
        Assert.That(bench.Rig.Questions, Is.Zero);
        bench.Switch.VoiceTapped();
        Assert.That(bench.State.IsMuted, Is.False, "a click on the bar turns it on again");
        Assert.That(bench.Rig.Microphone.IsRunning, Is.True);
    }

    [Test]
    public void MutingItselfIsNotTheSoundOfTheComputer()
    {
        using var schema = JsonDocument.Parse(JarvisPrompts.ExecuteBatchSchemaJson);
        var ops = schema.RootElement.GetProperty("properties").GetProperty("actions").GetProperty("items").GetProperty("properties").GetProperty("op").GetProperty("enum");
        Assert.That(ops.EnumerateArray().Select(o => o.GetString()), Does.Contain("mute_self"));
        Assert.That(SafetyGate.EvaluateRisk(new ActionStep { Op = "mute_self" }, "Notepad", "notepad"), Is.Null);
        // No list decides it: going to sleep would end the task, and Benson would still listen for its name.
        foreach (string words in new[] { "mute yourself", "benson, mute yourself", "mute your microphone for a bit" })
            Assert.That(VoiceTurnPolicy.IsDirectSleepCommand(words, "benson"), Is.False, words);
        Assert.That(VoiceTurnPolicy.IsDirectSleepCommand("benson, stop listening", "benson"), Is.True);
    }
}
