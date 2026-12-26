using Benson.Core.Brain;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public sealed class HomeFolderTests
{
    [TestCase("~/Desktop", "/home/user", "/home/user/Desktop")]
    [TestCase(" ~/Music/my song.wav ", "/home/user/", "/home/user/Music/my song.wav")]
    [TestCase("%UserProfile%\\Documents\\a.txt", @"C:\Users\user", @"C:\Users\user\Documents\a.txt")]
    [TestCase("~/Documents/a.txt", @"C:\Users\user", @"C:\Users\user\Documents\a.txt")]
    [TestCase("~", "/home/user", null)]
    [TestCase("~5 minutes", "/home/user", null)]
    [TestCase("/tmp/~/x", "/home/user", null)]
    [TestCase("~/a.txt\n~/b.txt", "/home/user", null)]
    [TestCase("", "/home/user", null)]
    [TestCase(null, "/home/user", null)]
    public void OnlyAPathInTheHomeFolder_IsWrittenOut(string? text, string home, string? full) =>
        Assert.That(HomeFolder.WrittenOut(text, "save it there", home), Is.EqualTo(full));

    [Test]
    public void WhatTheUserSaysLikeThat_StaysLikeThat() =>
        Assert.That(HomeFolder.WrittenOut("~/bin", "put ~/bin into the search field", "/home/user"), Is.Null);
}
