using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Benson.Core.Models;
using Benson.Core.Phone;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public sealed class PhoneTests
{
    // ---------------- a stand-in for the page ----------------

    /// <summary>Does what phone.html does, over the real connection.</summary>
    private sealed class Phone(HttpClient http, int port)
    {
        public string Id = "", Start = "";
        public byte[] Key = [];
        private long _last = 1_000;

        public static Task<Phone> Paired(Rig rig, string name = "iPhone") => Paired(rig.Http, rig.Desk.Port, rig.Desk.NewCode("http://127.0.0.1"), name);

        public static async Task<Phone> Paired(HttpClient http, int port, string code, string name)
        {
            var phone = new Phone(http, port);
            var got = await phone.Ask(new JsonObject { ["op"] = "pair", ["name"] = name }, "pair", PhoneSeal.Bytes(code[(code.IndexOf("#p=") + 3)..])!);
            (phone.Id, phone.Key, phone.Start) = ((string)got!["id"]!, PhoneSeal.Bytes((string)got["key"]!)!, (string)got["s"]!);
            return phone;
        }

        public Task<JsonObject?> Ask(string op, params (string Name, JsonNode? Value)[] more)
        {
            var ask = new JsonObject { ["op"] = op };
            foreach (var (name, value) in more) ask[name] = value?.DeepClone();
            return Ask(ask, Id, Key);
        }

        public async Task<JsonObject?> Ask(JsonObject ask, string id, byte[] key)
        {
            long number = ++_last;
            ask["n"] = number;
            ask["s"] = Start;
            var (status, body) = await Send(id, PhoneSeal.Seal(key, $"ask:{id}", Encoding.UTF8.GetBytes(ask.ToJsonString())));
            if (status != HttpStatusCode.OK) return null;
            byte[]? plain = PhoneSeal.Open(key, $"answer:{id}:{number}", body);
            Assert.That(plain, Is.Not.Null, "sealed to this request");
            return JsonNode.Parse(plain!) as JsonObject;
        }

        public async Task<(HttpStatusCode, byte[])> Send(string id, byte[] body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/m") { Content = new ByteArrayContent(body) };
            request.Headers.Add("X-Benson-Phone", id);
            using var reply = await http.SendAsync(request);
            return (reply.StatusCode, await reply.Content.ReadAsByteArrayAsync());
        }

        /// <summary>What it shows now.</summary>
        public async Task<JsonObject> Look() => (await Ask("look", ("v", -1)))!;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Rig : IDisposable
    {
        public readonly NameCheckTests.TempFolder Folder = new();
        public readonly InMemorySecretStore Secrets = new();
        public readonly AppState State;
        public readonly PhoneDesk Desk;
        public readonly Clock Clock = new();
        public readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(40) };
        public readonly List<string> Said = [];
        public readonly List<bool> Answers = [];
        public int Stops;

        public Rig(bool hears = true)
        {
            State = Folder.NewState(Secrets);
            Desk = New(hears);
            Assert.That(Desk.Open(0, onlyFromHere: true), Is.True);
        }

        public PhoneDesk New(bool hears = true) => new(State, Secrets, Hands(hears), Path.Combine(Folder.Path, "phones.json"), Clock);

        public PhoneDesk.Hands Hands(bool hears = true) => new(
            Said.Add, () => Stops++, yes => { Answers.Add(yes); State.PendingConfirmation = null; },
            _ => Task.FromResult<byte[]?>([1, 2, 3]),
            hears ? (samples, _) => Task.FromResult<string?>($"{samples.Length} samples, the first {samples[0]}") : null);

        public void Dispose() { Desk.Dispose(); Http.Dispose(); Folder.Dispose(); }
    }

    private static PendingConfirmation Sends => new("Send this message?", "", "On my way", IsMessage: true);
    private static PendingConfirmation Opens => new("Open example.com?", "", "https://example.com") { OnlyOpens = true };
    private static string? Problem(JsonObject? answer) => (string?)answer?["problem"];
    private static int AskedId(JsonObject shown) => (int)shown["ask"]!["id"]!;

    // ---------------- the seal ----------------

    [Test]
    public void TheSealIsTheOneOfThePageAndOfTheMac()
    {
        var examples = JsonNode.Parse(SharedFile("phone.json"))!["seals"]!.AsArray();
        Assert.That(examples, Has.Count.GreaterThan(2));
        foreach (var e in examples)
        {
            string about = (string)e!["about"]!;
            byte[] key = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes((string)e["keyFrom"]!)), text = Encoding.UTF8.GetBytes((string)e["text"]!), packed = PhoneSeal.Bytes((string)e["sealed"]!)!;
            Assert.That(PhoneSeal.Text(PhoneSeal.Seal(key, about, text, PhoneSeal.Bytes((string)e["nonce"]!)!)), Is.EqualTo((string)e["sealed"]!));
            Assert.That(PhoneSeal.Open(key, about, packed), Is.EqualTo(text));
            Assert.That(PhoneSeal.Open(key, about + "0", packed), Is.Null, "for something else");
            for (int i = 0; i < packed.Length; i += 7)
            {
                byte[] changed = [.. packed];
                changed[i] ^= 1;
                Assert.That(PhoneSeal.Open(key, about, changed), Is.Null, $"byte {i} changed");
            }
        }
    }

    private static string SharedFile(string name)
    {
        for (var at = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); at is not null; at = at.Parent)
            if (Path.Combine(at.FullName, "Tests", "Shared", name) is var path && File.Exists(path)) return File.ReadAllText(path);
        throw new FileNotFoundException(name);
    }

    // ---------------- pairing ----------------

    [Test]
    public async Task ACodePairsOnePhoneOnce()
    {
        using var rig = new Rig();
        string code = rig.Desk.NewCode("http://192.168.1.5:47113");
        Assert.That(code, Does.Match(@"^http://192\.168\.1\.5:47113/#p=[\w-]{43}$"));
        byte[] key = PhoneSeal.Bytes(code[^43..])!;
        var first = new Phone(rig.Http, rig.Desk.Port);
        var got = await first.Ask(new JsonObject { ["op"] = "pair", ["name"] = "  My\nphone " }, "pair", key);
        Assert.That((string?)got?["id"], Is.Not.Empty);
        Assert.That(rig.Desk.Phones.Single().Name, Is.EqualTo("Myphone"));
        Assert.That(await new Phone(rig.Http, rig.Desk.Port).Ask(new JsonObject { ["op"] = "pair" }, "pair", key), Is.Null, "the code is used up");
        Assert.That(rig.Desk.Phones, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ACodeDiesAfterFiveMinutes_AndANewOneReplacesIt()
    {
        using var rig = new Rig();
        byte[] KeyOf(string code) => PhoneSeal.Bytes(code[^43..])!;
        async Task<bool> Pairs(byte[] key) => await new Phone(rig.Http, rig.Desk.Port).Ask(new JsonObject { ["op"] = "pair" }, "pair", key) is not null;
        byte[] old = KeyOf(rig.Desk.NewCode("http://a")), now = KeyOf(rig.Desk.NewCode("http://a"));
        Assert.That(await Pairs(old), Is.False);
        rig.Clock.Now += PhoneDesk.CodeLife;
        Assert.That(await Pairs(now), Is.False);
        Assert.That(await Pairs(KeyOf(rig.Desk.NewCode("http://a"))), Is.True);
    }

    [Test]
    public async Task PairedPhonesStayPaired_AndTheFileAloneOpensNothing()
    {
        using var rig = new Rig();
        var phone = await Phone.Paired(rig);
        string file = File.ReadAllText(Path.Combine(rig.Folder.Path, "phones.json"));
        Assert.That(file, Does.Contain("iPhone").And.Not.Contain(PhoneSeal.Text(phone.Key)).And.Not.Contain(Convert.ToBase64String(phone.Key)));
        rig.Desk.Close();
        using var later = rig.New();
        Assert.That(later.Open(0, onlyFromHere: true), Is.True);
        var again = new Phone(rig.Http, later.Port) { Id = phone.Id, Key = phone.Key, Start = phone.Start };
        var answer = await again.Ask("look");
        Assert.That((string?)answer?["s"], Is.Not.Null.And.Not.EqualTo(phone.Start), "it learns the new start first");
        again.Start = (string)answer!["s"]!;
        Assert.That((await again.Look())["lines"], Is.Not.Null);
        rig.Secrets.Delete(SecretAccount.Phones);
        Assert.That(rig.New().Phones, Is.Empty, "without the secret they are strangers");
    }

    [Test]
    public async Task ARemovedPhoneIsAStranger_EvenWhileItWaits()
    {
        using var rig = new Rig();
        var phone = await Phone.Paired(rig);
        int has = (int)(await phone.Look())["v"]!;
        var waiting = phone.Ask("look", ("v", has));
        await Task.Delay(100);
        rig.Desk.Remove(rig.Desk.Phones.Single());
        Assert.That(Problem(await waiting), Is.EqualTo("removed"));
        Assert.That(await phone.Ask("say", ("text", "open notes")), Is.Null);
        Assert.That(rig.Said, Is.Empty);
    }

    // ---------------- strangers ----------------

    [Test]
    public async Task WithoutTheKeyNothingHappens_AndNothingCountsTwice()
    {
        using var rig = new Rig();
        var phone = await Phone.Paired(rig);
        byte[] Say(byte[] key, string about, long number, string start) => PhoneSeal.Seal(key, about, Encoding.UTF8.GetBytes(new JsonObject { ["op"] = "say", ["text"] = "open notes", ["n"] = number, ["s"] = start }.ToJsonString()));
        async Task<HttpStatusCode> Status(string id, byte[] body) => (await phone.Send(id, body)).Item1;
        Assert.That(await Status(phone.Id, Say(RandomNumberGenerator.GetBytes(32), $"ask:{phone.Id}", 5_000, phone.Start)), Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await Status("somebody", Say(phone.Key, "ask:somebody", 5_000, phone.Start)), Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await Status(phone.Id, Say(phone.Key, $"answer:{phone.Id}:5000", 5_000, phone.Start)), Is.EqualTo(HttpStatusCode.Forbidden), "an answer sent back is no request");
        await Status(phone.Id, Say(phone.Key, $"ask:{phone.Id}", 5_000, "an earlier start"));
        Assert.That(rig.Said, Is.Empty);
        byte[] real = Say(phone.Key, $"ask:{phone.Id}", 5_000, phone.Start);
        await Status(phone.Id, real);
        await Status(phone.Id, real);
        Assert.That(rig.Said, Is.EqualTo(new[] { "open notes" }), "what was overheard can't be sent again");
    }

    [Test]
    public async Task OldNumbersStayUsed_HoweverManyCameAfter()
    {
        using var rig = new Rig();
        var phone = await Phone.Paired(rig);
        byte[] body = PhoneSeal.Seal(phone.Key, $"ask:{phone.Id}", Encoding.UTF8.GetBytes(new JsonObject { ["op"] = "say", ["text"] = "once", ["n"] = 1, ["s"] = phone.Start }.ToJsonString()));
        await rig.Desk.SealedAsync(phone.Id, body, default);
        for (int i = 2; i < 1_200; i++)
            await rig.Desk.SealedAsync(phone.Id, PhoneSeal.Seal(phone.Key, $"ask:{phone.Id}", Encoding.UTF8.GetBytes($$"""{"op":"stop","n":{{i}},"s":"{{phone.Start}}"}""")), default);
        await rig.Desk.SealedAsync(phone.Id, body, default);
        Assert.That(rig.Said, Has.Count.EqualTo(1));
        Assert.That(rig.Stops, Is.EqualTo(1_198));
    }

    [TestCase("127.0.0.1", true)]
    [TestCase("192.168.1.20", true)]
    [TestCase("10.0.0.4", true)]
    [TestCase("172.16.0.1", true)]
    [TestCase("172.32.0.1", false)]
    [TestCase("100.101.102.103", true)]
    [TestCase("100.128.0.1", false)]
    [TestCase("8.8.8.8", false)]
    [TestCase("::ffff:192.168.1.20", true)]
    [TestCase("::ffff:8.8.8.8", false)]
    [TestCase("fe80::1", true)]
    [TestCase("fd00::1", true)]
    [TestCase("2001:4860:4860::8888", false)]
    public void OnlyTheOwnNetworkGetsIn(string address, bool isNear) => Assert.That(PhoneServer.IsNear(IPAddress.Parse(address)), Is.EqualTo(isNear));

    [TestCase("192.168.1.5:47113", true)]
    [TestCase("[::1]:47113", true)]
    [TestCase("localhost:47113", true)]
    [TestCase("desk.tail1234.ts.net:47113", true)]
    [TestCase("evil.example", false)]
    [TestCase("ts.net.evil.example:47113", false)]
    [TestCase("", false)]
    public void APageOfSomebodyElseCantUseThisServer(string host, bool isOurs) => Assert.That(PhoneServer.IsOurs(host), Is.EqualTo(isOurs));

    [TestCase("GET / HTTP/1.1\r\nHost: evil.example", "400")]
    [TestCase("GET / HTTP/1.1", "400")]
    [TestCase("GET /m HTTP/1.1\r\nHost: localhost", "404")]
    [TestCase("GET /../phones.json HTTP/1.1\r\nHost: localhost", "404")]
    [TestCase("PUT / HTTP/1.1\r\nHost: localhost", "400")]
    [TestCase("POST /m HTTP/1.1\r\nHost: localhost\r\nTransfer-Encoding: chunked", "400")]
    [TestCase("POST /m HTTP/1.1\r\nHost: localhost\r\nContent-Length: 5\r\nContent-Length: 6", "400")]
    [TestCase("POST /m HTTP/1.1\r\nHost: localhost\r\nX-Benson-Phone: nobody\r\nContent-Length: 900000", "403")]
    [TestCase("POST /m HTTP/1.1\r\nHost: localhost\r\nX-Benson-Phone: pair\r\nContent-Length: 100", "403")]
    [TestCase("hello", "400")]
    public async Task WhatIsNoRequestIsTurnedAway(string head, string status)
    {
        using var rig = new Rig();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, rig.Desk.Port);
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(head + "\r\n\r\n"));
        using var reader = new StreamReader(client.GetStream());
        Assert.That(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)), Does.Contain($" {status} "));
    }

    [Test]
    public async Task ThePageBringsEverythingItselfAndRunsNothingElse()
    {
        using var rig = new Rig();
        using var reply = await rig.Http.GetAsync($"http://127.0.0.1:{rig.Desk.Port}/");
        string page = await reply.Content.ReadAsStringAsync(), policy = reply.Headers.GetValues("Content-Security-Policy").Single();
        Assert.That(page, Does.Contain("<title>Benson</title>").And.Not.Contain("https://").And.Not.Contain("\r"));
        string script = page[(page.IndexOf("<script>") + 8)..page.IndexOf("</script>")];
        Assert.That(policy, Does.Contain("default-src 'none'").And.Contain($"'sha256-{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script)))}'").And.Contain("connect-src 'self';"));
        Assert.That(page.Split("<script").Length, Is.EqualTo(2));
        Assert.That((await rig.Http.GetByteArrayAsync($"http://127.0.0.1:{rig.Desk.Port}/icon.png"))[1..4], Is.EqualTo("PNG"u8.ToArray()));
    }

    // ---------------- saying and seeing ----------------

    [Test]
    public async Task WhatIsSaidThereIsDoneHere_AndTheAnswerComesBack()
    {
        using var rig = new Rig();
        var phone = await Phone.Paired(rig);
        Assert.That(Problem(await phone.Ask("say", ("text", " what's on my list? "))), Is.Null);
        Assert.That(rig.Said, Is.EqualTo(new[] { "what's on my list?" }));
        rig.State.Phase = JarvisPhase.Thinking;
        var shown = await phone.Look();
        Assert.That(((bool)shown["busy"]!, (string?)shown["now"]), Is.EqualTo((true, "Thinking")));
        rig.State.ReplyText = "Milk";
        rig.State.ReplyText = "Milk and stamps.";
        rig.State.Phase = JarvisPhase.Sleeping;
        shown = await phone.Look();
        Assert.That(shown["lines"]!.AsArray().Select(l => $"{l!["who"]}: {l["text"]}"), Is.EqualTo(new[] { "you: what's on my list?", "benson: Milk and stamps." }));
        Assert.That((bool)shown["busy"]!, Is.False);
    }

    [Test]
    public async Task ATaskWithoutWordsStillSaysThatItIsDone()
    {
        using var rig = new Rig();
        var phone = await Phone.Paired(rig);
        await phone.Ask("say", ("text", "open notes"));
        rig.State.Phase = JarvisPhase.Acting;
        rig.State.Phase = JarvisPhase.Sleeping;
        Assert.That((string?)(await phone.Look())["lines"]!.AsArray().Last()!["text"], Is.EqualTo("Done."));
        await phone.Ask("say", ("text", "add milk to my list"));
        rig.State.BarNote = "Added to your list: Milk";
        rig.State.Phase = JarvisPhase.Acting;
        rig.State.Phase = JarvisPhase.Sleeping;
        Assert.That((await phone.Look())["lines"]!.AsArray().Select(l => (string?)l!["text"]), Is.EqualTo(new[] { "open notes", "Done.", "add milk to my list", "Added to your list: Milk" }));
    }

    [TestCase("stop", "Stopped.")]
    [TestCase("answer", "OK, I left it.")]
    public async Task WhatWasStoppedOrTurnedDownIsNotCalledDone(string how, string ending)
    {
        using var rig = new Rig();
        var phone = await Phone.Paired(rig);
        await phone.Ask("say", ("text", "write to Sam"));
        rig.State.Phase = JarvisPhase.Confirming;
        rig.State.PendingConfirmation = Sends;
        await phone.Ask(how, ("id", AskedId(await phone.Look())), ("yes", false));
        rig.State.Phase = JarvisPhase.Sleeping;
        Assert.That((string?)(await phone.Look())["lines"]!.AsArray().Last()!["text"], Is.EqualTo(ending));
    }

    [Test]
    public async Task NewsComesAtOnce_AndWhatMeansNothingToThePhoneIsNoNews()
    {
        using var rig = new Rig();
        var phone = await Phone.Paired(rig);
        int has = (int)(await phone.Look())["v"]!;
        var waiting = phone.Ask("look", ("v", has));
        rig.State.IsHoldingForVoice = true;
        rig.State.IsHoldingForVoice = false;
        await Task.Delay(250);
        Assert.That(waiting.IsCompleted, Is.False);
        rig.State.Phase = JarvisPhase.Acting;
        Assert.That((bool)(await waiting.WaitAsync(TimeSpan.FromSeconds(2)))!["busy"]!, Is.True);
    }

    [Test]
    public async Task ALockedComputerTakesNoCommand()
    {
        using var rig = new Rig();
        var phone = await Phone.Paired(rig);
        rig.State.IsListeningPausedForLock = true;
        Assert.That(Problem(await phone.Ask("say", ("text", "open notes"))), Is.EqualTo("locked"));
        Assert.That(((bool)(await phone.Look())["locked"]!, rig.Said.Count), Is.EqualTo((true, 0)));
    }

    [Test]
    public async Task StopScreenAndSpeech()
    {
        using var rig = new Rig();
        var phone = await Phone.Paired(rig);
        await phone.Ask("stop");
        Assert.That(rig.Stops, Is.EqualTo(1));
        var seen = (await phone.Ask("screen"))!;
        Assert.That((string?)seen["jpeg"], Is.EqualTo("AQID"));
        var again = (await phone.Ask("screen", ("have", (string?)seen["p"])))!;
        Assert.That(((bool?)again["same"], again["jpeg"]), Is.EqualTo(((bool?)true, (JsonNode?)null)), "nothing has changed, so nothing is sent");
        Assert.That((string?)(await phone.Ask("screen", ("have", "another")))!["jpeg"], Is.EqualTo("AQID"));
        byte[] talk = new byte[2 * 60 * 16_000];
        talk[0] = 0x34;
        talk[1] = 0x12;
        Assert.That((string?)(await phone.Ask("hear", ("pcm", Convert.ToBase64String(talk))))!["text"], Is.EqualTo($"960000 samples, the first {0x1234}"), "a whole minute goes through");
        Assert.That(Problem(await phone.Ask("hear", ("pcm", "AAAA"))), Is.EqualTo("words"));
        using var deaf = new Rig(hears: false);
        Assert.That(Problem(await (await Phone.Paired(deaf)).Ask("hear", ("pcm", Convert.ToBase64String(talk)))), Is.EqualTo("deaf"));
    }

    // ---------------- yes and no ----------------

    [Test]
    public async Task NoAlwaysCounts_YesNeedsMoreThanThePhone()
    {
        using var rig = new Rig();
        var phone = await Phone.Paired(rig);
        rig.State.PendingConfirmation = Sends;
        var shown = await phone.Look();
        Assert.That((string?)shown["ask"]!["takes"], Is.EqualTo("computer"));
        Assert.That((string?)shown["ask"]!["detail"], Is.EqualTo("On my way"));
        Assert.That(Problem(await phone.Ask("answer", ("id", AskedId(shown)), ("yes", true))), Is.EqualTo("computer"));
        foreach (string yes in new[] { "yes", "send it", "allow", "Benson, go ahead" })
            Assert.That(Problem(await phone.Ask("say", ("text", yes))), Is.EqualTo("press"), yes);
        Assert.That((rig.Said.Count, rig.Answers.Count), Is.EqualTo((0, 0)));
        Assert.That(Problem(await phone.Ask("answer", ("id", AskedId(shown)), ("yes", false))), Is.Null);
        Assert.That(rig.Answers, Is.EqualTo(new[] { false }));
    }

    [Test]
    public async Task ThePinIsForOpeningAPage_NotForSending()
    {
        using var rig = new Rig();
        var phone = await Phone.Paired(rig);
        Assert.That(Problem(await phone.Ask("guard", ("pin", "12"))), Is.EqualTo("pin"));
        var waiting = phone.Ask("look", ("v", (int)(await phone.Look())["v"]!));
        Assert.That(Problem(await phone.Ask("guard", ("pin", "4711"))), Is.Null);
        Assert.That((bool)(await waiting.WaitAsync(TimeSpan.FromSeconds(5)))!["pin"]!, Is.True, "the page hears of it, or its card would stay");
        Assert.That(Problem(await phone.Ask("guard", ("pin", "0000"))), Is.EqualTo("pin"), "whoever has the phone can't choose a new one");
        Assert.That(File.ReadAllText(Path.Combine(rig.Folder.Path, "phones.json")), Does.Not.Contain("4711"));
        rig.State.PendingConfirmation = Sends;
        var shown = await phone.Look();
        Assert.That(Problem(await phone.Ask("answer", ("id", AskedId(shown)), ("yes", true), ("pin", "4711"))), Is.EqualTo("computer"));
        rig.State.PendingConfirmation = Opens;
        shown = await phone.Look();
        Assert.That((string?)shown["ask"]!["takes"], Is.EqualTo("pin"));
        Assert.That(Problem(await phone.Ask("answer", ("id", AskedId(shown)), ("yes", true))), Is.EqualTo("pin"));
        Assert.That(Problem(await phone.Ask("answer", ("id", AskedId(shown)), ("yes", true), ("pin", "1234"))), Is.EqualTo("pin"));
        Assert.That(rig.Answers, Is.Empty);
        Assert.That(Problem(await phone.Ask("answer", ("id", AskedId(shown)), ("yes", true), ("pin", "4711"))), Is.Null);
        Assert.That(rig.Answers, Is.EqualTo(new[] { true }));
    }

    [Test]
    public async Task FiveWrongPinsLockIt_EvenWhenTheyComeAllAtOnce()
    {
        using var rig = new Rig();
        var phone = await Phone.Paired(rig);
        await phone.Ask("guard", ("pin", "4711"));
        rig.State.PendingConfirmation = Opens;
        int id = AskedId(await phone.Look());
        await Task.WhenAll(Enumerable.Range(0, 5).Select(i => phone.Ask("answer", ("id", id), ("yes", true), ("pin", $"100{i}"))));
        Assert.That(rig.Desk.Phones.Single().IsPinLocked, Is.True);
        Assert.That(Problem(await phone.Ask("answer", ("id", id), ("yes", true), ("pin", "4711"))), Is.EqualTo("computer"));
        Assert.That((string?)(await phone.Look())["ask"]!["takes"], Is.EqualTo("computer"));
        Assert.That(rig.Answers, Is.Empty);
    }

    [Test]
    public async Task AYesIsForTheQuestionThatWasShown()
    {
        using var rig = new Rig();
        var phone = await Phone.Paired(rig);
        await phone.Ask("guard", ("pin", "4711"));
        rig.State.PendingConfirmation = Opens;
        int id = AskedId(await phone.Look());
        rig.State.PendingConfirmation = Opens with { CommandPreview = "https://other.example" };
        Assert.That(Problem(await phone.Ask("answer", ("id", id), ("yes", true), ("pin", "4711"))), Is.EqualTo("gone"));
        rig.State.PendingConfirmation = null;
        Assert.That(Problem(await phone.Ask("answer", ("id", id + 1), ("yes", true), ("pin", "4711"))), Is.EqualTo("gone"));
        Assert.That(rig.Answers, Is.Empty);
    }

    // ---------------- Face ID ----------------

    /// <summary>What the phone's browser makes and signs.</summary>
    private sealed class Face
    {
        public const string Page = "https://desk.tail1234.ts.net:47113";
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public byte[] Client(string kind, string number, string page = Page) => Encoding.UTF8.GetBytes(new JsonObject { ["type"] = kind, ["challenge"] = number, ["origin"] = page, ["crossOrigin"] = false }.ToJsonString());

        public (string, JsonNode?)[] Made(string number, string page = Page) =>
            [("pass", "cGFzcw"), ("key", PhoneSeal.Text(_key.ExportSubjectPublicKeyInfo())), ("client", PhoneSeal.Text(Client("webauthn.create", number, page)))];

        public (string, JsonNode?)[] Signed(int id, string number, byte flags = 0x05, string page = Page, string host = "desk.tail1234.ts.net")
        {
            byte[] about = [.. SHA256.HashData(Encoding.UTF8.GetBytes(host)), flags, 0, 0, 0, 1], client = Client("webauthn.get", number, page);
            byte[] signature = _key.SignData([.. about, .. SHA256.HashData(client)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            return [("id", id), ("yes", true), ("about", PhoneSeal.Text(about)), ("client", PhoneSeal.Text(client)), ("signature", PhoneSeal.Text(signature))];
        }
    }

    private static async Task<string> Number(Phone phone, int id) => (string)(await phone.Ask("number", ("id", id)))!["number"]!;

    [Test]
    public async Task AFaceSaysYesToAnything_OnceAndToOneQuestion()
    {
        using var rig = new Rig();
        var phone = await Phone.Paired(rig);
        var face = new Face();
        Assert.That(Problem(await phone.Ask("guard", face.Made(await Number(phone, 0), "http://192.168.1.5:47113"))), Is.EqualTo("face"), "a page without a lock");
        Assert.That(Problem(await phone.Ask("guard", face.Made(await Number(phone, 0)))), Is.Null);
        rig.State.PendingConfirmation = Sends;
        var shown = await phone.Look();
        Assert.That((string?)shown["ask"]!["takes"], Is.EqualTo("face"));
        int id = AskedId(shown);
        async Task<string?> Try((string, JsonNode?)[] proof) => Problem(await phone.Ask("answer", proof));
        Assert.That(await Try([("id", id), ("yes", true)]), Is.EqualTo("face"), "no proof");
        Assert.That(await Try(face.Signed(id, PhoneSeal.Text(new byte[32]))), Is.EqualTo("face"), "a number of its own");
        Assert.That(await Try(face.Signed(id, await Number(phone, id), flags: 0x01)), Is.EqualTo("face"), "nobody was recognised");
        Assert.That(await Try(face.Signed(id, await Number(phone, id), page: "https://evil.example")), Is.EqualTo("face"));
        Assert.That(await Try(face.Signed(id, await Number(phone, id), host: "evil.example")), Is.EqualTo("face"));
        Assert.That(await Try(new Face().Signed(id, await Number(phone, id))), Is.EqualTo("face"), "another key");
        Assert.That(await Try(face.Signed(id, await Number(phone, id + 7))), Is.EqualTo("face"), "for another question");
        Assert.That(rig.Answers, Is.Empty);
        var right = face.Signed(id, await Number(phone, id));
        Assert.That(await Try(right), Is.Null);
        Assert.That(rig.Answers, Is.EqualTo(new[] { true }));
        rig.State.PendingConfirmation = Sends;
        Assert.That(await Try(right), Is.EqualTo("gone"));
        Assert.That(rig.Answers, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task HowAYesIsProvedIsChosenRightAfterPairing_OrNeverAgain()
    {
        using var rig = new Rig();
        var phone = await Phone.Paired(rig);
        rig.Clock.Now += PhoneDesk.SettingUp + TimeSpan.FromSeconds(1);
        Assert.That((bool)(await phone.Look())["new"]!, Is.False);
        Assert.That(Problem(await phone.Ask("guard", ("pin", "4711"))), Is.EqualTo("late"));
        Assert.That(Problem(await phone.Ask("guard", new Face().Made(await Number(phone, 0)))), Is.EqualTo("late"));
        Assert.That((rig.Desk.Phones.Single().HasPin, rig.Desk.Phones.Single().PassKey), Is.EqualTo((false, (byte[]?)null)));
    }

    // ---------------- the code on the screen, Tailscale ----------------

    [Test]
    public void TheCodeOnTheScreenIsAQrCode()
    {
        string folder = Environment.GetEnvironmentVariable("BENSON_QR_DIR") ?? "";
        foreach (int length in new[] { 1, 14, 15, 60, 84, 85, 122, 152, 180, 213, 251, 300, 410 })
        {
            string text = $"http://192.168.100.100:47113/#p={new string('k', 500)}"[..length];
            var code = QrCode.Of(text);
            Assert.That(code, Is.Not.Null, $"{length}");
            Assert.That((code!.Size - 17) % 4, Is.EqualTo(0));
            Assert.That((code[0, 0], code[1, 1], code[3, 3], code[7, 7]), Is.EqualTo((true, false, true, false)));
            if (folder.Length == 0) continue;
            var rows = Enumerable.Range(0, code.Size).Select(y => string.Concat(Enumerable.Range(0, code.Size).Select(x => code[x, y] ? '1' : '0')));
            File.WriteAllText(Path.Combine(folder, $"{length}.txt"), text + "\n" + string.Join('\n', rows) + "\n");
        }
        Assert.That(QrCode.Of(new string('x', 2_000)), Is.Null);
    }

    [Test]
    public async Task TheCodeIsThereByItselfUntilAPhoneIs()
    {
        using var rig = new Rig();
        // Through Tailscale, so that nothing in the test listens on the network.
        rig.State.PhoneWay = PhoneWay.Tailscale;
        bool isTailscaleOn = false;
        var tailscale = new Tailscale((arguments, _) => Task.FromResult((0, arguments[0] != "status" ? "" : isTailscaleOn
            ? """{"BackendState":"Running","Self":{"DNSName":"desk.tail1234.ts.net."}}""" : """{"BackendState":"Stopped"}""")));
        using var remote = new PhoneRemote(rig.State, rig.Secrets, rig.Hands(), null, tailscale);
        async Task Until(Func<bool> isSo, string what)
        {
            for (int i = 0; i < 400 && !isSo(); i++) await Task.Delay(20);
            Assert.That(isSo(), Is.True, what);
        }
        await remote.SwitchAsync(true);
        Assert.That((remote.ShowsCode, remote.Code), Is.EqualTo((true, (string?)null)), "nobody looks at it");
        remote.Watch(true);
        await Until(() => remote.Problem is not null, "it says what is missing");
        Assert.That(remote.Code, Is.Null);
        isTailscaleOn = true;
        await Until(() => remote.Code is not null, "it looks again by itself");
        Assert.That(remote.Problem, Is.Null);
        string first = remote.Code!;
        Assert.That(first, Does.StartWith("https://desk.tail1234.ts.net:"));
        remote.Watch(false);
        Assert.That(remote.Code, Is.Null);
        remote.Watch(true);
        await Until(() => remote.Code is not null, "a new one");
        Assert.That(remote.Code, Is.Not.EqualTo(first), "a code nobody looks at is no longer good");
        await Phone.Paired(rig.Http, new Uri(remote.Code!).Port, remote.Code!, "iPhone");
        Assert.That((remote.ShowsCode, remote.Code), Is.EqualTo((false, (string?)null)), "it makes room for the phone");
        remote.Add();
        await Until(() => remote.Code is not null, "one more");
        remote.Watch(false);
        remote.Watch(true);
        Assert.That(remote.ShowsCode, Is.False, "only for that click");
        remote.Remove(remote.Phones.Single());
        await Until(() => remote.Code is not null, "without a phone it is there again");
        await remote.SwitchAsync(false);
        Assert.That((remote.ShowsCode, remote.Code), Is.EqualTo((false, (string?)null)));
    }

    [Test]
    public async Task TailscaleIsAskedForOneAddressAndGivesItBack()
    {
        var asked = new List<string>();
        (int, string) answer = (0, """{"BackendState":"Running","Self":{"DNSName":"desk.tail1234.ts.net."}}""");
        var tailscale = new Tailscale((arguments, _) => { asked.Add(string.Join(' ', arguments)); return Task.FromResult(answer); });
        Assert.That(await tailscale.LookAsync(default), Is.EqualTo(new Tailscale.State(true, "desk.tail1234.ts.net")));
        Assert.That(await tailscale.OpenAsync(47113, default), Is.Null);
        await tailscale.CloseAsync(47113, default);
        Assert.That(asked, Is.EqualTo(new[] { "status --json", "serve --bg --https=47113 http://127.0.0.1:47113", "serve --https=47113 off" }));
        answer = (0, """{"BackendState":"Stopped","Self":{"DNSName":"desk.tail1234.ts.net."}}""");
        Assert.That(await tailscale.LookAsync(default), Is.EqualTo(new Tailscale.State(true, null)));
        answer = (1, "Serve is not enabled on your tailnet.");
        Assert.That(await tailscale.LookAsync(default), Is.EqualTo(new Tailscale.State(true, null)));
        Assert.That(await tailscale.OpenAsync(47113, default), Does.Contain("not enabled"));
        answer = (-1, "");
        Assert.That((await tailscale.LookAsync(default)).IsThere, Is.False);
    }
}
