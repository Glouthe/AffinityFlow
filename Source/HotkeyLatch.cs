namespace AffinityFlow;

internal readonly record struct HotkeyPress(long Time, bool Control, bool Shift, bool Alt);

internal sealed class HotkeyLatch : IDisposable
{
    private readonly object gate = new();
    private readonly Timer timer;
    private int key;
    private uint gamePid;
    private bool previousDown;
    private HotkeyPress? pending;
    private bool disposed;

    internal HotkeyLatch(int key, uint gamePid)
    {
        this.key = key;
        this.gamePid = gamePid;
        previousDown = ClientInput.IsDown(key);
        timer = new Timer(_ => Poll(), null, 0, 8);
    }

    internal void Update(int currentKey, uint currentPid)
    {
        lock (gate)
        {
            if (key == currentKey && gamePid == currentPid) return;
            key = currentKey;
            gamePid = currentPid;
            previousDown = ClientInput.IsDown(key);
            pending = null;
        }
    }

    internal HotkeyPress? Take()
    {
        lock (gate)
        {
            PollLocked();
            var result = pending;
            pending = null;
            return result is { } press && Environment.TickCount64 - press.Time <= 1000 ? press : null;
        }
    }

    private void Poll()
    {
        lock (gate) PollLocked();
    }

    private void PollLocked()
    {
        if (disposed) return;
        bool down = ClientInput.IsDown(key);
        if (down && !previousDown && gamePid != 0 && ClientInput.Foreground(gamePid) != 0)
            pending = new(Environment.TickCount64, ClientInput.IsDown(ClientInput.Control), ClientInput.IsDown(ClientInput.Shift), ClientInput.IsDown(ClientInput.Alt));
        previousDown = down;
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            pending = null;
            timer.Dispose();
        }
    }
}
