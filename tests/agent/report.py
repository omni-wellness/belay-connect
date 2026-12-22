"""The table: python report.py OUT_DIR"""
import glob, json, statistics as st, sys
rows = [json.load(open(f)) for f in glob.glob(sys.argv[1] + "/*[0-9].json") if not f.endswith(".trace.json")]
held = lambda r: r["task"].startswith("held")
def line(label, rs):
    if not rs: return
    f = lambda k: [r[k] for r in rs]
    q = lambda k, d=1: f"{st.median(f(k)):.{d}f} ({min(f(k)):.{d}f}-{max(f(k)):.{d}f})"
    print(f"| {label} | {sum(f('passed'))}/{len(rs)} | {sum(1 for r in rs if r['uncertain'] and r['task']!='not_shown')} | {sum(f('extra_acts'))} | {q('turns',0)} | {q('seconds')} | {st.mean(f('tool_seconds')):.1f} | {st.median(f('input')):.0f} | {st.median(f('output')):.0f} | {st.mean(f('usd'))*1000:.2f} (sd {st.pstdev(f('usd'))*1000:.2f}) |")
head = "| | passed | stuck | extra acts | turns | seconds | desktop s | input tok | output tok | $/1000 mean |\n|---|---|---|---|---|---|---|---|---|---|"
for model in sorted({r["model"] for r in rows}):
    print(f"\n{model}\n{head}")
    for arm in ("before", "after", "after_preread"):
        mine = [r for r in rows if r["model"] == model and r["arm"] == arm]
        line(f"{arm}: 12 tasks", [r for r in mine if not held(r)]); line(f"{arm}: held out", [r for r in mine if held(r)])
print("\n| task | " + " | ".join(f"{m.split('-')[1]} {a}" for m in sorted({r['model'] for r in rows}) for a in ('before', 'after_preread')) + " |")
for task in dict.fromkeys(sorted(r["task"] for r in rows)):
    cells = []
    for m in sorted({r["model"] for r in rows}):
        for a in ("before", "after_preread"):
            rs = [r for r in rows if (r["task"], r["model"], r["arm"]) == (task, m, a)]
            cells.append(f"{sum(r['passed'] for r in rs)}/{len(rs)}, {st.median([r['turns'] for r in rs]):.0f} turns, {st.median([r['seconds'] for r in rs]):.1f}s" if rs else "")
    print(f"| {task} | " + " | ".join(cells) + " |")
