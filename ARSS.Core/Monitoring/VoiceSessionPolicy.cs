namespace ARSS.Core.Monitoring;

public static class VoiceSessionPolicy
{
    public static bool CanSpeak(int queryResult, int state, bool userInitiated = false)
    {
        // QUNS_APP (7) only means a Store-style app is running, not that the
        // desktop is locked or the user requested silence. WinUI may trigger it.
        if (queryResult < 0 || state is < 1 or > 7 || state == 1) return false;
        // Explicit previews can run during presentation/quiet time, but never
        // on an absent, locked or unknown desktop. Background checks remain quiet.
        return userInitiated || state is 5 or 7;
    }
}
