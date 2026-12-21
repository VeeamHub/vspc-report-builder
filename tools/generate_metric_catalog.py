#!/usr/bin/env python3
"""Generates src/Service/Metrics/metric-catalog.json from a VSPC REST API OpenAPI 3.0 specification.

Endpoints with path parameters (e.g. /organizations/companies/{companyUid}/sites) are included when another
endpoint can supply the parameter value: the metric gets a "source" that is called first, and the endpoint is
then called once per item returned by the source.

Usage: python3 tools/generate_metric_catalog.py <specification.json> [output.json]
"""
import json
import re
import sys
from pathlib import Path

EXCLUDED_TAGS = {"Authentication"}  # GETs here generate keys/secrets rather than return data.
EXCLUDED_PATHS = [re.compile(r"/oauth2/signin/")]  # Steps of interactive sign-in flows, not data.
# Endpoints about secrets are left out, so reports can't copy credential, API key or password details to disk or email.
# Matched case-insensitively against each endpoint's path, operationId and summary.
EXCLUDED_TERMS = ("credential", "key", "password")
ID_FIELDS = ("instanceUid", "uid", "id")
PARAM_PATTERN = re.compile(r"\{(\w+)\}")
# Only specific identifier names are matched by property name across unrelated endpoints.
FALLBACK_PARAMETER = re.compile(r"^[a-z]\w*[a-z0-9](Uid|Id)$")


def first_sentence(text, limit=200):
    if not text:
        return None
    text = re.sub(r"\s+", " ", re.sub(r"<[^>]+>", "", text)).strip()
    sentence = re.split(r"(?<=\.)\s", text, maxsplit=1)[0]
    return sentence if len(sentence) <= limit else sentence[: limit - 1].rstrip() + "…"


class Spec:
    def __init__(self, spec):
        self.spec = spec
        self.components = spec.get("components", {})

    def ref(self, node, kind):
        while isinstance(node, dict) and "$ref" in node:
            node = self.components[kind][node["$ref"].split("/")[-1]]
        return node

    def properties(self, schema, depth=0):
        """Top-level property names of a schema, following $ref and allOf."""
        schema = self.ref(schema, "schemas") or {}
        props = dict(schema.get("properties", {}))
        if depth < 5:
            for part in schema.get("allOf", []):
                props.update(self.properties(part, depth + 1))
        return props

    def item_fields(self, op):
        """Property names of the items in the response 'data' (array items or a single object)."""
        schema = op.get("responses", {}).get("200", {}).get("content", {}).get("application/json", {}).get("schema")
        data = self.properties(schema).get("data") if schema else None
        if not data:
            return set()
        data = self.ref(data, "schemas")
        if data.get("type") == "array":
            return set(self.properties(data.get("items", {})))
        return set(self.properties(data))


def choose_field(fields, parameter, allow_id_fallback):
    if parameter in fields:
        return parameter
    if allow_id_fallback:
        if parameter.endswith("Name") and "name" in fields:
            return "name"
        return next((f for f in ID_FIELDS if f in fields), None)
    return None


def stem(parameter):
    return re.sub(r"(Uid|Id|Name)$", "", parameter).lower()


def main():
    spec_path = Path(sys.argv[1])
    out_path = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parent.parent / "src/Service/Metrics/metric-catalog.json"
    spec = Spec(json.loads(spec_path.read_text(encoding="utf-8")))

    tag_order = [t["name"] for t in spec.spec.get("tags", [])]
    tag_descriptions = {t["name"]: first_sentence(t.get("description")) for t in spec.spec.get("tags", [])}
    skipped = []
    candidates = []

    for path, operations in spec.spec["paths"].items():
        op = operations.get("get")
        if not op:
            continue
        tag = (op.get("tags") or ["Misc"])[0]
        params = [spec.ref(p, "parameters") for p in operations.get("parameters", []) + op.get("parameters", [])]
        required_query = [p["name"] for p in params if p.get("in") == "query" and p.get("required")]
        content = op.get("responses", {}).get("200", {}).get("content", {})

        reason = None
        if tag in EXCLUDED_TAGS:
            reason = f"tag '{tag}' excluded"
        elif any(p.search(path) for p in EXCLUDED_PATHS):
            reason = "interactive flow step"
        elif term := next((t for t in EXCLUDED_TERMS if t in f"{path} {op.get('operationId', '')} {op.get('summary', '')}".lower()), None):
            reason = f"mentions '{term}'"
        elif op.get("deprecated"):
            reason = "deprecated"
        elif required_query:
            reason = "requires query parameters: " + ", ".join(required_query)
        elif "application/json" not in content:
            reason = "non-JSON response"
        if reason:
            skipped.append(f"{path} ({reason})")
            continue

        query_names = {p["name"] for p in params if p.get("in") == "query"}
        candidates.append({
            "tag": tag,
            "path": path,
            "parameters": PARAM_PATTERN.findall(path),
            "fields": spec.item_fields(op),
            "entry": {
                "id": op.get("operationId") or path,
                "name": op.get("summary") or path,
                "description": first_sentence(op.get("description")),
                "path": path,
                "paged": "limit" in query_names and "offset" in query_names,
            },
        })

    # Resolve parameters level by level so every source is itself an included metric.
    included = {}
    for level in range(0, max((len(c["parameters"]) for c in candidates), default=0) + 1):
        for candidate in (c for c in candidates if len(c["parameters"]) == level):
            if level == 0:
                included[candidate["path"]] = candidate
                continue

            parameter = candidate["parameters"][-1]
            parent_parameters = candidate["parameters"][:-1]
            source = field = None

            # Preferred source: the collection the parameter is taken from, e.g. /organizations/companies for {companyUid}.
            prefix = candidate["path"][: candidate["path"].index("{" + parameter + "}")].rstrip("/")
            prefix_source = included.get(prefix)
            if prefix_source and prefix_source["parameters"] == parent_parameters:
                field = choose_field(prefix_source["fields"], parameter, allow_id_fallback=True)
                source = prefix_source if field else None

            # Fallback: any included endpoint with the same parent parameters whose items expose the parameter by name.
            if not source and FALLBACK_PARAMETER.match(parameter):
                matches = [
                    c for c in included.values()
                    if c["parameters"] == parent_parameters and parameter in c["fields"] and c["path"] != candidate["path"]
                ]
                if matches:
                    def score(c):
                        last_segment = [s for s in c["path"].split("/") if s and "{" not in s][-1].lower()
                        return (0 if last_segment.startswith(stem(parameter)) else 1, len(c["path"]))
                    source = min(matches, key=score)
                    field = parameter

            if not source:
                skipped.append(f"{candidate['path']} (no endpoint provides '{parameter}')")
                continue

            candidate["entry"]["source"] = {"metricId": source["entry"]["id"], "parameter": parameter, "field": field}
            included[candidate["path"]] = candidate

    sections = {}
    for candidate in sorted(included.values(), key=lambda c: list(spec.spec["paths"]).index(c["path"])):
        sections.setdefault(candidate["tag"], []).append(candidate["entry"])

    ordered_tags = [t for t in tag_order if t in sections] + sorted(t for t in sections if t not in tag_order)
    catalog = {
        "version": spec.spec.get("info", {}).get("version"),
        "sections": [
            {
                "id": "tag." + re.sub(r"[^A-Za-z0-9]+", "", tag),
                "name": tag,
                "description": tag_descriptions.get(tag),
                "children": sections[tag],
            }
            for tag in ordered_tags
        ],
    }

    out_path.write_text(json.dumps(catalog, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    dependent = sum(1 for c in included.values() if c["parameters"])
    print(f"Wrote {len(included)} metrics ({dependent} with source endpoints) in {len(ordered_tags)} sections to {out_path}")
    for item in skipped:
        print(f"  skipped {item}")


if __name__ == "__main__":
    main()
