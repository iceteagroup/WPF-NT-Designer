// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows.Threading;

namespace WpfNT.Designer.Core.Rendering;

/// <summary>
/// The thread that owns every WPF object of the design surface. WPF objects have thread affinity, so all surface
/// work (loading, layout, rendering) is marshalled here through the thread's <see cref="Dispatcher"/>.
/// </summary>
public sealed class UiThread : IDisposable
{
    private readonly Thread thread;
    private readonly Dispatcher dispatcher;

    private UiThread(Thread thread, Dispatcher dispatcher)
    {
        this.thread = thread;
        this.dispatcher = dispatcher;
    }

    /// <summary>Starts a UI thread (STA on Windows) running a dispatcher loop.</summary>
    /// <param name="name">The thread name, for diagnostics.</param>
    /// <returns>The running UI thread.</returns>
    public static UiThread Start(string name = "Designer UI")
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        UiThread? self = null;
        var thread = new Thread(() =>
        {
            // WPF's own queued work (a binding that fails against design-time data, Phase 9d) must not end the
            // surface: the exception is handled and reported.
            Dispatcher.CurrentDispatcher.UnhandledException += (_, e) =>
            {
                e.Handled = true;
                self?.UnhandledException?.Invoke(e.Exception);
            };
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        })
        {
            Name = name,
            IsBackground = true,
        };

        if (OperatingSystem.IsWindows())
        {
            thread.SetApartmentState(ApartmentState.STA);
        }

        thread.Start();
        self = new UiThread(thread, ready.Task.GetAwaiter().GetResult());
        return self;
    }

    /// <summary>
    /// Raised on the UI thread for an exception thrown by work WPF queued itself (not by <see cref="InvokeAsync{T}"/>,
    /// whose task carries it), for example a binding that cannot work against design-time data. It is already handled.
    /// </summary>
    public event Action<Exception>? UnhandledException;

    /// <summary>
    /// On the UI thread: runs the work WPF has queued above background priority (bindings attaching to their data,
    /// layout), so a tree just loaded shows its bound values before it is measured or rendered.
    /// </summary>
    public static void Flush()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    /// <summary>Runs <paramref name="work"/> on the UI thread.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="work">The work.</param>
    /// <returns>The result.</returns>
    public Task<T> InvokeAsync<T>(Func<T> work) => dispatcher.InvokeAsync(work).Task;

    /// <summary>Runs <paramref name="work"/> on the UI thread.</summary>
    /// <param name="work">The work.</param>
    /// <returns>A task that completes when the work has run.</returns>
    public Task InvokeAsync(Action work) => dispatcher.InvokeAsync(work).Task;

    /// <summary>Stops the dispatcher and waits for the thread to end.</summary>
    public void Dispose()
    {
        dispatcher.InvokeShutdown();
        thread.Join();
    }
}
