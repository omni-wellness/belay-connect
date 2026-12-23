-------------------------------- MODULE Keys --------------------------------
EXTENDS Naturals
(* New keys for a paired computer. It can stop between any two writes, and any
   answer of Belay's can be lost. EndpointAgent.ExchangeAsync and AdoptAsync;
   Belay's side is connect/endpoints.py (sync, _rotate).
   SecondTry = FALSE leaves out asking once more with the new key. *)
CONSTANTS Renewals, SecondTry
VARIABLES mine, next, diskMine, diskNext, belay, made, answer, wanted, revoked
vars == <<mine, next, diskMine, diskNext, belay, made, answer, wanted, revoked>>
\* 0: none. Keys are numbered as they are made.
Init == /\ mine = 1 /\ next = 0 /\ diskMine = 1 /\ diskNext = 0 /\ belay = 1 /\ made = 1 /\ answer = "none" /\ wanted = FALSE /\ revoked = FALSE

Want == /\ ~wanted /\ made <= Renewals /\ wanted' = TRUE /\ UNCHANGED <<mine, next, diskMine, diskNext, belay, made, answer, revoked>>
\* One exchange: what is known by `mine`, with the new key beside it if there is one. The answer may never come.
Sync == /\ ~revoked /\ answer = "none"
        /\ IF mine = belay
           THEN /\ belay' = (IF next # 0 THEN next ELSE belay) /\ wanted' = (IF next # 0 THEN FALSE ELSE wanted)
                /\ answer' \in {"lost", IF next # 0 THEN "adopt" ELSE IF wanted THEN "make" ELSE "done"}
           ELSE /\ UNCHANGED <<belay, wanted>>
                /\ answer' \in {"lost", IF SecondTry /\ next # 0 /\ next = belay THEN "adopt" ELSE "unknown"}
        /\ UNCHANGED <<mine, next, diskMine, diskNext, made, revoked>>
Make == /\ answer = "make" /\ made' = made + 1 /\ diskNext' = made + 1 /\ answer' = "made"
        /\ UNCHANGED <<mine, next, diskMine, belay, wanted, revoked>>
Made == /\ answer = "made" /\ next' = diskNext /\ answer' = "none" /\ UNCHANGED <<mine, diskMine, diskNext, belay, made, wanted, revoked>>
Adopt == /\ answer = "adopt" /\ diskMine' = next /\ answer' = "written" /\ UNCHANGED <<mine, next, diskNext, belay, made, wanted, revoked>>
Adopted == /\ answer = "written" /\ diskNext' = 0 /\ mine' = next /\ next' = 0 /\ answer' = "none"
           /\ UNCHANGED <<diskMine, belay, made, wanted, revoked>>
Heard == /\ answer \in {"done", "lost"} /\ answer' = "none" /\ UNCHANGED <<mine, next, diskMine, diskNext, belay, made, wanted, revoked>>
Unknown == /\ answer = "unknown" /\ revoked' = TRUE /\ answer' = "none" /\ UNCHANGED <<mine, next, diskMine, diskNext, belay, made, wanted>>
Crash == /\ ~revoked /\ mine' = diskMine /\ next' = diskNext /\ answer' = "none" /\ UNCHANGED <<diskMine, diskNext, belay, made, wanted, revoked>>
Next == Want \/ Sync \/ Make \/ Made \/ Adopt \/ Adopted \/ Heard \/ Unknown \/ Crash
Spec == Init /\ [][Next]_vars

NeverLockedOut == ~revoked
BelayKnowsOneOfThem == belay \in {diskMine, diskNext}
=============================================================================
