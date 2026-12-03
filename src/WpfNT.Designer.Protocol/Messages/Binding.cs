// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json.Serialization;

namespace WpfNT.Designer.Protocol.Messages;

/// <summary>What kind of value a data member holds (Phase 9d).</summary>
public enum BindingMemberKind
{
    /// <summary>A value bound to one control (text, number, Boolean, date, enumeration).</summary>
    [JsonStringEnumMemberName("scalar")]
    Scalar,

    /// <summary>An object with members of its own.</summary>
    [JsonStringEnumMemberName("object")]
    Object,

    /// <summary>A collection.</summary>
    [JsonStringEnumMemberName("collection")]
    Collection,
}

/// <summary>A member of a data type.</summary>
public sealed record BindingMember
{
    /// <summary>Gets the property name.</summary>
    public required string Name { get; init; }

    /// <summary>Gets the type as C# writes it.</summary>
    public required string TypeName { get; init; }

    /// <summary>Gets the kind of value.</summary>
    public required BindingMemberKind Kind { get; init; }

    /// <summary>Gets a collection's item type, if known.</summary>
    public string? ItemTypeName { get; init; }

    /// <summary>Gets a value indicating whether the property has no public setter.</summary>
    public required bool IsReadOnly { get; init; }
}

/// <summary>
/// Lists the members at a path of the design-time data context a component sees (from <c>d:DataContext</c>, a
/// <c>DataContext</c> object element or a <c>DataContext</c> binding into the outer context), or of a source
/// component's own type (bindings by ElementName or to Self).
/// </summary>
[RpcMethod("binding/members", RpcMessageKind.Request, Result = typeof(BindingMembersResult))]
public sealed record BindingMembersParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the component whose data context is listed (the root when omitted).</summary>
    public string? ComponentId { get; init; }

    /// <summary>Gets the path from the context (empty: the context's own members).</summary>
    public string? Path { get; init; }

    /// <summary>Gets a component whose own type is listed instead of a data context.</summary>
    public string? SourceComponentId { get; init; }

    /// <summary>
    /// Gets an ancestor type (as the binding writes it, <c>Window</c> or <c>local:Panel</c>) whose members are listed: the
    /// nearest element of that type above <see cref="ComponentId"/> in the live tree (a RelativeSource FindAncestor
    /// binding; Phase 16q).
    /// </summary>
    public string? AncestorType { get; init; }

    /// <summary>Gets which ancestor of <see cref="AncestorType"/> (1, the nearest, when omitted).</summary>
    public int? AncestorLevel { get; init; }

    /// <summary>
    /// Gets a resource key whose object's members are listed: the resource as the element finds it on the surface (a
    /// <c>Source={StaticResource key}</c> binding; Phase 16q).
    /// </summary>
    public string? ResourceKey { get; init; }
}

/// <summary>Result of <c>binding/members</c>.</summary>
public sealed record BindingMembersResult
{
    /// <summary>Gets the full name of the context's type, or null when the component has no known data context.</summary>
    public string? ContextTypeName { get; init; }

    /// <summary>
    /// Gets where the context comes from: designInstance, designData, collectionView (a CollectionViewSource resource
    /// with d:DesignSource: its item type), resource, template (an item template's item), object, binding, unknown,
    /// none or element.
    /// </summary>
    public required string ContextSource { get; init; }

    /// <summary>Gets the component that sets the context, if any.</summary>
    public string? DeclaredOnId { get; init; }

    /// <summary>Gets the type at the path, as C# writes it, if known.</summary>
    public string? PathTypeName { get; init; }

    /// <summary>Gets the members at the path.</summary>
    public required BindingMember[] Members { get; init; }
}

/// <summary>A type of the project that can be a design-time data context.</summary>
public sealed record DataTypeInfo
{
    /// <summary>Gets the identifier: <c>Assembly:Namespace.Type</c>.</summary>
    public required string Id { get; init; }

    /// <summary>Gets the type's full name.</summary>
    public required string FullName { get; init; }

    /// <summary>Gets the type's name.</summary>
    public required string Name { get; init; }

    /// <summary>Gets the assembly's simple name.</summary>
    public required string AssemblyName { get; init; }

    /// <summary>Gets the type's description, if any.</summary>
    public string? Description { get; init; }
}

/// <summary>A keyed resource in scope of a component.</summary>
public sealed record ResourceInfo
{
    /// <summary>Gets the key.</summary>
    public required string Key { get; init; }

    /// <summary>Gets the type name as written.</summary>
    public required string TypeName { get; init; }

    /// <summary>Gets a value indicating whether it is a value converter (<c>IValueConverter</c>).</summary>
    public required bool IsConverter { get; init; }

    /// <summary>
    /// Gets the file the resource is defined in when it is not this document (Phase 16g): <c>App.xaml</c> for the
    /// application's resources, or the file name of a dictionary merged into them.
    /// </summary>
    public string? Source { get; init; }

    /// <summary>
    /// Gets a value indicating whether it is a system resource (Phase 16n): the key is then <c>SystemColors.ControlBrushKey</c>
    /// and is written as <c>{DynamicResource {x:Static SystemColors.ControlBrushKey}}</c>; omitted for keyed resources.
    /// </summary>
    public bool? IsSystem { get; init; }

    /// <summary>Gets the value to write for a system resource, with the document's prefixes; omitted for keyed resources.</summary>
    public string? Markup { get; init; }
}

/// <summary>
/// Lists the keyed resources in scope of a component: its own and its ancestors' <c>Resources</c>, nearest first, then the
/// application's (App.xaml's <c>Application.Resources</c> and the dictionaries merged into them, Phase 16g).
/// </summary>
[RpcMethod("binding/resources", RpcMessageKind.Request, Result = typeof(BindingResourcesResult))]
public sealed record BindingResourcesParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the component (the root when omitted).</summary>
    public string? ComponentId { get; init; }

    /// <summary>
    /// Gets a property of the component: only resources whose type fits it are listed (the property grid's Local
    /// Resource menu; Phase 15b).
    /// </summary>
    public string? PropertyName { get; init; }

    /// <summary>
    /// Gets a value indicating whether to add the system resources (the <c>*Key</c> properties of <c>SystemColors</c>,
    /// <c>SystemFonts</c> and <c>SystemParameters</c>) whose type fits the property, after the keyed ones (Phase 16n).
    /// </summary>
    public bool? IncludeSystem { get; init; }
}

/// <summary>Result of <c>binding/resources</c>.</summary>
public sealed record BindingResourcesResult
{
    /// <summary>Gets the resources.</summary>
    public required ResourceInfo[] Resources { get; init; }
}

/// <summary>Lists the project's data types (public classes that are not elements), for a design-time data context.</summary>
[RpcMethod("binding/types", RpcMessageKind.Request, Result = typeof(BindingTypesResult))]
public sealed record BindingTypesParams
{
    /// <summary>Gets the document whose project is listed.</summary>
    public required int DocumentId { get; init; }
}

/// <summary>Result of <c>binding/types</c>.</summary>
public sealed record BindingTypesResult
{
    /// <summary>Gets the types.</summary>
    public required DataTypeInfo[] Types { get; init; }
}

/// <summary>
/// Sets the design-time data context of a component to a project type (<c>d:DataContext</c> with a
/// <c>d:DesignInstance</c>; the <c>d</c> and <c>mc</c> namespaces are declared when missing), or removes it. One undo step.
/// </summary>
[RpcMethod("binding/setContext", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record BindingSetContextParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the component (the root when omitted).</summary>
    public string? ComponentId { get; init; }

    /// <summary>Gets the type (a <see cref="DataTypeInfo.Id"/>), or null to remove the design-time context.</summary>
    public string? TypeId { get; init; }
}
