// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Serialization.Xaml;
using WpfNT.Designer.Server.SurfaceHost;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>Phase 16c: following elements from one text of a document to the next, for the design-time view state.</summary>
public sealed class ViewStateFollowTests
{
    private const string Before = """
        <StackPanel>
            <Border Width="10"/>
            <TabControl Name="tabs" Width="300">
                <TabItem Header="A"/>
            </TabControl>
            <TabControl Name="others" Width="300">
                <TabItem Header="B"/>
            </TabControl>
        </StackPanel>
        """;

    private static string? Followed(string before, string after, int index)
    {
        XamlDocument from = XamlDocument.Parse(before);
        XamlDocument to = XamlDocument.Parse(after);
        XamlElement? found = ViewState.Follow(from, to)(from.Elements[index]);
        return found?.Attribute("Name")?.Value ?? found?.LocalName;
    }

    // Phase 16h with Phase 16e: an empty element that gets its first child (an Items editor's first item) is followed.
    [Theory]
    [InlineData("<Menu Name=\"menu\" Width=\"300\"/>")]
    [InlineData("<Menu Name=\"menu\" Width=\"300\" />")]
    public void AnEmptyElementThatGetsItsFirstChildIsFollowed(string empty)
    {
        string before = "<Canvas>\n    <Border/>\n    " + empty + "\n</Canvas>";
        string after = "<Canvas>\n    <Border/>\n    <Menu Name=\"menu\" Width=\"300\">\n        <MenuItem Header=\"File\"/>\n    </Menu>\n</Canvas>";
        Assert.Equal("menu", Followed(before, after, 2));
        Assert.Equal("menu", Followed(after, before, 2));
    }

    [Fact]
    public void AnElementAfterADeletedSiblingMoves() =>
        Assert.Equal("tabs", Followed(Before, Before.Replace("    <Border Width=\"10\"/>\n", string.Empty, StringComparison.Ordinal), 2));

    [Fact]
    public void ADeletedElementIsNotFollowedToTheSiblingInItsPlace()
    {
        string after = Before.Replace("    <TabControl Name=\"tabs\" Width=\"300\">\n        <TabItem Header=\"A\"/>\n    </TabControl>\n", string.Empty, StringComparison.Ordinal);
        Assert.Null(Followed(Before, after, 2));
        Assert.Equal("others", Followed(Before, after, 4));
    }

    [Fact]
    public void AnElementWhoseAttributesChangeIsTheSameElement() =>
        Assert.Equal("tabs", Followed(Before, Before.Replace("Name=\"tabs\" Width=\"300\"", "Name=\"tabs\" Width=\"320\" Height=\"40\"", StringComparison.Ordinal), 2));

    [Fact]
    public void AnElementWhoseContentChangesIsTheSameElement()
    {
        string after = Before.Replace("<TabItem Header=\"A\"/>", "<TabItem Header=\"A\"/>\n        <TabItem Header=\"A2\"/>", StringComparison.Ordinal);
        Assert.Equal("tabs", Followed(Before, after, 2));
        Assert.Equal("others", Followed(Before, after, 4));
        Assert.Equal("StackPanel", Followed(Before, after, 0));
    }

    [Fact]
    public void AnElementInsertedBeforeMovesTheOthers() =>
        Assert.Equal("others", Followed(Before, Before.Replace("<StackPanel>\n", "<StackPanel>\n    <Border/>\n", StringComparison.Ordinal), 4));

    [Fact]
    public void ASameTypeSiblingPutBackBeforeAnElementDoesNotTakeItsPlace()
    {
        string after = Before.Replace("    <TabControl Name=\"tabs\"", "    <TabControl Name=\"new\" Width=\"300\"/>\n    <TabControl Name=\"tabs\"", StringComparison.Ordinal);
        Assert.Equal("tabs", Followed(Before, after, 2));
        Assert.Equal("others", Followed(Before, after, 4));

        // Undoing a deletion: the deleted TabControl comes back before the other one, which keeps its own state.
        string deleted = Before.Replace("    <TabControl Name=\"tabs\" Width=\"300\">\n        <TabItem Header=\"A\"/>\n    </TabControl>\n", string.Empty, StringComparison.Ordinal);
        XamlDocument from = XamlDocument.Parse(deleted);
        Assert.Equal("others", ViewState.Follow(from, XamlDocument.Parse(Before))(from.Elements[2])?.Attribute("Name")?.Value);
    }

    // Two unnamed TabControls with the same start tag, told apart only by their tabs.
    private const string Twins = """
        <StackPanel>
            <TabControl Width="300">
                <TabItem Header="A"/>
            </TabControl>
            <TabControl Width="300">
                <TabItem Header="B"/>
            </TabControl>
        </StackPanel>
        """;

    private const string TwinA = "    <TabControl Width=\"300\">\n        <TabItem Header=\"A\"/>\n    </TabControl>\n";

    private static string? TabsOf(string before, string after, int index)
    {
        XamlDocument from = XamlDocument.Parse(before);
        XamlDocument to = XamlDocument.Parse(after);
        return ViewState.Follow(from, to)(from.Elements[index])?.Elements.First().Attribute("Header")?.Value;
    }

    [Fact]
    public void AnUnnamedTwinPutBackBeforeTheOtherDoesNotTakeItsState()
    {
        string deleted = Twins.Replace(TwinA, string.Empty, StringComparison.Ordinal);

        // Delete the first twin: the second one (index 1 now) is followed, as itself.
        Assert.Equal("B", TabsOf(Twins, deleted, 3));
        Assert.Null(TabsOf(Twins, deleted, 1));

        // Undo: the survivor is followed to itself, never to the twin put back before it.
        Assert.Equal("B", TabsOf(deleted, Twins, 1));
    }

    [Fact]
    public void ReorderedTwinsAreNeverSwapped()
    {
        string twinB = "    <TabControl Width=\"300\">\n        <TabItem Header=\"B\"/>\n    </TabControl>\n";
        string swapped = Twins.Replace(TwinA + twinB, twinB + TwinA, StringComparison.Ordinal);
        Assert.NotEqual(Twins, swapped);

        // A moved element may lose its state, but never gives it to the other twin.
        Assert.True(TabsOf(Twins, swapped, 1) is null or "A");
        Assert.True(TabsOf(Twins, swapped, 3) is null or "B");
    }
}
