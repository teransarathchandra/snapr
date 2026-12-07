using Snapr.App.Dialogs;

namespace Snapr.Tests;

public class SuppressCountTests
{
    [Fact]
    public void Enter_hides_once_and_shows_after_last_exit()
    {
        int hidden = 0, shown = 0;
        var s = new SuppressCount(() => hidden++, () => shown++);
        var a = s.Enter();
        var b = s.Enter();
        Assert.Equal(1, hidden);
        a.Dispose();
        Assert.Equal(0, shown);
        b.Dispose();
        Assert.Equal(1, shown);
    }

    [Fact]
    public void Double_dispose_counts_once()
    {
        int hidden = 0, shown = 0;
        var s = new SuppressCount(() => hidden++, () => shown++);
        var a = s.Enter();
        a.Dispose();
        a.Dispose();
        Assert.Equal(1, shown);
        s.Enter();
        Assert.Equal(2, hidden);
    }
}
