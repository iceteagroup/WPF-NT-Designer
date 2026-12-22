// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;

namespace WpfNT.Designer.VisualStudio;

/// <summary>GUIDs and command ids (keep in sync with Commands.vsct).</summary>
internal static class PackageIds
{
    public const string PackageGuidString = "4f6a1f2e-6b0e-4d8b-9a55-2a3a0f1c7e01";
    public const string XamlSelectedContextGuidString = "4f6a1f2e-6b0e-4d8b-9a55-2a3a0f1c7e0a";
    public const string EditorFactoryGuidString = "4f6a1f2e-6b0e-4d8b-9a55-2a3a0f1c7e02";
    public const string CommandSetGuidString = "4f6a1f2e-6b0e-4d8b-9a55-2a3a0f1c7e03";
    public const string PropertiesWindowGuidString = "4f6a1f2e-6b0e-4d8b-9a55-2a3a0f1c7e04";
    public const string OutlineWindowGuidString = "4f6a1f2e-6b0e-4d8b-9a55-2a3a0f1c7e05";
    public const string ToolboxWindowGuidString = "4f6a1f2e-6b0e-4d8b-9a55-2a3a0f1c7e06";
    public const string DataWindowGuidString = "4f6a1f2e-6b0e-4d8b-9a55-2a3a0f1c7e08";
    public const string ResourcesWindowGuidString = "4f6a1f2e-6b0e-4d8b-9a55-2a3a0f1c7e09";
    public const string OptionsPageGuidString = "4f6a1f2e-6b0e-4d8b-9a55-2a3a0f1c7e0b"; // also in registration.json

    public static readonly Guid CommandSet = new(CommandSetGuidString);

    public const int ShowProperties = 0x0100;
    public const int ShowOutline = 0x0101;
    public const int ShowToolbox = 0x0102;
    public const int ShowData = 0x0103;
    public const int CopyMcpConfiguration = 0x0104;
    public const int OpenInDesigner = 0x0105;
    public const int ShowResources = 0x0106;
    public const int OpenInDesignerFromTools = 0x0107; // the Tools menu's copy, always visible
}
