using System.Runtime.CompilerServices;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>The Mac's source files, for texts that have to be the same everywhere.</summary>
internal static class MacSource
{
    /// <param name="file">Under <c>Sources/Jarvis</c>.</param>
    public static void SaysToo(string file, string text) => Assert.That(Lines(Read(file)), Does.Contain(Lines(text)), $"{file} on the Mac says it differently");

    public static string Read(string file, [CallerFilePath] string here = "")
    {
        string path = Path.Combine(Path.GetDirectoryName(here)!, "../../../Sources/Jarvis", file);
        if (!File.Exists(path)) Assert.Ignore("The Mac's source files are not here.");
        return File.ReadAllText(path);
    }

    /// <summary>How far a text is set in says nothing, and Swift writes a backslash twice.</summary>
    private static string Lines(string text) => string.Join('\n', text.Replace("\\\\", "\\", StringComparison.Ordinal).Split('\n').Select(static line => line.Trim()));
}
