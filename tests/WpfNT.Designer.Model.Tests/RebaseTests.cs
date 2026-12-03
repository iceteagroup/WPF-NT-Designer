// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Extensibility;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Model.Tests;

/// <summary>Data types for <see cref="RebaseTests"/>: two types with a member of the same name, and a derived one.</summary>
public class RebaseOrder
{
    /// <summary>Gets or sets the order's name.</summary>
    public string Name { get; set; } = string.Empty;
}

/// <summary>A type with a member named like <see cref="RebaseOrder.Name"/>, which is not it.</summary>
public class RebaseCustomer
{
    /// <summary>Gets or sets the customer's name.</summary>
    public string Name { get; set; } = string.Empty;
}

/// <summary>An order of a kind: it has the order's members.</summary>
public class RebaseRushOrder : RebaseOrder
{
}

/// <summary>Phase 16q: a dropped member is bound from the target's own context only when it is the same member there.</summary>
public sealed class RebaseTests
{
    private const string View = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
              xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
              xmlns:t="clr-namespace:WpfNT.Designer.Model.Tests;assembly=WpfNT.Designer.Model.Tests"
              mc:Ignorable="d" d:DataContext="{d:DesignInstance t:RebaseOrder}">
            <StackPanel x:Name="buyer" d:DataContext="{d:DesignInstance t:RebaseCustomer}"/>
            <StackPanel x:Name="rush" d:DataContext="{d:DesignInstance t:RebaseRushOrder}"/>
        </Grid>
        """;

    [Fact]
    public void AMemberWithTheSameNameOfAnotherTypeIsNotRebased()
    {
        var model = new XamlModelService(XamlDocument.Parse(View.ReplaceLineEndings("\n")), new EditingContext());
        XamlModelItem root = model.ItemAt(0);
        XamlModelItem Named(string name) => (XamlModelItem)model.FromName(name)!;
        Assert.Equal(typeof(RebaseCustomer), DataBindings.ContextOf(Named("buyer")).Type);

        // Order.Name dropped where the context is a Customer: Customer.Name is another member, so it is not bound.
        Assert.Null(DataBindings.RebaseOutside(root, "Name", Named("buyer"), null));

        // Where the context is a kind of order, it is the same member.
        Assert.Equal((typeof(RebaseRushOrder), "Name", (string?)null), DataBindings.RebaseOutside(root, "Name", Named("rush"), null));
    }
}
