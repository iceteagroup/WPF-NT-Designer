// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Hosts;

namespace WpfNT.Designer.Server.Tests;

/// <summary>
/// hosts/common's <see cref="SnapMirror"/> (Phase 16b), which Visual Studio uses to keep Tools &gt; Options and
/// its designers' servers in step, driven with fake settings and fake servers; and <see cref="SnapSettings"/>' grid
/// size check.
/// </summary>
public sealed class SnapMirrorTests
{
    private static readonly SnapSettings Defaults = new();

    private SnapSettings settings = Defaults;
    private readonly List<SnapSettings> writes = [];
    private readonly List<string> logged = [];

    private SnapMirror NewMirror() => new(() => settings, s =>
    {
        writes.Add(s);
        settings = s;
        return Task.CompletedTask;
    }, logged.Add);

    [Fact]
    public async Task ALateNotificationOfAnOlderChangeIsIgnoredAndTheUsersNewerSettingKept()
    {
        SnapMirror mirror = NewMirror();
        var server = new FakeServer();
        using IDisposable _ = mirror.Attach(server, server.SendAsync);
        await mirror.ReconcileAsync();

        ServerSnapOptions stale = server.Set(server.Options.Settings with { SnapToGrid = true });
        settings = settings with { GridSize = 16 };
        await mirror.ReconcileAsync();
        await mirror.NotifiedAsync(server, stale with { Settings = stale.Settings with { GridSize = 8 } });

        Assert.Equal(16, settings.GridSize);
        Assert.Equal(16, server.Options.Settings.GridSize);
        Assert.Empty(writes);
    }

    [Fact]
    public async Task ANotificationWritesOnlyWhatChangedOnTheServer()
    {
        SnapMirror mirror = NewMirror();
        var server = new FakeServer();
        using IDisposable _ = mirror.Attach(server, server.SendAsync);
        await mirror.ReconcileAsync();

        ServerSnapOptions announced = server.Set(server.Options.Settings with { ShowGrid = true });
        settings = settings with { GridSize = 16 }; // the user, before the notification is handled
        await mirror.NotifiedAsync(server, announced);

        Assert.Equal(Defaults with { ShowGrid = true, GridSize = 16 }, settings);
        Assert.Equal(Defaults with { ShowGrid = true, GridSize = 16 }, server.Options.Settings);
    }

    [Fact]
    public async Task SeveralDesignersOnOneServerSendAndWriteOnce()
    {
        settings = Defaults with { GridSize = 12 };
        SnapMirror mirror = NewMirror();
        var server = new FakeServer();
        var sends = new List<string>();
        using IDisposable a = mirror.Attach(server, s => { sends.Add("a"); return server.SendAsync(s); });
        using IDisposable b = mirror.Attach(server, s => { sends.Add("b"); return server.SendAsync(s); });
        await mirror.ReconcileAsync();
        await mirror.ReconcileAsync();
        Assert.Equal(["a"], sends);

        ServerSnapOptions announced = server.Set(server.Options.Settings with { SnapToGrid = true });
        await mirror.NotifiedAsync(server, announced); // heard by each designer's connection
        await mirror.NotifiedAsync(server, announced);
        Assert.Single(writes);
        Assert.Equal(["a"], sends);
    }

    [Fact]
    public async Task AToolbarChangeGoesToTheOtherServersOnlyOnceAndAFailingOneDoesNotStopTheRest()
    {
        SnapMirror mirror = NewMirror();
        var a = new FakeServer();
        var b = new FakeServer { Failing = true };
        var c = new FakeServer();
        foreach (FakeServer s in new[] { a, b, c })
        {
            mirror.Attach(s, s.SendAsync);
        }

        await mirror.ReconcileAsync();
        a.Received.Clear();
        c.Received.Clear();

        await mirror.NotifiedAsync(a, a.Set(Defaults with { SnapToGrid = true }));
        Assert.Empty(a.Received); // not back to where it came from
        Assert.Equal([Defaults with { SnapToGrid = true }], c.Received);
        Assert.NotEmpty(logged); // b failed, c still got it

        await mirror.NotifiedAsync(c, c.Options);
        await mirror.ReconcileAsync();
        Assert.Single(c.Received); // the same values are not sent again
        Assert.Empty(a.Received);
        Assert.Single(writes);
    }

    [Fact]
    public async Task AFailingDesignerConnectionDoesNotKeepTheServersOtherDesignerFromIt()
    {
        SnapMirror mirror = NewMirror();
        var server = new FakeServer();
        using IDisposable a = mirror.Attach(server, _ => throw new InvalidOperationException("connection lost"));
        using IDisposable b = mirror.Attach(server, server.SendAsync);
        settings = settings with { ShowGrid = true };
        await mirror.ReconcileAsync();
        Assert.True(server.Options.Settings.ShowGrid);
        Assert.Empty(logged); // the server got them
    }

    [Fact]
    public async Task AHungServerDoesNotStopTheMirror()
    {
        var mirror = new SnapMirror(() => Defaults with { SnapToGrid = true }, _ => Task.CompletedTask, logged.Add, TimeSpan.FromMilliseconds(50));
        var other = new FakeServer();
        using IDisposable hung = mirror.Attach(new object(), _ => new TaskCompletionSource<ServerSnapOptions?>().Task);
        using IDisposable attached = mirror.Attach(other, other.SendAsync);
        await mirror.ReconcileAsync();
        Assert.True(other.Options.Settings.SnapToGrid);
        Assert.Single(logged);
    }

    [Fact]
    public async Task AHungServerIsSkippedAfterItsFirstTimeoutAndComesBackWhenItAnswers()
    {
        var mirror = new SnapMirror(() => settings, s =>
        {
            writes.Add(s);
            settings = s;
            return Task.CompletedTask;
        }, logged.Add, TimeSpan.FromSeconds(1));
        object hung = new();
        var answers = new List<TaskCompletionSource<ServerSnapOptions?>>();
        int AnswerCount()
        {
            lock (answers)
            {
                return answers.Count;
            }
        }

        Func<SnapSettings, Task<ServerSnapOptions?>> hangs = _ =>
        {
            var answer = new TaskCompletionSource<ServerSnapOptions?>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (answers)
            {
                answers.Add(answer);
            }

            return answer.Task;
        };
        var b = new FakeServer();
        var c = new FakeServer();
        for (int i = 0; i < 3; i++)
        {
            mirror.Attach(hung, hangs); // three designers: the timeout is waited for once, not three times
        }

        mirror.Attach(b, b.SendAsync);
        mirror.Attach(c, c.SendAsync);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await mirror.ReconcileAsync();
        Assert.InRange(watch.ElapsedMilliseconds, 900, 2500); // the servers in parallel, one timeout (not three)
        Assert.Single(answers);

        // A toolbar change on b reaches the settings and c at once: the hung server is not waited for again.
        watch.Restart();
        await mirror.NotifiedAsync(b, b.Set(Defaults with { SnapToGrid = true }));
        Assert.InRange(watch.ElapsedMilliseconds, 0, 500); // well under the timeout
        Assert.True(settings.SnapToGrid);
        Assert.True(c.Options.Settings.SnapToGrid);
        Assert.Equal(2, answers.Count); // a background send to the hung server, not waited for

        // It answers at last: it is back and has the settings.
        answers[1].SetResult(new ServerSnapOptions(Defaults with { SnapToGrid = true }, 1));
        await Task.Delay(100); // the probe's step takes the answer
        await mirror.ReconcileAsync();
        settings = settings with { ShowGrid = true };
        Task reconcile = mirror.ReconcileAsync();
        // Sent to again, normally (with a timeout), now that it answered: waited for with a deadline, not a fixed delay,
        // which a loaded machine can outrun.
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (AnswerCount() < 3 && deadline.ElapsedMilliseconds < 5000)
        {
            await Task.Delay(10);
        }

        Assert.Equal(3, AnswerCount());
        answers[2].SetResult(new ServerSnapOptions(settings, 2));
        await reconcile;
        Assert.True(b.Options.Settings.ShowGrid);
    }

    [Fact]
    public async Task ANotificationFromAServerWhoseOptionsWereNeverKnownWritesNothing()
    {
        settings = Defaults with { GridSize = 16 };
        SnapMirror mirror = NewMirror();
        var server = new FakeServer();
        bool fail = true;
        using IDisposable _ = mirror.Attach(server, s => fail ? throw new InvalidOperationException("not yet") : server.SendAsync(s));
        await mirror.ReconcileAsync();
        fail = false;

        // The server still has its own values (grid 8, snap lines off); a toolbar click turns the grid on.
        server.Set(Defaults with { SnapToSnapLines = false });
        await mirror.NotifiedAsync(server, server.Set(Defaults with { SnapToSnapLines = false, ShowGrid = true }));
        Assert.Empty(writes); // none of the server's stale values reach the settings
        Assert.Equal(Defaults with { GridSize = 16 }, settings);
        Assert.Equal(16, server.Options.Settings.GridSize); // the settings are what the server gets
    }

    [Fact]
    public async Task AForgottenServerIsNotSentTo()
    {
        SnapMirror mirror = NewMirror();
        var server = new FakeServer();
        mirror.Attach(server, server.SendAsync);
        await mirror.ReconcileAsync();
        mirror.Forget(server);
        settings = settings with { ShowGrid = true };
        await mirror.ReconcileAsync();
        Assert.False(server.Options.Settings.ShowGrid);
    }

    [Fact]
    public async Task ADetachedDesignersServerIsForgotten()
    {
        SnapMirror mirror = NewMirror();
        var server = new FakeServer();
        IDisposable attached = mirror.Attach(server, server.SendAsync);
        await mirror.ReconcileAsync();
        attached.Dispose();
        await mirror.NotifiedAsync(server, server.Set(Defaults with { ShowGrid = true }));
        Assert.Empty(writes);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(101)]
    [InlineData(-8)]
    public void AGridSizeTheServerRefusesFallsBackToEight(double size)
    {
        var bad = new SnapSettings(GridSize: size);
        Assert.Equal(8, SnapSettings.ValidGridSize(size));
        Assert.Empty(bad.Arguments()); // never --grid-size NaN
        Assert.EndsWith("\"gridSize\":8}", bad.ToJson()); // never invalid JSON
        System.Text.Json.JsonDocument.Parse(bad.ToJson()).Dispose();
        Assert.Equal(8, bad.Normalized().GridSize);
    }

    [Fact]
    public void AValidGridSizeIsKept()
    {
        Assert.Equal(["--grid-size", "12.5"], new SnapSettings(GridSize: 12.5).Arguments());
        Assert.EndsWith("\"gridSize\":2}", new SnapSettings(GridSize: 2).ToJson());
    }

    private sealed class FakeServer
    {
        public ServerSnapOptions Options { get; private set; } = new(new SnapSettings(), 0);

        public List<SnapSettings> Received { get; } = [];

        public bool Failing { get; init; }

        public Task<ServerSnapOptions?> SendAsync(SnapSettings settings)
        {
            if (Failing)
            {
                throw new InvalidOperationException("connection lost");
            }

            Received.Add(settings);
            return Task.FromResult<ServerSnapOptions?>(Set(settings));
        }

        public ServerSnapOptions Set(SnapSettings settings)
        {
            if (settings != Options.Settings)
            {
                Options = new ServerSnapOptions(settings, Options.Version + 1);
            }

            return Options;
        }
    }
}
