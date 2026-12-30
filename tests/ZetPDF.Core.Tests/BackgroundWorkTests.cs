using ZetPDF.Core.Services;

namespace ZetPDF.Core.Tests;

public class BackgroundWorkTests
{
    [Fact]
    public void Stop_cancels_running_work_and_waits_for_its_end()
    {
        using var work = new BackgroundWork();
        bool cleaned = false;
        var started = new ManualResetEventSlim();
        work.Run(async ct =>
        {
            started.Set();
            try { await Task.Delay(Timeout.Infinite, ct); }
            finally { await Task.Delay(100, CancellationToken.None); cleaned = true; }
        });
        started.Wait();

        Assert.True(work.Stop(TimeSpan.FromSeconds(10)));

        Assert.True(cleaned);
        Assert.Equal(0, work.RunningCount);
    }

    [Fact]
    public void Stop_gives_up_after_timeout_and_later_work_does_not_start()
    {
        using var work = new BackgroundWork();
        var never = new TaskCompletionSource();
        work.Track(never.Task);

        Assert.False(work.Stop(TimeSpan.FromMilliseconds(100)));

        bool ran = false;
        work.Run(_ => { ran = true; return Task.CompletedTask; }).Wait();
        Assert.False(ran);
        never.SetResult();
    }

    [Fact]
    public void Failed_work_does_not_break_stop()
    {
        using var work = new BackgroundWork();
        work.Run(async _ => { await Task.Delay(50); throw new InvalidOperationException(); });
        Assert.True(work.Stop(TimeSpan.FromSeconds(10)));
    }
}
