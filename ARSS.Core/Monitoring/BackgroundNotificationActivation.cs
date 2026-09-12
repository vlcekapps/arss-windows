namespace ARSS.Core.Monitoring;

/// <summary>
/// Parses the intentionally narrow command line emitted by the worker's
/// ProcessStartInfo.ArgumentList. Unlike string.Split, this preserves spaces in
/// the Windows executable argument. No shell expansion or arbitrary arguments.
/// </summary>
public static class BackgroundNotificationActivation
{
    public static string? ParseArguments(IReadOnlyList<string> arguments) =>
        arguments.Count == 2 && arguments[0] == "--open-notification" &&
        OpaqueNotificationToken.IsValid(arguments[1]) ? arguments[1] : null;

    public static string? ParseCommandLine(string commandLine, string expectedExecutable)
    {
        if (string.IsNullOrWhiteSpace(commandLine) || string.IsNullOrWhiteSpace(expectedExecutable)) return null;
        var text = commandLine.AsSpan().TrimStart();
        ReadOnlySpan<char> executable;
        ReadOnlySpan<char> arguments;
        if (text[0] == '"')
        {
            // Windows file names cannot contain quotes. The generated executable
            // argument is quoted only as a whole, so no escaped-quote grammar is
            // needed (and accepting one would permit an unintended command line).
            var closingQuote = text[1..].IndexOf('"');
            if (closingQuote < 0) return null;
            closingQuote++;
            executable = text[1..closingQuote];
            arguments = text[(closingQuote + 1)..];
            if (arguments.IsEmpty || !char.IsWhiteSpace(arguments[0])) return null;
        }
        else
        {
            var separator = text.IndexOfAny(' ', '\t');
            if (separator < 0) return null;
            executable = text[..separator];
            arguments = text[separator..];
        }

        if (!executable.Equals(expectedExecutable.AsSpan(), StringComparison.OrdinalIgnoreCase)) return null;
        return ParseArguments(arguments.ToString().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries));
    }
}
