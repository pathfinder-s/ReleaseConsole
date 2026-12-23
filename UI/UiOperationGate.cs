using System.Threading;

namespace PlantUMESReleaseConsole;

public sealed class UiOperationGate
{
    private int _busy;

    public bool TryEnter()
    {
        return Interlocked.CompareExchange(ref _busy, 1, 0) == 0;
    }

    public void Exit()
    {
        Volatile.Write(ref _busy, 0);
    }

    public bool IsBusy => Volatile.Read(ref _busy) == 1;
}
