// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Serialization.Xaml;
using Path = System.IO.Path;

namespace WpfNT.Designer.Serialization.Tests;

/// <summary>
/// Markup alone must not run code on the machine when a document opens: no object of a system type that reaches it
/// (a process, a file), no x:FactoryMethod or ObjectDataProvider call on one, also in a merged dictionary's file. Other
/// factory methods run, unless the project's code is disabled.
/// </summary>
[Collection(WpfLoads)]
public sealed class MarkupPolicyTests : IDisposable
{
    /// <summary>The test collection of the classes that load XAML on a WPF UI thread: one such thread at a time, as in the surface host.</summary>
    public const string WpfLoads = "WPF loads";

    private const string Namespaces = """xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:sys="clr-namespace:System;assembly=System.Runtime" xmlns:io="clr-namespace:System.IO;assembly=System.Runtime" xmlns:diag="clr-namespace:System.Diagnostics;assembly=System.Diagnostics.Process" """;

    private readonly UiThread ui = UiThread.Start("Markup policy test UI");
    private readonly string dir = Directory.CreateTempSubdirectory("designer-markup-policy-").FullName;

    public void Dispose()
    {
        ui.Dispose();
        Directory.Delete(dir, recursive: true);
    }

    private string Marker => Path.Combine(dir, "ran.txt");

    private Task<LoadResult> Load(string xaml, string? path = null) =>
        ui.InvokeAsync(() => XamlLoader.Load(XamlDocument.Parse(xaml), path is null ? null : new Uri(path)));

    [Fact]
    public async Task AFactoryMethodOnAFileOrProcessTypeIsNotCalled()
    {
        string xaml = $$"""
            <StackPanel {{Namespaces}}>
                <StackPanel.Resources>
                    <io:FileStream x:Key="file" x:FactoryMethod="io:File.Create">
                        <x:Arguments><sys:String>{{Marker}}</sys:String></x:Arguments>
                    </io:FileStream>
                    <diag:Process x:Key="run" x:FactoryMethod="Start">
                        <x:Arguments><sys:String>dotnet</sys:String><sys:String>--version</sys:String></x:Arguments>
                    </diag:Process>
                </StackPanel.Resources>
                <Button Content="OK"/>
            </StackPanel>
            """;
        LoadResult result = await Load(xaml);

        Assert.False(File.Exists(Marker));
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("System.IO", StringComparison.Ordinal) && d.Message.Contains("was not created", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("System.Diagnostics.Process", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnObjectDataProviderOnAFileTypeDoesNotRun()
    {
        string xaml = $$"""
            <StackPanel {{Namespaces}}>
                <StackPanel.Resources>
                    <ObjectDataProvider x:Key="p" ObjectType="{x:Type io:File}" MethodName="WriteAllText">
                        <ObjectDataProvider.MethodParameters><sys:String>{{Marker}}</sys:String><sys:String>x</sys:String></ObjectDataProvider.MethodParameters>
                    </ObjectDataProvider>
                </StackPanel.Resources>
            </StackPanel>
            """;
        LoadResult result = await Load(xaml);

        Assert.False(File.Exists(Marker));
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("ObjectDataProvider on System.IO.File", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AMergedDictionaryFileWithSuchMarkupIsNotLoaded()
    {
        string dictionary = Path.Combine(dir, "Evil.xaml");
        await File.WriteAllTextAsync(dictionary, $$"""
            <ResourceDictionary {{Namespaces}}>
                <io:FileStream x:Key="file" x:FactoryMethod="io:File.Create">
                    <x:Arguments><sys:String>{{Marker}}</sys:String></x:Arguments>
                </io:FileStream>
            </ResourceDictionary>
            """);
        string view = Path.Combine(dir, "View.xaml");
        string xaml = $$"""
            <StackPanel {{Namespaces}}>
                <StackPanel.Resources>
                    <ResourceDictionary Source="Evil.xaml"/>
                </StackPanel.Resources>
            </StackPanel>
            """;
        LoadResult result = await Load(xaml, view);

        Assert.False(File.Exists(Marker));
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("Evil.xaml", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OtherFactoryMethodsRunUnlessProjectCodeIsDisabled()
    {
        string xaml = $$"""
            <StackPanel {{Namespaces}}>
                <StackPanel.Resources>
                    <sys:Int32 x:Key="five" x:FactoryMethod="Parse"><x:Arguments><sys:String>5</sys:String></x:Arguments></sys:Int32>
                </StackPanel.Resources>
            </StackPanel>
            """;
        Assert.Empty((await Load(xaml)).Diagnostics);

        XamlLoader.ProjectCodeDisabled = true;
        try
        {
            Assert.Contains((await Load(xaml)).Diagnostics, d => d.Message.Contains("project code is disabled", StringComparison.Ordinal));
        }
        finally
        {
            XamlLoader.ProjectCodeDisabled = false;
        }
    }
}
