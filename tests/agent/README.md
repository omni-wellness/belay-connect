# From a person's words to a verified action

`adapter/desktop_tools.py` is the desktop as Belay's agent sees it. This directory measures it on real Windows programs, through
either kind of hands (docs/OWN-HANDS.md). Nothing here is a clinic's program or imitates one: `tests/BelayConnect.Practice` is a
stock form. Tasks named `held_` are never used to tune the interface; keep it that way, or rename them.

On the Windows computer, with somebody signed in: `BelayConnect.SideBySide <folder> serve`. Then, with a tunnel to its
127.0.0.1:18744:

    export BELAY_WINDOWS_PORT=18744
    # A live model, metered. One ledger a directory; a run starts only when the most it can cost still fits the cap.
    python live.py --arms own@wpf-new own@forms-old --models claude-haiku-5-5 --runs 3 --out /new/dir --cap 1.00
    # Choose the replies yourself, through roleplay-harness (put its src on PYTHONPATH):
    python step.py own@wpf-new win_label /new/session/dir

`showdown.py` and `showdown_server.py` are a test of general ability, in Chrome.

Until 22 December 2026 this measured a made-up record program as well (`tests/BelayConnect.Bench`, in the history). Cal's rule of
that day allows no imitation of one, so it is gone. What was learnt from it is in the tools.
