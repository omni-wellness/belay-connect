------------------------------ MODULE Endpoint ------------------------------
EXTENDS Moves, TLC
(* The service's whole standing, through every order of what a person here, a
   person in Belay, Belay itself, an administrator, Windows and the clock can
   do, with the service stopped by a crash at any point. Each step is a move of
   the code's own table (Moves.tla), made as Desk.Try makes it: looked up and
   changed under one lock, and what must outlast a crash stored first.
   OneLock = FALSE is the code until 22 December 2026: an answer from Belay
   was judged by the state as it was, and applied to the state as it had
   become. EarlyCheck = TRUE lets "I've checked it" end a step still being
   made. KeepsHold = FALSE lets Belay's own end of a task end a person's hold. *)
CONSTANTS OneLock, EarlyCheck, KeepsHold
VARIABLES s, last, stopKey, mark, loaded, paired, read, stopped, doubt, held
vars == <<s, last, stopKey, mark, loaded, paired, read, stopped, doubt, held>>

Life == s[1]  Locked == s[2]  Lease == s[3]  Hold == s[4]  Step == s[5]

\* Who can cause what. Nothing is left out and nothing is in two places.
Here     == {"PairAsked", "StoppedHere", "TurnedOn", "Locked", "Unlocked", "TookOver", "Paused", "LetGoOn", "Checked"}
Watching == {"PersonBegan", "PersonEnded"}
Belay    == {"ReadLease", "ActLease", "Released", "ActBegan"}
Admin    == {"Suspended", "Unsuspended", "Revoked"}
Computer == {"Loaded", "LoadedStopped", "Unreadable", "PairFailed", "Paired", "RanOut", "Lost", "ActProved", "ActUnproved"}
ASSUME Here \cup Watching \cup Belay \cup Admin \cup Computer = Happenings
ASSUME \A a, b \in {Here, Watching, Belay, Admin, Computer} : a = b \/ a \cap b = {}
ASSUME \A what \in Happenings : \A m, n \in Moves[what] : m[1] = n[1] => m[2] = n[2]

HeldHere(hold) == hold \in {"human_takeover", "paused_here"}
Boot(unproved) == <<"not_enrolled", FALSE, "none", "none", IF unproved THEN "unproved" ELSE "none">>

Init == /\ s = Boot(FALSE) /\ last = "boot" /\ stopKey = FALSE /\ mark = FALSE /\ loaded = FALSE /\ paired = FALSE
        /\ read = "none" /\ stopped = FALSE /\ doubt = FALSE /\ held = FALSE

\* What Desk.Keep stores before the change counts.
StopKeyAfter(what) == IF what = "StoppedHere" THEN TRUE ELSE IF what \in {"TurnedOn", "Paired"} THEN FALSE ELSE stopKey
MarkAfter(what) == IF what = "ActBegan" THEN TRUE ELSE IF what \in {"ActProved", "Checked"} THEN FALSE ELSE mark

\* What a person would say is so, whatever the program holds.
Told(what, to) ==
    /\ stopped' = IF what = "StoppedHere" THEN TRUE ELSE IF what \in {"TurnedOn", "Paired", "Revoked"} THEN FALSE ELSE stopped
    /\ doubt' = IF what = "ActBegan" THEN TRUE ELSE IF what = "ActProved" \/ (what = "Checked" /\ Step # "acting") THEN FALSE ELSE doubt
    /\ held' = IF what \in {"TookOver", "Paused"} THEN TRUE
               ELSE IF what \in {"LetGoOn", "Checked", "RanOut", "Lost", "Locked", "StoppedHere", "Suspended", "Revoked"} THEN FALSE ELSE held

Go(what, to) == /\ s' = to /\ last' = what /\ stopKey' = StopKeyAfter(what) /\ mark' = MarkAfter(what) /\ Told(what, to)

Start == /\ ~loaded /\ loaded' = TRUE
         /\ IF ~paired THEN UNCHANGED <<s, last, stopKey, mark, stopped, doubt, held>>
            ELSE \E what \in {IF stopKey THEN "LoadedStopped" ELSE "Loaded", "Unreadable"} : \E m \in Moves[what] : m[1] = s /\ Go(what, m[2])
         /\ UNCHANGED <<paired, read>>

Move == /\ loaded
        /\ \E what \in Happenings \ ({"Loaded", "LoadedStopped", "Unreadable"} \cup (IF OneLock THEN {} ELSE {"Suspended", "Unsuspended"})) :
              \E m \in Moves[what] :
                 /\ m[1] = s
                 /\ Go(what, IF what = "Released" /\ ~KeepsHold THEN <<m[2][1], m[2][2], "none", "none", m[2][5]>> ELSE m[2])
                 /\ paired' = IF what = "Paired" THEN TRUE ELSE IF what = "Revoked" THEN FALSE ELSE paired
        /\ UNCHANGED <<loaded, read>>

\* The old way: Belay's answer is compared with the state, and then the state is set.
ReadAnswer == /\ ~OneLock /\ loaded /\ read = "none"
              /\ \/ Life = "on" /\ read' = "Suspended"
                 \/ Life = "suspended" /\ read' = "Unsuspended"
              /\ UNCHANGED <<s, last, stopKey, mark, loaded, paired, stopped, doubt, held>>
SetAnswer == /\ read # "none" /\ read' = "none"
             /\ Go(read, <<IF read = "Suspended" THEN "suspended" ELSE "on", Locked, "none", "none", Step>>)
             /\ UNCHANGED <<loaded, paired>>

CheckedEarly == /\ EarlyCheck /\ loaded /\ Step = "acting" /\ Go("Checked", <<Life, Locked, "none", "none", "none">>)
                /\ UNCHANGED <<loaded, paired, read>>

\* At any point, also just after a change was stored and before it counted.
Crash == /\ loaded /\ loaded' = FALSE /\ last' = "crash" /\ read' = "none" /\ held' = FALSE
         /\ \E what \in {"none"} \cup {x \in {"StoppedHere", "TurnedOn", "ActBegan", "ActProved", "Checked"} : \E m \in Moves[x] : m[1] = s} :
               /\ stopKey' = StopKeyAfter(what) /\ mark' = MarkAfter(what)
               /\ stopped' = (IF what = "TurnedOn" THEN FALSE ELSE stopped)
               /\ doubt' = (IF what \in {"ActProved", "Checked"} THEN FALSE ELSE doubt)
               /\ s' = Boot(mark')
         /\ UNCHANGED paired

Next == Start \/ Move \/ ReadAnswer \/ SetAnswer \/ CheckedEarly \/ Crash
Spec == Init /\ [][Next]_vars /\ WF_vars(loaded /\ Step = "acting" /\ Move /\ last' \in {"ActProved", "ActUnproved"})

----------------------------------------------------------------------------
\* The program is never anywhere but in the table, so there is no state nobody wrote down.
OnlyWhatIsWritten == s \in Standings
NoTaskUnlessOnAndUnlocked == Lease # "none" => Life = "on" /\ ~Locked
LeaveOnlyForARunningTask == s \in HaveLeave <=> (Lease # "none" /\ Hold = "none" /\ ~(Lease = "act" /\ Step = "unproved"))
\* Only a person here undoes their Stop: no answer from Belay, no restart.
AStopStays == stopped => Life # "on"
\* What was perhaps done and not proved is known, through a crash too, until it is proved or a person has looked.
DoubtIsRemembered == doubt => mark /\ (loaded => Step # "none")
NothingChangedInDoubt == [][last' = "ActBegan" /\ last # "ActBegan" => ~doubt]_vars
\* While a person here holds it, Belay neither goes on nor starts again, also not by ending its task and taking another.
NothingWhileAPersonHoldsIt == [][last' \in {"ActBegan", "ReadLease", "ActLease"} /\ s' # s => ~held]_vars
OnlyOnesOwnHoldIsGivenBack == [][last' = "PersonEnded" /\ s' # s => Hold = "used_from_belay"]_vars

\* No dead ends. What waits for a person can be answered by one, and from everywhere Belay can be brought to work again.
Can(what) == \E m \in Moves[what] : m[1] = s
APersonCanAnswer == loaded => /\ Hold # "none" => Can("LetGoOn")
                              /\ Step = "unproved" => Can("Checked")
                              /\ Life \in {"on", "suspended"} => Can("StoppedHere")
                              /\ Life = "stopped" => Can("TurnedOn")
                              /\ Life \in {"not_enrolled", "enrolling", "revoked", "broken"} => Can("PairAsked")
RECURSIVE Before(_)
Before(set) == LET more == set \cup {m[1] : m \in {n \in UNION {Moves[what] : what \in Happenings} : n[2] \in set}}
               IN IF more = set THEN set ELSE Before(more)
ASSUME Before({<<"on", FALSE, "act", "none", "acting">>}) = Standings
AStepComesToAnEnd == (loaded /\ Step = "acting") ~> (Step # "acting")
=============================================================================
