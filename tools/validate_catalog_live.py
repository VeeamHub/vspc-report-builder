#!/usr/bin/env python3
"""Read-only check of every catalog metric against a live VSPC server (GET with limit=1)."""
import json
import os
import re
import subprocess
import sys
import urllib.parse
from collections import Counter
from concurrent.futures import ThreadPoolExecutor

BASE = os.environ["VSPC_URL"].rstrip("/") + "/api/v3"
CATALOG = sys.argv[1]


# Uses curl because some VSPC front ends reject Python's urllib HTTP/1.1 requests.
def curl(args):
    out = subprocess.run(["curl", "-s", "--max-time", "120", "-w", "\n%{http_code}", *args], capture_output=True, text=True)
    body, _, code = out.stdout.rpartition("\n")
    try:
        return int(code), json.loads(body) if body else None
    except ValueError:
        return int(code or 0), body[:200]


def token():
    code, body = curl(["-X", "POST", BASE + "/token",
                       "--data-urlencode", "grant_type=password",
                       "--data-urlencode", "username=" + os.environ["VSPC_USER"],
                       "--data-urlencode", "password=" + os.environ["VSPC_PASS"]])
    if code != 200:
        sys.exit(f"Authentication failed: HTTP {code}")
    return body["access_token"]


TOKEN = token()


def get(path, paged):
    url = BASE + path + (("&" if "?" in path else "?") + "limit=1" if paged else "")
    code, body = curl(["-H", "Authorization: Bearer " + TOKEN, "-H", "Accept: application/json", url])
    if code != 200:
        try:
            return code, body["errors"][0]["message"]
        except Exception:
            return code, body
    return code, body


def read_field(item, field):
    for part in field.split("."):
        item = item.get(part) if isinstance(item, dict) else None
    return None if item is None or isinstance(item, (dict, list)) else str(item)


catalog = json.load(open(CATALOG))
metrics = {m["id"]: m for s in catalog["sections"] for m in s["children"]}
cache = {}


def fetch(metric, binding):
    path = re.sub(r"\{(\w+)\}", lambda m: urllib.parse.quote(binding[m.group(1)], safe=""), metric["path"])
    if path not in cache:
        cache[path] = get(path, metric.get("paged", True))
    return path, cache[path]


def first_binding(metric):
    """Resolve one set of path parameters through the source chain, or return (None, reason)."""
    src = metric.get("source")
    if not src:
        return {}, None
    parent = metrics[src["metricId"]]
    binding, reason = first_binding(parent)
    if binding is None:
        return None, reason
    path, (code, body) = fetch(parent, binding)
    if code != 200:
        return None, f"source {parent['id']} -> {code}"
    data = body.get("data")
    items = data if isinstance(data, list) else [data] if data else []
    for item in items:
        value = read_field(item, src["field"])
        if value:
            return {**binding, src["parameter"]: value}, None
    return None, f"source {parent['id']} returned no items" if not items else f"source {parent['id']} items lack '{src['field']}'"


def check(metric):
    binding, reason = first_binding(metric)
    if binding is None:
        return metric["id"], metric["path"], "SKIPPED", reason
    path, (code, body) = fetch(metric, binding)
    return metric["id"], metric["path"], code, None if code == 200 else body


# Resolve sources sequentially first so the cache is shared, then check leaves in parallel.
results = []
with ThreadPoolExecutor(max_workers=6) as pool:
    independent = [m for m in metrics.values() if not m.get("source")]
    results += list(pool.map(check, independent))
for m in metrics.values():
    if m.get("source"):
        results.append(check(m))

summary = Counter("OK" if r[2] == 200 else ("SKIPPED" if r[2] == "SKIPPED" else f"HTTP {r[2]}") for r in results)
print("Summary:", dict(summary))
for metric_id, path, code, detail in sorted(results, key=lambda r: (str(r[2]), r[1])):
    if code != 200:
        print(f"{code}\t{metric_id}\t{path}\t{str(detail)[:160]}")
