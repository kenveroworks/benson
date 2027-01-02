using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.State;
using Benson.Linux.UI;
using NUnit.Framework;

namespace Benson.Linux.Tests;

// Notes: the line on the bar, the card with the summary, and the PDF.
public sealed partial class UiTests
{
    private static readonly NoteCard Launch = new(new("Launch", "It moves to March.", [new("Tell the printer"), new("Send the prices", "Anna")], ["Who pays for the hall?"]), "[0:00] So.", false, DateTimeOffset.Now, ToDos: 1);

    [Test]
    public Task WhileBensonTakesNotes_TheBarSaysSo_AndDoneEndsIt() => Ui(() =>
    {
        var (state, guide) = NewState();
        var bar = NewBar(state, guide);
        List<ShowingOrder> told = [];
        bar.OnShowing = told.Add;
        state.Notes = new(false);
        Dispatcher.UIThread.RunJobs();
        var done = PartsOf(bar).OfType<Button>().Single(static b => b is { Content: "Done", IsEffectivelyVisible: true });
        Assert.That(PartsOf(bar).OfType<TextBlock>().Where(static t => t.IsEffectivelyVisible).Select(static t => t.Text), Does.Contain("Taking notes"));
        Assert.That(PartsOf(bar).OfType<Button>().Any(static b => b is { Content: "Pause", IsEffectivelyVisible: true }), Is.False);
        state.IsMuted = true;
        Dispatcher.UIThread.RunJobs();
        Assert.That(PartsOf(bar).OfType<TextBlock>().Where(static t => t.IsEffectivelyVisible).Select(static t => t.Text), Does.Contain("Muted, no notes"));
        state.IsMuted = false;
        done.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(told, Is.EqualTo(new[] { ShowingOrder.Done }));
        state.Notes = new(false, IsSummingUp: true);
        Dispatcher.UIThread.RunJobs();
        Assert.That(PartsOf(bar).OfType<TextBlock>().Where(static t => t.IsEffectivelyVisible).Select(static t => t.Text), Does.Contain("Summing up"));
        Assert.That(done.IsEffectivelyVisible, Is.False);
    });

    [Test]
    public Task TheCardShowsWhatCameOfTheNotes_AndMakesRoomWhileBensonWorks() => Ui(() =>
    {
        var (state, guide) = NewState();
        _ = NewBar(state, guide);
        List<string> did = [];
        var card = new NoteWindow(state, text => did.Add(text), () => did.Add("save"), path => did.Add(path), _ => { });
        state.NoteCard = Launch;
        Dispatcher.UIThread.RunJobs();
        Assert.That(card.IsVisible, Is.True);
        Assert.That(card.PartTexts, Is.EqualTo(new[] { "Launch", "It moves to March.", "To do", "\u2022 Tell the printer", "\u2022 Anna: Send the prices", "Still open", "\u2022 Who pays for the hall?" }));
        Assert.That(card.FootText, Is.EqualTo("1 task is on your to-do list. The notes are deleted in 4 hours unless you save them."));
        var buttons = PartsOf(card).OfType<Button>().Where(static b => b.IsVisible).ToList();
        buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        state.NoteCard = Launch with { SavedAs = "/home/me/Launch.pdf" };
        Dispatcher.UIThread.RunJobs();
        Assert.That(card.SaveText, Is.EqualTo("Show in folder"));
        Assert.That(card.FootText, Does.EndWith("Saved as \u201CLaunch.pdf\u201D."));
        buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(did, Is.EqualTo(new[] { Launch.Words, "save", "/home/me/Launch.pdf" }));

        state.Phase = JarvisPhase.Acting;
        Dispatcher.UIThread.RunJobs();
        Assert.That(card.IsVisible, Is.False, "nothing of Benson's lies over what it works on");
        state.Phase = JarvisPhase.Sleeping;
        Dispatcher.UIThread.RunJobs();
        Assert.That(card.IsVisible, Is.True);
        bool isImageThere = true;
        card.IsImageThere = () => isImageThere;
        card.Sync();
        Assert.That(card.IsVisible, Is.False, "an image has the same place");
        isImageThere = false;
        card.Sync();
        Assert.That(card.IsVisible, Is.True);
        buttons[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.That(card.IsVisible, Is.False);
        Assert.That(state.NoteCard, Is.Null);
        card.DisposeWindow();
    });

    [Test]
    public Task InACallTheCardOffersNotes_AndTheSummaryOffersThemForEveryCall() => Ui(() =>
    {
        var (state, guide) = NewState();
        _ = NewBar(state, guide);
        List<OfferAnswer> said = [];
        var card = new NoteWindow(state, static _ => { }, static () => { }, static _ => { }, said.Add);
        Assert.That(card.IsVisible, Is.False);
        state.OffersNotes = true;
        Dispatcher.UIThread.RunJobs();
        Assert.That(card.IsVisible, Is.True);
        Assert.That(PartsOf(card).OfType<TextBlock>().Select(static t => t.Text), Does.Contain("You\u2019re in a call. Want me to take notes?"));
        var buttons = PartsOf(card).OfType<Button>().ToList();
        Assert.That(buttons.Select(static b => b.Content), Is.EqualTo(new[] { "Never again", "Not now", "Take notes" }));
        foreach (var button in buttons) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(said, Is.EqualTo(new[] { OfferAnswer.NeverAgain, OfferAnswer.NotNow, OfferAnswer.TakeNotes }));
        state.OffersNotes = false;
        Dispatcher.UIThread.RunJobs();
        Assert.That(card.IsVisible, Is.False);

        state.OfferedLanguage = SpokenLanguages.All.Find("bn");
        Dispatcher.UIThread.RunJobs();
        Assert.That(card.IsVisible, Is.True);
        Assert.That(PartsOf(card).OfType<TextBlock>().Select(static t => t.Text), Does.Contain("Want me to understand Bengali?"));
        PartsOf(card).OfType<Button>().First(static b => b.Content is LanguageOffer.No).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.That(card.IsVisible, Is.False);

        state.NoteCard = Launch with { IsCall = true };
        Dispatcher.UIThread.RunJobs();
        var always = PartsOf(card).OfType<Button>().First();
        Assert.That(always.Content, Is.EqualTo("Do this in every call"));
        always.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(state.TakesNotesInCalls, Is.True);
        Assert.That(always.Content, Is.EqualTo("On for every call"));
        state.NoteCard = Launch with { IsCall = true, MadeAt = DateTimeOffset.Now.AddMinutes(1) };
        Dispatcher.UIThread.RunJobs();
        Assert.That(always.IsVisible, Is.False, "it is on already");
        card.DisposeWindow();
    });

    [Test]
    public async Task TheNotesBecomeAPdf_OnAsManyPagesAsTheyNeed()
    {
        string path = Path.Combine(_dir, "notes.pdf");
        string longest = string.Join(' ', Enumerable.Repeat("a long thought without a pause", 400));
        await _session!.Dispatch(() => NotePaper.PrintAsync(Launch with { Notes = $"[0:00] {longest}\n[9:00] The end." }, path), CancellationToken.None);
        string pdf = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(path));
        Assert.That(pdf, Does.StartWith("%PDF"));
        Assert.That(System.Text.RegularExpressions.Regex.Count(pdf, @"/Type /Page\b(?!s)"), Is.GreaterThanOrEqualTo(3));
    }
}
