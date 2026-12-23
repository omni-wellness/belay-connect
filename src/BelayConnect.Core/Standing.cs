namespace BelayConnect.Core;

public enum LeaseKind { None, Read, Act }

public enum HoldReason { None, HumanTakeover, PausedHere, UsedFromBelay }

/// <summary>One change on its way: none, being made, or over without proof that it worked.</summary>
public enum Step { None, Acting, Unproved }

/// <summary>Everything that can happen to an endpoint. Who may cause what is in formal/Endpoint.tla.</summary>
public enum Happening
{
    // Its life.
    Loaded, LoadedStopped, Unreadable, PairAsked, PairFailed, Paired, Suspended, Unsuspended, StoppedHere, TurnedOn, Revoked,
    // Windows' session.
    Locked, Unlocked,
    // One task.
    ReadLease, ActLease, Released, RanOut, Lost,
    // Whoever holds it up.
    TookOver, Paused, PersonBegan, PersonEnded, LetGoOn,
    // One change.
    ActBegan, ActProved, ActUnproved, Checked,
}

/// <summary>
/// All that decides what Belay may do on this computer, in one value, with every move it can make in one place
/// (<see cref="Next"/>). Nothing else in the app decides it: <see cref="Desk"/> is the only holder and changes it only by
/// these moves. The table TLC checks (formal/Moves.tla) is written from this method by a test, so the two cannot differ.
/// </summary>
public readonly record struct Standing(string Life, bool Locked, LeaseKind Lease, HoldReason Hold, Step Step)
{
    public static Standing First(bool unproved) =>
        new(AgentStates.NotEnrolled, false, LeaseKind.None, HoldReason.None, unproved ? Step.Unproved : Step.None);

    /// <summary>Whether the desktop side has leave to work. It is told of every change of this, in order.</summary>
    public bool Leave => Lease != LeaseKind.None && Hold == HoldReason.None && !(Lease == LeaseKind.Act && Step == Step.Unproved);

    private Standing Over => this with { Lease = LeaseKind.None, Hold = HoldReason.None };
    private bool HeldHere => Hold is HoldReason.HumanTakeover or HoldReason.PausedHere;

    /// <summary>What it is after this, or null when this cannot happen now.</summary>
    public Standing? Next(Happening what) => what switch
    {
        Happening.Loaded when Life == AgentStates.NotEnrolled => this with { Life = AgentStates.On },
        Happening.LoadedStopped when Life == AgentStates.NotEnrolled => this with { Life = AgentStates.Stopped },
        Happening.Unreadable when Life == AgentStates.NotEnrolled => this with { Life = AgentStates.Broken },
        Happening.PairAsked when Life is AgentStates.NotEnrolled or AgentStates.Enrolling or AgentStates.Revoked or AgentStates.Broken
            => this with { Life = AgentStates.Enrolling },
        Happening.PairFailed when Life == AgentStates.Enrolling => this with { Life = AgentStates.NotEnrolled },
        Happening.Paired when Life == AgentStates.Enrolling => this with { Life = AgentStates.On },
        Happening.Suspended when Life == AgentStates.On => Over with { Life = AgentStates.Suspended },
        Happening.Unsuspended when Life == AgentStates.Suspended => this with { Life = AgentStates.On },
        Happening.StoppedHere when Life is AgentStates.On or AgentStates.Suspended => Over with { Life = AgentStates.Stopped },
        Happening.TurnedOn when Life == AgentStates.Stopped => this with { Life = AgentStates.On },
        Happening.Revoked when Life is AgentStates.On or AgentStates.Suspended or AgentStates.Stopped => Over with { Life = AgentStates.Revoked },

        Happening.Locked => Over with { Locked = true },
        Happening.Unlocked => this with { Locked = false },

        Happening.ReadLease when Free && Step != Step.Acting => this with { Lease = LeaseKind.Read },
        Happening.ActLease when Free && Step == Step.None => this with { Lease = LeaseKind.Act },
        // Belay may end its task, and not with it what a person here holds up: that stays until they say so, or its time is up.
        Happening.Released when Lease != LeaseKind.None && Hold != HoldReason.UsedFromBelay => this with { Lease = LeaseKind.None },
        Happening.RanOut or Happening.Lost when Lease != LeaseKind.None || Hold != HoldReason.None => Over,

        // Somebody at the computer comes before somebody who is not.
        Happening.TookOver when Lease != LeaseKind.None && !HeldHere => this with { Hold = HoldReason.HumanTakeover },
        Happening.Paused when Lease != LeaseKind.None && !HeldHere => this with { Hold = HoldReason.PausedHere },
        Happening.PersonBegan when Lease == LeaseKind.Act && !HeldHere => this with { Hold = HoldReason.UsedFromBelay },
        Happening.PersonEnded when Hold == HoldReason.UsedFromBelay => this with { Hold = HoldReason.None },
        Happening.LetGoOn when Hold != HoldReason.None => this with { Hold = HoldReason.None },

        Happening.ActBegan when Lease == LeaseKind.Act && Hold == HoldReason.None && Step == Step.None => this with { Step = Step.Acting },
        Happening.ActProved when Step == Step.Acting => this with { Step = Step.None },
        Happening.ActUnproved when Step == Step.Acting => this with { Step = Step.Unproved },
        // Only of a step that is over: one still being made may yet turn out unproved, and that must not be forgotten.
        Happening.Checked when Step == Step.Unproved => Over with { Step = Step.None },
        _ => null,
    };

    private bool Free => Life == AgentStates.On && !Locked && Lease == LeaseKind.None && Hold == HoldReason.None;
}
