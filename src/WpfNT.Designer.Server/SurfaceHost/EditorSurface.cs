// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using WpfNt.Platform.Headless;
using WpfNt.Platform.Windowing;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Core.Rendering;

namespace WpfNT.Designer.Server.SurfaceHost;

/// <summary>
/// An interactive property editor: the design assembly's WPF NT element in a headless window, so pointer and
/// keyboard input from the client can be injected into it, rendered where it is. Use on the UI thread.
/// </summary>
internal sealed class EditorSurface
{
    private readonly Window window;
    private readonly Border content;
    private readonly HeadlessWindow input;

    /// <summary>
    /// Gets or sets a value indicating whether the element the editor edits is gone (Phase 16h): it is not rebuilt again
    /// (never on whatever element now has its index) and takes no input; the server closes it.
    /// </summary>
    public bool Lost { get; set; }

    public EditorSurface(int owner, int element, string property, FrameworkElement editor, WpfNT.Designer.Extensibility.PropertyEditing.ItemTypeCatalog? catalog = null, WpfNT.Designer.Protocol.Messages.EditorTheme? theme = null, bool themed = true)
    {
        Catalog = catalog;
        Theme = theme;
        Themed = themed;
        Owner = owner;
        Element = element;
        Property = property;
        // The surface host makes its own Application to hold a project's App.xaml resources; its default shutdown mode
        // would end it when the last editor window closes (rebuilding an editor closes the old one; Phase 16d): editors
        // never shut the host down.
        if (Application.Current is { ShutdownMode: not ShutdownMode.OnExplicitShutdown } app)
        {
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }

        // The editor is drawn in the designer's theme (its background, text, boxes, lists and buttons), like the panel
        // or dialog it is shown in.
        content = new Border { Child = editor };
        EditorTheming.Apply(content, theme, Themed);
        window = new Window
        {
            Content = content,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            // Each editor window has a place of its own on the headless screen: the platform tracks the pointer in screen
            // coordinates, so overlapping editors (the property grid shows several, Phase 16d) would take each other's input.
            Left = ScreenSlots.Width * (slot = Slots.Take()),
            Top = 0,
        };
        window.Show();
        if (System.Windows.Threading.Dispatcher.CurrentDispatcher is { } dispatcher)
        {
            dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        }

        input = (WpfNt.Platform.PlatformServices.Current as HeadlessPlatform)?.HeadlessWindows.Windows.LastOrDefault()
            ?? throw new InvalidOperationException("Interactive editors need the headless platform.");
        Focus();
        Renderer = new SurfaceRenderer(content, hosted: true);
    }

    /// <summary>Gets the host document id of the document whose property this edits.</summary>
    public int Owner { get; }

    /// <summary>Gets the edited element's index.</summary>
    public int Element { get; }

    /// <summary>Gets the edited property.</summary>
    public string Property { get; }

    /// <summary>Gets the types the editor offers for new items (Phase 16e), published again when it is rebuilt.</summary>
    public WpfNT.Designer.Extensibility.PropertyEditing.ItemTypeCatalog? Catalog { get; }

    /// <summary>Gets the renderer.</summary>
    public SurfaceRenderer Renderer { get; }

    /// <summary>
    /// Gets a value indicating whether the editor follows the designer's theme (the designer's own editors); third-party
    /// editors stay on the light surface they were written for.
    /// </summary>
    public bool Themed { get; }

    /// <summary>Gets the colours the editor is drawn with (null: light), kept when it is rebuilt.</summary>
    public WpfNT.Designer.Protocol.Messages.EditorTheme? Theme { get; private set; }

    /// <summary>Draws the editor in new colours; it keeps its state (typed text, selection, focus).</summary>
    public void SetTheme(WpfNT.Designer.Protocol.Messages.EditorTheme? theme)
    {
        Theme = theme;
        EditorTheming.Apply(content, theme, Themed);
        Pump();
    }

    /// <summary>
    /// Gets a value indicating whether the button is down on the editor, and where the pointer was last: an editor rebuilt
    /// in the middle of a drag (its edit reloaded the document) is pressed there again, so the drag goes on (P2).
    /// </summary>
    public (double X, double Y)? PressedAt { get; private set; }

    /// <summary>Injects pointer input (design units = window pixels).</summary>
    public void Pointer(string kind, double x, double y, int clickCount, double deltaY)
    {
        Focus();
        PressedAt = kind switch
        {
            "down" => (x, y),
            "move" when PressedAt is not null => (x, y),
            "up" => null,
            _ => PressedAt,
        };
        switch (kind)
        {
            case "move":
                input.MouseMove(x, y);
                break;
            case "down":
                input.MouseMove(x, y);
                input.MouseDown(x, y, PointerButton.Left, Math.Max(1, clickCount));
                break;
            case "up":
                input.MouseUp(x, y);
                break;
            case "wheel":
                input.Wheel(x, y, -deltaY / 100);
                break;
        }

        Pump();
    }

    /// <summary>
    /// Lets go of the button on an editor that is being replaced (the platform has one pointer: the rebuilt editor is
    /// pressed after it).
    /// </summary>
    public void Release()
    {
        if (PressedAt is var (x, y))
        {
            PressedAt = null;
            input.MouseUp(x, y);
            Pump();
        }
    }

    /// <summary>Injects a key: printable characters are typed, named keys pressed.</summary>
    public void Key(string key, KeyModifiers modifiers)
    {
        Focus();
        if (key.Length == 1 && (modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == 0)
        {
            input.Type(key);
        }
        else if (VirtualKey(key) is int vk)
        {
            input.Key(vk, modifiers);
        }

        Pump();
    }

    public void Close()
    {
        if (current == this)
        {
            current = null;
        }

        window.Close();
        Slots.Release(slot);
    }

    // Several editors can be open at once (the property grid's category and extended editors, Phase 16d): the one that
    // takes input becomes the active window, and the pointer leaves the one that had it before.
    private void Focus()
    {
        if (current == this)
        {
            return;
        }

        if (current is { } previous)
        {
            previous.input.MouseLeave();
            previous.input.Activate(false);
        }

        current = this;
        input.Activate();
    }

    [ThreadStatic]
    private static EditorSurface? current;

    // The editors' places on the headless screen; a closed editor frees its place.
    [ThreadStatic]
    private static ScreenSlots? slots;

    private static ScreenSlots Slots => slots ??= new ScreenSlots();

    private readonly int slot;

    // Let the dispatcher run the work the input queued (layout, clicks, bindings) before the next frame.
    private static void Pump() =>
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);

    private static int? VirtualKey(string key) => key switch
    {
        "Enter" => 0x0D,
        "Tab" => 0x09,
        "Backspace" => 0x08,
        "Escape" => 0x1B,
        "Delete" => 0x2E,
        "ArrowLeft" => 0x25,
        "ArrowUp" => 0x26,
        "ArrowRight" => 0x27,
        "ArrowDown" => 0x28,
        "Home" => 0x24,
        "End" => 0x23,
        " " => 0x20,
        _ when key.Length == 1 && char.IsLetterOrDigit(key[0]) => char.ToUpperInvariant(key[0]),
        _ => null,
    };
}

/// <summary>
/// Places on the headless screen for editor windows (Phase 16d): each open editor has its own, so editors never
/// overlap; the lowest free place is taken and a closed editor gives its place back.
/// </summary>
internal sealed class ScreenSlots
{
    /// <summary>The width of a place, in design units (wider than any editor).</summary>
    public const double Width = 4096;

    private readonly SortedSet<int> free = [];
    private int next;

    /// <summary>Takes the lowest free place.</summary>
    public int Take()
    {
        if (free.Count > 0)
        {
            int slot = free.Min;
            free.Remove(slot);
            return slot;
        }

        return next++;
    }

    /// <summary>Gives a place back.</summary>
    public void Release(int slot)
    {
        if (slot >= 0 && slot < next)
        {
            free.Add(slot);
        }
    }

    /// <summary>Gets the number of places taken.</summary>
    public int InUse => next - free.Count;
}
