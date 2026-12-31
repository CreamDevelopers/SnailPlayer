#!/usr/bin/env python3
"""Gives the exported pictures of a test run the names they have in the tests."""
import json, pathlib, shutil, sys
raw, out = map(pathlib.Path, sys.argv[1:3])
m = raw / "manifest.json"
for test in json.loads(m.read_text()) if m.exists() else []:
    for a in test.get("attachments", []):
        name = a.get("suggestedHumanReadableName", a["exportedFileName"])
        src = raw / a["exportedFileName"]
        if src.suffix in (".png", ".jpg", ".jpeg", ".heic"):
            shutil.copy(src, out / (name.split("_")[0].removesuffix(src.suffix) + src.suffix))
