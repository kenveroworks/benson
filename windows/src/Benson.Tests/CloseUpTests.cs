using System.Text.Json.Nodes;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Vision;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;

namespace Benson.Tests;

/// <summary>What the model wants to see larger, and points that it takes up again when the picture has another size.</summary>
public class CloseUpTests
{
    private static CapturedFrame Frame(double wide = 1280) =>
        new([1], new RectD(0, 0, 1920, 1080), new SizeD(wide, wide * 9 / 16), 1, 1, false, 0);

    // A screen of 1920 x 1080 in a picture of 1280 x 720. The part is a tenth larger on each side.
    [TestCase(100, 100, 400, 200, 90, 120, 720, 360, TestName = "a part by its corner")]
    [TestCase(1100, 600, 300, 200, 1380, 720, 540, 360, TestName = "by its corner it would reach over the edge, around its middle not")]
    [TestCase(1000, 640, 300, 200, 1380, 720, 540, 360, TestName = "over the edge either way: the corner of the screen")]
    [TestCase(20, 540, 1240, 30, 0, 765, 1920, 135, TestName = "a strip as wide as the screen")]
    [TestCase(600, 300, null, null, 516, 234, 768, 432, TestName = "only a point")]
    public void ThePartIsGivenByItsCornerAndSize(double x, double y, double? w, double? h, double left, double top, double wide, double high)
    {
        Assert.That(Rounded(CloseUp.Region(Frame(), x, y, w, h, ModelCoordinateSpace.Pixels)), Is.EqualTo(new RectD(left, top, wide, high)));
    }

    private static RectD Rounded(RectD r) => new(Math.Round(r.X, 2), Math.Round(r.Y, 2), Math.Round(r.Width, 2), Math.Round(r.Height, 2));

    [Test]
    public void APartInSharesOfThePictureIsTheSamePart()
    {
        var frame = Frame();
        var part = Rounded(CloseUp.Region(frame, 320, 180, 256, 144, ModelCoordinateSpace.Pixels));
        Assert.That(Rounded(CloseUp.Region(frame, 250, 250, 200, 200, ModelCoordinateSpace.Normalized1000)), Is.EqualTo(part));
        Assert.That(Rounded(CloseUp.Region(frame, 0.25, 0.25, 0.2, 0.2, ModelCoordinateSpace.Normalized1)), Is.EqualTo(part));
    }

    [Test]
    public void SmallPrintIsMadeLargerAndNoPictureTooLarge()
    {
        Assert.That(VisionMath.CloseUpScale(240, 135), Is.EqualTo(3));
        Assert.That(VisionMath.CloseUpScale(1920, 135), Is.EqualTo(1));
        Assert.That(VisionMath.CloseUpScale(3840, 200), Is.EqualTo(0.5));
        Assert.That(VisionMath.CloseUpScale(1000, 800), Is.EqualTo(Math.Sqrt(1.5)).Within(0.001));
        Assert.That(VisionMath.ClampRetinaCrop(new RectD(1920, 0, 1920, 1080), new PointD(3800, 20), new SizeD(1900, 60)), Is.EqualTo(new RectD(1940, 0, 1900, 90)));
    }

    private static readonly SizeD Small = new(1280, 720), Large = new(1920, 1080);

    [Test]
    public void APointFromAPictureOfAnotherSizeIsMeantWhereItWas()
    {
        var points = new GivenPoints();
        var click = new ActionStep { Op = "click", X = 988, Y = 148 };
        Assert.That(points.InThisPicture(click, Large, []), Is.EqualTo(click), "a new point");
        for (int i = 0; i < 2; i++)
            Assert.That(points.InThisPicture(click with { X = 990 }, Small, []), Is.EqualTo(click with { X = 660, Y = 99 }), "it takes it up again");
        Assert.That(points.InThisPicture(click with { X = 660, Y = 99 }, Small, []), Is.EqualTo(click with { X = 660, Y = 99 }), "that one is in this picture");
        Assert.That(points.InThisPicture(click, Large, []), Is.EqualTo(click), "and this one in the large one");
        Assert.That(points.InThisPicture(click with { X = 980 }, Small, []), Is.EqualTo(click with { X = 980 }), "another point");
    }

    [Test]
    public void APointThatIsAControlsMiddleNowIsFromTheNewList()
    {
        var points = new GivenPoints();
        points.Add(new PointD(700, 300), Small);
        var click = new ActionStep { Op = "click", X = 700, Y = 300 };
        Assert.That(points.InThisPicture(click, Large, [new PointD(701.5, 298)]), Is.EqualTo(click));
        Assert.That(new GivenPoints().InThisPicture(click, SizeD.Zero, []), Is.EqualTo(click), "no picture, or points that are shares of it");
    }

    [Test]
    public void BothEndsOfADragAndTheSizeOfAPartGoAlong()
    {
        var points = new GivenPoints();
        points.Add(new PointD(300, 150), Large);
        points.Add(new PointD(900, 600), Large);
        Assert.That(points.InThisPicture(new ActionStep { Op = "drag", X = 300, Y = 150, EndX = 900, EndY = 600 }, Small, []), Is.EqualTo(new ActionStep { Op = "drag", X = 200, Y = 100, EndX = 600, EndY = 400 }));
        Assert.That(points.InThisPicture(new ActionStep { Op = "drag", X = 40, Y = 50, EndX = 900, EndY = 600 }, Small, []), Is.EqualTo(new ActionStep { Op = "drag", X = 40, Y = 50, EndX = 600, EndY = 400 }));
        Assert.That(points.InThisPicture(new ActionStep { Op = "zoom", X = 300, Y = 150, Width = 600, Height = 90 }, Small, []), Is.EqualTo(new ActionStep { Op = "zoom", X = 200, Y = 100, Width = 400, Height = 60 }));
    }

    [Test]
    public void EveryClientSendsBothPicturesAndOnlyAsLongAsTheyAreKept()
    {
        var message = new ConversationMessage(ConversationRole.User, "look", imageBase64: "AAAA", imageWidth: 1280, imageHeight: 720) { CloseUpBase64 = "BBBB" };
        var payload = new LLMRequestPayload("system", [message], "claude-haiku-5-5", "k", ModelTier.Vision, ReasoningEffortLevel.Medium);
        string anthropic = AnthropicClient.BuildRequestNode(payload).ToJsonString();
        Assert.That(anthropic.IndexOf("AAAA", StringComparison.Ordinal), Is.GreaterThan(0).And.LessThan(anthropic.IndexOf("BBBB", StringComparison.Ordinal)));
        var merged = AnthropicClient.NormalizeAlternatingMessages([message, new ConversationMessage(ConversationRole.User, "and?")]);
        Assert.That(merged.Single().PicturesBase64(), Is.EqualTo(new[] { "AAAA", "BBBB" }));
        Assert.That(message.Clone().PicturesBase64(), Is.EqualTo(new[] { "AAAA", "BBBB" }));
        message.ClearImage();
        Assert.That(message.PicturesBase64(), Is.Empty);
    }

    private static WritingModel.Piece[] Plan(string actions, bool done = false) => [new(0, $$"""{"actions":[{{actions}}],"more_steps":{{(done ? "false" : "true")}}}""")];

    private static LoopTests.Desk Desk(Func<int, WritingModel.Piece[]> answer)
    {
        var desk = new LoopTests.Desk(answer);
        desk.Vision.Screen = new RectD(0, 0, 1920, 1080);
        desk.App.Set([.. Enumerable.Range(1, 12).Select(i => Button($"Tool {i}", 20 + i * 90, 10))]);
        desk.Input.WhenClicked = _ => desk.App.Picture++;
        return desk;
    }

    [Test, CancelAfter(30_000)]
    public async Task ACloseUpIsASecondPictureAndPointsStayInTheFirst()
    {
        using var desk = Desk(n => n switch
        {
            1 => Plan("""{"op":"zoom","x":100,"y":100,"width":400,"height":200}"""),
            2 => Plan("""{"op":"click","x":440,"y":312}""", done: true),
            _ => Plan("", done: true)
        });

        await desk.Do("press the small sign beside the total");

        Assert.That(desk.Vision.CloseUps, Is.EqualTo(new[] { new RectD(90, 120, 720, 360) }));
        string told = desk.Model.Asked(2);
        Assert.That(told, Does.Contain("SCREENSHOT ATTACHED (FULL DISPLAY): 1280x720").And.Contain("SECOND PICTURE: the part of the first from (60,80) to (540,320), 3.2 times as large"), told);
        Assert.That(told, Does.Contain("OK zoom: a close-up comes with the next picture").And.Contain("Tool 7"));
        Assert.That((desk.Model.Pictures(1), desk.Model.Pictures(2)), Is.EqualTo((1, 2)));
        Assert.That(desk.Input.ClickedAt!.Value.DistanceTo(new PointD(660, 468)), Is.LessThan(0.01), "in the pixels of the whole screen");
    }

    [Test, CancelAfter(30_000)]
    public async Task SeveralPartsAreShownInOne()
    {
        using var desk = Desk(n => n == 1 ? Plan("""{"op":"zoom","x":100,"y":100,"width":400,"height":200},{"op":"zoom","x":600,"y":100,"width":400,"height":200}""") : Plan("", done: true));
        await desk.Do("which of the two is larger");
        Assert.That(desk.Vision.CloseUps, Is.EqualTo(new[] { new RectD(90, 120, 1470, 360) }));
    }

    [Test, CancelAfter(30_000)]
    public async Task PasswordFieldsAreHiddenInBothPictures()
    {
        using var desk = Desk(n => n == 1 ? Plan("""{"op":"zoom","x":100,"y":100,"width":400,"height":200}""") : Plan("", done: true));
        desk.App.Secrets = [new RectD(200, 200, 100, 30)];
        await desk.Do("read the small print");
        Assert.That(desk.Vision.Masked.TakeLast(2), Is.EqualTo(new[] { new RectD(0, 0, 1920, 1080), new RectD(90, 120, 720, 360) }));
    }

    [Test, CancelAfter(30_000)]
    public async Task AClickIsToldInThePixelsOfThePicture()
    {
        using var desk = Desk(n => n == 1 ? Plan("""{"op":"click","x":440,"y":312},{"op":"click","x":140,"y":14}""") : Plan("", done: true));
        await desk.Do("press the dot");
        string told = desk.Model.Asked(2);
        Assert.That(told, Does.Contain("OK click: Clicked at (440,312)").And.Contain("OK click: Clicked on Button \"Tool 2\""), told);
    }

    /// <summary>The first window lists nearly nothing, so the picture is a sharp one. After the click it is a smaller one.</summary>
    [Test, CancelAfter(30_000)]
    public async Task AnEarlierPointIsFoundAgainWhenThePictureHasAnotherSize()
    {
        var at = new List<PointD>();
        using var desk = new LoopTests.Desk(n => n <= 2 ? Plan("""{"op":"click","x":990,"y":600}""") : Plan("", done: true));
        desk.Vision.Screen = new RectD(0, 0, 1920, 1080);
        desk.App.Set(Button("Close", 900, 10));
        desk.Input.WhenClicked = p =>
        {
            at.Add(p);
            desk.App.Set([.. Enumerable.Range(1, 12).Select(i => Button($"Tool {i}", 20 + i * 90, 10))]);
            desk.App.Picture++;
        };

        await desk.Do("press the dot twice");

        string told = desk.Model.Asked(2);
        Assert.That(told, Does.Contain("1280x720 px"), "the picture is smaller now");
        Assert.That(told, Does.Contain("- click 660,400"), "a step is told in the pixels of the newest picture");
        Assert.That(at, Has.Count.EqualTo(2));
        Assert.That(at.Max(p => p.DistanceTo(new PointD(990, 600))), Is.LessThan(0.01), desk.Told());
    }
}
