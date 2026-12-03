// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;
using Microsoft.Extensions.Logging;

namespace WpfNT.Designer.Server.Hosting;

/// <summary>
/// Where the server's warnings and errors go for the IDE's own output window (Phase 16r): the VS Code output
/// channel, Visual Studio's Output pane, Rider's log. Entries carry the logger's formatted message (names, paths,
/// positions and codes; the server never logs file contents at these levels) and, for an exception, only its type.
/// </summary>
internal interface ILogSink
{
    /// <summary>Writes one entry.</summary>
    /// <param name="level">The level.</param>
    /// <param name="category">The logger's category.</param>
    /// <param name="message">The message.</param>
    void Write(LogLevel level, string category, string message);
}

/// <summary>
/// Telemetry of the host (Phase 16r): event names and durations only, never names of files or types. The designer
/// sends nothing anywhere by itself; the default sink drops every event.
/// </summary>
internal interface ITelemetrySink
{
    /// <summary>Records an event.</summary>
    /// <param name="name">The event's name (for example <c>document/open</c>).</param>
    /// <param name="duration">How long it took.</param>
    void Event(string name, TimeSpan duration);
}

/// <summary>The default telemetry sink: drops everything.</summary>
internal sealed class NullTelemetrySink : ITelemetrySink
{
    public static NullTelemetrySink Instance { get; } = new();

    public void Event(string name, TimeSpan duration)
    {
    }
}

/// <summary>
/// The log sink of a host adapter: sends each entry to the connections that asked for the log (<c>log/subscribe</c>),
/// from the level each asked for.
/// </summary>
internal sealed class SubscribedLogSink : ILogSink
{
    private readonly Lock gate = new();
    private readonly Dictionary<object, (LogLevel Level, Action<LogLevel, string, string, string> Send)> subscribers = [];

    /// <summary>Gets the number of subscribers.</summary>
    public int Count
    {
        get
        {
            lock (gate)
            {
                return subscribers.Count;
            }
        }
    }

    /// <summary>Sends entries from a level up to a subscriber (replacing its earlier subscription).</summary>
    public void Subscribe(object owner, LogLevel level, Action<LogLevel, string, string, string> send)
    {
        lock (gate)
        {
            subscribers[owner] = (level, send);
        }
    }

    /// <summary>Stops sending to a subscriber.</summary>
    public void Unsubscribe(object owner)
    {
        lock (gate)
        {
            subscribers.Remove(owner);
        }
    }

    public void Write(LogLevel level, string category, string message)
    {
        (LogLevel Level, Action<LogLevel, string, string, string> Send)[] to;
        lock (gate)
        {
            to = [.. subscribers.Values.Where(s => level >= s.Level)];
        }

        string time = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        foreach ((_, Action<LogLevel, string, string, string> send) in to)
        {
            send(level, category, message, time);
        }
    }

    /// <summary>The protocol's name of a level.</summary>
    public static string Name(LogLevel level) => level switch
    {
        LogLevel.Trace => "trace",
        LogLevel.Debug => "debug",
        LogLevel.Information => "information",
        LogLevel.Warning => "warning",
        LogLevel.Error => "error",
        _ => "critical",
    };

    /// <summary>Reads a level of <c>log/subscribe</c>; warning when missing or unknown.</summary>
    public static LogLevel Parse(string? level) => level?.ToLowerInvariant() switch
    {
        "trace" => LogLevel.Trace,
        "debug" => LogLevel.Debug,
        "information" or "info" => LogLevel.Information,
        "error" => LogLevel.Error,
        "critical" => LogLevel.Critical,
        _ => LogLevel.Warning,
    };
}

/// <summary>Feeds the server's log into a host adapter's <see cref="ILogSink"/>.</summary>
internal sealed class LogSinkProvider(ILogSink sink) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new SinkLogger(sink, categoryName);

    public void Dispose()
    {
    }

    private sealed class SinkLogger(ILogSink sink, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            // An exception's message can quote what it failed on (a XAML parser's, user code's): only its type goes.
            string message = formatter(state, null);
            sink.Write(logLevel, category, exception is null ? message : $"{message} ({exception.GetType().FullName})");
        }
    }
}

/// <summary>
/// The log entries waiting to be sent to one connection (Phase 16r): at most <c>capacity</c>; when the connection does
/// not keep up, new entries are dropped and counted, and the next entry sent is preceded by a notice of how many.
/// </summary>
internal sealed class LogQueue
{
    private readonly System.Threading.Channels.Channel<byte[]> channel;
    private readonly Func<byte[], Task> send;
    private readonly Func<long, byte[]> droppedNotice;
    private long dropped;
    private long noticed;

    public LogQueue(int capacity, Func<byte[], Task> send, Func<long, byte[]> droppedNotice)
    {
        channel = System.Threading.Channels.Channel.CreateBounded<byte[]>(new System.Threading.Channels.BoundedChannelOptions(capacity)
        {
            FullMode = System.Threading.Channels.BoundedChannelFullMode.Wait,
            SingleReader = true,
        });
        this.send = send;
        this.droppedNotice = droppedNotice;
        Sending = Task.Run(SendAllAsync);
    }

    /// <summary>Gets the number of entries dropped so far.</summary>
    public long Dropped => Interlocked.Read(ref dropped);

    /// <summary>Gets the task that sends the entries; it ends after <see cref="Complete"/>.</summary>
    public Task Sending { get; }

    /// <summary>Queues an entry; returns false (and counts it) when the queue is full.</summary>
    public bool Post(byte[] message)
    {
        if (channel.Writer.TryWrite(message))
        {
            return true;
        }

        Interlocked.Increment(ref dropped);
        return false;
    }

    /// <summary>Stops taking entries; those queued are still sent.</summary>
    public void Complete() => channel.Writer.TryComplete();

    private async Task SendAllAsync()
    {
        await foreach (byte[] message in channel.Reader.ReadAllAsync())
        {
            long lost = Interlocked.Read(ref dropped);
            if (lost > noticed)
            {
                await send(droppedNotice(lost - noticed));
                noticed = lost;
            }

            await send(message);
        }
    }
}
