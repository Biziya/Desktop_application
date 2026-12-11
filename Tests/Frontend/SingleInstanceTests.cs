using System.Diagnostics;

namespace Ct007.Tests.FrontendTests;

/// <summary>FE-SI: one running copy per user; a later launch asks the running copy to come to the front.</summary>
public static class SingleInstanceTests
{
    private static string NewKey() => $"CT007.Tests.SingleInstance.{Guid.NewGuid():N}";

    // Another copy, played by another thread: a mutex taken on one thread is free for that same thread again.
    private static bool OtherCopyCanStart(string key, TimeSpan wait = default) => Task.Run(() =>
    {
        using var other = SingleInstance.TryAcquire(key, wait);
        return other is not null;
    }).GetAwaiter().GetResult();

    [Test("FE-SI-01", "Single instance: the first launch takes the lock, a later one does not; after closing, the next launch starts")]
    public static void Lock()
    {
        var key = NewKey();
        var first = SingleInstance.TryAcquire(key);
        Assert.True(first is not null, "first launch takes the lock");
        Assert.False(OtherCopyCanStart(key), "second launch is refused while the first runs");

        first!.Dispose();
        Assert.True(OtherCopyCanStart(key), "next launch starts after the app is closed");
    }

    [Test("FE-SI-02", "Single instance: a later launch reaches the running copy once per launch, and the copy keeps listening")]
    public static void Signal()
    {
        var key = NewKey();
        using var first = SingleInstance.TryAcquire(key);
        var requests = 0;
        first!.ActivationRequested += () => Interlocked.Increment(ref requests);

        var watch = Stopwatch.StartNew();
        Assert.True(SingleInstance.SignalExisting(key), "first signal answered");
        Assert.True(watch.ElapsedMilliseconds < 1000, $"answered within 1 s ({watch.ElapsedMilliseconds} ms)");

        for (var i = 0; i < 4; i++)
        {
            Assert.True(SingleInstance.SignalExisting(key), $"signal {i + 2} answered");
        }

        Assert.Equal(5, Volatile.Read(ref requests), "one activation per launch");
    }

    [Test("FE-SI-03", "Single instance: with no running copy, the signal gives up within its time limit")]
    public static void NoOwner()
    {
        var watch = Stopwatch.StartNew();
        Assert.False(SingleInstance.SignalExisting(NewKey(), TimeSpan.FromMilliseconds(300)), "nobody answers");
        Assert.True(watch.ElapsedMilliseconds < 1500, $"gave up quickly ({watch.ElapsedMilliseconds} ms)");
    }

    [Test("FE-SI-04", "Single instance: a killed copy leaves no lock behind")]
    public static void Killed()
    {
        var key = NewKey();
        var script = $"$m = New-Object System.Threading.Mutex($false, 'Local\\{key}'); [void]$m.WaitOne(); 'ready'; Start-Sleep 60";
        using var child = Process.Start(new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", script])
        {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
        })!;

        try
        {
            Assert.Equal("ready", child.StandardOutput.ReadLine(), "the other copy holds the lock");
            Assert.False(OtherCopyCanStart(key), "refused while it runs");
        }
        finally
        {
            child.Kill();
            child.WaitForExit();
        }

        Assert.True(OtherCopyCanStart(key, TimeSpan.FromSeconds(1)), "starts after the kill");
    }
}
