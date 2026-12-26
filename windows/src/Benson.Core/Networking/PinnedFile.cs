using System.Buffers;
using System.Security.Cryptography;

namespace Benson.Core.Networking;

/// <summary>
/// A file Benson fetches once. Its size and checksum are part of the app, so only the file Benson was tested with is ever used.
/// </summary>
/// <param name="Addresses">Tried in this order. The first should be one where the file can never be replaced.</param>
public sealed record PinnedFile(string Name, long Bytes, string Sha256, params string[] Addresses)
{
    private const int MostRedirects = 5;

    /// <summary>Files come from these servers and their subdomains, over https, and from nowhere else.</summary>
    private static readonly string[] Servers = ["huggingface.co", "hf.co", "github.com", "githubusercontent.com"];

    /// <summary>A download that brings nothing for this long has stopped.</summary>
    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Puts the file at the path, or throws and leaves nothing behind.</summary>
    /// <param name="http">Must not follow redirects by itself, so that each server is checked first.</param>
    /// <param name="progress">Told how many bytes have arrived.</param>
    public async Task FetchAsync(HttpClient http, string path, Action<long>? progress, CancellationToken ct)
    {
        Exception? problem = null;
        foreach (string address in Addresses)
        {
            string arriving = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                await FetchAsync(http, new Uri(address), arriving, progress, ct).ConfigureAwait(false);
                File.Move(arriving, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                problem = ex is OperationCanceledException ? new IOException($"{Name}: nothing arrived for a while.") : ex;
            }
            finally
            {
                try { File.Delete(arriving); } catch (Exception) { }
            }
        }
        throw problem ?? new InvalidOperationException($"{Name} has no address.");
    }

    private async Task FetchAsync(HttpClient http, Uri address, string path, Action<long>? progress, CancellationToken ct)
    {
        using var stopped = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stopped.CancelAfter(Patience);
        using var answer = await AskAsync(http, address, stopped.Token).ConfigureAwait(false);
        answer.EnsureSuccessStatusCode();

        using var checksum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] piece = ArrayPool<byte>.Shared.Rent(131_072);
        try
        {
            long arrived = 0;
            await using var from = await answer.Content.ReadAsStreamAsync(stopped.Token).ConfigureAwait(false);
            await using (var to = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131_072, useAsync: true))
            {
                for (int read; (read = await from.ReadAsync(piece, stopped.Token).ConfigureAwait(false)) > 0;)
                {
                    arrived += read;
                    if (arrived > Bytes) break;
                    checksum.AppendData(piece, 0, read);
                    await to.WriteAsync(piece.AsMemory(0, read), stopped.Token).ConfigureAwait(false);
                    progress?.Invoke(arrived);
                    stopped.CancelAfter(Patience);
                }
            }
            if (arrived != Bytes || !Convert.ToHexString(checksum.GetHashAndReset()).Equals(Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{Name} is not the file Benson expects.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(piece);
        }
    }

    private async Task<HttpResponseMessage> AskAsync(HttpClient http, Uri address, CancellationToken ct)
    {
        for (int redirects = 0; redirects <= MostRedirects; redirects++)
        {
            if (!MayAsk(address)) throw new InvalidOperationException($"{Name}: {address.Host} is not a server Benson downloads from.");
            var answer = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)answer.StatusCode is not (301 or 302 or 303 or 307 or 308)) return answer;
            var next = answer.Headers.Location ?? throw new InvalidOperationException($"{Name}: redirected to nowhere.");
            answer.Dispose();
            // A whole address is taken as it is: with "%7E" for "~" in it, .NET's join takes all of it for the server's name.
            address = next.IsAbsoluteUri ? next : new Uri(address, next);
        }
        throw new InvalidOperationException($"{Name}: redirected too often.");
    }

    private static bool MayAsk(Uri address) =>
        address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.UserInfo.Length == 0 &&
        Servers.Any(s => address.Host.Equals(s, StringComparison.OrdinalIgnoreCase) || address.Host.EndsWith("." + s, StringComparison.OrdinalIgnoreCase));
}
