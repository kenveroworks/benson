using System.Text;
using System.Text.Json;

namespace Benson.Core.WebViewChecks;

/// <summary>
/// The log that a browser from the family of Chromium writes about its network ("--log-net-log"). No listener hears that it
/// asks for the address of a name, but it is in there.
/// </summary>
public static class NetLog
{
    public static string SwitchFor(string file) => $"--log-net-log={file}";
    public const string Everything = "--net-log-capture-mode=Everything";

    /// <summary>All that was said while the browser asked for addresses, in one text. Null when there is no log to read.</summary>
    public static string? NamesIn(string file)
    {
        try
        {
            // The browser may still have it open.
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return NamesInText(reader.ReadToEnd());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The same once the browser has ended, which is when the log is whole. Null when it does not end in time.</summary>
    public static async Task<string?> NamesInWhenDoneAsync(string file, TimeSpan longest)
    {
        long before = -1;
        for (var time = System.Diagnostics.Stopwatch.StartNew(); time.Elapsed < longest; await Task.Delay(1_000).ConfigureAwait(false))
        {
            // The end of an event looks like the end of the log. So it must have stopped growing as well.
            long? now = LengthIfWhole(file);
            if (now is not null && now == before) return NamesIn(file);
            before = now ?? -1;
        }
        return null;
    }

    private static long? LengthIfWhole(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Seek(-Math.Min(stream.Length, 8), SeekOrigin.End);
            using var reader = new StreamReader(stream);
            long length = stream.Length;
            return reader.ReadToEnd().TrimEnd().EndsWith('}') ? length : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>One event stands on each line, so a log that was cut off can be read as well.</summary>
    internal static string? NamesInText(string log)
    {
        var lines = log.Split('\n');
        if (KindsIn(lines[0]) is not { Count: > 0 } kinds) return null;
        var said = new StringBuilder();
        foreach (string line in lines.Skip(1))
        {
            string text = line.Trim().TrimEnd(',');
            if (!text.StartsWith('{')) continue;
            try
            {
                using var one = JsonDocument.Parse(text);
                if (one.RootElement.TryGetProperty("type", out var type) && type.TryGetInt32(out int kind) && kinds.Contains(kind)) said.AppendLine(text);
            }
            catch (JsonException) { }
        }
        return said.ToString();
    }

    /// <summary>The numbers of the events that are about addresses. They change from version to version, and the first line says them.</summary>
    private static HashSet<int>? KindsIn(string first)
    {
        try
        {
            using var constants = JsonDocument.Parse(first.Trim().TrimEnd(',') + "}");
            return [.. constants.RootElement.GetProperty("constants").GetProperty("logEventTypes").EnumerateObject()
                .Where(static e => e.Name.StartsWith("HOST_RESOLVER", StringComparison.Ordinal) || e.Name.StartsWith("DNS_TRANSACTION", StringComparison.Ordinal)).Select(static e => e.Value.GetInt32())];
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }
}
