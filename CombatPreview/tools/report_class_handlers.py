"""Join installed Blueprint type IDs to handler metadata and class acquisition paths."""
import argparse
import csv
import sqlite3
from collections import defaultdict, deque
from pathlib import Path


# Selection entries are possibilities. Archetypes report their additions separately.
EDGES = {"/m_Progression", "/LevelEntries[]/m_Features[]", "/AddFeatures[]/m_Features[]",
         "/m_AllFeatures[]", "/m_Spellbook", "/m_SpellList", "/SpellsByLevel[]/m_Spells[]",
         "/m_ReplaceSpellbook"}


def generate(database, handlers, out):
    db = sqlite3.connect(database.as_uri() + "?mode=ro", uri=True)
    roots = list(db.execute("select id,path from assets where kind in ('BlueprintCharacterClass','BlueprintArchetype') order by path"))
    by_type = defaultdict(set)
    with handlers.open(encoding="utf-8-sig") as source:
        for row in csv.DictReader(source):
            by_type[row["typeId"]].add((row["type"], row["event"], row["handler"]))
    edges = defaultdict(set)
    marks = ",".join("?" for _ in EDGES)
    for owner, child in db.execute(f"select asset,target from refs where field in ({marks})", tuple(EDGES)):
        edges[owner].add(child)
    for owner, child in db.execute("select asset,target from grants"):
        edges[owner].add(child)
    components_by_asset = defaultdict(set)
    component_owners = defaultdict(set)
    component_roots = defaultdict(set)
    for owner, kind in db.execute("select distinct asset,kind from components"):
        components_by_asset[owner].add(kind)
        component_owners[kind].add(owner)
    handlers_by_asset = defaultdict(set)
    with (out / "asset-rule-paths.csv").open("w", newline="", encoding="utf-8-sig") as stream:
        writer = csv.writer(stream)
        writer.writerow(["blueprintId", "blueprint", "field", "type", "event", "handler"])
        for owner, path, field, tid in db.execute("select t.asset,a.path,t.field,t.typeid from typed t join assets a on a.id=t.asset"):
            for handler in sorted(by_type.get(tid, ())):
                writer.writerow((owner, path, field, *handler))
                handlers_by_asset[owner].add(handler)
    with (out / "class-review.csv").open("w", newline="", encoding="utf-8-sig") as stream, (
        out / "class-handler-paths.csv").open("w", newline="", encoding="utf-8-sig") as detail:
        summary, paths = csv.writer(stream), csv.writer(detail)
        summary.writerow(["classOrArchetype", "reachableBlueprints", "withMatchedHandlers", "distinctHandlers"])
        paths.writerow(["classOrArchetype", "blueprintId", "acquisitionPathIds", "type", "event", "handler"])
        for root, label in roots:
            parent = {root: None}
            queue = deque([root])
            matched = 0
            distinct = set()
            while queue:
                node = queue.popleft()
                for kind in components_by_asset.get(node, ()):
                    component_roots[kind].add(label)
                entries = handlers_by_asset.get(node)
                if entries:
                    matched += 1
                    distinct.update(entries)
                    chain = [node]
                    while parent[chain[-1]] is not None:
                        chain.append(parent[chain[-1]])
                    for handler in sorted(entries):
                        paths.writerow((label, node, ">".join(reversed(chain)), *handler))
                for child in sorted(edges.get(node, ())):
                    if child not in parent:
                        parent[child] = node
                        queue.append(child)
            summary.writerow((label, len(parent), matched, len(distinct)))
    with (out / "blueprint-component-inventory.csv").open("w", newline="", encoding="utf-8-sig") as stream:
        writer = csv.writer(stream)
        writer.writerow(["componentDisplayType", "blueprints", "reachableClassOrArchetypeRoots"])
        for kind in sorted(component_owners, key=lambda name: (-len(component_roots[name]), name)):
            writer.writerow([kind, len(component_owners[kind]), len(component_roots[kind])])
    db.close()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ("database", "handlers", "output_directory"):
        parser.add_argument(arg, type=Path)
    args = parser.parse_args()
    generate(args.database.resolve(), args.handlers, args.output_directory)
