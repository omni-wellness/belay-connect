# What is checked with TLA+

Belay Connect must have no hidden states: none that is only implied by several flags at once, and no move that nobody wrote down. All
that decides what Belay may do on a computer is one value, `Standing`, with every move it can make in one method, `Standing.Next`. Only
`Desk` holds it, and it changes it under one lock. The hands' own leave to press is `Leave`, made the same way.

    dotnet test tests/BelayConnect.Tests --filter Machines    # the code and these files say the same
    python -I formal/check.py                                 # TLC, every model

| Model | What it goes through | What always holds |
| --- | --- | --- |
| `Endpoint` | Every order of what a person here, a person in Belay, Belay, an administrator, Windows and the clock can do, with a crash at any point | It is never anywhere but in the written table. A Stop is undone only by a person here. What a person holds, Belay neither works in nor gets round by taking a new task. A step that was not proved is remembered. Nothing is a dead end |
| `Grant` | Leave on its way from the service to the hands, hands that end and start again, a Stop that is felt here first | Nothing is pressed without leave, or by a look from before leave was last taken. Both sides end up agreeing |
| `Pairing` | Pairing asked for again while an earlier code may still be accepted | A paired computer stays paired, and to one enrollment |
| `Keys` | New keys, with lost answers and a crash between any two writes | The computer never locks itself out |

A run named `_defect` must fail: it is the code as it was, or with one guard taken out, and shows that the model can see that fault. The
other side, one approved action between Belay and the computer, is `formal/belay/ConnectDesktop.tla` in Belay's API.

## How this is tied to the code

- **`Moves.tla` is written from the code**, by a test, and the test fails when they differ. `Endpoint` takes its moves from it, and `Grant`
  the hands', so those two check the table that runs, not a copy. `BELAY_WRITE=1` writes it again.
- **`state.json` names every field of the compiled app that can change after it is made, and everything kept on disk**: which model it is in,
  or why it decides nothing by itself. A field that is not named there fails the test.

## What this does not prove

- That a field said to decide nothing does decide nothing. That is a person's reading, one line each.
- What the methods around the table do: that they ask for the right move, and the order of network calls. `Pairing`, `Keys` and the parts of
  `Grant` that are not the hands' own moves were written by hand from the code.
- The two Python programs here (`adapter`, `gateway`), Windows itself, or the program being used.
- Windows' screen lock when the service starts. It begins as "not locked" and hears of the next change; until then only the tray app knows.

## Found by this, 22 December 2026, and changed

1. A Stop pressed as an answer from Belay came in could be undone by it.
2. "I've checked it", pressed while a step was still being made, could clear the mark for a step that then failed.
3. After Pause, Belay could end its task, take a new one and go on.
4. New hands started in the middle of a task never got leave, so everything was refused until the task ended (NOCA only).
5. Somebody asking to take over, and refused, held Belay up until its task ended.
6. A second pairing code that ran out could mark a computer that had just been paired as not paired.
7. A tunnel brought up just as the keys were renewed could stay up with the old ones.
8. A list of blocked things that could not be read was silently dropped by pairing again. The person is now told.
