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

        using UiThread ui = UiThread.Start("Designer render");
        PixelBuffer? buffer = await ui.InvokeAsync(() =>
        {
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
