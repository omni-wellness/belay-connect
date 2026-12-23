------------------------------- MODULE Grant -------------------------------
EXTENDS Moves, Naturals, Sequences
(* Leave to press, from the service to the hands. The service's word goes to
   the tray app in order (IpcPeer writes one frame at a time and the app serves
   a notice before it reads the next). The hands can end and be started again
   at any point; a person's Stop acts in the app before the service has heard
   of it. The hands' own moves are the code's (GripMoves, Leave.Next).
   Remembers = FALSE is the tray app until 22 December 2026, whose new hands
   never got the leave that was already given. Turns = FALSE lets hands press
   by a look from before leave was taken and given again. *)
CONSTANTS Remembers, Turns, Most
VARIABLES leave, notices, here, up, grip, turn, seen, stale, pressed, changes
\* New hands have looked at nothing (OwnHands._seenIn starts at -1).
NoLook == Most + 1
vars == <<leave, notices, here, up, grip, turn, seen, stale, pressed, changes>>

Init == /\ leave = FALSE /\ notices = <<>> /\ here = FALSE /\ up = FALSE /\ grip = "resting" /\ turn = 0
        /\ seen = NoLook /\ stale = TRUE /\ pressed = "none" /\ changes = 0

\* Desk.Try: told inside the lock, so the order of the notices is the order of the changes.
Change == /\ changes < Most /\ changes' = changes + 1 /\ leave' = ~leave /\ notices' = Append(notices, ~leave)
          /\ UNCHANGED <<here, up, grip, turn, seen, stale, pressed>>

\* Taken while something is on its way: the hands are ended, and what became of it is not known.
Grip(change) == \E m \in GripMoves : m[1] = grip /\ m[2] = change /\ grip' = m[3]
Take == /\ Grip("taken") /\ turn' = turn + 1 /\ stale' = TRUE /\ pressed' = IF grip = "pressing" THEN "unknown" ELSE pressed
Hear == /\ notices # <<>> /\ notices' = Tail(notices) /\ here' = Head(notices)
        /\ IF ~up THEN UNCHANGED <<grip, turn, stale, pressed>>
           ELSE IF Head(notices) THEN Grip("given") /\ UNCHANGED <<turn, stale, pressed>>
           ELSE Take
        /\ UNCHANGED <<leave, up, seen, changes>>

\* Controller.Match: at the next beat, whenever they are not there.
HandsStart == /\ ~up /\ up' = TRUE /\ grip' = (IF Remembers /\ here THEN "allowed" ELSE "resting") /\ turn' = 0 /\ stale' = TRUE /\ seen' = NoLook
              /\ UNCHANGED <<leave, notices, here, pressed, changes>>
HandsEnd == /\ up /\ up' = FALSE /\ grip' = "ended" /\ stale' = TRUE /\ pressed' = (IF grip = "pressing" THEN "unknown" ELSE pressed)
            /\ UNCHANGED <<leave, notices, here, turn, seen, changes>>
\* In the app at once; the service's own Stop follows, and takes leave away there too.
StopHere == /\ here /\ changes < Most /\ here' = FALSE /\ up' = FALSE /\ grip' = "ended" /\ stale' = TRUE
            /\ pressed' = (IF grip = "pressing" THEN "unknown" ELSE pressed)
            /\ IF leave THEN leave' = FALSE /\ notices' = Append(notices, FALSE) /\ changes' = changes + 1
               ELSE UNCHANGED <<leave, notices, changes>>
            /\ UNCHANGED <<turn, seen>>

Look == /\ up /\ grip = "allowed" /\ seen' = turn /\ stale' = FALSE /\ UNCHANGED <<leave, notices, here, up, grip, turn, pressed, changes>>
Press == /\ up /\ (Turns => seen = turn) /\ Grip("pressed") /\ pressed' = (IF stale THEN "stale" ELSE "sent")
         /\ UNCHANGED <<leave, notices, here, up, turn, seen, stale, changes>>
Done == /\ up /\ Grip("done") /\ pressed' = "none" /\ UNCHANGED <<leave, notices, here, up, turn, seen, stale, changes>>

Next == Change \/ Hear \/ HandsStart \/ HandsEnd \/ StopHere \/ Look \/ Press \/ Done
Spec == Init /\ [][Next]_vars /\ WF_vars(Hear) /\ WF_vars(HandsStart)

----------------------------------------------------------------------------
PressingOnlyWithLeave == grip = "pressing" => here /\ up
NeverByAnOldLook == pressed # "stale"
\* Once the last word has come through, both sides hold the same. Neither waits on what the other thinks it has said.
BothSidesAgree == (notices = <<>> /\ up /\ (here = leave)) => (grip \in {"allowed", "pressing"} <=> leave)
TheLastWordCounts == (notices = <<>> /\ here) => leave
=============================================================================
