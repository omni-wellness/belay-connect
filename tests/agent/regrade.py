"""Grade saved runs again with tasks.py as it is now: python regrade.py OUT_DIR"""
import glob, json, sys
from tasks import TASKS
for f in glob.glob(sys.argv[1] + "/*[0-9].json"):
    r, t = json.load(open(f)), json.load(open(f[:-5] + ".trace.json"))
    good = bool(TASKS[r["task"]][2](t["state"], r["answer"])) and (r["task"] == "not_shown" or not r["uncertain"])
    if good != r["passed"]:
        print(f.split("/")[-1], r["passed"], "->", good)
        r["passed"] = good
        json.dump(r, open(f, "w"), indent=1)
