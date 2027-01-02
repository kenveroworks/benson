namespace Benson.Core.Audio;

/// <summary>
/// What the shortcut does: press it to talk to Benson, again to stop, twice quickly to type instead.
/// </summary>
public static class TalkShortcut
{
    public enum Act
    {
        Listen,
        /// <summary>The user is done talking: send what was heard.</summary>
        Finish,
        StopListening,
        OpenTyping,
        CloseTyping,
        Nothing
    }

    /// <param name="CanListen">There is a microphone, and Benson may use it.</param>
    /// <param name="IsAsking">Benson waits for an answer to its own question, and is listening for it already.</param>
    /// <param name="IsHearingCommand">Words meant for Benson are being taken down, after its name, this shortcut or a click.</param>
    /// <param name="IsOpenMicOn">Listening without its name. Not while a video holds that back.</param>
    /// <param name="IsBeingShown">Benson watches the user do a task, and hears what they say about it. Only "done" ends that.</param>
    public readonly record struct Situation(
        bool IsTyping = false,
        bool CanListen = true,
        bool IsAsking = false,
        bool IsSpeaking = false,
        bool IsHearingCommand = false,
        bool HasHeardWords = false,
        bool IsOpenMicOn = false,
        bool IsBeingShown = false,
        double SecondsSinceLastPress = double.PositiveInfinity);

    /// <summary>Two presses within this time are one double press.</summary>
    public const double DoublePressSeconds = 0.4;

    public static Act Decide(Situation now)
    {
        if (now.IsTyping) return Act.CloseTyping;
        if (now.SecondsSinceLastPress < DoublePressSeconds || !now.CanListen) return Act.OpenTyping;
        if (now.IsAsking) return Act.Nothing;
        if (now.IsHearingCommand) return now.HasHeardWords ? Act.Finish : now.IsBeingShown ? Act.Nothing : Act.StopListening;
        if (now.IsSpeaking) return Act.Listen;
        return !now.IsOpenMicOn ? Act.Listen : now.IsBeingShown ? Act.Nothing : Act.StopListening;
    }
}
