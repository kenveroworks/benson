using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>Runs a command of the model and says what came of it, or that it goes on.</summary>
public static class CommandRun
{
    /// <summary>
    /// What a command has written is there soon after it has ended. When it goes on longer, a program that the command
    /// started holds its output, and that may stay open for hours.
    /// </summary>
    private const int RestOfOutputMs = 500;

    /// <summary>What is told of a command that worked and wrote nothing.</summary>
    public const string Nothing = "OK";

    /// <summary>
    /// The result once the command has ended. After <paramref name="limit"/> it is what it has written so far, and
    /// <see cref="ToolExecResult.StillRunning"/>: nothing is stopped because it takes long.
    /// </summary>
    /// <param name="hold">Holds on to the shell as soon as it runs, and gives what ends every program that comes from it.</param>
    public static async Task<ToolExecResult> RunAsync(ProcessStartInfo start, TimeSpan limit, CancellationToken ct = default, Func<Process, Action?>? hold = null)
    {
        (start.UseShellExecute, start.CreateNoWindow) = (false, true);
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        Process process;
        try { process = Process.Start(start) ?? throw new InvalidOperationException("The shell did not start"); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException) { return new ToolExecResult(false, ex.Message); }

        var endAll = hold?.Invoke(process);
        // Nobody answers questions there.
        try { process.StandardInput.Close(); } catch (IOException) { }
        CappedOutput output = new(4000, 2000), errors = new(700, 1300);
        // All of it is read, also when nobody waits for it any more: a program whose output nobody takes stops.
        var read = Task.WhenAll(output.ReadAsync(process.StandardOutput.BaseStream), errors.ReadAsync(process.StandardError.BaseStream));
        var end = EndAsync();
        try { return await end.WaitAsync(limit, ct).ConfigureAwait(false); }
        catch (TimeoutException) { return new ToolExecResult(true, Text()) { StillRunning = new RunningCommand(end, Text, Stop) }; }
        catch (OperationCanceledException)
        {
            Stop();
            return new ToolExecResult(false, "Command cancelled");
        }

        async Task<ToolExecResult> EndAsync()
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.WhenAny(read, Task.Delay(RestOfOutputMs)).ConfigureAwait(false);
            int code = process.ExitCode;
            _ = read.ContinueWith(_ => process.Dispose(), TaskScheduler.Default);
            return new ToolExecResult(code == 0, Text() is { Length: > 0 } text ? text : code == 0 ? Nothing : $"it ended with exit code {code} and wrote nothing");
        }

        string Text() => (output.ToString().Trim(), errors.ToString().Trim()) switch
        {
            (var said, "") => said,
            ("", var wrong) => $"stderr: {wrong}",
            var (said, wrong) => $"{said}\nstderr: {wrong}"
        };

        void Stop()
        {
            try
            {
                // What a command that has ended left open is the user's.
                if (process.HasExited) return;
                try { process.Kill(entireProcessTree: true); }
                finally { endAll?.Invoke(); }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException or NotSupportedException) { }
        }
    }
}

/// <summary>
/// The beginning and the end of what a command writes. A long output has its columns named at the beginning, and what went
/// wrong is mostly told at the end.
/// </summary>
internal sealed class CappedOutput(int first, int last)
{
    /// <summary>So much of a line is given up for a cut between two lines, which leaves no half words or numbers.</summary>
    private const int MostGivenUp = 400;

    private readonly StringBuilder _first = new(), _last = new(), _line = new();
    private long _left;
    private bool _again;

    public async Task ReadAsync(Stream from)
    {
        var bytes = new byte[8192];
        var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        var decoder = Encoding.UTF8.GetDecoder();
        try
        {
            while (await from.ReadAsync(bytes).ConfigureAwait(false) is > 0 and var read) Add(chars.AsSpan(0, decoder.GetChars(bytes, 0, read, chars, 0)));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    public void Add(ReadOnlySpan<char> text)
    {
        lock (_line)
        {
            foreach (char c in text)
            {
                // A line that is written over again, as progress is, counts only as it was last.
                if (_again && c != '\n') _line.Clear();
                _again = c == '\r';
                if (_again) continue;
                _line.Append(c);
                if (c == '\n' || _line.Length >= first) Keep();
            }
        }
    }

    private void Keep()
    {
        int fits = Math.Min(_line.Length, first - _first.Length);
        _first.Append(_line, 0, fits);
        _last.Append(_line, fits, _line.Length - fits);
        _line.Clear();
        if (_last.Length <= 4 * last) return;
        int cut = _last.Length - 2 * last;
        _left += cut;
        _last.Remove(0, cut);
    }

    public override string ToString()
    {
        lock (_line)
        {
            string begin = _first.ToString(), end = _last.ToString() + _line;
            if (_left == 0 && begin.Length + end.Length <= first + last) return begin + end;
            int cut = Math.Max(0, end.Length - last);
            if (end.IndexOf('\n', cut) is >= 0 and var next && next - cut < MostGivenUp) cut = next + 1;
            int keep = begin.LastIndexOf('\n') is >= 0 and var line && begin.Length - line <= MostGivenUp ? line + 1 : begin.Length;
            return $"{begin[..keep].TrimEnd('\n')}\n… {_left + cut + begin.Length - keep} characters left out …\n{end[cut..]}";
        }
    }
}
