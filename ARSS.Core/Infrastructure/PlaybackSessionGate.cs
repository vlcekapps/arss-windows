using System.Diagnostics.CodeAnalysis;

namespace ARSS.Core.Infrastructure;

/// <summary>
/// Identifies one opening of one player. Native callbacks can arrive after a
/// different episode opens, and callbacks already queued to the UI must be
/// checked again when they run. Display titles are never playback identities.
/// </summary>
public sealed class PlaybackSessionGate<TPlayer> where TPlayer : class
{
    private Session? _current;

    public Session Begin(TPlayer player, string title)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(title);
        var session = new Session(player, title);
        Interlocked.Exchange(ref _current, session);
        return session;
    }

    public bool TryGetCurrent(TPlayer sender, [NotNullWhen(true)] out Session? session)
    {
        var current = Volatile.Read(ref _current);
        session = current is not null && ReferenceEquals(current.Player, sender) ? current : null;
        return session is not null;
    }

    public bool IsCurrent(Session session) => ReferenceEquals(Volatile.Read(ref _current), session);

    /// <summary>Invalidate before detaching or disposing native resources.</summary>
    public void Invalidate() => Interlocked.Exchange(ref _current, null);

    public sealed class Session
    {
        internal Session(TPlayer player, string title)
        {
            Player = player;
            Title = title;
        }

        public TPlayer Player { get; }
        public string Title { get; }
    }
}
