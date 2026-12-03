// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Hosts;

namespace WpfNT.Designer.Server.Tests;

/// <summary>The buffer-sync text operations of the .NET IDE hosts (hosts/common/TextSync.cs).</summary>
public sealed class TextSyncTests
{
    [Fact]
    public void AppliesEditsInOrder() =>
        Assert.Equal("  <Button Content=\"Apply\"/>", TextSync.Apply("<Button Content=\"OK\"/>", [new TextChange(17, 2, "Apply"), new TextChange(0, 0, "  ")]));

    // A new handler's code-behind and App.xaml of a new resource come as edits of another file: not the buffer's.
    [Theory]
    [InlineData(null, @"C:\p\View.xaml", true)]
    [InlineData(@"C:\p\view.xaml", "C:/p/View.xaml", true)]
    [InlineData(@"C:\p\View.xaml.cs", @"C:\p\View.xaml", false)]
    [InlineData(@"C:\p\App.xaml", @"C:\p\View.xaml", false)]
    public void EditsOfAnotherFileAreNotTheBuffers(string? path, string file, bool same) =>
        Assert.Equal(same, TextSync.IsSameFile(path, file));

    [Theory]
    [InlineData("<Button Content=\"OK\"/>", "<Button Content=\"Apply\"/>", 17, 2, "Apply")]
    [InlineData("abd", "abcd", 2, 0, "c")]
    [InlineData("same", "same", 4, 0, "")]
    public void DiffIsTheSmallestSingleReplacement(string before, string after, int start, int length, string text) =>
        Assert.Equal(new TextChange(start, length, text), TextSync.Diff(before, after));

    [Theory]
    [InlineData("", "x")]
    [InlineData("x", "")]
    [InlineData("aaa", "aa")]
    [InlineData("<a b=\"1\"/>", "<a b=\"10\" c=\"2\"/>")]
    [InlineData("line1\r\nline2", "line1\r\nline2\r\nline3")]
    public void TheDiffAppliedGivesTheTarget(string before, string after) =>
        Assert.Equal(after, TextSync.Apply(before, [TextSync.Diff(before, after)]));

    // Phase 16g: host/editFile's base hash, the same in the hosts as in the server.
    [Theory]
    [InlineData("abc", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    [InlineData("", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")]
    public void HashIsTheSha256OfTheUtf8TextInLowerCaseHex(string text, string hash) =>
        Assert.Equal(hash, TextSync.Hash(text));

    [Fact]
    public void TheHostsHashIsTheServers()
    {
        const string text = "<Style x:Key=\"Grüße\"/>\r\n";
        Assert.Equal(WpfNT.Designer.Server.Rpc.DesignerSession.TextHash(text), TextSync.Hash(text));
    }

    // Phase 16h: a rebased document/update answer goes into the buffer only while it is the text sent.
    [Theory]
    [InlineData("typed", "typed", "typed+designer", RebasedAction.Apply)]
    [InlineData("typed+designer", "typed", "typed+designer", RebasedAction.Agree)]
    [InlineData("typed more", "typed", "typed+designer", RebasedAction.Send)]
    public void ARebasedAnswerIsAppliedOnlyToTheTextSent(string buffer, string sent, string rebased, RebasedAction action) =>
        Assert.Equal(action, TextSync.RebasedActionFor(buffer, sent, rebased));
}
