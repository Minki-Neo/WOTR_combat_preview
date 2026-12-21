"""Join the existing game inventory to version-controlled, scoped implementation evidence."""
import argparse
import collections
import csv
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def digest(path):
    h = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1048576), b""):
            h.update(block)
    return h.hexdigest()


def rows(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.DictReader(stream))


def key(row):
    return tuple(row[k] for k in ("type", "event", "handler"))


def family(event):
    name = event.split(".")[-1]
    if name in ("RuntimeComponentFactory", "FactLifecycle", "Action"):
        return name
    for group, terms in (("defense", ("CalculateAC", "Resistance", "Immunity")),
                         ("damage", ("Damage", "EnergyDrain")),
                         ("attack", ("Attack", "Weapon", "Critical")),
                         ("spell", ("Ability", "Spell", "SavingThrow"))):
        if any(word in name for word in terms):
            return group
    return "other-review"


def evidence_paths(rule):
    return [rule[field] for field in ("reader", "test", "spec")] + rule.get("dependencies", [])


def scope_review(scopes):
    statuses = {scope["status"] for scope in scopes}
    if statuses & {"supported", "partial"}:
        return "scoped-evidence"
    if "unsupported" in statuses:
        return "known-unsupported"
    if statuses == {"excluded"}:
        return "scoped-exclusion"
    return "needs-review"


def build(folder, game=None):
    files = [folder / name for name in ("blueprint-handlers.csv", "handler-evidence.csv", "audit-versions.json")]
    versions = json.loads(files[2].read_text(encoding="utf-8-sig"))
    if game:
        for name, field in (("Wrath_Data/Managed/Assembly-CSharp.dll", "gameSha256"), ("blueprints.zip", "blueprintSha256")):
            if digest(game / name) != versions[field].lower():
                raise ValueError("Game changed, refresh the local inventory before using " + field)
    inventory = rows(files[0])
    evidence = {key(row): row for row in rows(files[1])}
    if not inventory or set(evidence) - {key(row) for row in inventory}:
        raise ValueError("Missing inventory or stale asset links")
    registry = ROOT / "rules/coverage.json"
    data = json.loads(registry.read_text(encoding="utf-8"))
    if data["schema"] != 1:
        raise ValueError("Unsupported schema")
    rules = collections.defaultdict(list)
    seen = set()
    evidence_hashes = {}
    scope_statuses = collections.Counter()
    for rule in data["rules"]:
        for path in evidence_paths(rule):
            if not (ROOT / path).is_file():
                raise ValueError("Missing evidence " + path)
            if path not in evidence_hashes:
                evidence_hashes[path] = digest(ROOT / path)
        if rule["component"] not in (ROOT / rule["reader"]).read_text(encoding="utf-8"):
            raise ValueError("Reader no longer references " + rule["component"])
        if not rule["scope"] or not rule["deliveries"] or rule["status"] not in ("partial", "supported", "unsupported", "excluded"):
            raise ValueError("Invalid scope")
        if rule["status"] == "supported" and rule["evidence"] not in ("end-to-end", "observed-and-tested"):
            raise ValueError("Arithmetic alone cannot certify delivery coverage")
        role = rule.get("role", "actor")
        if role not in ("actor", "target", "global") or not rule["stage"]:
            raise ValueError("Invalid runtime role or stage")
        for delivery in rule["deliveries"]:
            identity = (rule["typeId"], key(rule), rule["stage"], role, delivery)
            if identity in seen:
                raise ValueError("Duplicate ownership " + repr(identity))
            seen.add(identity)
            scope_statuses[rule["status"]] += 1
        rules[rule["typeId"], key(rule)].append(rule)
    result = []
    matched = set()
    for row in inventory:
        k = (row["typeId"], key(row))
        applicable = rules.get(k, [])
        if applicable:
            matched.add(k)
        if any(r["component"] != row["type"].split(".")[-1] for r in applicable):
            raise ValueError("Changed component " + repr(k))
        old = evidence.get(key(row), {})
        referenced_evidence = {path: evidence_hashes[path]
                               for rule in applicable for path in evidence_paths(rule)}
        result.append(dict(**row, family=family(row["event"]), assets=old.get("blueprints", ""),
            roots=old.get("classOrArchetypeRoots", ""), historicalReference=old.get("dllTypeReference", ""),
            historicalFixture=old.get("repositoryFixtureScope", ""),
            review=scope_review(applicable),
            evidenceHashes=json.dumps(referenced_evidence, sort_keys=True),
            scopes=json.dumps(applicable, ensure_ascii=False)))
    if set(rules) - matched:
        raise ValueError("Registered handlers disappeared " + repr(set(rules) - matched))
    summary = dict(baseline=versions, verifiedGame=bool(game), rows=len(result),
        types=len({r["type"] for r in result}), typeIds=len({r["typeId"] for r in result}), assetLinked=sum(bool(r["assets"]) for r in result),
        byReview=dict(collections.Counter(r["review"] for r in result)),
        byFamily=dict(collections.Counter(r["family"] for r in result)), deliveryScopes=len(seen),
        deliveryScopesByStatus=dict(scope_statuses),
        hashes={p.name: digest(p) for p in files + [registry, Path(__file__)]})
    return result, summary


def changes(old, new, old_version, new_version):
    def index(items):
        return {(r["typeId"],) + key(r): r for r in items}
    before, after = index(old), index(new)
    changed_build = any(old_version.get(k) != new_version.get(k)
                        for k in ("gameSha256", "blueprintSha256"))
    for identity in sorted(before.keys() | after.keys()):
        if identity not in before:
            status = "added"
        elif identity not in after:
            status = "removed"
        elif changed_build:
            # A signature cannot prove that the body or a transitive dependency is unchanged.
            status = "recheck-game-dependencies"
        elif (before[identity].get("evidenceHashes") or "{}") != (after[identity].get("evidenceHashes") or "{}"):
            status = "implementation-evidence-changed"
        elif ({k: v for k, v in before[identity].items() if k != "evidenceHashes"} !=
              {k: v for k, v in after[identity].items() if k != "evidenceHashes"}):
            status = "evidence-changed"
        else:
            status = "unchanged"
        old_evidence = json.loads(before.get(identity, {}).get("evidenceHashes") or "{}")
        new_evidence = json.loads(after.get(identity, {}).get("evidenceHashes") or "{}")
        changed_paths = sorted(path for path in old_evidence.keys() | new_evidence.keys()
                               if old_evidence.get(path) != new_evidence.get(path))
        yield dict(zip(("typeId", "type", "event", "handler"), identity),
                   change=status, previous=before.get(identity, {}).get("scopes", ""),
                   current=after.get(identity, {}).get("scopes", ""),
                   changedEvidenceFiles=json.dumps(changed_paths, ensure_ascii=False))


def class_summary(folder, records):
    by_handler = {key(r): r for r in records}
    roots = {r["classOrArchetype"]: set() for r in rows(folder / "class-review.csv")}
    with (folder / "class-handler-paths.csv").open(encoding="utf-8-sig", newline="") as stream:
        for row in csv.DictReader(stream):
            roots.setdefault(row["classOrArchetype"], set()).add(key(row))
    for root, handlers in sorted(roots.items()):
        counts = collections.Counter(by_handler[h]["review"] for h in handlers)
        yield dict(root=root, linkedHandlers=len(handlers), scopedEvidence=counts["scoped-evidence"],
                   needsReview=counts["needs-review"], knownUnsupported=counts["known-unsupported"],
                   scopedExclusions=counts["scoped-exclusion"], completeSupportInferred=False)


def write_csv(path, items):
    items = list(items)
    if not items:
        raise ValueError("No records for " + str(path))
    with path.open("w", encoding="utf-8-sig", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=items[0].keys())
        writer.writeheader()
        writer.writerows(items)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("inventory", type=Path)
    parser.add_argument("--game", type=Path)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--previous", type=Path, help="Prior coverage directory, retained unchanged")
    args = parser.parse_args()
    records, summary = build(args.inventory, args.game)
    args.out.mkdir(parents=True, exist_ok=True)
    if args.previous:
        if args.previous.resolve() == args.out.resolve():
            raise ValueError("Use a separate output directory to retain previous evidence")
        prior = json.loads((args.previous / "coverage.json").read_text(encoding="utf-8"))
        delta = list(changes(rows(args.previous / "coverage.csv"), records, prior["baseline"], summary["baseline"]))
        write_csv(args.out / "changes.csv", delta)
        summary["changes"] = dict(collections.Counter(r["change"] for r in delta))
    if (args.inventory / "class-handler-paths.csv").exists():
        classes = list(class_summary(args.inventory, records))
        write_csv(args.out / "classes.csv", classes)
        summary["classOrArchetypeRoots"] = len(classes)
        for name in ("class-review.csv", "class-handler-paths.csv"):
            summary["hashes"][name] = digest(args.inventory / name)
    write_csv(args.out / "coverage.csv", records)
    (args.out / "coverage.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    print(summary["byReview"])
