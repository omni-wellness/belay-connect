------------------------------ MODULE Pairing ------------------------------
EXTENDS Naturals
(* Pairing asked for more than once, each time with a code of its own, while an
   earlier code may be accepted at any moment. EndpointAgent.EnrollAsync asks
   Belay for a code (Ask, Shown), PollAsync waits (Accept, Keep, Fail).
   Guarded = FALSE is the code until 22 December 2026: nothing was looked at
   again after Belay had been asked, and a code that ran out always meant "not
   paired". Moves of Life are those of Standing.Next. *)
CONSTANTS Codes, Guarded
VARIABLES life, code, now, keys
vars == <<life, code, now, keys>>
Init == /\ life = "not_enrolled" /\ code = [c \in 1..Codes |-> "unused"] /\ now = 0 /\ keys = 0

MayPair == life \in {"not_enrolled", "enrolling"}
Ask(c) == /\ code[c] = "unused" /\ \A d \in 1..Codes : d < c => code[d] # "unused"
          /\ MayPair /\ code' = [code EXCEPT ![c] = "asking"] /\ UNCHANGED <<life, now, keys>>
Shown(c) == /\ code[c] = "asking"
            /\ IF Guarded /\ ~MayPair THEN code' = [code EXCEPT ![c] = "refused"] /\ UNCHANGED <<life, now>>
               ELSE /\ life' = "enrolling" /\ now' = c
                    /\ code' = [d \in 1..Codes |-> IF d = c THEN "waiting" ELSE IF Guarded /\ code[d] = "waiting" THEN "replaced" ELSE code[d]]
            /\ UNCHANGED keys
\* On the phone. Belay gives the enrollment once.
Accept(c) == /\ code[c] = "waiting" /\ code' = [code EXCEPT ![c] = "accepted"] /\ UNCHANGED <<life, now, keys>>
Keep(c) == /\ code[c] = "accepted"
           /\ IF Guarded /\ now # c THEN code' = [code EXCEPT ![c] = "replaced"] /\ UNCHANGED <<life, keys>>
              ELSE code' = [code EXCEPT ![c] = "kept"] /\ keys' = c /\ life' = "on"
           /\ UNCHANGED now
Fail(c) == /\ code[c] = "waiting" /\ code' = [code EXCEPT ![c] = "failed"]
           /\ life' = (IF Guarded /\ ~(now = c /\ life = "enrolling") THEN life ELSE "not_enrolled")
           /\ UNCHANGED <<now, keys>>
Next == \E c \in 1..Codes : Ask(c) \/ Shown(c) \/ Accept(c) \/ Keep(c) \/ Fail(c)
Spec == Init /\ [][Next]_vars

PairedStaysPaired == keys # 0 => life = "on"
PairedOnce == [][keys # 0 => keys' = keys]_vars
WaitingForOneCode == Guarded => \A c, d \in 1..Codes : (code[c] = "waiting" /\ code[d] = "waiting") => c = d
=============================================================================
