#!/usr/bin/env python3
"""Prints the id of the newest simulator of a kind: iPhone or iPad."""
import json, subprocess, sys
kind = sys.argv[1]
d = json.loads(subprocess.check_output(["xcrun", "simctl", "list", "devices", "available", "-j"]))["devices"]
runtimes = sorted((r for r in d if "iOS" in r), key=lambda r: [int(x) for x in r.split("iOS-")[1].split("-")])
for r in reversed(runtimes):
    found = [x for x in d[r] if x["name"].startswith(kind)]
    best = sorted(found, key=lambda x: ("Pro" in x["name"], "Max" not in x["name"], "11" not in x["name"], x["name"]))
    if best:
        print(best[-1]["name"], r, file=sys.stderr)
        print(best[-1]["udid"])
        break
else:
    sys.exit("no " + kind)
