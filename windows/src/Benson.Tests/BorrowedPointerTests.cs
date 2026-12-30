using Benson.Core.Models;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>The pointer goes back to where the user had it.</summary>
[TestFixture]
public sealed class BorrowedPointerTests
{
    private static readonly PointD User = new(100, 100), Button = new(700, 400), Other = new(300, 600);

    private PointD? _pointer;
    private BorrowedPointer _borrowed = null!;

    [SetUp]
    public void SetUp()
    {
        _pointer = User;
        _borrowed = new BorrowedPointer(() => _pointer, at => _pointer = at);
    }

    /// <summary>Benson moves it there and does its step.</summary>
    private int StepAt(PointD at, bool stays = false)
    {
        _borrowed.Take();
        _pointer = at;
        return _borrowed.Leave(at, stays);
    }

    /// <summary>LibreOffice asks where the pointer is when it gets round to the click. A pointer that is home by then makes a drag of it.</summary>
    [Test]
    public void ItGoesOnceTheScreenIsAtRestAndNotSooner()
    {
        Assert.That(BorrowedPointer.LatestMs, Is.GreaterThanOrEqualTo(1_000));
        _borrowed.Take();
        _pointer = Button;
        _borrowed.ScreenIsAtRest();
        Assert.That(_pointer, Is.EqualTo(Button), "the click is still going on");
        int number = _borrowed.Leave(Button);
        _borrowed.ScreenIsAtRest();
        Assert.That(_pointer, Is.EqualTo(User));
        _pointer = Button;
        _borrowed.GiveBack(number);
        _borrowed.ScreenIsAtRest();
        Assert.That(_pointer, Is.EqualTo(Button), "the later moment has nothing left to do");
    }

    /// <summary>A menu that is only there while the pointer is over it. Nobody may take the pointer away before the next step.</summary>
    [Test]
    public void ItStaysOverWhatTheClickBroughtUp()
    {
        int number = StepAt(Button);
        _borrowed.ScreenIsAtRest(broughtMore: true);
        _borrowed.GiveBack(number);
        Assert.That(_pointer, Is.EqualTo(Button), "the later moment does not take it either");
        _borrowed.ScreenIsAtRest();
        Assert.That(_pointer, Is.EqualTo(User), "the task is over, or a step brought up nothing more");

        StepAt(Button);
        _borrowed.ScreenIsAtRest(broughtMore: true);
        _borrowed.GiveBack(StepAt(Other));
        Assert.That(_pointer, Is.EqualTo(User), "the next click takes it home");
    }

    [Test]
    public void ItGoesBackAfterAClick()
    {
        int number = StepAt(Button);
        _borrowed.GiveBack(number);
        Assert.That(_pointer, Is.EqualTo(User));
        _pointer = Button;
        _borrowed.GiveBack(number);
        Assert.That(_pointer, Is.EqualTo(Button), "only once");
    }

    [Test]
    public void SeveralClicksInARowGoBackToWhereTheUserHadIt()
    {
        int first = StepAt(Button);
        _borrowed.Take();
        _borrowed.GiveBack(first);
        Assert.That(_pointer, Is.EqualTo(Button), "Benson is using it again");
        _pointer = Other;
        _borrowed.GiveBack(_borrowed.Leave(Other));
        Assert.That(_pointer, Is.EqualTo(User));
    }

    [Test]
    public void ItStaysWhenTheUserHasMovedIt()
    {
        int number = StepAt(Button);
        _pointer = new PointD(720, 410);
        _borrowed.GiveBack(number);
        Assert.That(_pointer, Is.EqualTo(new PointD(720, 410)));
    }

    /// <summary>A hover leaves it there, for what only shows under the pointer. The click after it takes it home, unless the user came in between.</summary>
    [Test]
    public void AfterAHoverTheNextClickTakesItHome()
    {
        StepAt(Button, stays: true);
        _borrowed.ScreenIsAtRest();
        Assert.That(_pointer, Is.EqualTo(Button), "a screen at rest does not end a hover");
        _borrowed.GiveBack(StepAt(Other));
        Assert.That(_pointer, Is.EqualTo(User));

        StepAt(Button, stays: true);
        var moved = new PointD(900, 50);
        _pointer = moved;
        _borrowed.GiveBack(StepAt(Other));
        Assert.That(_pointer, Is.EqualTo(moved));
    }

    [Test]
    public void ItIsNotMovedWhereNobodyKnowsWhereItWas()
    {
        int moves = 0;
        var borrowed = new BorrowedPointer(() => null, _ => moves++);
        borrowed.Take();
        borrowed.GiveBack(borrowed.Leave(Button));
        Assert.That(moves, Is.Zero);
    }

    [Test]
    public async Task NothingWaitsForIt()
    {
        _borrowed.Take();
        _pointer = Button;
        _borrowed.GiveBackSoon(Button);
        Assert.That(_pointer, Is.EqualTo(Button), "the app still has to notice the click");
        for (int i = 0; i < 100 && _pointer != User; i++) await Task.Delay(20);
        Assert.That(_pointer, Is.EqualTo(User));
    }
}
