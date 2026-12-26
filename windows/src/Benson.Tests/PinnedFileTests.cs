using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Networking;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Files that Benson fetches once: only the tested file is kept, from places where it cannot be replaced.</summary>
[TestFixture]
public sealed class PinnedFileTests
{
    private const string First = "https://huggingface.co/some/model/resolve/0123/voice.bin", Second = "https://github.com/some/model/voice.bin";
    private static readonly byte[] Tested = Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7)).ToArray();

    private string _folder = "";
    private string Here => Path.Combine(_folder, "voice.bin");

    [SetUp]
    public void MakeFolder() => _folder = Directory.CreateTempSubdirectory("pinned").FullName;

    [TearDown]
    public void RemoveFolder() => Directory.Delete(_folder, recursive: true);

    private static PinnedFile Voice(params string[] addresses) =>
        new("voice.bin", Tested.Length, Convert.ToHexString(SHA256.HashData(Tested)), addresses) { Patience = TimeSpan.FromMilliseconds(300) };

    /// <summary>A server that gives an answer for each address and keeps a list of what it was asked.</summary>
    private sealed class Server(Func<string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(answer(Asked[^1]));
        }
    }

    private static HttpResponseMessage Gives(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    /// <summary>The address goes in as text, as from a real server: .NET then reads it in its own way.</summary>
    private static HttpResponseMessage SendsOnTo(string address)
    {
        var answer = new HttpResponseMessage(HttpStatusCode.Found);
        answer.Headers.TryAddWithoutValidation("Location", address);
        return answer;
    }

    /// <summary>Gives a few bytes, and then nothing more.</summary>
    private sealed class Stops : MemoryStream
    {
        private bool _began;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_began) await Task.Delay(Timeout.Infinite, ct);
            _began = true;
            Tested.AsMemory(0, 100).CopyTo(buffer);
            return 100;
        }
    }

    [Test]
    public async Task TheTestedFileIsKept_AndProgressIsTold()
    {
        long arrived = 0;
        using var http = new HttpClient(new Server(_ => Gives(Tested)));
        await Voice(First).FetchAsync(http, Here, n => arrived = n, default);
        Assert.That(File.ReadAllBytes(Here), Is.EqualTo(Tested));
        Assert.That(arrived, Is.EqualTo(Tested.Length));
        Assert.That(Directory.GetFiles(_folder), Has.Length.EqualTo(1));
    }

    [Test]
    public void AReplacedFileIsRefused_AndNothingIsLeftBehind()
    {
        foreach (byte[] other in new byte[][] { [.. Enumerable.Reverse(Tested)], Tested[..^1], [.. Tested, 1], [] })
        {
            using var http = new HttpClient(new Server(_ => Gives(other)));
            Assert.ThrowsAsync<InvalidDataException>(() => Voice(First).FetchAsync(http, Here, null, default));
            Assert.That(Directory.GetFiles(_folder), Is.Empty);
        }
    }

    [Test]
    public async Task WhenOnePlaceFails_TheNextIsAsked()
    {
        foreach (var fails in new Func<HttpResponseMessage>[]
        {
            () => Gives([.. Enumerable.Reverse(Tested)]),
            () => new HttpResponseMessage(HttpStatusCode.NotFound),
            () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Stops()) }
        })
        {
            var server = new Server(address => address == First ? fails() : Gives(Tested));
            using var http = new HttpClient(server);
            await Voice(First, Second).FetchAsync(http, Here, null, default);
            Assert.That(server.Asked, Is.EqualTo(new[] { First, Second }));
            Assert.That(File.ReadAllBytes(Here), Is.EqualTo(Tested));
        }
    }

    [Test]
    public async Task RedirectsBetweenKnownServersAreFollowed()
    {
        var server = new Server(address => address == First ? SendsOnTo("/files/voice.bin")
            : address.StartsWith("https://huggingface.co", StringComparison.Ordinal) ? SendsOnTo("https://us.aws.cdn.hf.co/x?key=1") : Gives(Tested));
        using (var http = new HttpClient(server)) await Voice(First).FetchAsync(http, Here, null, default);
        Assert.That(server.Asked, Has.Count.EqualTo(3));
    }

    /// <summary>
    /// The kind of address Hugging Face sends its big files from. It writes "~" as "%7E", and .NET then takes the whole
    /// address for the server's name when it is joined to the one that was asked.
    /// </summary>
    [Test]
    public async Task AnAddressWithACharacterWrittenOutIsFollowed()
    {
        const string Big = "https://us.aws.cdn.hf.co/files/5c5b211a?filename=%22voice.bin%22&signature=a%7Eb";
        var server = new Server(address => address == First ? SendsOnTo(Big) : Gives(Tested));
        using var http = new HttpClient(server);
        await Voice(First).FetchAsync(http, Here, null, default);
        Assert.That(server.Asked, Is.EqualTo(new[] { First, Big.Replace("%7E", "~") }));
    }

    [Test]
    public void RedirectsToOtherServersAreRefused()
    {
        foreach (string elsewhere in new[] { "https://example.com/voice.bin", "http://huggingface.co/voice.bin", "https://nothf.co/voice.bin", "https://huggingface.co:8443/voice.bin" })
        {
            var sendsAway = new Server(_ => SendsOnTo(elsewhere));
            using var http = new HttpClient(sendsAway);
            Assert.ThrowsAsync<InvalidOperationException>(() => Voice(First).FetchAsync(http, Here, null, default), elsewhere);
            Assert.That(sendsAway.Asked, Is.EqualTo(new[] { First }), elsewhere);
        }
        using (var http = new HttpClient(new Server(_ => SendsOnTo(First))))
            Assert.ThrowsAsync<InvalidOperationException>(() => Voice(First).FetchAsync(http, Here, null, default), "round and round");
    }

    [Test]
    public void StoppingTheDownloadAsksNobodyElse()
    {
        using var stop = new CancellationTokenSource();
        var server = new Server(_ => Gives(Tested));
        using var http = new HttpClient(server);
        Assert.CatchAsync<OperationCanceledException>(() => Voice(First, Second).FetchAsync(http, Here, _ => stop.Cancel(), stop.Token));
        Assert.That(server.Asked, Is.EqualTo(new[] { First }));
        Assert.That(Directory.GetFiles(_folder), Is.Empty);
    }

    private static IEnumerable<PinnedFile> All =>
        Enum.GetValues<ParakeetModelChoice>().SelectMany(VoicePackFiles.For).Append(VoicePackFiles.SpeechDetection);

    [Test]
    public void TheVoicePackComesFromWhereNobodyCanReplaceIt()
    {
        foreach (var choice in Enum.GetValues<ParakeetModelChoice>())
            Assert.That(VoicePackFiles.For(choice).Select(f => f.Name), Is.EquivalentTo(BensonPaths.ParakeetRequiredFiles));
        foreach (var file in All)
        {
            Assert.That(file.Addresses[0], Does.Match(@"^https://huggingface\.co/[^/]+/[^/]+/resolve/[0-9a-f]{40}/" + Regex.Escape(file.Name) + "$"));
            Assert.That(file.Sha256, Does.Match("^[0-9a-f]{64}$"));
        }
        Assert.That(ParakeetModelChoice.EnglishV2.ApproxDownloadLabel(), Is.EqualTo("~630 MB"));
        Assert.That(ParakeetModelChoice.MultilingualV3.ApproxDownloadLabel(), Is.EqualTo("~640 MB"));
    }

    [Test, Explicit("asks the real servers")]
    public async Task TheRealFilesAreStillThere()
    {
        using var http = new HttpClient();
        foreach (var file in All)
            foreach (string address in file.Addresses)
            {
                using var answer = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead);
                Assert.That(answer.Content.Headers.ContentLength, Is.EqualTo(file.Bytes), address);
            }
    }
}
