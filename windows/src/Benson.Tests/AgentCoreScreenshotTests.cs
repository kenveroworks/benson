using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public sealed class AgentCoreScreenshotTests
{
    [Test]
    public void Width_IsSharpOnlyWhereThePictureHasToCarryTheTask()
    {
        Assert.That(ScreenshotPolicy.WidthFor(goesByPicture: false, "claude-haiku-5-5"), Is.EqualTo(1280));
        Assert.That(ScreenshotPolicy.WidthFor(goesByPicture: true, "claude-haiku-5-5"), Is.EqualTo(1920));
        Assert.That(ScreenshotPolicy.WidthFor(goesByPicture: true, "anthropic/claude-haiku-5.5"), Is.EqualTo(1920));
        // Other models scale a larger picture down again.
        Assert.That(ScreenshotPolicy.WidthFor(goesByPicture: true, "claude-sonnet-4-6"), Is.EqualTo(1280));
    }

    [Test]
    public void HighResTierAndTokenEstimates()
    {
        Assert.That(ScreenshotPolicy.SupportsHighResTier("claude-opus-4-7"), Is.True);
        Assert.That(ScreenshotPolicy.SupportsHighResTier("claude-sonnet-5-5"), Is.True);
        Assert.That(ScreenshotPolicy.SupportsHighResTier("claude-opus-5"), Is.True);
        Assert.That(ScreenshotPolicy.SupportsHighResTier("claude-sonnet-4-6"), Is.False);
        Assert.That(ScreenshotPolicy.SupportsHighResTier("gpt-5.4"), Is.False);

        Assert.That(ScreenshotPolicy.EstimatedImageTokens(0, 100), Is.EqualTo(0));
        Assert.That(ScreenshotPolicy.EstimatedImageTokens(28, 28), Is.EqualTo(1));
        Assert.That(ScreenshotPolicy.EstimatedImageTokens(29, 28), Is.EqualTo(2));

        Assert.That(ScreenshotPolicy.EstimatedBase64UploadBytes(0), Is.EqualTo(0));
        Assert.That(ScreenshotPolicy.EstimatedBase64UploadBytes(3), Is.EqualTo(4));
        Assert.That(ScreenshotPolicy.EstimatedBase64UploadBytes(4), Is.EqualTo(8));
    }

    [Test]
    public void MetricsLineAndAgentCoreSettingsDefaults_AreConsistent()
    {
        var line = ScreenshotPolicy.MetricsLine(
            width: 1280,
            height: 720,
            bytes: 65_536,
            captureMs: 24,
            encodeMs: 11.4,
            highRes: true,
            reused: false);
        Assert.That(line, Does.Contain("1280x720 px"));
        Assert.That(line, Does.Contain("capture 24 ms"));
        Assert.That(line, Does.Contain("encode 11 ms"));
        Assert.That(line, Does.Contain("64 KB"));
        Assert.That(line, Does.Contain("high-res"));

        var reusedLine = ScreenshotPolicy.MetricsLine(1024, 640, 32_768, 0, null, highRes: false, reused: true);
        Assert.That(reusedLine, Does.Contain("reused"));
        Assert.That(reusedLine, Does.Contain("encode cached"));
        Assert.That(reusedLine, Does.Not.Contain("high-res"));

        var defaults = new AppSettings();
        Assert.That(AgentCoreSettings.ScreenshotEveryTurn(defaults), Is.True);
        Assert.That(AgentCoreSettings.ConfirmSends(defaults), Is.True);
        Assert.That(AgentCoreSettings.GuardUnrequestedLinks(defaults), Is.True);
        Assert.That(AgentCoreSettings.UseLocalAddresseeFilter(defaults), Is.True);
        Assert.That(AgentCoreSettings.PauseListeningWhenLocked(defaults), Is.True);
        Assert.That(AgentCoreSettings.ListeningEnabled(defaults), Is.True);
        Assert.That(AgentCoreSettings.GetStatusPillPlacement(defaults), Is.EqualTo(StatusPillPlacement.TopCenter));
    }
}
