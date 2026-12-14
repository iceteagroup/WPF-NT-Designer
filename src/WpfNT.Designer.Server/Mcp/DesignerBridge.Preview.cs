// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json.Nodes;
using ModelContextProtocol;
using WpfNT.Designer.Protocol;
using WpfNT.Designer.Protocol.Messages;

namespace WpfNT.Designer.Server.Mcp;

/// <summary>
/// set_preview (the NT designers' shared preview tool): how a document is shown. In WPF that is its design size
/// (d:DesignWidth and d:DesignHeight, which only the designer reads), the artboard background and whether effects are
/// drawn. With nothing given it only reads.
/// </summary>
internal sealed partial class DesignerBridge
{
    public async Task<string> SetPreviewAsync(int document, double? designWidth, double? designHeight, bool clearDesignSize, string? background, bool? effects, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        if (background is not null && background is not ("plain" or "checkerboard"))
        {
            throw new McpException($"'{background}' is not a background: plain (the theme's) or checkerboard (shows transparency).");
        }

        if ((designWidth is not null || designHeight is not null) && clearDesignSize)
        {
            throw new McpException("Give a design size or clearDesignSize, not both.");
        }

        if (designWidth is <= 0 || designHeight is <= 0)
        {
            throw new McpException("The design size is in design units and above zero.");
        }

        if (designWidth is not null || designHeight is not null || clearDesignSize)
        {
            DesignSizeResult now = await c.RequestAsync("document/designSize", new DesignSizeParams { DocumentId = document }, ProtocolJsonContext.Default.DesignSizeParams, ProtocolJsonContext.Default.DesignSizeResult, cancellationToken);
            await c.RequestAsync(
                "document/setDesignSize",
                clearDesignSize ? new SetDesignSizeParams { DocumentId = document } : new SetDesignSizeParams { DocumentId = document, Width = designWidth ?? now.Width ?? Open(document).Host.Width, Height = designHeight ?? now.Height ?? Open(document).Host.Height },
                ProtocolJsonContext.Default.SetDesignSizeParams,
                cancellationToken);
            LogWrite(logger, "wpf_set_preview", document);
        }

        if (background is not null || effects is not null)
        {
            await c.RequestAsync("artboard/setPreferences", new SetArtboardPreferencesParams { ArtboardBackground = background, EffectsEnabled = effects }, ProtocolJsonContext.Default.SetArtboardPreferencesParams, cancellationToken);
        }

        DesignSizeResult size = await c.RequestAsync("document/designSize", new DesignSizeParams { DocumentId = document }, ProtocolJsonContext.Default.DesignSizeParams, ProtocolJsonContext.Default.DesignSizeResult, cancellationToken);
        ArtboardPreferencesResult artboard = await c.RequestAsync("artboard/preferences", new ArtboardPreferencesParams(), ProtocolJsonContext.Default.ArtboardPreferencesParams, ProtocolJsonContext.Default.ArtboardPreferencesResult, cancellationToken);
        return At(new JsonObject
        {
            ["designSize"] = size.Width is double w && size.Height is double h ? new JsonObject { ["width"] = w, ["height"] = h } : null,
            ["rootSetsSize"] = size.Fixed ? true : null,
            ["background"] = artboard.ArtboardBackground,
            ["effects"] = artboard.EffectsEnabled,
            ["backgrounds"] = new JsonArray("plain", "checkerboard"),
            ["note"] = size.Fixed ? "The root sets its own Width or Height, which the design size does not change." : null,
        }, document);
    }
}
