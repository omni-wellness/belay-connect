"""The desktop, as Belay's agent sees it: read the screen, and do named steps on it. Standard library only.

Belay runs the same file (``deploy/hermes/sandbox_desktop.py``); here it is measured against scripted and
live tasks (``tests/agent``). ``send`` takes one ``DesktopCommand`` as JSON, signs and delivers
it, and returns the endpoint's ``CommandResult``. Everything the agent should not have to know, or should not be able to get
wrong, is filled in here:

- the lease, taken on first use and released by ``close``;
- the patient. The identifiers come from Belay's own record of the request, never from the agent and so never from the
  screen it is meant to be checked against; every read and every step carries them;
- a control's role and group, from what the endpoint last showed;
- the readback, where only one is right: a field holds what was put in it, a tab is the selected one. For a button it is
  what the clinic's policy says shows it worked (``proofs``), else what the agent said beforehand would.

Nothing here decides safety. The endpoint judges every command again.
"""

from __future__ import annotations

import re
from typing import Any, Callable, Mapping, Sequence

VERBS = ("press", "invoke", "select", "expand", "collapse", "set_text", "set_value")
LISTS = ("list", "tree", "table", "grid")
ROWS = ("listitem", "dataitem", "row", "treeitem", "list_item", "cell", "tree_item")
STATE_AFTER = {"select": "selected", "expand": "expanded", "collapse": "collapsed"}
#: Told in words that say what to do next. Codes not here are shown as they are.
SAY = {
    "patient_mismatch": "The chart open on the screen is not this patient's, so nothing was read or changed. Ask the person to open "
    "{patient}'s chart. Do not try again until they have.",
    "approval_required": "This step needs the person's approval of exactly this action, so it was not done. Tell them what is "
    "waiting for approval.",
    "person_only": "This step is the person's own, because it signs or prescribes or because of the mode they chose, so it was not done. "
    "Tell them which step it is. When they say it is done, read the screen again and go on.",
    "window_behind": "Something else on the screen is in front of the program and would not give way. Ask the person to bring it forward.",
    "person_in_control": "The person is doing a step themselves. Go on when they say they are done.",

    "sign_in_is_yours": "Signing in is the person's own: Belay never types a user name, password or code. Ask them to sign in.",
    "human_takeover": "The person is using the computer, so Belay stopped. They can press Let Belay continue in Belay Connect.",
    "paused_here": "The person paused Belay on the computer. They can press Let Belay continue in Belay Connect.",
    "session_locked": "The computer is locked. Ask the person to unlock it.",
    "endpoint_off": "Belay Connect is turned off on that computer.",
    "check_needed": "An earlier step could not be confirmed. Belay does nothing more there until the person has looked at the screen and "
    "pressed I've checked it in Belay Connect.",
    "declined_here": "The person at the computer said no to this task.",
    "already_so": "The screen already shows that, so the step was not done. If the step is still needed, say something else that will show it worked.",
    "control_disabled": "That control is greyed out.",
    "question_open": "The program is asking something in front of that, so nothing behind it can be used. Read the screen and deal "
    "with what it asks first, or tell the person.",
    "control_changed": "The screen changed just before the step, so it was not done. Read it again and decide again.",
    "window_changed": "Another window or chart came up just before the step, so it was not done. Read the screen again.",
    "program_busy": "The program is not answering, so the step was not done. Try once more, then tell the person.",
    "value_out_of_range": "That control does not go that far, so nothing was changed.",
    "control_denied": "The clinic does not allow that control to be used.",
    "window_too_large": "The window shows too much to be checked safely. Ask the person to close or narrow part of it.",
    "waiting_for_approval": "The person has not answered yet. Ask again once they have.",
    "approval_denied": "The person turned this step down. It was not done, and it is not to be asked for again.",
    "approval_expired": "The time to approve this ran out, so it was not done.",
    "approval_used": "This exact step was already approved and sent once. Look at the screen; do not send it again.",
    "computer_locked_or_stopped": "The computer is locked, or Belay was stopped there. Ask the person.",
    "computer_unreachable": "That computer cannot be reached now.",
    "patient_needed": "This program shows patient records, and no patient is chosen for this request.",
    "patient_identifiers_too_few": "Belay's record of this patient lacks something the clinic checks a chart by, so nothing was done. Ask the person to complete it.",
    "patient_checks_invalid": "The clinic's settings for checking a chart in this program need to be saved again by an administrator. Nothing was done.",
    "app_not_allowed": "The clinic does not allow that program.",
    "blocked": "The clinic or the person at that computer has blocked this from Belay, so it was not read or used. Do not look for another way to it.",
}


def _tool(name, description, properties, required):
    return {"name": name, "description": description, "parameters": {"type": "object", "properties": properties, "required": required}}


class DesktopTools:
    instructions = (
        "You are Belay. You carry out a staff member's request in a program on their Windows computer. "
        "Work only from what the tools show. When you are done, or cannot go on, answer the person in one or two sentences "
        "saying what was and was not done."
    )

    def __init__(
        self, send: Callable[[dict[str, Any]], Mapping[str, Any]], *, run_ref: str, purpose: str, patient: Mapping[str, Any] | None,
        programs: Mapping[str, str], proofs: Mapping[tuple[str, str], Mapping[str, Any]] | None = None, seconds: int = 600,
    ):
        self._send, self._run_ref, self._purpose, self._patient = send, run_ref, purpose[:120], patient
        self._programs, self._proofs, self._seconds = programs, proofs or {}, seconds
        self._leased, self._window, self._nodes, self._typed = False, None, [], []
        choice = {"program": {"enum": list(programs), "description": "Which program."}} if len(programs) > 1 else {}
        named = ", ".join(programs.values())
        self.tools = [
            _tool("desktop_read", f"Read what {named} shows on the person's computer. Give `find` to get only the rows and controls "
                  "with those words; leave it out to see the whole window. What is under another tab is not shown until you press that tab. "
                  "[ ] can be typed in, < > can be pressed or chosen, and = < > is a list: give the choice as `text`.", {
                      "find": {"type": "string", "description": "One or two words as the program would show them."},
                      "window": {"type": "string", "description": "Only when told there are several."}, **choice}, []),
            _tool("desktop_do", "Do steps in order, each checked on the screen before the next. Put every step you can already see into one "
                  "call. It stops at the first step that is not done, and answers with what is new on the screen, so there is no need to read again. "
                  "Signing in, signing and prescribing are always the person's own: say so instead of trying.", {
                      "steps": {"type": "array", "minItems": 1, "items": {"type": "object", "properties": {
                          "control": {"type": "string", "description": "The control's name as shown."},
                          "in": {"type": "string", "description": "The group it is in, when the name is shown more than once."},
                          "text": {"type": "string", "description": "What to put in a field, replacing what is there, or the choice to make in a list that opens. Leave out to press the button or choose the tab."},
                          "shows": {"type": "object", "description": "Buttons only: the one thing on the screen that will prove it worked, compared "
                                    "letter for letter. If it does not appear, the work stops until a person has looked. When the button adds to a list "
                                    "whose rows are shown, give `row`. When a status is shown beside it, give `control` and what it `becomes`. Otherwise a "
                                    "field that the button empties: `control`, and `becomes` \"\". When it opens a form or a question, `asks`: true, "
                                    "and what it asks comes back. When it opens something else, `appears`: the exact name of something not on the screen yet.", "properties": {
                                        "row": {"type": "string", "description": "The whole new row, worded just as the rows there now, with what you typed."},
                                        "control": {"type": "string"}, "in": {"type": "string"},
                                        "becomes": {"type": "string", "description": "Its exact value afterwards."},
                                        "gone": {"type": "boolean"}, "asks": {"type": "boolean"}, "appears": {"type": "string"}}}},
                          "required": ["control"]}}, **choice}, ["steps"]),
        ]

    # ------------------------------------------------------------------------------------------------ the agent's calls

    def call(self, name: str, args: Mapping[str, Any]) -> str:
        app = args.get("program") or next(iter(self._programs))
        if name == "desktop_read":
            problem = self._look(app, args.get("window"), args.get("find"))
            if problem:
                return problem
            if not self._nodes:
                return "Nothing on the screen has those words. Read without `find`, or press the tab it would be under."
            return outline(self._nodes) + ("\n(more is shown there; use find)" if self._cut else "")
        if name == "desktop_do":
            return self._do(app, args.get("steps") or [])
        return f"There is no tool {name}."

    def close(self) -> None:
        if self._leased:
            self._send({"kind": "lease.release"})
            self._leased = False

    # ------------------------------------------------------------------------------------------------ reading

    def _look(self, app: str, window: str | None = None, find: str | None = None) -> str | None:
        if not self._leased:
            got = self._send({"kind": "lease.acquire", "lease": {
                "purpose": self._purpose, "run_ref": self._run_ref, "scopes": ["desktop.observe", "desktop.act"],
                "ttl_seconds": self._seconds, **({"patient_ref": self._patient["ref"]} if self._patient else {})}})
            if got["outcome"] != "ok":
                return self._said(got)
            self._leased = True
        if window or self._window is None or self._window[0] != app:
            got = self._send({"kind": "observe.windows"})
            if got["outcome"] != "ok":
                return self._said(got)
            mine = [w for w in got.get("windows") or [] if w["app_id"] == app]
            if window:
                mine = [w for w in mine if w["window_id"] == window]
            if not mine:
                return f"{self._programs[app]} is not open on that computer. Ask the person to open it."
            if len(mine) > 1:
                return "Several windows are open. Say which with `window`:\n" + "\n".join(f"{w['window_id']}: {w['title']}" for w in mine)
            self._window = (app, mine[0]["window_id"])
        observe = {"app_id": app, "window_id": self._window[1], "max_nodes": 500, **self._checked()}
        if find:
            observe["find"] = find
        got = self._send({"kind": "observe.window", "observe": observe})
        if got["outcome"] != "ok":
            if got["code"] == "window_gone":
                self._window = None
            return self._said(got)
        self._nodes, self._cut, self._whole = list(got.get("nodes") or []), bool(got.get("truncated")), not find
        return None

    def _checked(self) -> dict[str, Any]:
        if not self._patient:
            return {}
        return {"patient": {"patient_ref": self._patient["ref"], "identifiers": [
            {"kind": kind, "expected": value} for kind, value in self._patient["identifiers"].items()]}}

    # ------------------------------------------------------------------------------------------------ doing

    def _do(self, app: str, steps: Sequence[Mapping[str, Any]]) -> str:
        if self._window is None or self._window[0] != app:
            if problem := self._look(app):
                return problem
        done, fresh = [], []
        typed = self._typed
        for number, step in enumerate(steps, 1):
            act = self._act(app, step, typed)
            if isinstance(act, str) and not self._whole:
                # Named from a narrowed or older view: look at the whole window once before saying it is not there.
                if problem := self._look(app):
                    return self._report(done, fresh, number, len(steps), problem)
                act = self._act(app, step, typed)
            if isinstance(act, str):
                return self._report(done, fresh, number, len(steps), act)
            got = self._send({"kind": "act", "act": act})
            if "text" in step and act["action"] == "expand" and (got["outcome"] == "verified" or got["code"] == "already_so"):
                # A list to choose from: it is open now, and what was asked for is one of its choices.
                self._nodes = [*self._nodes, *(got.get("nodes") or [])]
                choice = self._act(app, {"control": step["text"], "in": step["control"]}, typed)
                if isinstance(choice, str):
                    return self._report(done, got.get("nodes") or [], number, len(steps), choice)
                act, got = choice, self._send({"kind": "act", "act": choice})
            if got["code"] == "already_so" and act["action"] in ("set_text", "set_value", *STATE_AFTER):
                # Read just now, on this patient's chart: the field holds it or the tab is open. There is nothing to do.
                done.append(f"{step['control']} (already so)")
                continue
            if got["outcome"] != "verified":
                said = self._said(got)
                if got["code"] == "already_so":
                    said += self._beside(self._groups(act["control"]))
                if got["outcome"] == "uncertain":
                    return self._report(done, fresh, number, len(steps), said, sent=True)
                return self._report(done, fresh, number, len(steps), said)
            if step.get("text"):
                typed.append(step["text"])
            done.append(step["control"] + (f" = {step['text']}" if "text" in step else ""))
            fresh = got.get("nodes") or []
            # The rest of the last view is now a guess; what is new is certain.
            self._nodes, self._whole = [*self._nodes, *fresh], False
        return self._report(done, fresh, 0, len(steps), "")

    def _act(self, app: str, step: Mapping[str, Any], typed: Sequence[str]) -> dict[str, Any] | str:
        wanted = ("set_text", "set_value") if "text" in step else VERBS[:5]
        found = self._find(step.get("control", ""), step.get("in"), wanted)
        if "text" in step and not found:
            found = [(n, g) for n, g in self._find(step.get("control", ""), step.get("in"), ("expand",)) if n["role"] == "combobox"]
            wanted = ("expand",)
        if len(found) != 1:
            return self._which(step, found)
        node, groups = found[0]
        able = [verb for verb in wanted if verb in node["actions"]]
        # An open branch offers both; what is wanted is the one that changes it.
        verb = "collapse" if "collapse" in able and "expanded" in node["states"] else "select" if "select" in able else able[0]
        if node["role"] == "combobox" and verb == "press" and "expand" in able:
            verb = "expand"
        control = self._locator(node, groups, step.get("in"))
        if "text" in step and verb != "expand":
            readback = {"control": control, "expect": "value_equals", "value": step["text"]}
        elif verb in STATE_AFTER:
            readback = {"control": control, "expect": "has_state", "value": STATE_AFTER[verb]}
        elif node["role"] == "checkbox":
            readback = {"control": control, "expect": "has_state", "value": "unchecked" if "checked" in node["states"] else "checked"}
        elif proof := self._proofs.get((app, node["name"])):
            readback = dict(proof)
        else:
            # These belong in `shows`; beside it, they mean the same.
            shows = {**{key: step[key] for key in ("row", "asks", "appears", "becomes", "gone") if step.get(key)}, **(step.get("shows") or {})}
            readback = {"control": control, "expect": "asks"} if shows.get("asks") else self._shows(shows, node, groups, typed)
            if isinstance(readback, str):
                return readback
        return {"app_id": app, "window_id": self._window[1], "control": control, "action": verb, "readback": readback,
                **({"text": step["text"]} if "text" in step and verb != "expand" else {}), **self._checked()}

    def _shows(
        self, shows: Mapping[str, Any], button: Mapping[str, Any], groups: Sequence[str], typed: Sequence[str]
    ) -> dict[str, Any] | str:
        if shows.get("appears"):
            return {"control": {"role": "any", "name": str(shows["appears"]).strip()}, "expect": "exists"}
        listed = next((n for n, _ in walk(self._nodes) if n["role"] in LISTS and n.get("name")
                       and n["name"].strip().casefold() == str(shows.get("control", "")).strip().casefold()), None)
        if listed and shows.get("becomes") and not shows.get("row"):
            # What a list becomes is what is added to it.
            shows = {**shows, "row": shows["becomes"]}
        if shows.get("row"):
            text = shows["row"].strip().removeprefix("- ")
            for value in typed:
                # The program shows what was typed, letter for letter; only the agent's retelling of it may differ.
                text = re.sub(re.escape(value), lambda _, value=value: value, text, flags=re.IGNORECASE)
            shown = list(enumerate(walk(self._nodes)))
            rows = [(i, n, g) for i, (n, g) in shown if n["role"] in ROWS and n.get("name")]
            lists = [n["name"] for _, (n, _) in shown if n["role"] in LISTS and n.get("name")]
            asked = [str(shows.get(k, "")).strip().casefold() for k in ("in", "control")]
            empty = next((name for name in lists if name.strip().casefold() in asked), lists[0] if len(lists) == 1 and not rows else None)
            if empty and not any(g and g[-1] == empty for _, _, g in rows):
                return {"control": {"role": "list_item", "name": text, "within": empty}, "expect": "exists"}
            if not rows:
                return "`shows`: no list is on the screen now, so its rows cannot be worded." + self._beside(groups)
            # The list it names, by either word; else the one nearest to the button, as it was last shown.
            named = [str(shows[key]).strip().casefold() for key in ("in", "control") if shows.get(key)]
            rows = next((mine for name in named if (mine := [x for x in rows if any(g.casefold() == name for g in x[2])])), rows)
            at = max((i for i, (n, _) in shown if (n["role"], n.get("name")) == (button["role"], button["name"])), default=len(shown))
            _, node, path = min(rows, key=lambda row: abs(row[0] - at))
            return {"control": {"role": node["role"], "name": text, **({"within": path[-1]} if path else {})}, "expect": "exists"}
        if not shows.get("control"):
            return "Say in `shows` what will be on the screen once it has worked." + self._beside(groups)
        now = next((n["name"] for n, _ in walk(self._nodes) if n.get("value") and n["value"] == shows["control"] != n.get("name")), None)
        if now:
            return f"{shows['control']!r} is what {now} shows now. In `shows`, name {now} and what it `becomes`."
        found = self._find(shows["control"], shows.get("in"), None)
        control = self._locator(*found[0], shows.get("in")) if len(found) == 1 else None
        if shows.get("gone"):
            return {"control": control, "expect": "absent"} if control else f"`shows`: {shows['control']} is not on the screen now."
        if "becomes" in shows:
            if control is None:
                return f"`shows`: {self._which(shows, found)}"
            if self._holds_others(found[0][0]):
                # A list or a section has no value of its own: waiting for one would leave a step that worked unconfirmed.
                return f"`shows`: {shows['control']} has no value to become anything. Give the new `row`, or a field." + self._beside(groups)
            return {"control": control, "expect": "value_equals", "value": shows["becomes"]}
        return "`shows`: say what " + shows["control"] + " `becomes`, or give the new `row`." + self._beside(groups)

    def _holds_others(self, node: Mapping[str, Any]) -> bool:
        after = next((self._nodes[i + 1 : i + 2] for i, n in enumerate(self._nodes) if n is node), [])
        return node.get("value") is None and not node["actions"] and bool(after) and after[0]["depth"] > node["depth"]

    def _beside(self, groups: Sequence[str]) -> str:
        """What the button's own group shows now: the likeliest places for it to say that it worked."""
        now = {n["name"]: n.get("value") or "" for n, g in walk(self._nodes)
               if g == tuple(groups) and n.get("name") and (n.get("value") if not n["actions"] else "set_text" in n["actions"])}
        rows = [n["name"] for n, _ in walk(self._nodes) if n["role"] in ROWS and n.get("name")]
        beside = f" The last row of the list reads {rows[-1]!r}." if rows else ""
        return beside + " Shown beside it now: " + "; ".join(f"{k}: {v or '(empty)'}" for k, v in list(now.items())[-6:]) + "." if now else beside

    def _find(self, name: str, group: str | None, verbs: Sequence[str] | None):

        def same(a, b):
            return (a or "").strip().casefold() == (b or "").strip().casefold()

        found = {}
        for node, groups in walk(self._nodes):
            if not same(node.get("name"), name) or (group and not any(same(g, group) for g in groups)):
                continue
            if verbs is not None and not set(verbs) & set(node["actions"]):
                continue
            # The last one is as it was shown last.
            found[(node["role"], node["name"], groups)] = (node, groups)
        return list(found.values())

    def _groups(self, control: Mapping[str, Any]) -> tuple[str, ...]:
        return next((g for n, g in walk(self._nodes) if n["role"] == control["role"] and n["name"] == control["name"]
                     and control.get("within") in g), ())

    def _locator(self, node, groups, asked):
        within = next((g for g in groups if asked and g.strip().casefold() == asked.strip().casefold()), groups[-1] if groups else None)
        return {"role": node["role"], "name": node["name"], **({"within": within} if within else {})}

    def _which(self, step, found) -> str:
        if found:
            return f"{step['control']} is shown more than once. Say which with `in`: " + ", ".join(g[-1] for _, g in found if g) + "."
        near = [f"{n['name']} (in {g[-1]})" if g else n["name"] for n, g in walk(self._nodes)
                if n["actions"] and n.get("name") and any(w in n["name"].casefold() for w in re.findall(r"\w{3,}", step.get("control", "").casefold()))]
        if any(n.get("withheld") and (n.get("name") or "").strip().casefold() == step.get("control", "").strip().casefold() for n, _ in walk(self._nodes)):
            return SAY["sign_in_is_yours"]
        return f"No control called {step.get('control')!r} can do that here." + (f" Closest: {', '.join(near[:6])}." if near else "")

    # ------------------------------------------------------------------------------------------------ telling

    def _said(self, got: Mapping[str, Any]) -> str:
        where = got["code"].partition(". ")[2]
        if got["outcome"] == "uncertain":
            return (
                "It was sent, but the screen did not show that it worked. Do not repeat it. Belay does nothing more on that "
                "computer until the person has looked. Tell them what to check, and that it is not confirmed."
                + (f" {where}" if where else "")
            )
        # A code may come with where to go, after a full stop.
        code, _, where = got["code"].partition(". ")
        text = SAY.get(code, code.replace("_", " ") + ".").format(patient=(self._patient or {}).get("name", "the patient"))
        text += f" {where}" if where else ""
        if got.get("nodes"):
            text += " Shown there:\n" + outline(got["nodes"])
        return text

    def _report(self, done, fresh, number, total, problem, sent=False) -> str:
        lines = [f"Done and confirmed on the screen: {'; '.join(done)}."] if done else []
        if problem:
            lines.append(f"Step {number} {'NOT CONFIRMED' if sent else 'not done'}: {problem}")
            if number < total:
                lines.append(f"Not tried: step {total}." if number + 1 == total else f"Not tried: steps {number + 1} to {total}.")
        if fresh:
            lines.append("New on the screen:\n" + outline(fresh))
        return "\n".join(lines) or "Give at least one step."


def walk(nodes):
    """Each node with the names of the groups it is in, outermost first."""
    path: list[tuple[int, str]] = []
    for node in nodes:
        while path and path[-1][0] >= node["depth"]:
            path.pop()
        yield node, tuple(name for _, name in path if name)
        path.append((node["depth"], (node.get("name") or "").strip()))


def outline(nodes) -> str:
    """The view as an indented outline: rows on one line, buttons side by side, roles only where they matter."""
    lines: list[str] = []
    kinds: list[str] = []
    row_depth = None
    nodes = list(nodes)
    for at, node in enumerate(nodes):
        depth, name, value = node["depth"], (node.get("name") or "").strip(), node.get("value")
        acts, marks = set(node["actions"]) - {"focus"}, [s for s in node["states"] if s not in ("collapsed", "read_only")]
        if node["role"] == "checkbox":
            marks = ["ticked" if "checked" in marks else "not ticked", *(m for m in marks if m != "checked")]
        if row_depth is not None and depth > row_depth and not acts:
            cell = name if not value or value == name else f"{name}: {value}" if name else value
            lines[-1] += (" | " if lines[-1].strip() != "-" else " ") + cell
            continue
        row_depth = None
        pad = "  " * depth
        note = f" ({', '.join(marks)})" if marks else ""
        if node.get("withheld"):
            text, kind = f"{name}: {'withheld' if acts else 'private, only the person can use it'}", "field"
        elif node["role"] in ROWS:
            text, kind, row_depth = f"- {name}".rstrip() + note, "row", depth
        elif node["role"] == "combobox" and "expand" in acts and "set_text" not in acts:
            text, kind = f"{name} = <{value or ' '}>{note}", "field"
        elif acts & {"set_text", "set_value"}:
            text, kind = f"{name} = [{value or ''}]{note}", "field"
        elif acts:
            text, kind = f"<{name}>{f' = {value}' if value and value != name else ''}{note}", f"button{depth}"
        elif value and value != name:
            text, kind = f"{name}: {value}{note}", "field"
        else:
            bare = node["role"] in LISTS and (at + 1 == len(nodes) or nodes[at + 1]["depth"] <= depth)
            text, kind = f"{name}{' (empty)' if bare else ''}{note}", "text"
        if kind.startswith("button") and kinds and kinds[-1] == kind:
            lines[-1] += f" {text}"
        else:
            lines.append(pad + text)
            kinds.append(kind)
    return "\n".join(lines)
