using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Benson.Core.Phone;

/// <summary>
/// The user's own Tailscale, when they have it: it brings the phone here from anywhere, over an https address only their own
/// devices reach. Benson asks it for one address of its own and gives that one back. It never signs in or changes anything else.
/// </summary>
/// <param name="run">Runs its command line tool: the exit code and what it wrote.</param>
public sealed class Tailscale(Func<string[], CancellationToken, Task<(int Exit, string Text)>> run)
{
    /// <summary>What there is of it on this computer.</summary>
    /// <param name="Name">This computer's name in it, as "desk.tail1234.ts.net". Null while it is off or signed out.</param>
    public sealed record State(bool IsThere, string? Name);

    private static readonly string[] Places = OperatingSystem.IsWindows()
        ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe")]
        : ["/usr/bin/tailscale", "/usr/local/bin/tailscale", "/usr/sbin/tailscale"];

    public static Tailscale OnThisComputer() => new(RunAsync);

    public async Task<State> LookAsync(CancellationToken ct)
    {
        var (exit, text) = await run(["status", "--json"], ct).ConfigureAwait(false);
        if (exit == NotThere) return new State(false, null);
        try
        {
            var status = JsonNode.Parse(text) as JsonObject;
            string? name = (string?)status?["BackendState"] == "Running" ? ((string?)status["Self"]?["DNSName"])?.TrimEnd('.') : null;
            return new State(true, name is { Length: > 0 } ? name : null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return new State(true, null); }
    }

    /// <summary>Brings the phone from "https://name:port" to that port of this computer. What went wrong, in Tailscale's words, or null.</summary>
    public async Task<string?> OpenAsync(int port, CancellationToken ct)
    {
        var (exit, text) = await run(["serve", "--bg", $"--https={port}", $"http://127.0.0.1:{port}"], ct).ConfigureAwait(false);
        return exit == 0 ? null : text.Trim() is { Length: > 0 } said ? said : "Tailscale did not answer.";
    }

    public Task CloseAsync(int port, CancellationToken ct) => run(["serve", $"--https={port}", "off"], ct);

    private const int NotThere = -1;

    private static async Task<(int, string)> RunAsync(string[] arguments, CancellationToken ct)
    {
        if (Array.Find(Places, File.Exists) is not { } tool) return (NotThere, string.Empty);
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(tool, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true }
        };
        // Without https switched on in the account it prints an address to visit and waits for that.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        var said = new System.Text.StringBuilder();
        // Its answer to "status" is read, and a warning beside it must not get in between.
        bool isRead = arguments[0] == "status";
        void Add(object _, DataReceivedEventArgs line) { if (line.Data is { } text) lock (said) said.AppendLine(text); }
        process.OutputDataReceived += Add;
        if (!isRead) process.ErrorDataReceived += Add;
        try
        {
            process.Start();
            process.StandardInput.Close();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            lock (said) return (process.ExitCode, said.ToString());
        }
        catch (Win32Exception) { return (NotThere, string.Empty); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { process.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            lock (said) return (1, said.ToString());
        }
    }
}
