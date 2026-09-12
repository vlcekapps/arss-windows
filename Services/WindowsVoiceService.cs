using System.Runtime.InteropServices;
using ARSS.Core.Monitoring;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;

namespace ARSS.Services;

/// <summary>Own speech player; never changes the screen reader or podcast player.</summary>
public sealed class WindowsVoiceService
{
    private readonly string _leasePath;

    public WindowsVoiceService(string directory)
    {
        _leasePath = Path.Combine(directory, ".speech.lock");
    }

    public static string? DefaultVoiceName
    {
        get
        {
            try { return SpeechSynthesizer.DefaultVoice?.DisplayName; }
            catch { return null; }
        }
    }

    // This deliberately does not inspect app-notification permission. Windows
    // suppresses speech on an inactive/locked desktop, full-screen or presentation.
    // This legacy API is not a complete detector of all Windows Focus/DND modes.
    public static bool CanSpeakNow(bool userInitiated = false)
    {
        var result = SHQueryUserNotificationState(out var state);
        return VoiceSessionPolicy.CanSpeak(result, state, userInitiated);
    }

    public async Task SpeakAsync(string text, CancellationToken cancellationToken, Func<bool>? stillEnabled = null,
        bool userInitiated = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        Directory.CreateDirectory(Path.GetDirectoryName(_leasePath)!);
        using var lease = await AcquireSpeechLeaseAsync(token).ConfigureAwait(false);
        CheckEnabled();
        if (!CanSpeakNow(userInitiated)) throw new InvalidOperationException("The current Windows session does not accept spoken alerts.");

        using var synthesizer = new SpeechSynthesizer(); // Keep the user's default OneCore voice.
        using var stream = await synthesizer.SynthesizeTextToStreamAsync(text).AsTask(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        CheckEnabled();
        if (!CanSpeakNow(userInitiated)) throw new InvalidOperationException("The Windows session became unavailable for spoken alerts.");
        using var source = MediaSource.CreateFromStream(stream, stream.ContentType);
        using var player = new MediaPlayer { AutoPlay = false, AudioCategory = MediaPlayerAudioCategory.Speech };
        player.CommandManager.IsEnabled = false;
        player.SystemMediaTransportControls.IsEnabled = false;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Ended(MediaPlayer _, object __) => completion.TrySetResult();
        void Failed(MediaPlayer _, MediaPlayerFailedEventArgs __) =>
            completion.TrySetException(new InvalidOperationException("Windows could not play the spoken alert."));
        player.MediaEnded += Ended;
        player.MediaFailed += Failed;
        try
        {
            token.ThrowIfCancellationRequested();
            CheckEnabled();
            player.Source = source;
            player.Play();
            // Check session privacy throughout a long title, not only at its start.
            while (!completion.Task.IsCompleted)
            {
                await Task.WhenAny(completion.Task, Task.Delay(250, token)).ConfigureAwait(false);
                // Once MediaEnded has won, preserve that successful delivery even
                // if cancellation/session state changes at this exact boundary.
                if (completion.Task.IsCompleted) break;
                token.ThrowIfCancellationRequested();
                CheckEnabled();
                if (!CanSpeakNow(userInitiated)) throw new InvalidOperationException("The Windows session no longer accepts spoken alerts.");
            }
            await completion.Task.ConfigureAwait(false);
        }
        finally
        {
            player.MediaEnded -= Ended;
            player.MediaFailed -= Failed;
            player.Pause();
            player.Source = null;
        }

        void CheckEnabled()
        {
            if (stillEnabled is not null && !stillEnabled())
                throw new OperationCanceledException("Spoken alerts have been disabled or restarted.");
        }
    }

    private async Task<FileStream> AcquireSpeechLeaseAsync(CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var lease = BackgroundMonitorTransaction.TryAcquireLease(_leasePath);
            if (lease is not null) return lease;
            await Task.Delay(250, token).ConfigureAwait(false);
        }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHQueryUserNotificationState(out int state);
}
