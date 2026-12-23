namespace BelayConnect.Core;

public enum Grip { Resting, Allowed, Pressing, Ended }

public enum GripChange { Given, Taken, Pressed, Done, Over }

/// <summary>
/// Whether the hands may press, on their own side. Leave taken away and given again is not leave for what was looked at before:
/// each time it is taken, a new turn begins. Checked with the rest in formal/Grant.tla, from this table.
/// </summary>
public sealed class Leave
{
    private readonly Lock _gate = new();
    private Grip _grip = Grip.Resting;
    private int _turn;

    public static Grip? Next(Grip grip, GripChange change) => (grip, change) switch
    {
        (Grip.Ended, _) => null,
        (_, GripChange.Over) => Grip.Ended,
        (Grip.Resting, GripChange.Given) => Grip.Allowed,
        (Grip.Allowed or Grip.Pressing, GripChange.Given) => grip,
        (_, GripChange.Taken) => Grip.Resting,
        (Grip.Allowed, GripChange.Pressed) => Grip.Pressing,
        (Grip.Pressing, GripChange.Done) => Grip.Allowed,
        _ => null,
    };

    public bool Ended { get { lock (_gate) return _grip == Grip.Ended; } }

    public void Give()
    {
        lock (_gate) Move(GripChange.Given);
    }

    /// <summary>True when something was being pressed: it may still be on its way, and has to be ended.</summary>
    public bool Take()
    {
        lock (_gate)
        {
            var pressing = _grip == Grip.Pressing;
            if (Move(GripChange.Taken)) _turn++;
            return pressing;
        }
    }

    /// <summary>The turn a look is made in, or null without leave.</summary>
    public int? Look()
    {
        lock (_gate) return _grip is Grip.Allowed or Grip.Pressing ? _turn : null;
    }

    /// <summary>The last moment before anything is on its way. False: not in this turn any more, and nothing is sent.</summary>
    public bool Press(int turn)
    {
        lock (_gate) return turn == _turn && Move(GripChange.Pressed);
    }

    public void Done(int turn)
    {
        lock (_gate)
            if (turn == _turn) Move(GripChange.Done);
    }

    public void End()
    {
        lock (_gate) Move(GripChange.Over);
    }

    private bool Move(GripChange change)
    {
        if (Next(_grip, change) is not { } next) return false;
        _grip = next;
        return true;
    }
}
