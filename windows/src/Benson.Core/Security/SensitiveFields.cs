namespace Benson.Core.Security;

/// <summary>Tells by its name that a field holds a secret, for apps that do not mark it as a password.</summary>
public static class SensitiveFields
{
    /// <summary>What such a control is called in every list.</summary>
    public const string Title = "[Sensitive Field]";

    private static readonly string[] Hints = ["password", "passcode", "pin", "cvv", "cvc", "otp", "secret", "api key", "private key", "token", "passphrase"];

    /// <summary>
    /// Whether this control may only be told as <see cref="Title"/>. What does something when it is pressed and holds nothing
    /// keeps its name, whatever word is in it: "Forgot password?", "Pin to Quick access".
    /// </summary>
    public static bool Hides(string role, params ReadOnlySpan<string?> names) =>
        role is not ("Button" or "MenuButton" or "SplitButton" or "Hyperlink" or "MenuItem" or "TabItem" or "CheckBox" or "RadioButton" or "Switch" or "ListItem" or "TreeItem") && Suggests(names);

    public static bool Suggests(params ReadOnlySpan<string?> names)
    {
        foreach (string? name in names)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            foreach (string hint in Hints)
            {
                // "pin" is in "shopping" as well.
                if (name.Contains(hint, StringComparison.OrdinalIgnoreCase) && (hint != "pin" || SafetyGate.ContainsWholePhrase(hint, name.Trim().ToLowerInvariant()))) return true;
            }
        }
        return false;
    }
}
