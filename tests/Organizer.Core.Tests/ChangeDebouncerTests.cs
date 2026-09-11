using Microsoft.Extensions.Time.Testing;
using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

public sealed class ChangeDebouncerTests : IDisposable
{
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(300);
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 9, 11, 10, 0, 0, TimeSpan.Zero));
    private readonly List<DebouncedBatch> _batches = [];
    private readonly ChangeDebouncer _debouncer;

    public ChangeDebouncerTests()
    {
        _debouncer = new ChangeDebouncer(Delay, (b, _) =>
        {
            lock (_batches)
            {
                _batches.Add(b);
            }

            return Task.CompletedTask;
        }, time: _time);
    }

    public void Dispose() => _debouncer.Dispose();

    [Fact]
    public async Task Flushes_after_the_quiet_period_not_before()
    {
        _debouncer.Post(@"C:\d\a.md");
        _debouncer.IsBusy.Should().BeTrue();

        _time.Advance(Delay - TimeSpan.FromMilliseconds(1));
        _batches.Should().BeEmpty();
        _debouncer.PendingCount.Should().Be(1);

        _time.Advance(TimeSpan.FromMilliseconds(1));
        await _debouncer.FlushAsync();

        _batches.Should().ContainSingle().Which.Paths.Should().Equal(@"C:\d\a.md");
        _debouncer.IsBusy.Should().BeFalse();
    }

    [Fact]
    public async Task Same_path_is_coalesced_and_extends_the_quiet_period()
    {
        _debouncer.Post(@"C:\d\a.md");
        _time.Advance(TimeSpan.FromMilliseconds(200));
        _debouncer.Post(@"C:\D\A.MD");
        _time.Advance(TimeSpan.FromMilliseconds(200));
        _batches.Should().BeEmpty("the second post restarted the quiet period");

        _time.Advance(TimeSpan.FromMilliseconds(100));
        await _debouncer.FlushAsync();

        _batches.Should().ContainSingle().Which.Paths.Should().Equal(@"C:\d\a.md");
    }

    [Fact]
    public async Task Distinct_paths_arrive_in_one_batch_in_first_seen_order()
    {
        _debouncer.Post(@"C:\d\b.md");
        _debouncer.Post(@"C:\d\a.md");
        _debouncer.Post(@"C:\d\b.md");
        _debouncer.Post(@"C:\d\c.md");

        _time.Advance(Delay);
        await _debouncer.FlushAsync();

        _batches.Should().ContainSingle().Which.Paths.Should().Equal(@"C:\d\b.md", @"C:\d\a.md", @"C:\d\c.md");
    }

    [Fact]
    public async Task Continuous_posting_is_capped_by_max_delay()
    {
        var start = _time.GetUtcNow();
        for (int i = 0; i < 20; i++)
        {
            _debouncer.Post($@"C:\d\{i}.md");
            _time.Advance(TimeSpan.FromMilliseconds(100));
        }

        await _debouncer.FlushAsync();

        _batches.Should().HaveCountGreaterThanOrEqualTo(2, "a batch must flush after MaxDelay even while posts keep coming");
        _batches[0].Paths.Should().HaveCount((int)(_debouncer.MaxDelay / TimeSpan.FromMilliseconds(100)));
        _debouncer.MaxDelay.Should().Be(Delay * 5);
        (_time.GetUtcNow() - start).Should().Be(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Reset_replaces_pending_paths()
    {
        _debouncer.Post(@"C:\d\a.md");
        _debouncer.PostReset();
        _debouncer.Post(@"C:\d\b.md");

        _time.Advance(Delay);
        await _debouncer.FlushAsync();

        var batch = _batches.Should().ContainSingle().Subject;
        batch.Reset.Should().BeTrue();
        batch.Paths.Should().BeEmpty();
    }

    [Fact]
    public async Task FlushAsync_forces_an_immediate_flush()
    {
        _debouncer.Post(@"C:\d\a.md");

        await _debouncer.FlushAsync();

        _batches.Should().ContainSingle();
        _debouncer.PendingCount.Should().Be(0);

        _time.Advance(Delay * 2);
        await _debouncer.FlushAsync();
        _batches.Should().ContainSingle("the timer must not fire again for an already flushed batch");
    }

    [Fact]
    public async Task Nothing_posted_means_nothing_flushed()
    {
        _time.Advance(Delay * 10);
        await _debouncer.FlushAsync();

        _batches.Should().BeEmpty();
        _debouncer.IsBusy.Should().BeFalse();
    }

    [Fact]
    public async Task Flushes_do_not_overlap_and_posts_during_a_flush_form_the_next_batch()
    {
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var batches = new List<DebouncedBatch>();
        int concurrent = 0, maxConcurrent = 0;
        using var debouncer = new ChangeDebouncer(Delay, async (b, _) =>
        {
            maxConcurrent = Math.Max(maxConcurrent, Interlocked.Increment(ref concurrent));
            lock (batches)
            {
                batches.Add(b);
            }

            started.TrySetResult();
            await release.Task;
            Interlocked.Decrement(ref concurrent);
        }, time: _time);

        debouncer.Post(@"C:\d\a.md");
        _time.Advance(Delay);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        debouncer.Post(@"C:\d\b.md");
        _time.Advance(Delay);
        debouncer.IsBusy.Should().BeTrue();
        batches.Should().ContainSingle("the second batch waits for the first flush");

        release.SetResult();
        await debouncer.FlushAsync();

        batches.Select(b => b.Paths.Single()).Should().Equal(@"C:\d\a.md", @"C:\d\b.md");
        maxConcurrent.Should().Be(1);
    }

    [Fact]
    public async Task A_failing_flush_is_reported_and_does_not_stop_later_batches()
    {
        int calls = 0;
        var failures = new List<Exception>();
        using var debouncer = new ChangeDebouncer(Delay, (_, _) =>
            ++calls == 1 ? throw new IOException("disk") : Task.CompletedTask, time: _time);
        debouncer.FlushFailed += (_, ex) => failures.Add(ex);

        debouncer.Post(@"C:\d\a.md");
        await debouncer.FlushAsync();
        debouncer.Post(@"C:\d\b.md");
        await debouncer.FlushAsync();

        calls.Should().Be(2);
        failures.Should().ContainSingle().Which.Should().BeOfType<IOException>();
    }

    [Fact]
    public async Task Dispose_drops_pending_work_and_rejects_new_posts()
    {
        _debouncer.Post(@"C:\d\a.md");
        _debouncer.Dispose();

        _time.Advance(Delay * 2);
        await Task.Delay(50);

        _batches.Should().BeEmpty();
        var act = () => _debouncer.Post(@"C:\d\b.md");
        act.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public void Rejects_invalid_arguments()
    {
        var negative = () => new ChangeDebouncer(TimeSpan.FromSeconds(-1), (_, _) => Task.CompletedTask);
        negative.Should().Throw<ArgumentOutOfRangeException>();

        var maxTooSmall = () => new ChangeDebouncer(Delay, (_, _) => Task.CompletedTask, maxDelay: TimeSpan.FromMilliseconds(10));
        maxTooSmall.Should().Throw<ArgumentOutOfRangeException>();

        var empty = () => _debouncer.Post(" ");
        empty.Should().Throw<ArgumentException>();
    }
}
