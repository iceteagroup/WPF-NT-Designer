// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Protocol.Tests;

public sealed class CatalogTests
{
    // The plan's method list, plus frame/ack from "Frames".
    private static readonly string[] PlanMethods =
    [
        "action/invoke", "action/list", "clipboard/copy", "clipboard/cut", "clipboard/paste", "component/add",
        "component/delete", "diagnostics/update", "document/close", "document/dirtyChanged", "document/open", "document/outline",
        "document/viewChanged", "document/attach", "document/closed", "document/update", "view/options", "view/templateScope", "view/scroll", "component/reparent", "document/text",
        "document/save", "document/sourceChanged", "drag/begin", "drag/cancel", "drag/commit", "event/create", "frame/ack", "grid/track", "layout/pin", "layout/arrange", "resource/create", "resource/targets",
        "resource/tree", "resource/rename", "resource/delete", "resource/apply", "resource/add", "resource/setValue",
        "glyphs/update", "input/key", "input/pointer", "property/list", "property/openEditor", "property/set",
        "redo", "selection/changed", "selection/hitTest", "selection/set", "session/initialize",
        "property/convertToLocal", "property/locate", "property/openCategoryEditor", "property/newTypes", "property/new", "property/setTransform",
        "surface/sizeChanged", "editor/surfaceReset", "editor/surfaceClosed", "editor/setTheme", "toolbox/list", "toolbox/choose", "undo", "viewport/set", "binding/members", "binding/types", "binding/setContext", "binding/resources", "project/images", "document/designSize", "document/setDesignSize", "property/setMany",
        "component/setDesignFlags", "document/reload", "artboard/preferences", "artboard/setPreferences", "artboard/preferencesChanged",
        "designer/options", "designer/optionsChanged", "code/locate",
        "xaml/complete",

        // The user's snap lines, from the rulers.
        "snapLines/list", "snapLines/set", "snapLines/move",

        // Phase 16l: in-place text editing (F2).
        "component/textEdit",

        // Phase 16g: the server's requests to an IDE host.
        "host/readFile", "host/editFile", "host/openDocument", "host/saveFiles",

        // Phase 16r: the tool context item, extension menu entries, the log for IDE output windows, problem files.
        "tool/set", "contextMenu/items", "contextMenu/run", "log/subscribe", "log/entry", "source/read",
    ];

    [Fact]
    public void CatalogHasExactlyThePlanMethods()
    {
        Assert.Equal(PlanMethods.Order(StringComparer.Ordinal), ProtocolCatalog.Methods.Select(m => m.Name));
    }

    [Fact]
    public void EveryMessageTypeHasJsonMetadata()
    {
        foreach (Type type in Samples.RecordTypes())
        {
            Assert.NotNull(ProtocolJsonContext.Default.GetTypeInfo(type));
        }
    }

    [Fact]
    public void RequestsHaveResultsAndNotificationsDoNot()
    {
        foreach (RpcMethodInfo m in ProtocolCatalog.Methods)
        {
            Assert.Equal(m.Kind is RpcMessageKind.Request or RpcMessageKind.ServerRequest, m.ResultType is not null);
            Assert.NotNull(m.ParamsTypeInfo);
        }
    }
}
