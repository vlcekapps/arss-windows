using ARSS.Core.Monitoring;

namespace ARSS.Core.Tests;

public sealed class BackgroundNotificationActivationTests
{
    private static readonly string Token = new string('a', OpaqueNotificationToken.EncodedLength - 2) + "_-";

    [Theory]
    [InlineData("C:\\Program Files\\ARSS\\ARSS.exe", true)]
    [InlineData("C:\\ARSS\\ARSS.exe", false)]
    [InlineData("C:\\uživatel & podcasty\\ARSS.exe", true)]
    public void FullWindowsCommandLinePreservesQuotedExecutable(string executable, bool quoted)
    {
        var command = (quoted ? $"\"{executable}\"" : executable) + " --open-notification " + Token;
        Assert.Equal(Token, BackgroundNotificationActivation.ParseCommandLine(command, executable));
        Assert.Equal(Token, BackgroundNotificationActivation.ParseArguments(["--open-notification", Token]));
    }

    [Theory]
    [InlineData("C:\\Other\\ARSS.exe --open-notification ")]
    [InlineData("\"C:\\ARSS\\ARSS.exe\"--open-notification ")]
    [InlineData("\"C:\\ARSS\\ARSS.exe --open-notification ")]
    [InlineData("C:\\ARSS\\ARSS.exe --other ")]
    public void UnexpectedExecutableOrMalformedSyntaxCannotBecomeNotification(string prefix) =>
        Assert.Null(BackgroundNotificationActivation.ParseCommandLine(prefix + Token, "C:\\ARSS\\ARSS.exe"));

    [Fact]
    public void ExtraArgumentsAndNonOpaqueTokensAreRejected()
    {
        const string executable = "C:\\ARSS\\ARSS.exe";
        Assert.Null(BackgroundNotificationActivation.ParseCommandLine(executable + " --open-notification " + Token + " extra", executable));
        Assert.Null(BackgroundNotificationActivation.ParseArguments(["--open-notification", "https://example.test"]));
        Assert.Null(BackgroundNotificationActivation.ParseArguments(["--open-notification", Token, "extra"]));
    }
}
