// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Buffers.Binary;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Core.Samples;

namespace WpfNT.Designer.Server;

/// <summary>
/// <c>--render-out</c>: renders a document once with the same renderer as the live surface and writes the pixels to
/// a file. The end-to-end tests compare it with a screenshot of the web client, pixel for pixel.
/// </summary>
internal static class RenderOnce
{
    public static async Task<int> RunAsync(ServerOptions options, string output)
    {
        string file = options.File!;
        bool isXaml = file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase);
        if (!file.StartsWith(SampleSurfaces.Prefix, StringComparison.Ordinal) && !isXaml)
        {
            Console.Error.WriteLine("error: --render-out renders built-in samples and .xaml files.");
            return 2;
        }

        byte[]? xaml = isXaml ? await File.ReadAllBytesAsync(file) : null;

        // With --project, the project's assemblies and App.xaml, as the live surface host has them (F-21): its controls
        // render instead of "(not loaded)".
        string? application = null;
        if (options.Project is { } projectPath)
        {
            ProjectSystem.DesignTimeBuildResult result = await ProjectSystem.DesignTimeBuild.RunAsync(projectPath, "Debug");
            if (result.Project is { } project && File.Exists(project.TargetPath))
            {
                var manifest = new Core.Hosting.HostProjectManifest { TargetPath = project.TargetPath, CopyLocalPaths = [.. project.CopyLocalPaths], ApplicationDefinition = project.ApplicationDefinition, ProjectDirectory = Path.GetDirectoryName(project.ProjectPath) };
                SurfaceHost.ProjectAssemblies loaded = SurfaceHost.ProjectAssemblies.Load(manifest);
                Serialization.Xaml.XamlLoader.SetLocalAssembly(loaded.Main, manifest.ProjectDirectory);
                application = project.ApplicationDefinition is { } app && File.Exists(app) ? app : null;
            }
            else
            {
                Console.Error.WriteLine(result.Project is null
                    ? $"warning: the project could not be read: {string.Join("; ", result.Errors)}"
                    : "warning: the project has not been built; rendering without its assembly.");
            }
        }

        using UiThread ui = UiThread.Start("Designer render");
        PixelBuffer? buffer = await ui.InvokeAsync(() =>
        {
            if (application is not null)
            {
                (System.Windows.ResourceDictionary? resources, _) = Serialization.Xaml.XamlLoader.LoadApplicationResources(application);
                if (resources is not null)
                {
                    (System.Windows.Application.Current ?? new System.Windows.Application()).Resources = resources;
                }
            }

            System.Windows.FrameworkElement? root = xaml is not null
                ? Serialization.Xaml.XamlLoader.LoadFile(xaml, file).Result.Root
                : SampleSurfaces.Create(file[SampleSurfaces.Prefix.Length..]);
            if (root is null)
            {
                return null;
            }

            var renderer = new SurfaceRenderer(root);
            (double width, double height) = options.RenderSize ?? (renderer.RootBounds.Width, renderer.RootBounds.Height);
            return renderer.Render(new RenderViewport
            {
                Zoom = options.RenderScale,
                Dpr = 1,
                ScrollX = 0,
                ScrollY = 0,
                Width = width * options.RenderScale,
                Height = height * options.RenderScale,
            });
        });
        if (buffer is null)
        {
            Console.Error.WriteLine($"error: unknown sample '{file}'.");
            return 2;
        }

        byte[] header = new byte[12];
        "BGRA"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)buffer.Width);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), (uint)buffer.Height);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        await using (FileStream stream = File.Create(output))
        {
            await stream.WriteAsync(header);
            await stream.WriteAsync(buffer.Pixels);
        }

        Console.WriteLine($"{buffer.Width}x{buffer.Height} -> {output}");
        return 0;
    }
}
