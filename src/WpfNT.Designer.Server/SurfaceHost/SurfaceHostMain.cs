// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Core.Samples;
using WpfNT.Designer.Serialization.Xaml;
using WpfNT.Designer.Server.Streaming;

using WpfNT.Designer.Model;
using WpfNT.Designer.Extensibility.PropertyEditing;

namespace WpfNT.Designer.Server.SurfaceHost;

/// <summary>
/// The surface host process (<c>--surface-host</c>): owns the design surfaces and the project's code, renders on
/// request. Requests arrive on stdin, responses leave on stdout (<see cref="HostChannel"/>); logs go to stderr.
/// The host exits when stdin closes, so it never outlives the server.
/// </summary>
internal static class SurfaceHostMain
{
    public static async Task<int> RunAsync(string? manifestPath)
    {
        using Stream stdin = Console.OpenStandardInput();
        using Stream stdout = Console.OpenStandardOutput();
        var channel = new HostChannel(stdin, stdout);

        // "Disable project code" (Phase 16p): markup then calls no factory method or ObjectDataProvider either.
        XamlLoader.ProjectCodeDisabled = Environment.GetEnvironmentVariable(CodeDisabledVariable) == "1";

        ProjectAssemblies? project = null;
        string? projectError = null;
        if (manifestPath is not null)
        {
            try
            {
                HostProjectManifest manifest = HostChannel.DeserializeManifest(await File.ReadAllTextAsync(manifestPath))
                    ?? throw new InvalidDataException("Empty project manifest.");
                project = ProjectAssemblies.Load(manifest);
                // A clr-namespace without an assembly in the project's XAML names the project (Phase 16g).
                XamlLoader.SetLocalAssembly(project.Main, manifest.ProjectDirectory);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or BadImageFormatException or System.Text.Json.JsonException)
            {
                projectError = $"The project's assemblies could not be loaded: {e.Message}";
                HostStderr.Write($"the project's assemblies could not be loaded ({e.GetType().Name})", e.Message);
            }
        }

        // The WPF NT assemblies that map their controls into WPF's XAML namespace (WpfNt.Modern...): XAML finds a
        // control in that namespace only in a loaded assembly, and the toolbox offers them with or without a project.
        _ = Editing.ToolboxRules.FrameworkControls;

        using UiThread ui = UiThread.Start("Surface host UI");
        ui.UnhandledException += e => HostStderr.Write($"unhandled {e.GetType().Name} on the UI thread", e.Message);

        // Designer features: the built-ins, then the project's design assemblies (later tables win at the same type).
        var features = new FeatureHost();
        var startupFailures = new List<FeatureFailure>();
        // A design assembly that does not load: its controls show without their designer features, and every document
        // says so (the banner and the IDE's problems), not only the log.
        var unloadedDesign = new List<HostDiagnostic>();
        features.Failed += startupFailures.Add;
        features.AddAssembly(typeof(WpfNT.Designer.Design.BuiltInMetadata).Assembly);
        foreach (string designAssembly in project?.DesignAssemblyPaths ?? [])
        {
            try
            {
                features.AddAssembly(System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyPath(designAssembly));
            }
            catch (Exception e) when (e is IOException or BadImageFormatException)
            {
                HostStderr.Write($"design assembly {Path.GetFileName(designAssembly)} could not be loaded ({e.GetType().Name})", e.Message);
                unloadedDesign.Add(new HostDiagnostic
                {
                    Message = $"The design assembly {Path.GetFileName(designAssembly)} could not be loaded ({e.GetType().Name}), so its controls have no designer features (editors, adorners, smart tags, initializers).",
                    Code = "design-assembly",
                });
            }
        }

        features.Failed -= startupFailures.Add;
        HostDiagnostic[] designProblems = [.. unloadedDesign, .. HostDesign.Failures(startupFailures) ?? []];

        // App.xaml: its resources are visible to StaticResource lookups in every document, as in the running app.
        HostDiagnostic[] applicationProblems = [];
        string? applicationPath = null;
        if (project is not null && manifestPath is not null
            && HostChannel.DeserializeManifest(await File.ReadAllTextAsync(manifestPath)) is { ApplicationDefinition: { } app } && File.Exists(app))
        {
            applicationPath = app;
            applicationProblems = await ui.InvokeAsync(() =>
            {
                (System.Windows.ResourceDictionary? resources, LoadDiagnostic? problem) = XamlLoader.LoadApplicationResources(app);
                if (resources is not null)
                {
                    (System.Windows.Application.Current ?? new System.Windows.Application()).Resources = resources;
                }

                return problem is null ? Array.Empty<HostDiagnostic>() : [ToHost(problem, isError: false, path: app)];
            });
        }

        if (projectError is not null)
        {
            // The project's controls cannot be created: every document says why, not only type: documents.
            applicationProblems = [.. applicationProblems, new HostDiagnostic { Message = projectError, Code = "project-load" }];
        }

        var documents = new Dictionary<int, HostSurface>();
        bool effectsEnabled = true;
        var producers = new Dictionary<int, FrameProducer>();
        int nextId = 1;
        HostTypeRef[] editorTypes = [];
        try
        {
            while (await channel.ReadRequestAsync() is { } request)
            {
                try
                {
                    switch (request.Operation)
                    {
                        case HostOperation.ViewOptions when request.Effects is bool effects:
                            // Effects rendering (Phase 16p): every surface, applied before each frame.
                            effectsEnabled = effects;
                            await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true, ViewChanged = true }, default);
                            break;
                        case HostOperation.ViewOptions:
                            if (!documents.TryGetValue(request.DocumentId ?? 0, out HostSurface? viewed))
                            {
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = false, Error = "Unknown document." }, default);
                                break;
                            }

                            if (request.ViewState is { } shownState)
                            {
                                // The server's copy of the design-time view state, after a host restart (Phase 16c).
                                (bool stateChanged, HostViewState[] kept) = await ui.InvokeAsync(() => viewed.Design is null ? (false, Array.Empty<HostViewState>()) : (viewed.Design.ApplyViewState(shownState, request.Text), viewed.Design.ViewState));
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true, ViewChanged = stateChanged, ViewState = kept }, default);
                                break;
                            }

                            if (request.DragHidden is { } dragged)
                            {
                                // A move's elements, not drawn in their places while it lasts (or drawn again).
                                bool hiddenChanged = await ui.InvokeAsync(() => viewed.Design?.HideForDrag(dragged) ?? false);
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true, ViewChanged = hiddenChanged }, default);
                                break;
                            }

                            if (request.Selection is not null || request.SetsTool)
                            {
                                // The context items of extensions (Phase 16r): the selection and the tool.
                                HostDiagnostic[]? contextFailures = await ui.InvokeAsync(() =>
                                {
                                    if (viewed.Design is null)
                                    {
                                        return null;
                                    }

                                    var failed = new List<FeatureFailure>();
                                    viewed.Design.Features.Failed += failed.Add;
                                    try
                                    {
                                        if (request.Selection is { } selected)
                                        {
                                            viewed.Design.SetSelection(selected);
                                        }

                                        if (request.SetsTool)
                                        {
                                            viewed.Design.SetTool(request.Tool);
                                        }

                                        return HostDesign.Failures(failed);
                                    }
                                    finally
                                    {
                                        viewed.Design.Features.Failed -= failed.Add;
                                    }
                                });
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true, Failures = contextFailures }, default);
                                break;
                            }

                            if (request.TemplateScope is int scopeIndex)
                            {
                                // Template editing scope (Phase 15g): enter a control's template, or leave it (-1).
                                string? scopeError = await ui.InvokeAsync(() =>
                                {
                                    if (viewed.Design is null)
                                    {
                                        return "Only XAML documents have templates to edit.";
                                    }

                                    string? entered = null;
                                    if (scopeIndex < 0)
                                    {
                                        viewed.Design.LeaveTemplate();
                                    }
                                    else
                                    {
                                        entered = viewed.Design.EnterTemplate(scopeIndex, request.TemplateProperty);
                                    }

                                    viewed.Design.PublishView();
                                    return entered;
                                });
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = scopeError is null, Error = scopeError, ViewChanged = scopeError is null }, default);
                                break;
                            }

                            viewed.ShowHidden = request.ShowHidden ?? true;
                            bool shadowChanged = await ui.InvokeAsync(() => viewed.Design?.ShowHidden(viewed.ShowHidden) ?? false);
                            await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true, ViewChanged = shadowChanged }, default);
                            break;
                        case HostOperation.ToolboxTypes when request.Text == "references":
                            HostToolboxType[] referenced = await ui.InvokeAsync(() => project?.ReferencedToolboxTypes() ?? []);
                            await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true, ToolboxTypes = referenced }, default);
                            break;
                        case HostOperation.ToolboxTypes:
                            string? ownClass = documents.TryGetValue(request.DocumentId ?? 0, out HostSurface? listing) ? listing.Design?.XClass : null;
                            HostToolboxType[] toolboxTypes = await ui.InvokeAsync(() => project?.ToolboxTypes(ownClass) ?? []);
                            await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true, ToolboxTypes = toolboxTypes }, default);
                            break;
                        case HostOperation.ToolboxSupport:
                            HostTypeRef[] candidates = request.Types ?? [];
                            bool[] supported = await ui.InvokeAsync(() =>
                                documents.TryGetValue(request.DocumentId ?? 0, out HostSurface? context) && context.Design is { } contextDesign
                                    ? contextDesign.ToolboxSupport(request.Indexes is [int at, ..] ? at : 0, candidates)
                                    : [.. candidates.Select(_ => true)]);
                            await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true, Supported = supported }, default);
                            break;
                        case HostOperation.Binding when request.Text == "types":
                            HostToolboxType[] dataTypes = await ui.InvokeAsync(() => project?.DataTypes() ?? []);
                            await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true, Binding = new HostBindingResult { Types = dataTypes } }, default);
                            break;
                        case HostOperation.Binding:
                            if (!documents.TryGetValue(request.DocumentId ?? 0, out HostSurface? bound) || bound.Design is null)
                            {
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = false, Error = "Only elements of XAML documents have a data context." }, default);
                                break;
                            }

                            HostResponse members = await ui.InvokeAsync(() =>
                            {
                                try
                                {
                                    return request.Text is "resources" or "resources+system"
                                        ? bound.Design.BindingResources(request.Id, request.Index ?? 0, request.Name, request.Text == "resources+system", applicationPath)
                                        : bound.Design.BindingMembers(request.Id, request.Index ?? 0, request.Name ?? string.Empty, request.Indexes is [int source, ..] ? source : null,
                                            request.SourceKind == "ancestor" ? request.SourceName : null, request.SourceLevel ?? 1, request.SourceKind == "resource" ? request.SourceName : null);
                                }
                                catch (Exception e) when (e is ArgumentException or InvalidOperationException)
                                {
                                    return new HostResponse { Id = request.Id, Ok = false, Error = e.Message };
                                }
                            });
                            await channel.WriteAsync(members, default);
                            break;
                        case HostOperation.ApplicationResources when applicationPath is not null && request.Text is { } applicationText:
                            // App.xaml's unsaved buffer (Phase 16g): its resources replace the file's.
                            applicationProblems = await ui.InvokeAsync(() =>
                            {
                                XamlDocument applicationDocument;
                                try
                                {
                                    applicationDocument = XamlDocument.Parse(applicationText);
                                }
                                catch (XamlSyntaxException e)
                                {
                                    return [new HostDiagnostic { Message = $"The resources of {Path.GetFileName(applicationPath)} could not be loaded: {e.Message}", Path = applicationPath, Code = "app-resources" }];
                                }

                                (System.Windows.ResourceDictionary? resources, LoadDiagnostic? problem) = XamlLoader.LoadApplicationResources(applicationDocument, applicationPath);
                                if (resources is not null)
                                {
                                    (System.Windows.Application.Current ?? new System.Windows.Application()).Resources = resources;
                                }

                                return problem is null ? Array.Empty<HostDiagnostic>() : [ToHost(problem, isError: false, path: applicationPath)];
                            });
                            await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true }, default);
                            break;
                        case HostOperation.ApplicationResources:
                            // The project's code is not loaded (not built yet): no application resources to replace.
                            await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true }, default);
                            break;
                        case HostOperation.Completion:
                            // XAML completion (Phase 16f): types only, so it needs no document.
                            HostCompletion[] completions = request.Completion is { } query ? await ui.InvokeAsync(() => HostCompletions.Answer(query)) : [];
                            await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true, Completions = completions }, default);
                            break;
                        case HostOperation.NewTypes:
                            if (!documents.TryGetValue(request.DocumentId ?? 0, out HostSurface? typed) || typed.Design is null)
                            {
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = false, Error = "Only elements of XAML documents have properties." }, default);
                                break;
                            }

                            HostResponse newTypes = await ui.InvokeAsync(() =>
                            {
                                try
                                {
                                    return typed.Design.NewTypes(request.Id, request.Index ?? 0, request.Name ?? string.Empty, project is null ? [] : [project.Main]);
                                }
                                catch (Exception e) when (e is ArgumentException or InvalidOperationException)
                                {
                                    return new HostResponse { Id = request.Id, Ok = false, Error = e.Message };
                                }
                            });
                            await channel.WriteAsync(newTypes, default);
                            break;
                        case HostOperation.Scroll:
                            if (!documents.TryGetValue(request.DocumentId ?? 0, out HostSurface? scrolled) || scrolled.Design is null || request.Scroll is null)
                            {
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = false, Error = "Only ScrollViewers of XAML documents scroll." }, default);
                                break;
                            }

                            HostResponse scroll = await ui.InvokeAsync(() =>
                            {
                                try
                                {
                                    bool moved = scrolled.Design.Scroll(request.Index ?? -1, request.Scroll.DeltaX, request.Scroll.DeltaY);
                                    return new HostResponse { Id = request.Id, Ok = true, ViewChanged = moved };
                                }
                                catch (ArgumentException e)
                                {
                                    return new HostResponse { Id = request.Id, Ok = false, Error = e.Message };
                                }
                            });
                            await channel.WriteAsync(scroll, default);
                            break;
                        case HostOperation.EditorTheme:
                            if (!documents.TryGetValue(request.DocumentId ?? 0, out HostSurface? themed) || themed.Editor is null)
                            {
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = false, Error = "Only editor surfaces take a theme." }, default);
                                break;
                            }

                            await ui.InvokeAsync(() => themed.Editor.SetTheme(request.Theme));
                            await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true }, default);
                            break;
                        case HostOperation.EditorTypes:
                            // The toolbox's controls, for the editors opened next (Phase 16e); the server sends them before each.
                            editorTypes = request.Types ?? [];
                            await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true }, default);
                            break;
                        case HostOperation.Ping:
                            await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true }, default);
                            break;
                        case HostOperation.Open:
                            (HostSurface? opened, string? error, HostDiagnostic[] diagnostics) = await ui.InvokeAsync(() => Create(request.Path ?? string.Empty, project, projectError, features, documents, editorTypes, request.Theme));
                            diagnostics = [.. applicationProblems, .. designProblems, .. diagnostics];
                            if (opened is null)
                            {
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = false, Error = error }, default);
                                break;
                            }

                            int id = nextId++;
                            documents[id] = opened;
                            await ui.InvokeAsync(() => opened.Design?.ShowHidden(opened.ShowHidden));
                            Rect bounds = await ui.InvokeAsync(() => opened.Renderer.RootBounds);
                            await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true, DocumentId = id, RootWidth = bounds.Width, RootHeight = bounds.Height, Diagnostics = diagnostics }, default);
                            break;
                        case HostOperation.RenderFrame:
                            if (!documents.TryGetValue(request.DocumentId ?? 0, out HostSurface? surface) || request.Viewport is null)
                            {
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = false, Error = "Unknown document or missing viewport." }, default);
                                break;
                            }

                            if (!producers.TryGetValue(request.DocumentId!.Value, out FrameProducer? producer))
                            {
                                producer = new FrameProducer(request.FrameDocumentId);
                                producers[request.DocumentId.Value] = producer;
                            }

                            PixelBuffer? reuse = producer.Spare;
                            bool drawEffects = effectsEnabled;
                            PixelBuffer rendered = await ui.InvokeAsync(() =>
                            {
                                DesignEffects.Apply(surface.Renderer.Root, drawEffects);
                                surface.Design?.ShowViewport(request.Viewport);
                                return surface.Renderer.Render(request.Viewport, reuse);
                            });
                            byte[]? frame = producer.Produce(rendered, request.Viewport, request.Full, request.Compression);
                            await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true }, frame ?? ReadOnlyMemory<byte>.Empty);
                            break;
                        case HostOperation.Layout:
                            if (!documents.TryGetValue(request.DocumentId ?? 0, out HostSurface? measured))
                            {
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = false, Error = "Unknown document." }, default);
                                break;
                            }

                            (HostElementLayout[] elements, HostViewState[]? measuredState) = await ui.InvokeAsync(() =>
                            {
                                measured.Renderer.UpdateLayout();
                                return (measured.Load is null ? [] : LayoutCapture.Capture(measured.Load, measured.Renderer.Root, measured.Design), measured.Design?.ViewState);
                            });
                            await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true, Elements = elements, ViewState = measuredState, Inherited = HostDesign.ToHost(measured.Design?.LoadedDocument.Inherited) }, default);
                            break;
                        case HostOperation.Reload:
                            if (!documents.TryGetValue(request.DocumentId ?? 0, out HostSurface? previous) || previous.Path is null || request.Text is null)
                            {
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = false, Error = "Only XAML documents can be reloaded from text." }, default);
                                break;
                            }

                            (HostSurface reloaded, HostDiagnostic[] reloadDiagnostics, bool inPlace) = await ui.InvokeAsync(() =>
                            {
                                if (InPlace(previous, request.Text, features, request.RemovedSpan is [int start, int length] ? (start, length) : null) is { } done)
                                {
                                    return (done.Surface, done.Diagnostics, true);
                                }

                                (HostSurface full, HostDiagnostic[] problems) = LoadXaml(System.Text.Encoding.UTF8.GetBytes(request.Text), previous.Path, features);
                                return (full, problems, false);
                            });
                            reloaded.ShowHidden = previous.ShowHidden;
                            await ui.InvokeAsync(() => reloaded.Design?.ShowHidden(reloaded.ShowHidden));
                            // The design-time view state (shown tab, open Expander; Phase 16c) carries over, before the scope.
                            await ui.InvokeAsync(() => previous.Design is { } before && reloaded.Design?.CarryViewState(before) == true);
                            // The template scope stays on the same control (edits inside a template do not move it) while
                            // the control still has its template in the document.
                            await ui.InvokeAsync(() => HostDesign.CarryOver(previous.Design, reloaded.Design, inPlace));

                            documents[request.DocumentId!.Value] = reloaded;
                            await ui.InvokeAsync(() => RebuildEditors(documents, request.DocumentId.Value, previous.Design?.LoadedDocument));
                            Rect reloadedBounds = await ui.InvokeAsync(() => reloaded.Renderer.RootBounds);
                            await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true, DocumentId = request.DocumentId, RootWidth = reloadedBounds.Width, RootHeight = reloadedBounds.Height, Diagnostics = [.. applicationProblems, .. reloadDiagnostics], InPlace = inPlace }, default);
                            break;
                        case HostOperation.Edit:
                            if (!documents.TryGetValue(request.DocumentId ?? 0, out HostSurface? edited) || edited.Design is null || request.Edit is null)
                            {
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = false, Error = "Only XAML documents can be edited." }, default);
                                break;
                            }

                            HostResponse result = await ui.InvokeAsync(() =>
                            {
                                edited.Renderer.UpdateLayout();
                                return edited.Design.Run(request.Id, request.Edit);
                            });
                            await channel.WriteAsync(result, default);
                            break;
                        case HostOperation.Actions:
                            if (!documents.TryGetValue(request.DocumentId ?? 0, out HostSurface? tagged) || tagged.Design is null || request.Index is not int actionIndex)
                            {
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = false, Error = "Only elements of XAML documents have actions." }, default);
                                break;
                            }

                            await channel.WriteAsync(await ui.InvokeAsync(() => tagged.Design.Actions(request.Id, actionIndex)), default);
                            break;
                        case HostOperation.ContextMenu:
                            if (!documents.TryGetValue(request.DocumentId ?? 0, out HostSurface? menued) || menued.Design is null)
                            {
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true, MenuItems = [] }, default);
                                break;
                            }

                            await channel.WriteAsync(await ui.InvokeAsync(() => menued.Design.MenuItems(request.Id, request.Indexes ?? [])), default);
                            break;
                        case HostOperation.Adorners:
                            if (!documents.TryGetValue(request.DocumentId ?? 0, out HostSurface? adorned) || adorned.Design is null || request.Viewport is null)
                            {
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = false, Error = "Only XAML documents have adorners." }, default);
                                break;
                            }

                            (PixelBuffer? layer, HostDiagnostic[]? layerFailures, bool viewChanged) = await ui.InvokeAsync(() =>
                            {
                                var failed = new List<FeatureFailure>();
                                adorned.Design.Features.Failed += failed.Add;
                                try
                                {
                                    adorned.Renderer.UpdateLayout();
                                    PixelBuffer? pixels = adorned.Design.Adorners(request.Index ?? -1, request.Viewport, request.SelectionChanged, out bool changed, request.Selection);
                                    if (changed)
                                    {
                                        adorned.Renderer.UpdateLayout();
                                    }

                                    // With those of view subscribers during frames since the last report (Phase 16r), once each.
                                    return (pixels, HostDesign.Failures([.. adorned.Design.TakeDeferredFailures().Concat(failed).DistinctBy(f => (f.Provider, f.Message, f.StackTrace, f.Disabled))]), changed);
                                }
                                finally
                                {
                                    adorned.Design.Features.Failed -= failed.Add;
                                }
                            });
                            await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true, Failures = layerFailures, ViewChanged = viewChanged }, GlyphFrame(layer, request.Viewport, request.FrameDocumentId, request.Compression));
                            break;
                        case HostOperation.Properties:
                        case HostOperation.EventSignature:
                        case HostOperation.TextEdit:
                            if (!documents.TryGetValue(request.DocumentId ?? 0, out HostSurface? inspected) || inspected.Design is null)
                            {
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = false, Error = "Only elements of XAML documents have properties." }, default);
                                break;
                            }

                            HostResponse inspection = await ui.InvokeAsync(() =>
                            {
                                try
                                {
                                    inspected.Renderer.UpdateLayout();
                                    return request.Operation switch
                                    {
                                        HostOperation.Properties => inspected.Design.Properties(request.Id, request.Indexes ?? [], request.WithEvents),
                                        HostOperation.TextEdit => inspected.Design.TextEdit(request.Id, request.Index ?? -1),
                                        _ => inspected.Design.EventSignature(request.Id, request.Index ?? -1, request.Name ?? string.Empty),
                                    };
                                }
                                catch (Exception e) when (e is ArgumentException or InvalidOperationException)
                                {
                                    return new HostResponse { Id = request.Id, Ok = true, Error = e.Message };
                                }
                            });
                            await channel.WriteAsync(inspection, default);
                            break;
                        case HostOperation.Input:
                            if (!documents.TryGetValue(request.DocumentId ?? 0, out HostSurface? target) || target.Editor is null || request.Input is null)
                            {
                                await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = false, Error = "Only editor surfaces take input." }, default);
                                break;
                            }

                            await channel.WriteAsync(await ui.InvokeAsync(() => Inject(request.Id, target.Editor, request.Input, documents)), default);
                            break;
                        case HostOperation.Close:
                            if (documents.TryGetValue(request.DocumentId ?? 0, out HostSurface? closing) && closing.Editor is { } closingEditor)
                            {
                                await ui.InvokeAsync(closingEditor.Close);
                            }

                            documents.Remove(request.DocumentId ?? 0);
                            producers.Remove(request.DocumentId ?? 0);
                            await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = true }, default);
                            break;
                    }
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    // A failing document must not end the host; extension code is isolated further in FeatureHost. This
                    // includes file errors of the document's own code or converters (FileNotFoundException is an
                    // IOException): they once ended the host silently as if the server had closed the pipe. When the
                    // pipe really is closed, the answer below fails too and the loop ends there.
                    HostStderr.Write($"{request.Operation} failed ({e.GetType().Name})", e.ToString());
                    await channel.WriteAsync(new HostResponse { Id = request.Id, Ok = false, Error = $"{e.GetType().Name}: {e.Message}" }, default);
                }
            }
        }
        catch (IOException)
        {
            // The server closed the pipe.
        }

        project?.Dispose();
        return 0;
    }

    private static (HostSurface? Surface, string? Error, HostDiagnostic[] Diagnostics) Create(string path, ProjectAssemblies? project, string? projectError, FeatureHost features, Dictionary<int, HostSurface> documents, HostTypeRef[] editorTypes, WpfNT.Designer.Protocol.Messages.EditorTheme? theme = null)
    {
        if (path.StartsWith(EditorPrefix, StringComparison.Ordinal))
        {
            // editor:<document>:<element>:<property> — a property editor from a design assembly, streamed like a surface.
            string[] parts = path[EditorPrefix.Length..].Split(':', 3);
            if (parts.Length != 3 || !int.TryParse(parts[0], out int owner) || !int.TryParse(parts[1], out int element)
                || !documents.TryGetValue(owner, out HostSurface? source) || source.Design is null)
            {
                return (null, $"'{path}' does not name a property of an open XAML document.", []);
            }

            ItemTypeCatalog catalog = Catalog(project, editorTypes, source.Design.Model.Document.Root);
            FrameworkElement? editor = source.Design.CreateEditor(element, parts[2], catalog, out Type? provider);
            if (editor is null)
            {
                return (null, $"The property '{parts[2]}' has no editor.", []);
            }

            var editorSurface = new EditorSurface(owner, element, parts[2], editor, catalog, theme, EditorTheming.Themes(provider));
            return (new HostSurface(editorSurface.Renderer, null, null, null) { Editor = editorSurface }, null, []);
        }

        if (path.StartsWith(SampleSurfaces.Prefix, StringComparison.Ordinal))
        {
            FrameworkElement? sample = SampleSurfaces.Create(path[SampleSurfaces.Prefix.Length..]);
            return sample is null
                ? (null, $"Unknown sample '{path}'. Samples: {string.Join(", ", SampleSurfaces.Names.Select(n => SampleSurfaces.Prefix + n))}.", [])
                : (new HostSurface(new SurfaceRenderer(sample), null, null, null), null, []);
        }

        if (path.StartsWith(TypePrefix, StringComparison.Ordinal))
        {
            if (project is null)
            {
                return (null, projectError ?? "type: documents need a project (--project).", []);
            }

            string typeName = path[TypePrefix.Length..];
            Type? type = project.FindType(typeName);
            if (type is null)
            {
                return (null, $"The project has no public type '{typeName}'.", []);
            }

            if (!typeof(FrameworkElement).IsAssignableFrom(type) || type.IsAbstract || type.GetConstructor(Type.EmptyTypes) is null)
            {
                return (null, $"'{typeName}' must be a non-abstract FrameworkElement with a public parameterless constructor.", []);
            }

            if (typeof(Window).IsAssignableFrom(type) || typeof(System.Windows.Controls.Page).IsAssignableFrom(type))
            {
                return (null, $"'{typeName}' is a {(typeof(Window).IsAssignableFrom(type) ? "Window" : "Page")}; open its XAML file instead.", []);
            }

            try
            {
                return (new HostSurface(new SurfaceRenderer((FrameworkElement)Activator.CreateInstance(type)!), null, null, null), null, []);
            }
            catch (Exception e) when (e is System.Reflection.TargetInvocationException or TypeInitializationException or MemberAccessException)
            {
                // The control's own code threw: show what and where, instead of failing the open.
                LoadException? thrown = LoadException.From(e);
                var placeholder = XamlLoader.ErrorPlaceholder(type.Name, thrown?.Message ?? e.Message);
                return (new HostSurface(new SurfaceRenderer(placeholder), null, null, null), null,
                    [new HostDiagnostic { Message = $"{type.Name} could not be created: {thrown?.Message ?? e.Message}", IsError = true, Code = "document-load", Exception = ToProtocol(thrown) }]);
            }
        }

        if (!path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
        {
            return (null, "Only .xaml files, built-in samples (sample:name) and project controls (type:Namespace.Class) can be opened.", []);
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, $"The file could not be read: {e.Message}", []);
        }

        (HostSurface surface, HostDiagnostic[] diagnostics) = LoadXaml(bytes, path, features);
        return (surface, null, diagnostics);
    }

    private static (HostSurface Surface, HostDiagnostic[] Diagnostics) LoadXaml(byte[] bytes, string path, FeatureHost features)
    {
        (XamlDocument? document, LoadResult result) = XamlLoader.LoadFile(bytes, path);
        UiThread.Flush();
        HostDiagnostic[] diagnostics = result.Diagnostics
            .Select(d => ToHost(d, isError: d.Code is "xaml-syntax" or "document-load" || d.Element is null || d.Element.Parent is null))
            .ToArray();
        var renderer = new SurfaceRenderer(result.Root);
        HostDesign? design = document is null ? null : new HostDesign(document, result, renderer.Root, features, path,
            document.Inherited.Count == 0 ? null : XamlDocument.Load(bytes).WithInherited(document.Inherited));
        if (design is not null)
        {
            renderer.Overlays = () => design.MenuLayers;
        }

        return (new HostSurface(renderer, result, path, design) { LoadDiagnostics = diagnostics }, diagnostics);
    }

    // An edit that only changed attribute values, applied to the live tree instead of loading it again: the same
    // objects and load, a design over the new text. Null when the edit needs a full reload.
    private static (HostSurface Surface, HostDiagnostic[] Diagnostics)? InPlace(HostSurface previous, string text, FeatureHost features, (int Start, int Length)? removed = null)
    {
        if (previous.Design is null || previous.Load is null || previous.Path is null || previous.Editor is not null)
        {
            return null;
        }

        if (previous.Design.LoadedDocument.Inherited.Count > 0)
        {
            return null; // a value taken away from an inherited element is the base class's again: only a load knows it
        }

        XamlDocument after;
        try
        {
            after = XamlDocument.Parse(text);
        }
        catch (XamlSyntaxException)
        {
            return null;
        }

        if (XamlLoader.RefusedMarkup(text, previous.Path).Count > 0)
        {
            return null; // the full load shows what it does not run as placeholders, and never sets it on a live object
        }

        // Structural edits in place (Phase 16h) need the document's view: not inside a template being edited.
        LoadResult load;
        try
        {
            if (!IncrementalReload.TryApply(previous.Design.LoadedDocument, after, previous.Load, new Uri(Path.GetFullPath(previous.Path)), out load, structural: previous.Design.TemplateScopePath is null, removed: removed))
            {
                return null;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // A property's own validation or change handler refused: the full reload builds a new tree anyway.
            return null;
        }

        UiThread.Flush();
        previous.Renderer.UpdateLayout();
        var design = new HostDesign(after, load, previous.Renderer.Root, features, previous.Path);
        previous.Renderer.Overlays = () => design.MenuLayers;
        return (new HostSurface(previous.Renderer, load, previous.Path, design) { LoadDiagnostics = previous.LoadDiagnostics }, previous.LoadDiagnostics);
    }

    // A load problem for the server: its code, element and the exception behind it.
    private static HostDiagnostic ToHost(LoadDiagnostic d, bool isError, string? path = null) => new()
    {
        Message = d.Message,
        Path = d.Path ?? path,
        Line = d.Line,
        Column = d.Column,
        IsError = isError,
        Code = d.Code,
        ComponentId = d.Element is { } element && d.Code is "element-load" or "design-data" ? WpfNT.Designer.Core.Editing.ComponentIds.Of(element.Index) : null,
        Exception = ToProtocol(d.Exception),
    };

    internal static WpfNT.Designer.Protocol.Messages.DiagnosticException? ToProtocol(LoadException? e) => e is null ? null : new()
    {
        Type = e.Type,
        Message = e.Message,
        Frames = [.. e.Frames.Select(f => new WpfNT.Designer.Protocol.Messages.DiagnosticFrame { Method = f.Method, User = f.User, Path = f.Path, Line = f.Line, Column = f.Column })],
    };

    // Input to an editor: whatever its handlers change in the owner's model is returned as the owner's new text.
    private static HostResponse Inject(long id, EditorSurface editor, HostInput input, Dictionary<int, HostSurface> documents)
    {
        if (editor.Lost)
        {
            return new HostResponse { Id = id, Ok = true, Error = "The element this editor edits is no longer in the document." };
        }

        if (!documents.TryGetValue(editor.Owner, out HostSurface? owner) || owner.Design is null)
        {
            return new HostResponse { Id = id, Ok = true, Error = "The document this editor edits is closed." };
        }

        var failures = new List<FeatureFailure>();
        WpfNT.Designer.Model.ModelCommit? first = null;
        WpfNT.Designer.Model.ModelCommit? last = null;
        void OnCommit(WpfNT.Designer.Model.ModelCommit c)
        {
            first ??= c;
            last = c;
        }

        owner.Design.Model.Committed += OnCommit;
        owner.Design.Features.Failed += failures.Add;
        try
        {
            var modifiers = (input.Shift ? WpfNt.Platform.Windowing.KeyModifiers.Shift : 0)
                | (input.Ctrl ? WpfNt.Platform.Windowing.KeyModifiers.Control : 0)
                | (input.Alt ? WpfNt.Platform.Windowing.KeyModifiers.Alt : 0);
            if (input.Kind == "key")
            {
                editor.Key(input.Key ?? string.Empty, modifiers);
            }
            else
            {
                editor.Pointer(input.Kind, input.X, input.Y, input.ClickCount, input.DeltaY);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Extension code in the editor's handlers: reported, the session goes on.
            owner.Design.Features.ReportFailure(typeof(EditorSurface), e);
        }
        finally
        {
            owner.Design.Model.Committed -= OnCommit;
            owner.Design.Features.Failed -= failures.Add;
        }

        return new HostResponse
        {
            Id = id,
            Ok = true,
            OwnerDocumentId = last is null ? null : editor.Owner,
            Text = owner.Design.Saved(last?.After, []).Text,
            Description = first?.Description,
            Failures = HostDesign.Failures(failures),
        };
    }

    // After its document reloads, an editor is rebuilt on the new model (its old model items are gone), on its element
    // followed from the text before (Phase 16h: elements added or removed before it move its index).
    private static void RebuildEditors(Dictionary<int, HostSurface> documents, int owner, XamlDocument? before)
    {
        if (!documents.TryGetValue(owner, out HostSurface? source) || source.Design is null)
        {
            return;
        }

        Func<XamlElement, XamlElement?>? follow = before is null || before.Text == source.Design.LoadedDocument.Text ? null : ViewState.Follow(before, source.Design.LoadedDocument);
        foreach ((int id, HostSurface surface) in documents.Where(d => d.Value.Editor?.Owner == owner).ToArray())
        {
            EditorSurface old = surface.Editor!;
            int at = old.Element;
            if (old.Lost)
            {
                continue;
            }

            if (follow is not null)
            {
                if (old.Element >= before!.Elements.Count || follow(before.Elements[old.Element]) is not { } moved)
                {
                    // The element is gone: the editor is never rebuilt again (the server closes it).
                    old.Lost = true;
                    continue;
                }

                at = moved.Index;
            }

            if (at >= source.Design.LoadedDocument.Elements.Count)
            {
                old.Lost = true;
                continue;
            }

            if (source.Design.CreateEditor(at, old.Property, old.Catalog, out Type? provider) is { } element)
            {
                // The new window first, then the old one closes (the host always has an editor window meanwhile).
                var rebuilt = new EditorSurface(owner, at, old.Property, element, old.Catalog, old.Theme, EditorTheming.Themes(provider));
                if (old.PressedAt is var (x, y))
                {
                    // A drag that changed the value (a slider's thumb) goes on in the rebuilt editor (P2).
                    old.Release();
                    rebuilt.Pointer("down", x, y, 1, 0);
                }

                old.Close();
                documents[id] = new HostSurface(rebuilt.Renderer, null, null, null) { Editor = rebuilt };
            }
        }
    }

    // What editors offer for new items (Phase 16e): the project's creatable types (not the document's own class) and the
    // toolbox's controls the server sent, resolved by XAML namespace and name (one that does not resolve is left out).
    private static ItemTypeCatalog Catalog(ProjectAssemblies? project, HostTypeRef[] toolbox, XamlElement root)
    {
        System.Xaml.XamlSchemaContext schema = System.Windows.Markup.XamlReader.GetWpfSchemaContext();
        var toolboxTypes = new List<Type>();
        foreach (HostTypeRef type in toolbox)
        {
            try
            {
                if (schema.GetXamlType(new System.Xaml.Schema.XamlTypeName(type.Namespace, type.Name))?.UnderlyingType is { } resolved)
                {
                    toolboxTypes.Add(resolved);
                }
            }
            catch (Exception e) when (e is System.Xaml.XamlSchemaException or FileNotFoundException or FileLoadException or TypeLoadException or BadImageFormatException)
            {
                // A control whose assembly cannot be loaded is not offered.
            }
        }

        string? ownClass = root.Attributes.FirstOrDefault(a => a.Name.EndsWith(":Class", StringComparison.Ordinal))?.Value;
        return new ItemTypeCatalog(project?.CreatableTypes(ownClass) ?? [], toolboxTypes);
    }

    /// <summary>The prefix of documents that show a property editor.</summary>
    public const string EditorPrefix = "editor:";

    /// <summary>The environment variable that tells a surface host the project's code is disabled.</summary>
    public const string CodeDisabledVariable = "WPFNT_DESIGNER_CODE_DISABLED";

    // The glyph layer as a frame: the adorners in one full rectangle, or no rectangles to clear the layer.
    private static byte[] GlyphFrame(PixelBuffer? layer, RenderViewport viewport, uint documentId, bool compression)
    {
        var header = new WpfNT.Designer.Protocol.Frames.FrameHeader
        {
            Flags = WpfNT.Designer.Protocol.Frames.FrameFlags.FullFrame | WpfNT.Designer.Protocol.Frames.FrameFlags.GlyphLayer,
            DocumentId = documentId,
            FrameSeq = 0,
            Scale = (float)viewport.Scale,
            ViewportX = viewport.DeviceX,
            ViewportY = viewport.DeviceY,
            ViewportWidth = layer?.Width ?? viewport.DeviceWidth,
            ViewportHeight = layer?.Height ?? viewport.DeviceHeight,
        };
        return layer is null
            ? WpfNT.Designer.Protocol.Frames.FrameCodec.Encode(header, [])
            : FrameEncoder.Encode(header, layer, [new PixelRect(0, 0, layer.Width, layer.Height)], compression);
    }

    /// <summary>The prefix of documents that show a control type of the project.</summary>
    public const string TypePrefix = "type:";

    /// <summary>A document in the host: its renderer, and for XAML documents the load result, file path and design session.</summary>
    private sealed record HostSurface(SurfaceRenderer Renderer, LoadResult? Load, string? Path, HostDesign? Design)
    {
        /// <summary>Gets the interactive editor this surface shows, for <c>editor:</c> documents.</summary>
        public EditorSurface? Editor { get; init; }

        /// <summary>Gets or sets whether elements hidden in the source are shown (the designer's Visibility shadow).</summary>
        public bool ShowHidden { get; set; } = true;

        /// <summary>Gets the problems of the load behind this surface, reported again when an edit is applied in place.</summary>
        public HostDiagnostic[] LoadDiagnostics { get; init; } = [];
    }
}

/// <summary>
/// The surface host's log on stderr (Phase 16r). The server relays a line that starts with <see cref="SafePrefix"/> at
/// warning: the host writes only names, operations and exception types there. Anything else (an exception's message or
/// stack, which can quote the XAML or user code, and whatever the runtime prints) goes to the server's debug level only.
/// </summary>
internal static class HostStderr
{
    /// <summary>The prefix of a line the server may log at warning.</summary>
    public const string SafePrefix = "[safe] ";

    /// <summary>Writes a safe summary line and, when given, a detail line for the debug log.</summary>
    public static void Write(string summary, string? detail = null)
    {
        Console.Error.WriteLine(SafePrefix + "surface host: " + summary.ReplaceLineEndings(" "));
        if (detail is not null)
        {
            Console.Error.WriteLine("surface host detail: " + detail);
        }
    }
}
