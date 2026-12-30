using System.Text.RegularExpressions;
using Benson.Core.Brain;

namespace Benson.Core.Security;

/// <summary>
/// "Get-ChildItem C:\Windows\Media -Filter '*tada*' | Select-Object Name": names, sizes and dates out of a folder, and what
/// PowerShell picks from them. It is what <c>ls | grep</c> is on the Mac, and harms as little. Only what is written out here
/// counts, from the first letter to the last: whatever PowerShell could read in another way is not among it.
/// </summary>
internal static class FolderLookUp
{
    /// <summary>
    /// No control signs, no line breaks, and none of the curly quotes, which end a text for PowerShell too. In straight double
    /// quotes it also fills in <c>$</c> and takes <c>`</c> apart.
    /// </summary>
    private const string InSingle = @"[^'\p{C}\p{Zl}\p{Zp}\u2018-\u201E]", InDouble = @"[^""$`\p{C}\p{Zl}\p{Zp}\u2018-\u201E]";
    private const string Text = "(?:'" + InSingle + "*'|\"" + InDouble + "*\")";

    /// <summary>It begins with the letter of a drive: <c>Env:</c> and the registry are no folders, and nothing goes to another computer.</summary>
    private const string Folder = @"(?:'[a-z]:\\" + InSingle + @"*'|""[a-z]:\\" + InDouble + @"*""|[a-z]:\\[\w.\\*?~-]*)";

    /// <summary>Of names only. With a <c>\</c> it could lead to another place.</summary>
    private const string Pattern = @"(?:'[\w .*?()&+-]*'|""[\w .*?()&+-]*""|[\w*?.][\w.*?-]*)";

    private const string Names = @"\w+(?:[ ]*,[ ]*\w+)*";

    private const string Listing = @"(?:get-childitem|gci|dir|ls)(?:[ ]+(?:-(?:file|directory|recurse|force|name)|-depth[ ]+\d{1,2}|(?:-(?:path|literalpath)[ ]+)?" + Folder +
        "|-(?:filter|include|exclude)[ ]+" + Pattern + "|" + Pattern + "|-(?:erroraction|ea)[ ]+(?:silentlycontinue|ignore)))*";

    private const string Item = @"(?:get-item|gi|test-path)[ ]+(?:-(?:path|literalpath)[ ]+)?" + Folder;

    /// <summary>One thing about a file compared with a fixed value. In braces anything else could be run.</summary>
    private const string Compared = @"[ ]+-[ci]?(?:like|notlike|eq|ne|match|notmatch|gt|ge|lt|le)[ ]+(?:" + Text + @"|\d+(?:\.\d+)?(?:kb|mb|gb)?)";
    private const string Wanted = @"(?:where-object|where|\?)[ ]*(?:\{[ ]*\$_\.\w+" + Compared + @"(?:[ ]+-(?:and|or)[ ]+\$_\.\w+" + Compared + @")*[ ]*\}|[ ]\w+" + Compared + ")";

    private const string Picked = "(?:" + Wanted +
        @"|(?:select-object|select)(?:[ ]+(?:-(?:first|last|skip)[ ]+\d+|-unique|(?:-(?:expandproperty|property)[ ]+)?" + Names + "))+" +
        @"|(?:sort-object|sort)(?:[ ]+(?:-(?:descending|unique)|(?:-property[ ]+)?" + Names + "))*" +
        @"|(?:measure-object|measure)(?:[ ]+(?:-(?:sum|average|maximum|minimum)|(?:-property[ ]+)?" + Names + "))*" +
        @"|(?:format-table|ft|format-list|fl)(?:[ ]+(?:-autosize|(?:-property[ ]+)?" + Names + "))*)";

    private static readonly Regex Whole = new(
        @"\A[ ]*(?:(?:" + Listing + "|" + Item + @")(?:[ ]*\|[ ]*" + Picked + @")*|\((?:" + Listing + "|" + Item + @")\)\.\w+)[ ]*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex AnyFolder = new(@"[a-z]:\\[^'""|]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool Is(string command) =>
        command.Length <= 500 && Whole.IsMatch(command) && AnyFolder.Matches(command).All(folder => FileTools.ReadBlockReason(folder.Value.TrimEnd()) is null);
}
