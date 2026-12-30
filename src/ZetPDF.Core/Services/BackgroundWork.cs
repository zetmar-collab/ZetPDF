using System.Windows.Threading;

namespace ZetPDF.Core.Services;

/// <summary>
/// Zadania działające w tle poza oknem postępu (indeksowanie, monitorowane foldery, historia wersji). Przy wyjściu z programu
/// <see cref="Stop"/> je anuluje i czeka na koniec, zanim kontener usług zostanie zwolniony: żadne zadanie nie sięga wtedy
/// po zwolnione usługi.
/// </summary>
public sealed class BackgroundWork : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly HashSet<Task> _running = new();
    private readonly object _gate = new();

    public BackgroundWork() => Token = _cts.Token;

    /// <summary>Anulowany na początku zamykania programu.</summary>
    public CancellationToken Token { get; }

    public bool IsStopping => Token.IsCancellationRequested;

    public int RunningCount { get { lock (_gate) return _running.Count; } }

    /// <summary>Dopisuje trwające zadanie. Błędów nie obsługuje: robi to wywołujący, a <see cref="Stop"/> tylko czeka na koniec.</summary>
    public Task Track(Task task)
    {
        if (task.IsCompleted) return task;
        lock (_gate) _running.Add(task);
        task.ContinueWith(t => { lock (_gate) _running.Remove(t); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    /// <summary>Uruchamia i śledzi pracę na puli wątków. Po rozpoczęciu zamykania nic już nie startuje.</summary>
    public Task Run(Func<CancellationToken, Task> work) => IsStopping ? Task.CompletedTask : Track(Task.Run(() => work(Token), Token));

    /// <summary>
    /// Anuluje zadania i czeka na nie najwyżej <paramref name="timeout"/>. Na wątku UI pompuje komunikaty, bo dokończenie zadania
    /// może wymagać tego wątku. Zwraca, czy wszystkie się zakończyły.
    /// </summary>
    public bool Stop(TimeSpan timeout)
    {
        _cts.Cancel();
        Task[] pending;
        lock (_gate) pending = _running.ToArray();
        if (pending.Length == 0) return true;
        var all = Task.WhenAll(pending).ContinueWith(_ => { }, TaskScheduler.Default); // błędy obsłużyli wywołujący
        if (Dispatcher.FromThread(Thread.CurrentThread) is not { HasShutdownFinished: false } dispatcher) return all.Wait(timeout);
        var frame = new DispatcherFrame();
        Task.WhenAny(all, Task.Delay(timeout)).ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        return all.IsCompleted;
    }

    public void Dispose()
    {
        if (!_cts.IsCancellationRequested) _cts.Cancel();
        _cts.Dispose();
    }
}
