using BelayConnect.Protocol;

namespace BelayConnect.Core;

public sealed record Lease(string Id, string RunRef, string Purpose, IReadOnlySet<string> Scopes, string? PatientRef, long ExpiresAt);

/// <summary>
/// Holds this endpoint's one <see cref="Standing"/>, and what goes with it: whose lease, its last number, which person. Every
/// change is one move under one lock, and the desktop is told inside it. So no two parts of the app can each act on what the
/// other has just changed, and the desktop hears of leave given and taken in the order it happened.
/// </summary>
public sealed class Desk(ISecretStore store, IDesktopChannel desktop)
{
    private const string UncertainKey = "uncertain";
    private const string StoppedKey = "stopped-here";
    private readonly Lock _gate = new();
    private Standing _standing = Standing.First(store.Read(UncertainKey) is not null);
    private Lease? _lease;
    private long _lastSeq;
    private long _holdEnds;
    private (string Id, string Name)? _person;

    public Standing Standing { get { lock (_gate) return _standing; } }
    public string Life => Standing.Life;
    public Lease? Current { get { lock (_gate) return _lease; } }
    public string? PersonName { get { lock (_gate) return _person?.Name; } }
    /// <summary>Kept across restarts. A step being made right now counts, should the computer stop in the middle of it.</summary>
    public bool Uncertain => Standing.Step != Step.None;

    /// <summary>False, and nothing is changed, when this cannot happen now.</summary>
    public bool Try(Happening what)
    {
        lock (_gate)
        {
            if (_standing.Next(what) is not { } next) return false;
            Keep(what);
            var before = _standing;
            _standing = next;
            if (next.Lease == LeaseKind.None) _lease = null;
            if (next.Hold != HoldReason.UsedFromBelay) _person = null;
            // Told every time leave is not there, not only when it goes: the desktop then never waits on what it missed.
            if (next.Leave && !before.Leave) desktop.Allow();
            else if (!next.Leave && (before.Leave || before != next)) desktop.Suspend(what.ToString());
            return true;
        }
    }

    // What must outlast this process is stored before the change counts.
    private void Keep(Happening what)
    {
        switch (what)
        {
            case Happening.ActBegan: store.Write(UncertainKey, [1]); break;
            case Happening.ActProved or Happening.Checked: store.Delete(UncertainKey); break;
            case Happening.StoppedHere: store.Write(StoppedKey, [1]); break;
            case Happening.TurnedOn or Happening.Paired: store.Delete(StoppedKey); break;
        }
    }

    /// <summary>What a restart finds: a Stop from here is still one.</summary>
    public void Load() => Try(store.Read(StoppedKey) is null ? Happening.Loaded : Happening.LoadedStopped);

    // ------------------------------------------------------------------------------------------------ one task

    /// <summary>Whether a task could start now, by code. Asked before a person is, and again when it starts.</summary>
    public void RequireFree(bool changes, long nowMs)
    {
        lock (_gate)
        {
            RunOut(nowMs);
            if (_standing.Next(changes ? Happening.ActLease : Happening.ReadLease) is null) throw new ProtocolException(Why(changes));
        }
    }

    public void Acquire(string id, LeaseTerms terms, long seq, long nowMs, int maxSeconds)
    {
        lock (_gate)
        {
            if (terms.TtlSeconds < 1 || terms.TtlSeconds > maxSeconds) throw new ProtocolException("lease_ttl_invalid");
            var scopes = terms.Scopes.ToHashSet();
            if (scopes.Count == 0 || !scopes.IsSubsetOf([Scopes.Observe, Scopes.Act])) throw new ProtocolException("scope_invalid");
            RequireFree(scopes.Contains(Scopes.Act), nowMs);
            _lease = new Lease(id, terms.RunRef, terms.Purpose, scopes, terms.PatientRef, nowMs + terms.TtlSeconds * 1000L);
            (_lastSeq, _holdEnds) = (seq, _lease.ExpiresAt);
            Try(scopes.Contains(Scopes.Act) ? Happening.ActLease : Happening.ReadLease);
        }
    }

    private string Why(bool changes) => _standing switch
    {
        { Locked: true } => "session_locked",
        { Life: not AgentStates.On } => "endpoint_off",
        { Lease: not LeaseKind.None } => "lease_held",
        { Hold: not HoldReason.None } => Held(),
        _ => changes ? "check_needed" : "busy",
    };

    private string Held() => _standing.Hold switch
    {
        HoldReason.HumanTakeover => "human_takeover",
        HoldReason.PausedHere => "paused_here",
        _ => "person_in_control",
    };

    public Lease Require(string id, long nowMs)
    {
        lock (_gate)
        {
            var mine = _lease?.Id == id;
            RunOut(nowMs);
            return _lease is { } lease && lease.Id == id ? lease : throw new ProtocolException(mine ? "lease_expired" : "lease_unknown");
        }
    }

    /// <summary>
    /// A lease nobody released still ends on time, and what a person held up with it. Without Belay's time it ends too.
    /// True when a task ended by it.
    /// </summary>
    public bool RunOut(long? nowMs)
    {
        lock (_gate)
        {
            var had = _lease is not null;
            return !(nowMs < _holdEnds) && Try(Happening.RanOut) && had;
        }
    }

    /// <summary>Spends a sequence number. A number at or below the last one is a replay, whatever it asks for.</summary>
    public void Spend(string id, long seq)
    {
        lock (_gate)
        {
            if (_lease?.Id != id) throw new ProtocolException("lease_unknown");
            if (seq <= _lastSeq) throw new ProtocolException("replayed");
            _lastSeq = seq;
        }
    }

    public void RequireAuthority(string id, string scope)
    {
        lock (_gate)
        {
            if (_lease?.Id != id) throw new ProtocolException("lease_unknown");
            if (!_lease.Scopes.Contains(scope)) throw new ProtocolException("scope_missing");
            if (_standing.Hold != HoldReason.None) throw new ProtocolException(Held());
            if (scope == Scopes.Act && _standing.Step != Step.None) throw new ProtocolException("check_needed");
        }
    }

    public void Renew(string id, int seconds, long nowMs, int maxSeconds)
    {
        lock (_gate)
        {
            if (_lease?.Id != id) throw new ProtocolException("lease_unknown");
            if (seconds < 1 || seconds > maxSeconds) throw new ProtocolException("lease_ttl_invalid");
            _lease = _lease with { ExpiresAt = nowMs + seconds * 1000L };
            _holdEnds = _lease.ExpiresAt;
        }
    }

    /// <summary>Belay's own end of its task. Not from under a person who is using the program from Belay.</summary>
    public void Release(string id)
    {
        lock (_gate)
        {
            if (_lease?.Id != id) throw new ProtocolException("lease_unknown");
            if (!Try(Happening.Released)) throw new ProtocolException(Held());
        }
    }

    /// <summary>The last look before a change is sent, and the mark that one may have been made, in one.</summary>
    public void BeginAct(string id)
    {
        lock (_gate)
        {
            RequireAuthority(id, Scopes.Act);
            if (!Try(Happening.ActBegan)) throw new ProtocolException("check_needed");
        }
    }

    // ------------------------------------------------------------------------------------------------ a person, from Belay

    /// <summary>A person takes the desktop from Belay, through the live view. Not from a person at the computer.</summary>
    public void BeginPerson(string id, string person, string name)
    {
        lock (_gate)
        {
            if (_lease?.Id != id) throw new ProtocolException("lease_unknown");
            if (_standing.Hold == HoldReason.UsedFromBelay && _person?.Id != person) throw new ProtocolException("person_in_control");
            if (!Try(Happening.PersonBegan)) throw new ProtocolException(_standing.Hold == HoldReason.None ? "scope_missing" : "human_takeover");
            _person = (person, name);
        }
    }

    public void RequirePerson(string id, string person)
    {
        lock (_gate)
        {
            if (_lease?.Id != id) throw new ProtocolException("lease_unknown");
            if (_standing.Hold != HoldReason.UsedFromBelay || _person?.Id != person) throw new ProtocolException("not_in_control");
        }
    }

    /// <summary>Gives the desktop back to Belay. Lifts only the hold this person made.</summary>
    public void EndPerson(string id, string person)
    {
        lock (_gate)
        {
            RequirePerson(id, person);
            Try(Happening.PersonEnded);
        }
    }
}
