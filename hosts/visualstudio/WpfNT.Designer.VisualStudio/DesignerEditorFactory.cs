// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.TextManager.Interop;
using IServiceProvider = Microsoft.VisualStudio.OLE.Interop.IServiceProvider;

namespace WpfNT.Designer.VisualStudio;

/// <summary>
/// Creates designer views for <c>.xaml</c> files ("Open With… > WPF NT Designer"; registered with a low priority so
/// the other editors stay the default). The document data is the file's text buffer, shared with a text editor
/// opened on the same file.
/// </summary>
[Guid(PackageIds.EditorFactoryGuidString)]
internal sealed class DesignerEditorFactory(DesignerPackage package) : IVsEditorFactory
{
    private ServiceProvider? site;

    public int SetSite(IServiceProvider psp)
    {
        site = new ServiceProvider(psp);
        return VSConstants.S_OK;
    }

    public int Close()
    {
        site?.Dispose();
        site = null;
        return VSConstants.S_OK;
    }

    public int MapLogicalView(ref Guid rguidLogicalView, out string? pbstrPhysicalView)
    {
        pbstrPhysicalView = null;
        return rguidLogicalView == VSConstants.LOGVIEWID_Primary || rguidLogicalView == VSConstants.LOGVIEWID_Designer
            ? VSConstants.S_OK
            : VSConstants.E_NOTIMPL;
    }

    public int CreateEditorInstance(
        uint grfCreateDoc,
        string pszMkDocument,
        string pszPhysicalView,
        IVsHierarchy pvHier,
        uint itemid,
        IntPtr punkDocDataExisting,
        out IntPtr ppunkDocView,
        out IntPtr ppunkDocData,
        out string? pbstrEditorCaption,
        out Guid pguidCmdUI,
        out int pgrfCDW)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ppunkDocView = IntPtr.Zero;
        ppunkDocData = IntPtr.Zero;
        pbstrEditorCaption = null;
        pguidCmdUI = typeof(DesignerEditorFactory).GUID;
        pgrfCDW = 0;
        if ((grfCreateDoc & (VSConstants.CEF_OPENFILE | VSConstants.CEF_SILENT)) == 0)
        {
            return VSConstants.E_INVALIDARG;
        }

        IVsTextLines? textLines;
        if (punkDocDataExisting == IntPtr.Zero)
        {
            // No document data yet: a new text buffer, which Visual Studio loads from the file.
            Type bufferClass = typeof(VsTextBufferClass);
            Guid riid = typeof(IVsTextLines).GUID;
            Guid clsid = bufferClass.GUID;
            if (site?.GetService(typeof(SLocalRegistry)) is not ILocalRegistry registry)
            {
                return VSConstants.E_UNEXPECTED;
            }

            ErrorHandler.ThrowOnFailure(registry.CreateInstance(clsid, null, ref riid, (uint)CLSCTX.CLSCTX_INPROC_SERVER, out IntPtr pointer));
            try
            {
                textLines = (IVsTextLines)Marshal.GetObjectForIUnknown(pointer);
            }
            finally
            {
                Marshal.Release(pointer);
            }

            if (textLines is IObjectWithSite withSite && site.GetService(typeof(IServiceProvider)) is { } provider)
            {
                withSite.SetSite(provider);
            }
        }
        else
        {
            textLines = Marshal.GetObjectForIUnknown(punkDocDataExisting) as IVsTextLines;
            if (textLines is null)
            {
                return VSConstants.VS_E_INCOMPATIBLEDOCDATA; // open in another editor that is not text-based
            }
        }

        var pane = new DesignerPane(package, pszMkDocument, textLines);
        ppunkDocView = Marshal.GetIUnknownForObject(pane);
        ppunkDocData = Marshal.GetIUnknownForObject(textLines);
        pbstrEditorCaption = " [Design]";
        return VSConstants.S_OK;
    }
}
