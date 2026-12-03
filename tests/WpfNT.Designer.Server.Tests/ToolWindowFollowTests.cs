// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Hosts;

namespace WpfNT.Designer.Server.Tests;

/// <summary>
/// hosts/common's <see cref="ToolWindowFollow"/>: which WPF NT tool windows Visual Studio hides while
/// another product's designer is in front, and which it shows again.
/// </summary>
public sealed class ToolWindowFollowTests
{
    private static readonly string[] Panels = ["toolbox", "properties", "outline"];

    [Theory]
    [InlineData(true, "Design", FrontDocument.WpfNTDesigner)]
    [InlineData(true, null, FrontDocument.WpfNTDesigner)]
    [InlineData(false, "Design", FrontDocument.OtherDesigner)]
    [InlineData(false, "design", FrontDocument.OtherDesigner)]
    [InlineData(false, "Form", FrontDocument.OtherDesigner)]
    [InlineData(false, "Code", FrontDocument.Other)]
    [InlineData(false, "", FrontDocument.Other)]
    [InlineData(false, null, FrontDocument.Other)]
    public void TheFrontDocumentsKindComesFromTheViewAndThePhysicalViewName(bool ours, string? physical, FrontDocument expected) =>
        Assert.Equal(expected, ToolWindowFollow.Kind(ours, physical));

    // another XAML designer and the WinForms NT designer may have no physical view name: their editor says what they
    // are; a XAML or C# file opened as text is not a designer.
    [Fact]
    public void AnotherXamlDesignerAndTheWinFormsNTDesignerAreKnownByTheirEditor()
    {
        Assert.Equal(FrontDocument.OtherDesigner, ToolWindowFollow.Kind(false, null, new Guid("f11acc28-31d1-4c80-a34b-f4e09d3d753c")));
        Assert.Equal(FrontDocument.OtherDesigner, ToolWindowFollow.Kind(false, "", new Guid("F11ACC28-31D1-4C80-A34B-F4E09D3D753C")));
        Assert.Equal(FrontDocument.OtherDesigner, ToolWindowFollow.Kind(false, null, new Guid("d86d8626-915a-4718-a2bd-a7132b925860")));
        Assert.Equal(FrontDocument.Other, ToolWindowFollow.Kind(false, null, new Guid("8b382828-6202-11d1-8870-0000f87579d2")));
        Assert.Equal(FrontDocument.Other, ToolWindowFollow.Kind(false, null, Guid.Empty));
    }

    [Fact]
    public void AnotherDesignerHidesTheVisiblePanelsOnly()
    {
        var follow = new ToolWindowFollow();
        var steps = follow.Steps(FrontDocument.OtherDesigner, Panels, p => p != "outline");
        Assert.Equal([("toolbox", true), ("properties", true)], steps);
        Assert.Equal(["properties", "toolbox"], follow.SteppedAside.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void OurDesignerShowsAgainOnlyWhatStepsAsideHid()
    {
        var follow = new ToolWindowFollow();
        follow.Steps(FrontDocument.OtherDesigner, Panels, p => p == "toolbox");
        var steps = follow.Steps(FrontDocument.WpfNTDesigner, Panels, _ => false);
        Assert.Equal([("toolbox", false)], steps);
        Assert.Empty(follow.SteppedAside);
    }

    [Fact]
    public void ACodeDocumentInFrontChangesNothing()
    {
        var follow = new ToolWindowFollow();
        follow.Steps(FrontDocument.OtherDesigner, Panels, _ => true);
        Assert.Empty(follow.Steps(FrontDocument.Other, Panels, _ => false));
        Assert.Equal(3, follow.SteppedAside.Count);
    }

    [Fact]
    public void OurDesignerWithNothingSteppedAsideShowsNothing()
    {
        var follow = new ToolWindowFollow();
        Assert.Empty(follow.Steps(FrontDocument.WpfNTDesigner, Panels, _ => false));
    }

    [Fact]
    public void TwoOtherDesignersInARowHideOnceAndOurDesignerBringsEachBackOnce()
    {
        var follow = new ToolWindowFollow();
        var visible = new HashSet<string>(Panels);
        foreach ((string panel, bool hide) in follow.Steps(FrontDocument.OtherDesigner, Panels, visible.Contains))
        {
            if (hide) visible.Remove(panel);
        }

        Assert.Empty(follow.Steps(FrontDocument.OtherDesigner, Panels, visible.Contains));
        Assert.Equal(3, follow.Steps(FrontDocument.WpfNTDesigner, Panels, visible.Contains).Count);
    }

    [Fact]
    public void AForgottenPanelIsNotShownAgain()
    {
        var follow = new ToolWindowFollow();
        follow.Steps(FrontDocument.OtherDesigner, Panels, _ => true);
        follow.Forget("properties");
        Assert.DoesNotContain(follow.Steps(FrontDocument.WpfNTDesigner, Panels, _ => false), s => s.Panel == "properties");
    }
}
