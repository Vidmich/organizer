using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

public class SelfWriteTrackerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 11, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Marked_path_is_self_write_within_window()
    {
        var time = new TestTimeProvider(T0);
        var tracker = new SelfWriteTracker(time);

        tracker.Mark(@"C:\data\P\L\0001-x.md");

        tracker.IsSelfWrite(@"C:\data\P\L\0001-x.md").Should().BeTrue();
        tracker.IsSelfWrite(@"c:\DATA\p\l\0001-X.MD").Should().BeTrue("paths compare case-insensitively");
        tracker.IsSelfWrite(@"C:\data\P\L\0002-y.md").Should().BeFalse();
    }

    [Fact]
    public void Mark_expires_after_window()
    {
        var time = new TestTimeProvider(T0);
        var tracker = new SelfWriteTracker(time);
        tracker.Mark(@"C:\data\x.md");

        time.Advance(TimeSpan.FromSeconds(1.5));
        tracker.IsSelfWrite(@"C:\data\x.md").Should().BeTrue();

        time.Advance(TimeSpan.FromSeconds(1));
        tracker.IsSelfWrite(@"C:\data\x.md").Should().BeFalse();
        tracker.IsSelfWrite(@"C:\data\x.md", TimeSpan.FromSeconds(10)).Should().BeTrue("a wider window can be requested");
    }

    [Fact]
    public void Prune_drops_old_marks()
    {
        var time = new TestTimeProvider(T0);
        var tracker = new SelfWriteTracker(time);
        tracker.Mark(@"C:\data\old.md");
        time.Advance(TimeSpan.FromMinutes(1));
        tracker.Mark(@"C:\data\new.md");

        tracker.Prune(TimeSpan.FromSeconds(30));

        tracker.Count.Should().Be(1);
        tracker.IsSelfWrite(@"C:\data\new.md").Should().BeTrue();
    }
}
