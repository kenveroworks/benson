using Benson.Core.Brain;
using Benson.Core.Models;

namespace Benson.Core.Accessibility;

/// <summary>
/// The numbers in the lists for the model. A control keeps its number for the whole conversation and no other one ever
/// gets it. So a number from an earlier screen still means what it meant there, and never something else.
/// </summary>
public sealed class ControlNumbers
{
    private const int MostRemembered = 20_000;

    private readonly object _lock = new();
    private readonly Dictionary<int, AXNodeSnapshot> _given = [];
    private readonly Dictionary<string, int> _byKey = new(StringComparer.Ordinal);
    /// <summary>Zero where several controls had that name at once, so that it does not say which one is meant.</summary>
    private readonly Dictionary<(string Role, string Title), int> _byName = [];
    private int _last;

    public AccessibilitySnapshot Number(AccessibilitySnapshot list)
    {
        if (list.Nodes.Count == 0) return list;
        lock (_lock)
        {
            if (_given.Count > MostRemembered) Forget();
            var numbers = new int[list.Nodes.Count];
            var used = new HashSet<int>();
            for (int i = 0; i < numbers.Length; i++)
            {
                var n = list.Nodes[i];
                if (n.Key is { } key && _byKey.TryGetValue(key, out int same) && IsSame(_given[same], n) && used.Add(same)) numbers[i] = same;
            }
            // A page that is drawn anew gives everything on it a new key. What has a name of its own is still the same to the eye.
            var once = list.Nodes.GroupBy(ScreenChange.NameOf).Where(g => g.Key.Title.Length > 0).ToDictionary(g => g.Key, g => g.Count() == 1);
            for (int i = 0; i < numbers.Length; i++)
            {
                var name = ScreenChange.NameOf(list.Nodes[i]);
                bool isOnlyOne = once.GetValueOrDefault(name);
                if (numbers[i] == 0 && isOnlyOne && _byName.GetValueOrDefault(name) is var known and > 0 && used.Add(known)) numbers[i] = known;
                if (numbers[i] == 0) numbers[i] = ++_last;
                if (name.Title.Length > 0) _byName[name] = isOnlyOne ? numbers[i] : 0;
                _given[numbers[i]] = list.Nodes[i];
                if (list.Nodes[i].Key is { } key) _byKey[key] = numbers[i];
            }
            return list with { Nodes = [.. list.Nodes.Select((n, i) => n with { Number = numbers[i] })] };
        }
    }

    /// <summary>The control with this number as it was last seen. Null when another one had the same name, which then does not say which is meant.</summary>
    public AXNodeSnapshot? OnlyOneNamed(int number)
    {
        lock (_lock) return _given.GetValueOrDefault(number) is { } was && _byName.GetValueOrDefault(ScreenChange.NameOf(was)) == number ? was : null;
    }

    public void Clear()
    {
        lock (_lock)
        {
            Forget();
            _last = 0;
        }
    }

    private void Forget()
    {
        _given.Clear();
        _byKey.Clear();
        _byName.Clear();
    }

    /// <summary>Some apps hand the key of a control that is gone to another one.</summary>
    private static bool IsSame(AXNodeSnapshot was, AXNodeSnapshot now) =>
        was.Role == now.Role && (was.Title == now.Title || (Math.Abs(was.X - now.X) <= 4 && Math.Abs(was.Y - now.Y) <= 4));
}
