using ARSS.Core.Infrastructure;

namespace ARSS.Core.Tests;

public sealed class PlaybackSessionGateTests
{
    [Fact]
    public void OnlyTheCurrentPlayerCanCaptureACallback()
    {
        var gate = new PlaybackSessionGate<object>();
        var firstPlayer = new object();
        gate.Begin(firstPlayer, "First episode");
        var secondPlayer = new object();
        var second = gate.Begin(secondPlayer, "Second episode");

        Assert.False(gate.TryGetCurrent(firstPlayer, out var obsolete));
        Assert.Null(obsolete);
        Assert.True(gate.TryGetCurrent(secondPlayer, out var current));
        Assert.Same(second, current);
        Assert.Equal("Second episode", current.Title);
    }

    [Theory]
    [InlineData("First episode", "Second episode")]
    [InlineData("Same title", "Same title")]
    public void CallbackQueuedBeforeEpisodeSwitchIsRejectedWhenItRuns(string firstTitle, string secondTitle)
    {
        var gate = new PlaybackSessionGate<object>();
        var firstPlayer = new object();
        gate.Begin(firstPlayer, firstTitle);
        Assert.True(gate.TryGetCurrent(firstPlayer, out var queuedCallback));

        var replacement = gate.Begin(new object(), secondTitle);

        Assert.False(gate.IsCurrent(queuedCallback));
        Assert.True(gate.IsCurrent(replacement));
    }

    [Fact]
    public void StopInvalidatesCallbacksBeforeNativeResourcesAreReleased()
    {
        var gate = new PlaybackSessionGate<object>();
        var player = new object();
        var session = gate.Begin(player, "Episode");

        gate.Invalidate();

        Assert.False(gate.IsCurrent(session));
        Assert.False(gate.TryGetCurrent(player, out _));
    }

    [Fact]
    public void ReplayAndPageReloadDoNotRevalidateAnOldCallback()
    {
        var gate = new PlaybackSessionGate<object>();
        var player = new object();
        var old = gate.Begin(player, "Episode");
        gate.Invalidate();

        // Even accidental reuse of the same wrapper cannot revive a queued callback.
        var replay = gate.Begin(player, "Episode");

        Assert.False(gate.IsCurrent(old));
        Assert.True(gate.IsCurrent(replay));
    }

    [Fact]
    public void RepeatedInvalidationIsSafeWithoutAnActivePlayer()
    {
        var gate = new PlaybackSessionGate<object>();

        gate.Invalidate();
        gate.Invalidate();

        Assert.False(gate.TryGetCurrent(new object(), out _));
    }

    [Fact]
    public async Task NativeCallbackCapturedOnAnotherThreadIsInvalidatedBeforeUiDispatch()
    {
        var gate = new PlaybackSessionGate<object>();
        var player = new object();
        gate.Begin(player, "Episode");
        var captured = new TaskCompletionSource<PlaybackSessionGate<object>.Session>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nativeCallback = Task.Run(async () =>
        {
            Assert.True(gate.TryGetCurrent(player, out var session));
            captured.SetResult(session);
            await dispatch.Task;
            return gate.IsCurrent(session);
        });

        await captured.Task;
        gate.Invalidate();
        dispatch.SetResult();

        Assert.False(await nativeCallback);
    }
}
