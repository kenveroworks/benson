using Benson.Core.Brain;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public sealed class AgentCoreCompletionTests
{
    [Test]
    public void SearchTerms_IncludesOpeningFourWordsForLongExpectations()
    {
        Assert.That(CompletionCheck.SearchTerms(null), Is.Empty);
        Assert.That(CompletionCheck.SearchTerms("   "), Is.Empty);

        var shortTerms = CompletionCheck.SearchTerms("Order confirmed");
        Assert.That(shortTerms, Is.EqualTo(new List<string> { "Order confirmed" }));

        var mediumTerms = CompletionCheck.SearchTerms("Your invoice has been sent successfully");
        Assert.That(mediumTerms, Has.Count.EqualTo(2));
        Assert.That(mediumTerms[0], Is.EqualTo("Your invoice has been sent successfully"));
        Assert.That(mediumTerms[1], Is.EqualTo("Your invoice has been"));

        var veryLong = string.Join(" ", Enumerable.Repeat("word", 25));
        var longTerms = CompletionCheck.SearchTerms(veryLong);
        Assert.That(longTerms, Is.EqualTo(new List<string> { "word word word word" }));
    }
}
