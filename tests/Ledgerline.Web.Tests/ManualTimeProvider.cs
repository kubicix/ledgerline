namespace Ledgerline.Web.Tests;

/// <summary>
/// A clock that only moves when a test says so. It owns the timers made by <c>Task.Delay(..., TimeProvider, ...)</c>, so
/// polling code never waits real time. Advance one step at a time and wait for the next timer in between
/// (<see cref="TickAsync"/>): the code under test registers its next timer only after its HTTP call has finished.
/// </summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private static readonly DateTimeOffset Start = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);

    private readonly object gate = new();
    private readonly List<ManualTimer> timers = [];
    private long ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp()
    {
        lock (gate) return ticks;
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (gate) return Start.AddTicks(ticks);
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>Timers that are armed and have not fired yet.</summary>
    public int PendingTimers
    {
        get
        {
            lock (gate) return timers.Count;
        }
    }

    /// <summary>Moves the clock and fires the timers that fall due, in order. A callback runs outside the lock.</summary>
    public void Advance(TimeSpan by)
    {
        long target;
        lock (gate) target = ticks + by.Ticks;
        while (true)
        {
            ManualTimer next;
            lock (gate)
            {
                var due = timers.OrderBy(timer => timer.Due).FirstOrDefault(timer => timer.Due <= target);
                if (due is null)
                {
                    ticks = target;
                    return;
                }

                next = due;
                ticks = Math.Max(ticks, next.Due);
                timers.Remove(next);
                if (next.Period > 0)
                {
                    next.Due = ticks + next.Period;
                    timers.Add(next);
                }
            }

            next.Fire();
        }
    }

    /// <summary>Waits until some code has armed a timer (a yield loop, not a sleep), then moves the clock by <paramref name="by"/>.</summary>
    public async Task TickAsync(TimeSpan by)
    {
        await WaitUntilArmedAsync();
        Advance(by);
    }

    public Task WaitUntilArmedAsync() => WaitUntilAsync(() => PendingTimers > 0, "No timer was armed.");

    /// <summary>Waits (yielding, never sleeping) until <paramref name="condition"/> holds; a guard turns a hang into a failure.</summary>
    public static async Task WaitUntilAsync(Func<bool> condition, string failure)
    {
        var started = global::System.Diagnostics.Stopwatch.GetTimestamp();
        while (!condition())
        {
            if (global::System.Diagnostics.Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(10)) throw new TimeoutException(failure);
            await Task.Yield();
        }
    }

    private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        public long Due { get; set; }

        public long Period { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner.gate)
            {
                owner.timers.Remove(this);
                if (dueTime == Timeout.InfiniteTimeSpan) return true;
                Due = owner.ticks + dueTime.Ticks;
                Period = period == Timeout.InfiniteTimeSpan ? 0 : period.Ticks;
                owner.timers.Add(this);
                return true;
            }
        }

        public void Fire() => callback(state);

        public void Dispose()
        {
            lock (owner.gate) owner.timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
