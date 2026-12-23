namespace PlantUMESReleaseConsole;

public sealed class ReusableRemoteClient<T> : IDisposable where T : class, IDisposable
{
    private readonly Func<T> _factory;
    private readonly object _sync = new();
    private T? _client;

    public ReusableRemoteClient(Func<T> factory)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
    }

    public T GetOrCreate()
    {
        lock (_sync)
        {
            return _client ??= _factory();
        }
    }

    public void Reset()
    {
        T? client;
        lock (_sync)
        {
            client = _client;
            _client = null;
        }

        try
        {
            client?.Dispose();
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        Reset();
    }
}
