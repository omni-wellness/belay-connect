# Two kinds of hands

The executor makes every safety check and reads every result itself. What presses and types is behind one interface
(`IHands`), and there are two:

| | NOCA | Belay Connect's own (default) |
| --- | --- | --- |
| What it is | NVIDIA's controller, our fork, a packaged Python program | This program once more, as a small helper (`--hands`) |
| Reached by | HTTPS on the tunnel address, two credentials | Its own input and output. No port |
| Before it acts | Reads the window again | Reads the window again and keeps hold of the control; asks that control, and the places that say whose chart it is, once more just before it is used |
| A question open in front | Not noticed by it; our reader refuses | Noticed by both |
| Leaves the last field first, as a person does | No | Yes. Many programs take in what was typed only then |
| A press that opens a question | Older programs answer nobody until it is closed | An ordinary click left with the button, so nothing waits |
| Somebody at the computer | Seen by the app before and after | Also just before it acts; its own input is told apart |
| Pause while it acts | The action goes on | The helper is ended. If it had been told to act, the step is uncertain |

Our own became the default on 22 December 2026. An administrator of the computer can still choose NOCA, which stays in the
installer for that. It is read when the app starts its hands:

    reg add "HKLM\SOFTWARE\Belay Connect" /v Hands /t REG_SZ /d noca

Removing the value goes back to our own. Within a step neither ever stands in for the other: that could do it twice.

Holding on to a control, asking it again before use, and keeping it all in a process that can be ended follow
[Opensky](https://github.com/saadkamal/opensky) (MIT). No code of it is used.

## Side by side, 22 December 2026

One Windows 11 laptop, busy with other work. A made-up program in four builds: Windows Forms and WPF, each on .NET Framework 4.8
and .NET 10. The program wrote down what it was really made to do. Three rounds, turn about, 192 tries each.

| | NOCA | Own |
| --- | --- | --- |
| Steps as Belay sends them | 113 of 156 | 150 of 156 |
| The program changed between looking and acting, forced | 6 of 36 | 36 of 36 |
| Said to be verified, and wrong | 4 | 0 |
| One verified step, median (slowest tenth from) | 424 ms (522) | 287 ms (381) |

NOCA's four: an invalid weight saved three times, and a typed note lost once. Own's six are sliders in Windows Forms, which offer no
way to be set; they are refused and nothing is changed. **An independent reading of the code then found ten faults in the own
hands, all since changed. That table is from before those changes and has not been run again.** After them, 96 agent runs
(Haiku 5.5, about $0.0003 a task) used the four programs through it: 91 did what was asked, and all of the last 36, which were
of the three tasks that had failed before.

The made-up program is now a plain stock form with nobody's record in it. On it, the final code did 62 of 64 tries right in one
round of four builds; the other two are the sliders.

## A program it was not made for

To see how general it is: Pokemon Showdown's own site in Chrome on the laptop, read and played by the same tools
(`tests/agent/showdown.py`). Both sides of a private battle were ours. Sonnet 5.5 played one and random legal moves the other.

- Two battles won, each in 19 turns. The second ran from start to finish untouched: 23 steps, 21 confirmed, median 0.5 s, and
  the other two refused with nothing pressed (a move named short, and one with no proof given). $0.14.
- Everything was read as text from what Chrome tells Windows. No picture was used.
- Its guards held there too: it would not type a user name, and "Cancel" asked for approval.
- Two buttons of one name with nothing around them to tell them apart cannot be used. Another page of the site had them apart.
- The model had to be told what shows that a move was taken.

In those battles the test runner said that Chrome was another program, because the app refused every browser. Since later that day an
administrator may allow one. Tried on the same laptop with Chrome under its own name and certificate: a field typed in and a button
pressed on a page, both confirmed, and the address bar refused because it was on the list of what is never pressed.

## Not known

- Any real clinical program. Programs that draw their own controls may offer less than these did.
- Input within some 50 ms of entering a control or choosing a tab counts as ours, a person's too.
- A question opened by something that is not one of Windows' own buttons still holds up an older program.
- What a newer program's list shows when closed: it says nothing, and reads as `< >`.
