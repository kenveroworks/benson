using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public sealed class AgentCoreBatchTests
{
    [Test]
    public void BatchResultLines_PrefixOkAndErrWithAsciiPunctuation()
    {
        var ok = BatchExecutionPolicy.ResultLine("click", "clicked at (100,200)", failed: false);
        var err = BatchExecutionPolicy.ResultLine("click", "target not found", failed: true);

        Assert.That(ok, Is.EqualTo("OK click: clicked at (100,200)"));
        Assert.That(err, Is.EqualTo("ERR click: target not found"));
        Assert.That(BatchExecutionPolicy.NotExecutedReason, Does.Not.Contain("\u2014"));
        Assert.That(BatchExecutionPolicy.NotExecutedReason, Does.Not.Contain("\u2013"));
    }

    [Test]
    public void BatchNotExecutedLines_ReportsEveryRemainingStepInOrder()
    {
        var remaining = new List<ActionStep>
        {
            new() { Op = "type_text", Text = "hello" },
            new() { Op = "key", Key = "return" }
        };

        var lines = BatchExecutionPolicy.NotExecutedLines(remaining);
        Assert.That(lines, Has.Count.EqualTo(2));
        Assert.That(lines[0], Is.EqualTo($"ERR type_text: {BatchExecutionPolicy.NotExecutedReason}"));
        Assert.That(lines[1], Is.EqualTo($"ERR key: {BatchExecutionPolicy.NotExecutedReason}"));
        Assert.That(BatchExecutionPolicy.NotExecutedLines([]), Is.Empty);
    }

    [Test]
    public void MissingPointerTargetDetail_ExplainsStaleId()
    {
        var withId = TargetResolver.MissingPointerTargetDetail(new ActionStep { Op = "double_click", Id = 99 });
        var withoutId = TargetResolver.MissingPointerTargetDetail(new ActionStep { Op = "click" });

        Assert.That(withId, Does.Contain("#99"));
        Assert.That(withId, Does.Contain("current list"));
        Assert.That(withoutId, Does.Contain("x/y"));
    }

    [Test]
    public void CachedCenterStillMatches_RefusesStaleControlAtRememberedPoint()
    {
        Assert.That(TargetResolver.CachedCenterStillMatches("AXButton", "Save", "AXButton", "Save"), Is.True);
        Assert.That(TargetResolver.CachedCenterStillMatches("AXButton", "Save", "AXButton", "Save Document"), Is.True);
        Assert.That(TargetResolver.CachedCenterStillMatches("AXButton", "Save", "AXButton", "Delete"), Is.False);
        Assert.That(TargetResolver.CachedCenterStillMatches("AXButton", "Save", "AXButton", ""), Is.False);
        Assert.That(TargetResolver.CachedCenterStillMatches("AXButton", "", "ControlType.Button", ""), Is.True);
        Assert.That(TargetResolver.CachedCenterStillMatches("AXButton", "", "AXTextField", ""), Is.False);
    }

    [Test]
    public void BackgroundModePolicy_DistinguishesSilentAndForegroundSteps()
    {
        Assert.That(BackgroundModePolicy.NeedsForeground("type_text", "typed 5 chars"), Is.True);
        Assert.That(BackgroundModePolicy.NeedsForeground("key", "pressed return"), Is.True);
        Assert.That(BackgroundModePolicy.NeedsForeground("hotkey", "ctrl+s"), Is.True);
        Assert.That(BackgroundModePolicy.NeedsForeground("ax_press", "Invoked button"), Is.False);
        Assert.That(BackgroundModePolicy.NeedsForeground("ax_press", "Clicked center of AX element"), Is.True);
        Assert.That(BackgroundModePolicy.NeedsForeground("press", "OCR clicked \"Send\""), Is.True);
        Assert.That(BackgroundModePolicy.NeedsForeground("click", "Background click-and-restore"), Is.True);

        var results = new List<string>
        {
            "OK ax_press: Invoked button",
            "OK type_text: typed 10 chars",
            "ERR key: not executed",
            "OK press: OCR clicked \"Send\""
        };
        Assert.That(BackgroundModePolicy.ForegroundSteps(results), Is.EqualTo(2));
        Assert.That(BackgroundModePolicy.LogLine(1), Is.EqualTo("Background Mode: 1 step needed the front window"));
        Assert.That(BackgroundModePolicy.LogLine(3), Is.EqualTo("Background Mode: 3 steps needed the front window"));

        var explanation = BackgroundModePolicy.Explanation(2);
        Assert.That(explanation, Does.Contain("2 steps"));
        Assert.That(explanation, Does.Not.Contain("\u2014"));
        Assert.That(explanation, Does.Not.Contain("\u2013"));
    }
}
