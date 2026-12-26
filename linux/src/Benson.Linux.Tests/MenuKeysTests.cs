using Benson.Linux.Platform.AtSpi;
using NUnit.Framework;

namespace Benson.Linux.Tests;

/// <summary>What programs publish about the keys of a menu command, and what the model is told.</summary>
public class MenuKeysTests
{
    [TestCase("a;<Alt>f:a;<Primary>s", "ctrl+s")]
    [TestCase("u;<Alt>v:u;<Primary><Shift>j", "ctrl+shift+j")]
    [TestCase(";;<Shift><Control>s", "ctrl+shift+s")]
    [TestCase("m;<Alt>o:t:m;<Primary><Alt>Down", "ctrl+alt+down")]
    [TestCase("f;<Alt>i:o:f;<Primary><Alt>equal", "ctrl+alt+=")]
    [TestCase("y;<Alt>v:y;F11", "f11")]
    [TestCase("p;<Alt>i:p;<Primary>Return", "ctrl+return")]
    [TestCase("p;<Alt>ip;<Control>p", null)]
    [TestCase("1;<Alt>y1;<Control>1", null)]
    [TestCase("Ctrl+O", "ctrl+o")]
    [TestCase("Ctrl+Shift+P", "ctrl+shift+p")]
    [TestCase("F11", "f11")]
    [TestCase("Alt+F", null)]
    [TestCase("Alt+Left", "alt+left")]
    [TestCase("x;<Alt>e:x;", null)]
    [TestCase("s", null)]
    [TestCase("", null)]
    [TestCase(null, null)]
    [TestCase("a;b;<Primary>Unheardof", null)]
    public void OnlyKeysThatCanBePressedAreTold(string? published, string? told) =>
        Assert.That(MenuKeys.Shortcut(published), Is.EqualTo(told));
}
