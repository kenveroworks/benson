using Benson.Core.Audio;
using Benson.Core.Models;
using NUnit.Framework;
using Act = Benson.Core.Audio.TalkShortcut.Act;
using Now = Benson.Core.Audio.TalkShortcut.Situation;

namespace Benson.Tests;

/// <summary>The shortcut listens. Pressed again it stops, pressed twice it opens the typing bar.</summary>
[TestFixture]
public sealed class TalkShortcutTests
{
    // A record struct made with "new Now()" has zeros, so a field is always named.
    private static readonly Now Idle = new(IsTyping: false);

    [Test]
    public void OnePressTalksAndTheNextStops()
    {
        Assert.That(TalkShortcut.Decide(Idle), Is.EqualTo(Act.Listen));
        Assert.That(TalkShortcut.Decide(Idle with { IsHearingCommand = true }), Is.EqualTo(Act.StopListening));
        Assert.That(TalkShortcut.Decide(Idle with { IsHearingCommand = true, HasHeardWords = true }), Is.EqualTo(Act.Finish));
        Assert.That(TalkShortcut.Decide(Idle with { IsOpenMicOn = true }), Is.EqualTo(Act.StopListening));
        // Not while the user shows Benson a task: it goes on until they say "done".
        Assert.That(TalkShortcut.Decide(Idle with { IsOpenMicOn = true, IsBeingShown = true }), Is.EqualTo(Act.Nothing));
        Assert.That(TalkShortcut.Decide(Idle with { IsOpenMicOn = true, IsBeingShown = true, SecondsSinceLastPress = 0.2 }), Is.EqualTo(Act.OpenTyping));
    }

    [Test]
    public void TwoQuickPressesType()
    {
        Assert.That(TalkShortcut.Decide(Idle with { SecondsSinceLastPress = 0.2, IsHearingCommand = true }), Is.EqualTo(Act.OpenTyping));
        Assert.That(TalkShortcut.Decide(Idle with { SecondsSinceLastPress = 0.2, IsAsking = true }), Is.EqualTo(Act.OpenTyping));
        Assert.That(TalkShortcut.Decide(Idle with { SecondsSinceLastPress = 0.9 }), Is.EqualTo(Act.Listen));
        Assert.That(TalkShortcut.Decide(Idle with { SecondsSinceLastPress = 3, IsTyping = true }), Is.EqualTo(Act.CloseTyping));
    }

    [Test]
    public void WithoutAMicrophoneItTypesAndOverAReplyItListens()
    {
        Assert.That(TalkShortcut.Decide(Idle with { CanListen = false }), Is.EqualTo(Act.OpenTyping));
        Assert.That(TalkShortcut.Decide(Idle with { IsAsking = true }), Is.EqualTo(Act.Nothing));
        Assert.That(TalkShortcut.Decide(Idle with { IsSpeaking = true, IsOpenMicOn = true }), Is.EqualTo(Act.Listen));
    }

    [Test]
    public void WhatWasSaidIsSentWhenItIsPressedAgain()
    {
        using var ears = new NameCheckTests.Ears();
        Assert.That(ears.Voice.ShortcutPressed(isTyping: false), Is.EqualTo(Act.Listen));
        Assert.That(ears.State.Phase, Is.EqualTo(JarvisPhase.Listening));
        ears.Partial("open the budget");
        Thread.Sleep(450);
        Assert.That(ears.Voice.ShortcutPressed(isTyping: false), Is.EqualTo(Act.Finish));
        Assert.That(() => ears.Heard.Count, Is.EqualTo(1).After(3000, 20));
        Assert.That(ears.Heard[0].Command, Does.StartWith("open the budget"));
    }

    [Test]
    public void PressedAgainInSilenceItStopsListeningAndTwiceQuicklyItTypes()
    {
        using var ears = new NameCheckTests.Ears();
        // As the app does it: the request goes to the orchestrator, which puts listening to sleep.
        ears.Voice.SleepRequested += () => { ears.State.IsSessionAwake = false; ears.Voice.ForceSleep(); };
        ears.Voice.ShortcutPressed(isTyping: false);
        Thread.Sleep(450);
        Assert.That(ears.Voice.ShortcutPressed(isTyping: false), Is.EqualTo(Act.StopListening));
        Assert.That(ears.Heard, Is.Empty);

        Thread.Sleep(450);
        Assert.That(ears.State.IsSessionAwake, Is.False);
        Assert.That(ears.Voice.ShortcutPressed(isTyping: false), Is.EqualTo(Act.Listen));
        Assert.That(ears.Voice.ShortcutPressed(isTyping: false), Is.EqualTo(Act.OpenTyping));
        Assert.That(ears.State.Phase, Is.EqualTo(JarvisPhase.Sleeping));
        Assert.That(ears.Voice.ShortcutPressed(isTyping: true), Is.EqualTo(Act.CloseTyping));
    }

    [Test]
    public void DuringATaskItListensForAChangeAndTheTaskGoesOn()
    {
        using var ears = new NameCheckTests.Ears { IsWorking = true };
        ears.State.Phase = JarvisPhase.Acting;
        Assert.That(ears.Voice.ShortcutPressed(isTyping: false), Is.EqualTo(Act.Listen));
        Assert.That(ears.State.Phase, Is.EqualTo(JarvisPhase.Acting), "the task is still shown");
        Thread.Sleep(450);
        Assert.That(ears.Voice.ShortcutPressed(isTyping: false), Is.EqualTo(Act.StopListening));
        Assert.That(ears.Sleeps, Is.Zero);
        Assert.That(ears.State.Phase, Is.EqualTo(JarvisPhase.Acting));
    }
}
