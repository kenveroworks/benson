using Benson.Core.MiniApps;
using Benson.Core.WebViewChecks;
using Benson.WebViewCheck;

// dotnet run -c Release --project windows/src/Benson.WebViewCheck -- <path of the browser> [more switches for it]
// Exit code: 0 all is well, 1 something got out or the page agent does not work, 2 not everything could be checked.
if (args is not [var program, .. var more] || !File.Exists(program))
{
    Console.Error.WriteLine("Benson.WebViewCheck <path of Chromium, Chrome or Edge> [more switches for it]");
    Console.Error.WriteLine("Starts it without a window and with a new empty profile, and tries whether anything gets out of the seal of the mini apps.");
    return SealCheck.IsNotProven;
}

try
{
    int agent;
    await using (var browser = await Chromium.StartAsync(program, more))
    {
        Console.WriteLine($"{(string?)(await browser.CallAsync("Browser.getVersion"))["product"]}");
        agent = await AgentCheck.RunAsync(new AgentPages(browser), Console.WriteLine, hasProgram: false);
    }

    // Each round has a browser of its own, because the switches are for all of it.
    SealRound Round(string name, bool isSealed, bool hasSwitches)
    {
        Task<Chromium>? started = null;
        var once = new object();
        Task<Chromium> Start() { lock (once) return started ??= Chromium.StartAsync(program, hasSwitches ? [.. more, .. MiniAppSeal.Switches] : more); }
        return new SealRound(name, async () => await CheckedPage.MakeAsync(await Start(), isSealed, isGivenAsText: hasSwitches))
        {
            IsSealed = hasSwitches, HasProgram = false,
            NamesAskedFor = async () =>
            {
                await using var browser = await Start();
                return await browser.EndAsync();
            }
        };
    }

    int seal = await SealCheck.RunAsync(Round("a page without the seal", isSealed: false, hasSwitches: false),
    [
        Round("a page with the policy, the scripts and the switches of the seal", isSealed: true, hasSwitches: true),
        Round("a page with only the switches", isSealed: false, hasSwitches: true)
    ], Console.WriteLine);
    return SealCheck.End(agent, seal, Console.WriteLine);
}
catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or TimeoutException or InvalidOperationException)
{
    Console.WriteLine($"Result: FAILED, {ex.Message}");
    return SealCheck.IsWrong;
}
