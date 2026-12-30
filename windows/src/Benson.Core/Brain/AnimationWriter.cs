using Benson.Core.Networking;

namespace Benson.Core.Brain;

/// <summary>
/// Asks the user's own AI for a small animation (<see cref="Ink.InkMotion"/>): numbers and words in a form that Benson draws
/// itself. In the same words as on the Mac (AnimationWriter.swift).
/// </summary>
internal static class AnimationWriter
{
    internal const string Instructions = """
        You draw one small animation that explains something on someone's screen, like a teacher with a pen. Answer with JSON alone, in this form:

        {"title": "Pendulum", "width": 420, "height": 340, "seconds": 6, "values": {"a": "0.6*cos(2*pi*t/3)", "bx": "210+220*sin(a)", "by": "30+220*cos(a)"}, "parts": [
        {"kind": "line", "x": "110", "y": "30", "end_x": "310", "end_y": "30"},
        {"kind": "line", "x": "210", "y": "30", "end_x": "bx", "end_y": "by"},
        {"kind": "circle", "x": "bx", "y": "by", "width": "44", "color": "orange", "fill": true},
        {"kind": "label", "x": "210", "y": "318", "label": "fastest at the bottom", "show": "abs(a) < 0.15"}]}

        t is the time: it runs from 0 to "seconds" and starts again, so what moves must be back at its start by then. Numbers are pixels from the top left, y grows downward. Every number of a value and of a part is a formula in quotes, with t and the values before it, + - * / ^ ( ) < > and or, pi sin cos tan atan2 sqrt abs min max floor mod(a, b), if(test, a, b), ease(a, b), which goes smoothly from 0 at second a to 1 at second b and stays there, and pick(n, a, b, c, ...), which is a for n = 0, b for n = 1 and so on.

        Parts, drawn in this order, the last on top:
        - circle: x, y is its center, width its diameter; with height, an oval.
        - box: x, y is its top left, with width and height.
        - line, arrow: from x, y to end_x, end_y.
        - curve: x and y are formulas of u, which runs from 0 to 1 along it. A closed one with "fill" is a shape of any form.
        - label: a few words, centered on x, y; about 10 px a letter and 26 px high. {a formula} in the words shows its value.
        Any part can have "color" (a name or #RRGGBB), "fill": true, "show", a formula: it is there only while that is true, and "times": 5, which draws it five times, with i from 0 to 4 in its formulas.

        Think briefly: choose the few positions, then write it down, without checking every moment. Show the one thing that matters, in 3 to 14 parts and 300 to 640 px each way, slow enough to follow. Name the positions that several parts share as values. Things that aren't plain to see get a label with their name. Nothing covers anything else that must be seen, and labels stay clear of shapes and of each other. Leave the color out for lines and words, they are drawn in ink; use two or three colors for the things that move. No background and no frame. The title is drawn above it, so no label repeats it. All words are in the language of the user.
        """;

    /// <summary>The sheet that shows from the start, until the model has written what comes on it.</summary>
    internal static readonly Ink.InkMotion? BeingMade = Ink.InkMotion.Read("""
        {"width": 420, "height": 300, "seconds": 2.4, "parts": [
        {"kind": "circle", "x": "180+30*i", "y": "140", "width": "10+6*max(0, sin(2*pi*(t/2.4 - i/6)))", "fill": true, "times": 3},
        {"kind": "label", "x": "210", "y": "185", "label": "Drawing it for you"}]}
        """);

    /// <summary>
    /// Now and then a model thinks until there is no room left to write in. So it has less room the first time, and after that it
    /// writes at once.
    /// </summary>
    public static SideRequest Request(string asked, SideRequest.Route route, bool isSecondTry = false) =>
        new(route, Instructions, asked, []) { MaxTokens = isSecondTry ? 16_000 : 8_000, Thinks = !isSecondTry };
}
