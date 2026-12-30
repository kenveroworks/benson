namespace Benson.Core.Audio;

/// <summary>
/// "Mute", said to Benson about itself: done at once and without the model, as "stop" is. One rule: it is told to mute, and
/// nothing but Benson itself is named. "Mute the video", "can you mute when I'm in a call?" and all the rest go to the
/// model, which can mute Benson too (<c>mute_self</c>).
/// </summary>
public enum MuteOrder
{
    /// <summary>"Mute yourself", "mute the microphone": nothing else can be meant.</summary>
    Itself,
    /// <summary>"Mute" and nothing more. "The video" may still follow, and while something plays it is about that.</summary>
    Alone
}

public static class MuteOrders
{
    /// <summary>How long nothing more was said before it counts: the sentence may go on.</summary>
    public static int QuietMs(this MuteOrder order) => order == MuteOrder.Itself ? 120 : 250;

    /// <param name="verb">"unmute" for a muted Benson that is typed to.</param>
    public static MuteOrder? Read(string said, string wakeWord, string verb = "mute")
    {
        if (ShortOrder.Words(said, wakeWord) is not { } words || words[0] != verb) return null;
        return string.Join(' ', words[1..]) switch
        {
            "" => MuteOrder.Alone,
            "yourself" or "your self" => MuteOrder.Itself,
            _ when words is [_, "mic" or "mike" or "microphone"] or [_, "the" or "your" or "my", "mic" or "mike" or "microphone"] => MuteOrder.Itself,
            _ => null
        };
    }
}
