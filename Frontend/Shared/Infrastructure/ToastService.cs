using System.Collections.ObjectModel;

namespace Frontend.Shared.Infrastructure;

public enum ToastKind
{
    Success,
    Information,
    Warning,
    Error
}

public sealed class Toast(ToastKind kind, string message, TimeSpan duration)
{
    public ToastKind Kind { get; } = kind;

    public string Message { get; } = message;

    public TimeSpan Duration { get; } = duration;

    internal CancellationTokenSource Lifetime { get; } = new();
}

/// <summary>
/// The app's toast list. A repeat of a visible toast restarts its timer instead of stacking, so polling never
/// produces duplicates. Must be used from the UI thread.
/// </summary>
public sealed class ToastService
{
    public static readonly TimeSpan ShortDuration = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan WarningDuration = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan ErrorDuration = TimeSpan.FromSeconds(6);

    // At most this many toasts at once, newest first; the oldest goes first.
    public const int MaxVisible = 3;

    private readonly Func<TimeSpan, CancellationToken, Task> delay;

    /// <param name="delay">Replaceable in tests.</param>
    public ToastService(Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        this.delay = delay ?? Task.Delay;
        DismissCommand = new RelayCommand(parameter =>
        {
            if (parameter is Toast toast)
            {
                Dismiss(toast);
            }
        });
    }

    public ObservableCollection<Toast> Items { get; } = [];

    public RelayCommand DismissCommand { get; }

    public void Success(string message) => Show(ToastKind.Success, message);

    public void Information(string message) => Show(ToastKind.Information, message);

    public void Warning(string message) => Show(ToastKind.Warning, message);

    public void Error(string message) => Show(ToastKind.Error, message);

    public static TimeSpan DurationOf(ToastKind kind) => kind switch
    {
        ToastKind.Error => ErrorDuration,
        ToastKind.Warning => WarningDuration,
        _ => ShortDuration
    };

    public void Show(ToastKind kind, string message)
    {
        if (Items.FirstOrDefault(t => t.Kind == kind && t.Message == message) is { } shown)
        {
            Items.Remove(shown);
            shown.Lifetime.Cancel();
        }

        while (Items.Count >= MaxVisible)
        {
            Dismiss(Items[^1]);
        }

        var toast = new Toast(kind, message, DurationOf(kind));
        Items.Insert(0, toast);
        _ = ExpireAsync(toast);
    }

    public void Dismiss(Toast toast)
    {
        toast.Lifetime.Cancel();
        Items.Remove(toast);
    }

    private async Task ExpireAsync(Toast toast)
    {
        try
        {
            await delay(toast.Duration, toast.Lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!toast.Lifetime.IsCancellationRequested)
        {
            Items.Remove(toast);
        }
    }
}
