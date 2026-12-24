namespace Benson.Core.Brain;

/// <summary>
/// What was taken as talk between people, kept for two minutes. The user may have meant Benson after all ("why haven't
/// you written it?"), and without the words Benson can't know what "it" is.
/// </summary>
public sealed class HeardAside
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(2);
    public const int Most = 3;

    /// <summary>Goes outside the untrusted block: it quotes nothing.</summary>
    public const string Note =
        "JUST HEARD (below) is what you took as talk between people and did nothing with. If the user means it now, for example " +
        "by asking why nothing happened, do it as they said it. Otherwise leave it.";

    private readonly List<(string Text, DateTimeOffset At)> _said = [];

    public void Heard(string text, DateTimeOffset now)
    {
        _said.Add((text.Length > 400 ? text[..400] : text, now));
        if (_said.Count > Most) _said.RemoveRange(0, _said.Count - Most);
    }

    public void Forget() => _said.Clear();

    public IReadOnlyList<string> Recent(DateTimeOffset now) => [.. _said.Where(s => now - s.At < KeepFor).Select(s => s.Text)];

    /// <summary>The words themselves, for the untrusted block: anyone in the room could have said them.</summary>
    public static string List(IReadOnlyList<string> said) =>
        said.Count == 0 ? string.Empty : "JUST HEARD:\n" + string.Join("\n", said.Select(s => $"- \"{s}\""));
}
