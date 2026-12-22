using BelayConnect.Protocol;

namespace BelayConnect.Core;

public sealed record Lease(string Id, string RunRef, string Purpose, IReadOnlySet<string> Scopes, string? PatientRef, long ExpiresAt);

public enum HoldReason { None, HumanTakeover, PausedHere, UsedFromBelay }

/// <summary>
/// The one lease on this desktop. At most one run holds it; a person's input holds it until that person lets it go on;
/// an action whose result could not be proved stops all further actions, across leases and restarts, until a person here
/// says they have checked.
/// </summary>
public sealed class LeaseBook(ISecretStore store)
{
    private const string UncertainKey = "uncertain";
    private readonly Lock _gate = new();
    private Lease? _lease;
    private long _lastSeq;
    private HoldReason _hold;
    private string? _person, _personName;
    private bool _acting;
    private bool _uncertain = store.Read(UncertainKey) is not null;

    public Lease? Current { get { lock (_gate) return _lease; } }
    public HoldReason Hold { get { lock (_gate) return _hold; } }
    public bool Uncertain { get { lock (_gate) return _uncertain; } }

    public void Acquire(string id, LeaseTerms terms, long seq, long nowMs, int maxSeconds)
    {
        lock (_gate)
        {
            if (_lease is { } held && held.ExpiresAt > nowMs) throw new ProtocolException("lease_held");
            if (terms.TtlSeconds < 1 || terms.TtlSeconds > maxSeconds) throw new ProtocolException("lease_ttl_invalid");
            var scopes = terms.Scopes.ToHashSet();
            if (scopes.Count == 0 || !scopes.IsSubsetOf([Scopes.Observe, Scopes.Act])) throw new ProtocolException("scope_invalid");
            if (scopes.Contains(Scopes.Act) && _uncertain) throw new ProtocolException("check_needed");
            _lease = new Lease(id, terms.RunRef, terms.Purpose, scopes, terms.PatientRef, nowMs + terms.TtlSeconds * 1000L);
            _lastSeq = seq;
            (_hold, _person, _personName) = (HoldReason.None, null, null);
        }
    }

    public Lease Require(string id, long nowMs)
    {
        lock (_gate)
        {
            if (_lease is not { } lease || lease.Id != id) throw new ProtocolException("lease_unknown");
            if (lease.ExpiresAt <= nowMs)
            {
                _lease = null;
                throw new ProtocolException("lease_expired");
            }
            return lease;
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
            if (_hold == HoldReason.HumanTakeover) throw new ProtocolException("human_takeover");
            if (_hold == HoldReason.PausedHere) throw new ProtocolException("paused_here");
            if (_hold == HoldReason.UsedFromBelay) throw new ProtocolException("person_in_control");
            if (scope == Scopes.Act && _uncertain) throw new ProtocolException("check_needed");
        }
    }

    public void Renew(string id, int seconds, long nowMs, int maxSeconds)
    {
        lock (_gate)
        {
            if (_lease?.Id != id) throw new ProtocolException("lease_unknown");
            if (seconds < 1 || seconds > maxSeconds) throw new ProtocolException("lease_ttl_invalid");
            _lease = _lease with { ExpiresAt = nowMs + seconds * 1000L };
        }
    }

    public bool End(string? id = null)
    {
        lock (_gate)
        {
            if (_lease is null || (id is not null && _lease.Id != id)) return false;
            _lease = null;
            (_hold, _person, _personName) = (HoldReason.None, null, null);
            return true;
        }
    }

    /// <summary>True when this call is what put the lease on hold.</summary>
    public bool PutOnHold(HoldReason reason)
    {
        lock (_gate)
        {
            // Somebody at the computer comes before somebody who is not.
            if (_lease is null || (_hold != HoldReason.None && _hold != HoldReason.UsedFromBelay)) return false;
            (_hold, _person, _personName) = (reason, null, null);
            return true;
        }
    }

    public string? PersonName { get { lock (_gate) return _personName; } }

    /// <summary>A person takes the desktop from Belay, through the live view. Not from a person at the computer.</summary>
    public void BeginPerson(string id, string person, string name)
    {
        lock (_gate)
        {
            if (_lease?.Id != id) throw new ProtocolException("lease_unknown");
            if (_hold is HoldReason.HumanTakeover or HoldReason.PausedHere) throw new ProtocolException("human_takeover");
            if (_hold == HoldReason.UsedFromBelay && _person != person) throw new ProtocolException("person_in_control");
            (_hold, _person, _personName) = (HoldReason.UsedFromBelay, person, name);
        }
    }

    public void RequirePerson(string id, string person)
    {
        lock (_gate)
        {
            if (_lease?.Id != id) throw new ProtocolException("lease_unknown");
            if (_hold != HoldReason.UsedFromBelay || _person != person) throw new ProtocolException("not_in_control");
        }
    }

    /// <summary>Gives the desktop back to Belay. Lifts only the hold this person made.</summary>
    public void EndPerson(string id, string person)
    {
        lock (_gate)
        {
            RequirePerson(id, person);
            (_hold, _person, _personName) = (HoldReason.None, null, null);
        }
    }

    /// <summary>Only a person at this computer resumes. No command from Belay reaches this.</summary>
    public bool ResumeByPerson()
    {
        lock (_gate)
        {
            if (_lease is null || _hold == HoldReason.None) return false;
            (_hold, _person, _personName) = (HoldReason.None, null, null);
            return true;
        }
    }

    /// <summary>Whether a person has something to look at: an unproved step that is over, not one being made right now.</summary>
    public bool CheckNeeded { get { lock (_gate) return _uncertain && !_acting; } }

    /// <summary>The step is over, and still unproved unless <see cref="ClearUncertain"/> was called.</summary>
    public void StepOver()
    {
        lock (_gate) _acting = false;
    }

    /// <summary>Stored before the action is sent, so a crash in the middle of one is found on the next start.</summary>
    public void MarkUncertain()
    {
        lock (_gate)
        {
            _acting = true;
            store.Write(UncertainKey, [1]);
            _uncertain = true;
        }
    }

    public void ClearUncertain()
    {
        lock (_gate)
        {
            store.Delete(UncertainKey);
            _uncertain = false;
        }
    }
}
