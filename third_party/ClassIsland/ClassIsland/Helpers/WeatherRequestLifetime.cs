using System;
using System.Threading;
using System.Threading.Tasks;

namespace ClassIsland.Helpers;

// A provider can complete successfully after shutdown even when it accepted a cancellation token.
internal sealed class WeatherRequestLifetime : IDisposable
{
    private readonly CancellationTokenSource source;
    private readonly CancellationToken token;

    public WeatherRequestLifetime(CancellationToken stopping)
    {
        source = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        token = source.Token;
    }

    private int disposed;

    public bool Stopped => Volatile.Read(ref disposed) != 0 || token.IsCancellationRequested;

    public async Task<T> ReadAsync<T>(Func<CancellationToken, Task<T>> read)
    {
        if (Stopped) throw new OperationCanceledException();
        token.ThrowIfCancellationRequested();
        var value = await read(token);
        token.ThrowIfCancellationRequested();
        return value;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        source.Cancel();
        source.Dispose();
    }
}
