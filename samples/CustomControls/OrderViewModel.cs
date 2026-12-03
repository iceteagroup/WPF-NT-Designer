// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Collections.ObjectModel;
using System.ComponentModel;

namespace CustomControls;

/// <summary>A view model for the data binding samples and tests (Phase 9d): scalars, an object and a collection.</summary>
[Description("An order with its customer and lines.")]
public class OrderViewModel
{
    /// <summary>Gets or sets the order number.</summary>
    public string Number { get; set; } = "SO-1001";

    /// <summary>Gets or sets a value indicating whether the order ships express.</summary>
    public bool IsExpress { get; set; } = true;

    /// <summary>Gets or sets the customer.</summary>
    public Customer Customer { get; set; } = new();

    /// <summary>Gets the order lines.</summary>
    public ObservableCollection<OrderLine> Lines { get; } = [new() { Product = "Tea", Quantity = 2, Price = 3.5m }];

    /// <summary>Gets the tags.</summary>
    public List<string> Tags { get; } = ["new"];

    /// <summary>Gets the order total.</summary>
    public decimal Total => 7m;
}

/// <summary>A customer.</summary>
public class Customer
{
    /// <summary>Gets or sets the name.</summary>
    public string FullName { get; set; } = "Ice Tea Group";

    /// <summary>Gets or sets the email address.</summary>
    public string Email { get; set; } = "orders@example.com";

    /// <summary>Gets or sets a value indicating whether the customer is a VIP.</summary>
    public bool IsVip { get; set; }
}

/// <summary>An order line.</summary>
public class OrderLine
{
    /// <summary>Gets or sets the product.</summary>
    public string Product { get; set; } = string.Empty;

    /// <summary>Gets or sets the quantity.</summary>
    public int Quantity { get; set; }

    /// <summary>Gets or sets the unit price.</summary>
    public decimal Price { get; set; }

    /// <summary>Gets a value indicating whether the line is free.</summary>
    public bool IsFree => Price == 0;
}
