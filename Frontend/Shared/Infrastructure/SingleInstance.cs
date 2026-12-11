using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;

namespace Frontend.Shared.Infrastructure;

/// <summary>
/// One running copy of the app per Windows user. The first copy holds a named mutex (a kernel object: the OS frees it
/// when the process ends, also after a crash or a kill, so no lock is left behind) and listens on a named pipe. A later
/// copy finds the mutex taken, asks the first copy through the pipe to bring its window to the front, and exits
/// before it creates any window or opens the device, database or backend.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const string ActivateMessage = "activate";
    private const string DoneMessage = "ok";

    private readonly Mutex mutex;
    private readonly string pipeName;
    private readonly CancellationTokenSource stop = new();
    private readonly Task server;
    private bool disposed;

    private SingleInstance(Mutex mutex, string pipeName)
    {
        this.mutex = mutex;
        this.pipeName = pipeName;
        server = Task.Run(ServeAsync);
    }

    /// <summary>
    /// Raised on a background thread each time another copy asks this one to come to the front.
    /// </summary>
    public event Action? ActivationRequested;

    /// <summary>
    /// The lock name: the app id plus the user's SID. "Local\" keeps the mutex per sign-in session; the pipe is
    /// machine-wide, so the SID keeps two users apart there too (and the pipe accepts only the same user).
    /// </summary>
    public static string DefaultKey { get; } =
        $"CT007.MeasurementStudio.SingleInstance.{WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName}";

    /// <summary>
    /// Takes the lock, waiting up to <paramref name="wait"/> for a copy that is closing.
    /// Call <see cref="Dispose"/> on the same thread: a mutex belongs to the thread that took it.
    /// </summary>
    /// <returns>The lock, or null when another copy holds it.</returns>
    public static SingleInstance? TryAcquire(string? key = null, TimeSpan wait = default)
    {
        key ??= DefaultKey;
        var mutex = new Mutex(false, @"Local\" + key);
        bool acquired;

        try
        {
            acquired = mutex.WaitOne(wait);
        }
        catch (AbandonedMutexException)
        {
            acquired = true; // the previous owner ended without releasing it (crash or kill): the lock is ours now
        }

        if (!acquired)
        {
            mutex.Dispose();
            return null;
        }

        return new SingleInstance(mutex, key);
    }

    /// <summary>
    /// Asks the running copy to bring its window to the front, and lets it take the foreground (Windows only lets a
    /// process steal the focus when the process that has it, this freshly clicked one, allows it).
    /// </summary>
    /// <returns>True when the running copy answered within <paramref name="timeout"/>.</returns>
    public static bool SignalExisting(string? key = null, TimeSpan? timeout = null)
    {
        key ??= DefaultKey;
        var limit = timeout ?? TimeSpan.FromMilliseconds(700);

        try
        {
            return Task.Run(async () =>
            {
                using var cancel = new CancellationTokenSource(limit);
                using var pipe = new NamedPipeClientStream(".", key, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(cancel.Token);

                using var reader = new StreamReader(pipe, leaveOpen: true);
                using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };

                if (int.TryParse(await reader.ReadLineAsync(cancel.Token), out var processId))
                {
                    AllowSetForegroundWindow(processId);
                }

                await writer.WriteLineAsync(ActivateMessage.AsMemory(), cancel.Token);
                return await reader.ReadLineAsync(cancel.Token) == DoneMessage;
            }).GetAwaiter().GetResult();
        }
        catch (Exception error) when (error is OperationCanceledException or TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Restores (to maximised if it was), shows and focuses <paramref name="window"/>, or its open dialog. Nothing else
    /// changes: the page, the form and a running measurement stay as they are.
    /// </summary>
    public static void BringToFront(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
        {
            SystemCommands.RestoreWindow(window);
        }

        if (!window.IsVisible)
        {
            window.Show();
        }

        // A dialog open over the window keeps the window disabled: the dialog is what gets the focus.
        var target = window.OwnedWindows.OfType<Window>().LastOrDefault(w => w.IsVisible) ?? window;
        target.Activate();

        // Activate alone can leave the window behind others; a brief always-on-top lifts it.
        var wasTopmost = target.Topmost;
        target.Topmost = true;
        target.Topmost = wasTopmost;
        target.Focus();
    }

    private async Task ServeAsync()
    {
        var token = stop.Token;

        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token);

                using var answer = CancellationTokenSource.CreateLinkedTokenSource(token);
                answer.CancelAfter(TimeSpan.FromSeconds(2));
                using var reader = new StreamReader(pipe, leaveOpen: true);
                using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };

                await writer.WriteLineAsync(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture).AsMemory(), answer.Token);

                if (await reader.ReadLineAsync(answer.Token) == ActivateMessage)
                {
                    ActivationRequested?.Invoke();
                    await writer.WriteLineAsync(DoneMessage.AsMemory(), answer.Token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException)
            {
                // A client that hung up or stalled: serve the next one. A short pause stops a tight loop on a broken pipe.
                try
                {
                    await Task.Delay(50, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        stop.Cancel();

        try
        {
            server.Wait(TimeSpan.FromSeconds(1));
        }
        catch (AggregateException)
        {
        }

        try
        {
            mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Not the owning thread: closing the handle below still frees the lock once the process ends.
        }

        mutex.Dispose();
        stop.Dispose();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
