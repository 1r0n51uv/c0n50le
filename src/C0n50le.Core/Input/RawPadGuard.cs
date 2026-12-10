namespace C0n50le.Core.Input;

/// <summary>
/// Decides how far a raw (PlayStation / Switch) pad's reading can be trusted. Two things go wrong with them on Windows:
/// a pad that has not sent a report yet reads all axes at 0, which is the stick pushed fully up-left; and when another
/// program (Steam Input above all, which switches a DualSense to its extended Bluetooth reports) takes the pad over,
/// the reading freezes on whatever was held at that moment. Either way a direction stays "held" forever and the focus
/// runs on its own. So the stick only counts once it has been seen at rest, and a reading that has stopped changing
/// for <see cref="StaleAfter"/> counts as nothing held.
/// </summary>
public sealed class RawPadGuard
{
    /// <summary>How long a reading may stay identical before it is taken for a frozen one.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMilliseconds(1500);

    /// <summary>How close to the middle both stick axes (from -1 to 1) must be to count as "at rest".</summary>
    public const double RestZone = .3;

    private ulong _timestamp;
    private DateTimeOffset _changedAt;
    private bool _seen;
    private bool _stickTrusted;

    /// <summary>True while the pad keeps sending fresh readings.</summary>
    public bool Live { get; private set; }

    /// <summary>
    /// The state to use for this poll. <paramref name="buttons"/> are the buttons and the D-pad, <paramref name="stick"/>
    /// the directions from the left stick, <paramref name="x"/> and <paramref name="y"/> that stick from -1 to 1.
    /// </summary>
    public int Filter(int buttons, int stick, double x, double y, ulong timestamp, DateTimeOffset now)
    {
        if (timestamp == 0) // no report has arrived yet: the arrays are just zeros
        {
            Live = false;
            return 0;
        }
        if (!_seen || timestamp != _timestamp)
        {
            _seen = true;
            _timestamp = timestamp;
            _changedAt = now;
        }
        Live = now - _changedAt <= StaleAfter;
        if (!Live) return 0;
        if (Math.Abs(x) < RestZone && Math.Abs(y) < RestZone) _stickTrusted = true;
        return buttons | (_stickTrusted ? stick : 0);
    }
}
