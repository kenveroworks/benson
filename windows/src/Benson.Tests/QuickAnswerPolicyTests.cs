using Benson.Core.Brain;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Talk or something to do, when no model could be asked (<see cref="Benson.Core.Live.LiveDecision.ByItsWords"/>). As on the Mac.</summary>
[TestFixture]
public sealed class QuickAnswerPolicyTests
{
    private static void Are(QuickAnswerPolicy.Kind kind, params string[] said)
    {
        foreach (string q in said) Assert.That(QuickAnswerPolicy.Classify(q, "benson"), Is.EqualTo(kind), q);
    }

    private static void AreNoTalk(params string[] said)
    {
        foreach (string q in said) Assert.That(QuickAnswerPolicy.Classify(q, "benson"), Is.Not.EqualTo(QuickAnswerPolicy.Kind.Answer), q);
    }

    [Test]
    public void QuestionsAreAnsweredFromKnowledge() => Are(QuickAnswerPolicy.Kind.Answer,
            "what are the three ways to become articulate", "What are the three ways to become articulate?", "um so what's the capital of Australia",
            "Benson, how do I become a better public speaker", "who was Ada Lovelace", "why is the sky blue", "how many feet are in a mile",
            "what time is it in Tokyo", "what's the difference between affect and effect", "should I learn Swift or Rust first", "is it going to rain tomorrow",
            "can dogs eat grapes", "can you explain how vaccines work", "could you tell me a fun fact about octopuses", "tell me a joke",
            "give me three tips for sleeping better", "explain quantum entanglement simply", "define serendipity", "translate good morning into Spanish",
            "convert 5 miles to kilometers", "what's 15 percent of 80", "write me a haiku about rain", "help me understand compound interest",
            "summarize the plot of Hamlet", "what's the best way to learn piano as an adult", "how do I open a terminal on a Mac",
            "what are the pros and cons of electric cars", "who won the world cup in 2022 and what was the score", "what's the weather like this weekend",
            "do you know who invented the telephone", "thanks", "thank you Benson", "how are you", "what can you do", "can you hear me",
            "Can you hear me all right?", "Benson, can you hear me?", "hey Benson do you still hear me okay", "are you hearing me now",
            "Can you understand me well?");

    [Test]
    public void QuestionsAboutTheScreen() => Are(QuickAnswerPolicy.Kind.ScreenQuestion,
            "what's on my screen", "what is this", "what does this email say", "summarize this page", "summarize the article", "who is that guy",
            "what does that mean", "translate this to French", "explain this code", "what am I looking at", "what does the error mean", "how do I fix it",
            "what's the weather here", "what is in my clipboard", "what just happened", "what flashed on screen", "what disappeared", "did that finish loading",
            "read me what I selected", "is this correct", "what's under my cursor");

    [Test]
    public void WhereSomethingIsNeedsALook()
    {
        AreNoTalk("Where do I turn on dark mode?", "where do I change the paper size", "Benson, where's the export button?", "where can I see my downloads",
            "do you know where I change the font", "okay so where is the settings icon");
        Are(QuickAnswerPolicy.Kind.Answer, "why is the sky blue", "who invented the telephone", "how do I open a terminal on a Mac");
    }

    [Test]
    public void TellMeWhenNeedsALook()
    {
        AreNoTalk("Tell me when the download is done", "tell me once she has answered", "Benson, tell me if the build fails", "tell me as soon as it's my turn");
        Are(QuickAnswerPolicy.Kind.Answer, "tell me a joke", "tell me about the French Revolution", "tell me how a pendulum works");
    }

    [Test]
    public void QuestionsAboutWhatBensonDidLookAtTheScreen()
    {
        AreNoTalk("Why haven't you written it?", "why didn't you send that one", "what did you click", "where have you put the file", "did you finish",
            "how did you get there", "have you replied to her yet");
        Are(QuickAnswerPolicy.Kind.Answer, "how do you make pancakes", "what do you think about electric cars", "how do you say hello in French", "why do cats purr");
    }
}
