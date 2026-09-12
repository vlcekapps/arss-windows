using ARSS.Core.Infrastructure;

namespace ARSS.Core.Tests;

public sealed class LatestRequestGateTests
{
    [Fact]
    public void NewRequestCancelsAndInvalidatesPreviousRequest()
    {
        using var gate = new LatestRequestGate();
        using var first = gate.Begin();

        using var second = gate.Begin();

        Assert.True(first.Token.IsCancellationRequested);
        Assert.False(first.IsCurrent);
        Assert.False(second.Token.IsCancellationRequested);
        Assert.True(second.IsCurrent);
    }

    [Fact]
    public void CancelInvalidatesCurrentRequest()
    {
        using var gate = new LatestRequestGate();
        using var request = gate.Begin();

        gate.Cancel();

        Assert.True(request.Token.IsCancellationRequested);
        Assert.False(request.IsCurrent);
    }

    [Fact]
    public void CancelledLifetimeCanBeRestartedWithoutRevalidatingOldWork()
    {
        using var gate = new LatestRequestGate();
        using var firstLifetime = gate.Begin();
        using var firstOperation = CancellationTokenSource.CreateLinkedTokenSource(firstLifetime.Token);

        gate.Cancel();
        using var secondLifetime = gate.Begin();

        Assert.True(firstLifetime.Token.IsCancellationRequested);
        Assert.True(firstOperation.Token.IsCancellationRequested);
        Assert.False(firstLifetime.IsCurrent);
        Assert.False(secondLifetime.Token.IsCancellationRequested);
        Assert.True(secondLifetime.IsCurrent);
    }
}
