using ARSS.Core.Monitoring;

namespace ARSS.Core.Tests;

public class VoiceSessionPolicyTests
{
    [Theory]
    [InlineData(1, false, false)]
    [InlineData(1, true, false)]
    [InlineData(2, false, false)]
    [InlineData(2, true, true)]
    [InlineData(3, false, false)]
    [InlineData(3, true, true)]
    [InlineData(4, false, false)]
    [InlineData(4, true, true)]
    [InlineData(5, false, true)]
    [InlineData(5, true, true)]
    [InlineData(6, false, false)]
    [InlineData(6, true, true)]
    [InlineData(7, false, true)]
    [InlineData(7, true, true)]
    [InlineData(0, true, false)]
    [InlineData(8, true, false)]
    public void DistinguishesAbsentQuietAndModernApp(int state, bool preview, bool expected) =>
        Assert.Equal(expected, VoiceSessionPolicy.CanSpeak(0, state, preview));

    [Fact]
    public void FailedQueryNeverPermitsSpeech() =>
        Assert.False(VoiceSessionPolicy.CanSpeak(unchecked((int)0x80004005), 5, true));
}
