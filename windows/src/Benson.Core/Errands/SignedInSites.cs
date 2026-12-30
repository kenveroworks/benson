namespace Benson.Core.Errands;

/// <summary>
/// The sites where the user signed in, in Benson's own browser, one to a line. The file stands beside the cookies of that
/// browser: whoever deletes the one deletes the other.
/// </summary>
public sealed class SignedInSites(string file) : IErrandMemory
{
    private readonly object _lock = new();
    private IReadOnlyList<string>? _sites;

    public IReadOnlyList<string> PersonalSites
    {
        get
        {
            lock (_lock) return _sites ??= Load();
        }
        set
        {
            lock (_lock)
            {
                _sites = value;
                PrivateFile.Write(file, stream =>
                {
                    using var writer = new StreamWriter(stream);
                    foreach (string site in value) writer.WriteLine(site);
                });
            }
        }
    }

    private IReadOnlyList<string> Load()
    {
        try { return File.Exists(file) ? [.. File.ReadLines(file).Select(static l => l.Trim()).Where(static l => l.Length > 0)] : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
