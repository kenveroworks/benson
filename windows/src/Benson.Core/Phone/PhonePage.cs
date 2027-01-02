using System.Security.Cryptography;
using System.Text;

namespace Benson.Core.Phone;

/// <summary>The page the phone opens: one file, the same on every system (Resources/Shared/phone.html), and nothing from anywhere else.</summary>
internal static class PhonePage
{
    public static readonly PhoneServer.Reply Page = Made();
    public static readonly PhoneServer.Reply Icon = new(200, "image/png", Bytes("phone-icon.png"));

    private static PhoneServer.Reply Made()
    {
        // A browser reads every line end as \n, and the script's hash is about what it reads.
        string page = Encoding.UTF8.GetString(Bytes("phone.html")).ReplaceLineEndings("\n");
        return new(200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(page), Policy(page));
    }

    /// <summary>Only the script that is in the file runs, and it may talk to this computer alone.</summary>
    internal static string Policy(string page)
    {
        int from = page.IndexOf("<script>", StringComparison.Ordinal) + "<script>".Length, to = page.IndexOf("</script>", from, StringComparison.Ordinal);
        string script = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(page[from..to])));
        return $"default-src 'none'; script-src 'sha256-{script}'; style-src 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
    }

    private static byte[] Bytes(string name)
    {
        using var stream = typeof(PhonePage).Assembly.GetManifestResourceStream($"Benson.Shared.{name}") ?? throw new InvalidOperationException($"{name} is missing");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
