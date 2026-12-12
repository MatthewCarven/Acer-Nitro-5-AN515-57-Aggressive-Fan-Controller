using FanController.Control;

namespace FanController.Tests;

public class ControlLockTests
{
    // A name of its own, so a fanctl or fantray running on this machine doesn't interfere.
    private readonly string _name = @"Local\FanController.Tests." + Guid.NewGuid().ToString("N");

    // A mutex belongs to a thread, and the same thread may take it twice; another process is
    // another thread, so that's what these take it from.
    private ControlLock? TryOnAnotherThread()
    {
        ControlLock? taken = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                taken = ControlLock.TryAcquire(_name);
                taken?.Dispose();
            }
            catch (Exception ex)
            {
                failure = ex; // brought back to the test, rather than crashing the test host
            }
        });
        thread.Start();
        thread.Join();
        if (failure is not null)
            throw new InvalidOperationException("the other thread failed", failure);
        return taken;
    }

    [Fact]
    public void A_second_driver_is_refused_while_the_first_holds_it()
    {
        using ControlLock? first = ControlLock.TryAcquire(_name);
        Assert.NotNull(first);
        Assert.Null(TryOnAnotherThread());
    }

    [Fact]
    public void Once_let_go_the_next_one_gets_it()
    {
        ControlLock? first = ControlLock.TryAcquire(_name);
        Assert.NotNull(first);
        first.Dispose();
        Assert.NotNull(TryOnAnotherThread());
    }

    [Fact]
    public void A_driver_that_died_holding_it_doesnt_block_the_next()
    {
        var thread = new Thread(() => ControlLock.TryAcquire(_name)); // taken, never released
        thread.Start();
        thread.Join(); // the thread ends: the mutex is abandoned
        Assert.NotNull(TryOnAnotherThread());
    }
}
