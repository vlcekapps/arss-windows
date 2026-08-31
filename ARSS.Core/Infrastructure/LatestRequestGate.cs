namespace ARSS.Core.Infrastructure;

public sealed class LatestRequestGate : IDisposable
{
    private readonly object _sync = new();
    private CancellationTokenSource? _current;
    private long _generation;
    private bool _disposed;

    public Lease Begin()
    {
        CancellationTokenSource? previous;
        Lease result;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            previous = _current;
            var cancellation = new CancellationTokenSource();
            _current = cancellation;
            result = new Lease(this, ++_generation, cancellation);
        }

        Cancel(previous);
        return result;
    }

    public void Cancel()
    {
        CancellationTokenSource? current;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            ++_generation;
            current = _current;
            _current = null;
        }

        Cancel(current);
    }

    public void Dispose()
    {
        CancellationTokenSource? current;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ++_generation;
            current = _current;
            _current = null;
        }

        Cancel(current);
    }

    private bool IsCurrent(long generation, CancellationTokenSource cancellation)
    {
        lock (_sync)
        {
            return !_disposed && generation == _generation && ReferenceEquals(_current, cancellation);
        }
    }

    private void Release(long generation, CancellationTokenSource cancellation)
    {
        lock (_sync)
        {
            if (generation == _generation && ReferenceEquals(_current, cancellation))
            {
                _current = null;
            }
        }

        cancellation.Dispose();
    }

    private static void Cancel(CancellationTokenSource? cancellation)
    {
        try
        {
            cancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The completed lease won the race and already released its source.
        }
    }

    public sealed class Lease : IDisposable
    {
        private readonly LatestRequestGate _owner;
        private readonly long _generation;
        private CancellationTokenSource? _cancellation;

        internal Lease(LatestRequestGate owner, long generation, CancellationTokenSource cancellation)
        {
            _owner = owner;
            _generation = generation;
            _cancellation = cancellation;
            Token = cancellation.Token;
        }

        public CancellationToken Token { get; }

        public bool IsCurrent =>
            _cancellation is { } cancellation && _owner.IsCurrent(_generation, cancellation);

        public void Dispose()
        {
            var cancellation = Interlocked.Exchange(ref _cancellation, null);
            if (cancellation is not null)
            {
                _owner.Release(_generation, cancellation);
            }
        }
    }
}
