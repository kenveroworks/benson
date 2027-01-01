using System.Globalization;
using System.Text.Json;
using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Runs the examples that the Mac's tests run too: <c>Tests/Shared/list-dates.json</c>.</summary>
[TestFixture]
public sealed class ListDatesTests
{
    [Test]
    public void EveryDateAndTimeInTheSharedExamplesIsChosenAsWritten()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestCases", "list-dates.json");
        var cases = JsonDocument.Parse(File.ReadAllText(path)).RootElement.GetProperty("cases").EnumerateArray().ToList();
        Assert.That(cases, Has.Count.GreaterThan(40));
        Assert.Multiple(() =>
        {
            foreach (var c in cases)
            {
                string wanted = c.GetProperty("wanted").GetString()!;
                string[] options = [.. c.GetProperty("options").EnumerateArray().Select(o => o.GetString()!)];
                CultureInfo[] languages = c.TryGetProperty("language", out var l) ? [CultureInfo.InvariantCulture, CultureInfo.GetCultureInfo(l.GetString()!)] : [CultureInfo.InvariantCulture];
                var choice = ListDates.Choose(wanted, options, languages);
                string about = $"\"{wanted}\" in {string.Join(", ", options)}";
                Assert.That(choice is { } one ? options[one.Index] : null, Is.EqualTo(c.GetProperty("chosen").GetString()), about);
                if (choice is { } chosen) Assert.That(chosen.IsCertain, Is.EqualTo(c.GetProperty("certain").GetBoolean()), about);
                // The order of a list changes nothing.
                var back = ListDates.Choose(wanted, [.. options.Reverse()], languages);
                Assert.That(back is { } other ? options[options.Length - 1 - other.Index] : null, Is.EqualTo(c.GetProperty("chosen").GetString()), about + ", backwards");
            }
        });
    }

    private static AXNodeSnapshot[] Entries(params string[] names) =>
        [.. names.Select((n, i) => new AXNodeSnapshot(i, "MenuItem", n, null, 100, 100 + 20 * i, 120, 20))];

    [Test]
    public void AnOptionThatFitsByItsNameComesFirst()
    {
        var match = TargetResolver.OptionCalled("3:00 PM", Entries("15:00", "3:00 PM (last one)"), anywhere: true);
        Assert.That(match?.Node.Title, Is.EqualTo("3:00 PM (last one)"));
        Assert.That(TargetResolver.OptionCalled("3:00 PM", Entries("14:00", "15:00"), anywhere: true)?.Fit, Is.EqualTo(NameFit.Same));
        Assert.That(TargetResolver.OptionCalled("3:00 PM", Entries("14:00", "15:00"), anywhere: true)?.Node.Title, Is.EqualTo("15:00"));
        Assert.That(TargetResolver.OptionCalled("3:00 PM", Entries("14:00", "15:00")), Is.Null, "only in a list that was opened to choose from");
    }

    [Test]
    public void WhatTheRestOfTheListCanChangeIsOnlyAGuess()
    {
        Assert.That(TargetResolver.OptionCalled("3:00", Entries("14:00", "15:00"), anywhere: true)?.Fit, Is.EqualTo(NameFit.Inside));
        Assert.That(TargetResolver.OptionCalled("3:00", Entries("03:00", "14:00", "15:00"), anywhere: true), Is.Null);
    }
}
