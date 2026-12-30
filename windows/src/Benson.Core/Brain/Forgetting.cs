using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>What `forget` has to ask first, after a look at what is kept. Without a risk there is nothing to ask.</summary>
public sealed record ForgetQuestion(SafetyRisk? Risk);

/// <summary>
/// "Get rid of that shortcut", "forget where I work": what Benson keeps for the user goes when they ask, in any words. The
/// model says what is meant (`forget`), and the user reads what went. The same as <c>Forgetting</c> on the Mac.
/// </summary>
internal sealed class Forgetting(SkillAssistant? skills, VoiceShortcutStore? shortcuts, JarvisMemoryStore memory)
{
    internal enum Kind { Skill, Shortcut, Memory }

    /// <param name="IsFound">Whether there is such a thing. If not, <paramref name="Text"/> says what there is.</param>
    internal readonly record struct Outcome(string Text, bool IsFound = true);

    /// <summary>Null for a word that is none of them. Without a word a memory is meant.</summary>
    public static Kind? KindOf(string? word) => word?.ToLowerInvariant() switch
    {
        "skill" => Kind.Skill,
        "shortcut" => Kind.Shortcut,
        "memory" or null => Kind.Memory,
        _ => null
    };

    private static (string Name, bool All) Meant(string target) => (target.Trim(), target.Trim().Equals("all", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// One that the user asked for goes at once: they read all that is needed to have it again. Everything at once is asked
    /// about, and so is what a page may have asked for. Null when nothing has to be asked, and when there is no such thing.
    /// </summary>
    /// <param name="target">A name, for a memory some of its words, or "all".</param>
    public SafetyRisk? Question(Kind kind, string target, IReadOnlyList<string> said, bool mayBeFromAPage)
    {
        var (name, all) = Meant(target);
        if (kind == Kind.Skill) return skills?.QuestionBeforeForgetting(name, all, said);
        if (!all && (!mayBeFromAPage || SkillMaker.IsNamed(name, said))) return null;
        return kind == Kind.Shortcut
            ? Shortcuts(name, all) is { Missing: null } found ? Risk(found.Meant.Count, "voice shortcut", "voice shortcuts", Told(found.Meant, all)) : null
            : Memories(name, all) is { Missing: null } known ? Risk(known.Meant.Count, "memory", "things I remember", string.Join(", ", known.Meant)) : null;

        static SafetyRisk Risk(int count, string one, string many, string preview) =>
            new("This can't be undone.", count == 1 ? $"Delete this {one}" : $"Delete all {count} {many}", preview, IgnoresGlobalToggle: true);
    }

    /// <summary>
    /// What Benson noticed without being asked (`remember` with `kind: "noticed"`). It never asks and never fails the task: a
    /// fact is kept only when it is short, lasting and plainly in the user's own words, and the bar shows it with a way to take
    /// it back.
    /// </summary>
    public Outcome Notice(string fact, IReadOnlyList<string> said, bool mayBeFromAPage)
    {
        static Outcome No(string why) => new($"not saved: {why}", IsFound: false);
        string text = string.Join(' ', fact.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (!memory.IsOn() || !memory.LearnsFacts()) return No("remembering things by itself is off. Only do it when the user asks");
        if (text.Length is 0 or > 160) return No("one short fact");
        if (PrivacyRedactor.ContainsSecret(text) || SafetyGate.HoldsPrivateDetails(text, said: "")) return No("that is private");
        if (!IsOwn(text, said, everyWord: mayBeFromAPage)) return No("only what the user said themselves");
        string words = string.Join(' ', SkillText.Words(text));
        var all = memory.Facts();
        if (all.Any(f => string.Join(' ', SkillText.Words(f)) == words)) return No("you know that already");
        if (all.Count >= JarvisMemoryStore.Most) return No("the memory is full");
        return memory.AppendBullet(text) is { } kept ? new(kept.StartsWith("- ", StringComparison.Ordinal) ? kept[2..] : kept) : No("nothing to keep");
    }

    /// <summary>Whether these are the user's own words: most of the ones that carry something, and every name and number.</summary>
    internal static bool IsOwn(string text, IReadOnlyList<string> said, bool everyWord)
    {
        HashSet<string> own = [.. said.SelectMany(static s => SkillText.Words(s))];
        bool IsSaid(string word)
        {
            if (own.Contains(word)) return true;
            // "Works" is "work".
            if (word.Length < 4 || word.Any(char.IsDigit)) return false;
            string stem = word[..^(word.Length > 5 ? 2 : 1)];
            return own.Any(w => w.Length >= 4 && (w.StartsWith(stem, StringComparison.Ordinal) || word.StartsWith(w, StringComparison.Ordinal)));
        }
        List<string> carrying = [.. SkillText.Words(text).Where(static w => (w.Length >= 4 || w.Any(char.IsDigit)) && w != "user")];
        var names = text.Split(' ').Skip(1).Where(static w => w.Length > 0 && (char.IsUpper(w[0]) || w.Any(char.IsDigit))).SelectMany(static w => SkillText.Words(w));
        if (carrying.Count == 0 || !names.All(w => w == "i" || IsSaid(w))) return false;
        int theirs = carrying.Count(IsSaid);
        return everyWord ? theirs == carrying.Count : theirs * 3 >= carrying.Count * 2;
    }

    /// <summary>Deletes it. What has to be asked was asked before (<see cref="Question"/>).</summary>
    public Outcome Run(Kind kind, string target)
    {
        var (name, all) = Meant(target);
        switch (kind)
        {
            case Kind.Skill: return skills?.Forget(name, all) ?? new(SkillAssistant.NoSkills, IsFound: false);
            case Kind.Shortcut:
            {
                var (meant, missing) = Shortcuts(name, all);
                if (missing is not null) return new(missing, IsFound: false);
                if (all) shortcuts!.Clear();
                else if (!shortcuts!.Delete(meant[0].Trigger)) return new("Nothing was deleted.", IsFound: false);
                return new($"Deleted: {Told(meant, all)}");
            }
            default:
            {
                var (meant, missing) = Memories(name, all);
                if (missing is not null) return new(missing, IsFound: false);
                if (all) memory.Clear();
                else memory.Remove(meant[0]);
                return new(all ? "Forgot everything I remembered." : $"Forgot: {meant[0]}");
            }
        }
    }

    private static string Quoted(string text) => $"\u201C{text}\u201D";
    private static string Names(IEnumerable<VoiceShortcut> kept) => string.Join(", ", kept.Select(static s => Quoted(s.Trigger)));
    private static string Told(IReadOnlyList<VoiceShortcut> meant, bool all) => all ? Names(meant) : $"{Quoted(meant[0].Trigger)}: {meant[0].Action}";

    private (IReadOnlyList<VoiceShortcut> Meant, string? Missing) Shortcuts(string name, bool all)
    {
        var kept = shortcuts?.All() ?? [];
        if (kept.Count == 0) return ([], "There are no voice shortcuts.");
        if (all) return (kept, null);
        return shortcuts!.Lookup(name) is { } one ? ([one], null) : ([], $"No voice shortcut has that name. There are: {Names(kept)}.");
    }

    private (IReadOnlyList<string> Meant, string? Missing) Memories(string words, bool all)
    {
        var kept = memory.Facts();
        if (kept.Count == 0) return ([], "Nothing is remembered.");
        var meant = all ? kept : memory.FactsAbout(words);
        if (all || meant.Count == 1) return (meant, null);
        return ([], meant.Count == 0 ? "Nothing that is remembered has these words." : $"Which of these? {string.Join(" / ", meant)}");
    }
}
