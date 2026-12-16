// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using WpfNT.Designer.Server.Editing;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// The toolbox rules WinForms, WPF and MAUI designers share: [Obsolete] hides, a root type is an item only when it
/// declares [ToolboxItem] itself, [Category] is inherited, and a library's types without one group under the
/// assembly's name.
/// </summary>
public sealed class ToolboxSharedRulesTests
{
#pragma warning disable CS0618 // the obsolete sample type is the point
    [Fact]
    public void ObsoleteTypesAreNoItems() => Assert.False(ToolboxRules.IsOffered(typeof(SharedRulesOldButton)));
#pragma warning restore CS0618

    [Fact]
    public void ARootTypeIsAnItemOnlyWhenItDeclaresToolboxItemItself()
    {
        Assert.False(ToolboxRules.IsOffered(typeof(SharedRulesPlainWindow)));
        Assert.True(ToolboxRules.IsOffered(typeof(SharedRulesToolWindow)));
    }

    [Fact]
    public void CategoryIsInheritedElseTheAssemblysName()
    {
        Assert.Equal("Cards", ToolboxRules.CategoryOf(typeof(SharedRulesDerivedCard)));
        Assert.Equal(typeof(SharedRulesPlainCard).Assembly.GetName().Name, ToolboxRules.CategoryOf(typeof(SharedRulesPlainCard)));
        Assert.True(ToolboxRules.IsOffered(typeof(SharedRulesPlainCard)));
    }
}

[Obsolete("Use Button.")]
public class SharedRulesOldButton : Button;

public class SharedRulesPlainWindow : Window;

[ToolboxItem(true)]
public class SharedRulesToolWindow : Window;

[Category("Cards")]
public class SharedRulesCard : Control;

public class SharedRulesDerivedCard : SharedRulesCard;

public class SharedRulesPlainCard : Control;
