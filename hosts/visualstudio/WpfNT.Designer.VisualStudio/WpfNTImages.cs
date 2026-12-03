// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Windows.Media.Imaging;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace WpfNT.Designer.VisualStudio;

/// <summary>
/// The extension's images (tools/icons/gen-icons.mjs): the tool windows' glyphs with the orange WPF NT diamond, and
/// Visual Studio's own XAML, user control and C# file images with that diamond drawn over them for Solution Explorer. They are drawn
/// for the light theme and added to the image service as themable images, so Visual Studio inverts their lightness on a
/// dark theme as it does for its own image library. Made once, on the UI thread, the first time one is asked for.
/// </summary>
internal static class WpfNTImages
{
    private static readonly Dictionary<string, ImageMoniker> ToolWindows = new(StringComparer.Ordinal);
    private static readonly Dictionary<XamlKind, ImageMoniker> Files = new();
    // The handles keep the images in the image service's cache.
    private static readonly List<object> Handles = new();
    private static bool made;

    /// <summary>The icon of a tool window (properties, outline, toolbox, data, resources).</summary>
    public static ImageMoniker ToolWindow(string panel)
    {
        Make();
        return ToolWindows.TryGetValue(panel, out ImageMoniker image) ? image : default;
    }

    /// <summary>The Solution Explorer image of a XAML view or its code-behind.</summary>
    public static ImageMoniker File(XamlKind kind)
    {
        Make();
        return Files.TryGetValue(kind, out ImageMoniker image) ? image : kind switch
        {
            XamlKind.CodeBehind => KnownMonikers.CSFileNode,
            XamlKind.VisualBasicCodeBehind => KnownMonikers.VBFileNode,
            XamlKind.UserControl => KnownMonikers.WPFUserControl,
            _ => KnownMonikers.WPFFile,
        };
    }

    private static void Make()
    {
        if (made)
        {
            return;
        }

        if (!ThreadHelper.CheckAccess())
        {
            ThreadHelper.JoinableTaskFactory.Run(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                Make();
            });
            return;
        }

        made = true;
        try
        {
            object service = ServiceProvider.GlobalProvider.GetService(typeof(SVsImageService));
            if (service is not IVsManagedImageService managed || service is not IVsImageService2 images)
            {
                return;
            }

            foreach (string panel in new[] { "properties", "outline", "toolbox", "data", "resources" })
            {
                ToolWindows[panel] = Embedded(managed, "ToolWindow" + char.ToUpperInvariant(panel[0]) + panel.Substring(1) + "32.png");
            }

            ImageMoniker badge = Embedded(managed, "Badge32.png");
            // The image catalog has no Window or Page image: both take its XAML file image.
            ImageMoniker view = Badged(images, KnownMonikers.WPFFile, badge);
            Files[XamlKind.Window] = view;
            Files[XamlKind.Page] = view;
            Files[XamlKind.UserControl] = Badged(images, KnownMonikers.WPFUserControl, badge);
            Files[XamlKind.CodeBehind] = Badged(images, KnownMonikers.CSFileNode, badge);
            Files[XamlKind.VisualBasicCodeBehind] = Badged(images, KnownMonikers.VBFileNode, badge);
        }
        catch (Exception e)
        {
            System.Diagnostics.Debug.WriteLine("WPF NT Designer: the images could not be made: " + e.Message);
        }
    }

    /// <summary>An image embedded in the assembly (32 px: 16 device-independent pixels at 192 dpi), added as themable.</summary>
    private static ImageMoniker Embedded(IVsManagedImageService managed, string name)
    {
        using System.IO.Stream stream = typeof(WpfNTImages).Assembly.GetManifestResourceStream("WpfNT.Designer.VisualStudio.Resources." + name)!;
        BitmapFrame image = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        image.Freeze();
        IImageHandle handle = managed.AddCustomImage(image, true);
        Handles.Add(handle);
        return handle.Moniker;
    }

    private static ImageMoniker Badged(IVsImageService2 images, ImageMoniker image, ImageMoniker badge)
    {
        ImageCompositionLayer[] layers = { Layer(image), Layer(badge) };
        IImageHandle handle = images.AddCustomCompositeImage(16, 16, layers.Length, layers);
        Handles.Add(handle);
        return handle.Moniker;
    }

    // A whole-image layer; its alignments must be set (the default 0 is rejected when Visual Studio draws the composite).
    private static ImageCompositionLayer Layer(ImageMoniker moniker) => new()
    {
        ImageMoniker = moniker,
        VirtualWidth = 16,
        VirtualHeight = 16,
        HorizontalAlignment = (uint)_UIImageHorizontalAlignment.IHA_Left,
        VerticalAlignment = (uint)_UIImageVerticalAlignment.IVA_Top,
    };
}

/// <summary>What a XAML file of a project is, for its image.</summary>
internal enum XamlKind
{
    Window,
    Page,
    UserControl,
    CodeBehind,

    /// <summary>A view's Visual Basic code-behind, .xaml.vb.</summary>
    VisualBasicCodeBehind,
}
