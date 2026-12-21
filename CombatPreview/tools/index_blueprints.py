"""Build a local, queryable inventory from the installed Owlcat blueprint export."""
import argparse
import json
import os
from pathlib import Path
import sqlite3
import tempfile
import zipfile


def name(obj):
    return obj.get("$type", "").split(", ")[-1]


# Only edges that grant, select, apply, or deliver an effect; prerequisite and
# removal fields often have the same value type but the opposite meaning.
GRANTS = {
    "AddFacts": "m_Facts", "AddFeatureOnClassLevel": "m_Feature",
    "AddFeatureIfHasFact": "m_Feature", "ContextActionApplyBuff": "m_Buff",
    "AbilityVariants": "m_Variants",
}


def typed_objects(obj, grants, path=""):
    if isinstance(obj, dict):
        if "$type" in obj:
            yield path, obj["$type"].split(",")[0]
            kind = name(obj)
            field = GRANTS.get(kind)
            if field and field in obj:
                for _, target in references(obj[field]):
                    grants.add((kind, field, target))
        for key, value in obj.items():
            yield from typed_objects(value, grants, f"{path}/{key}")
    elif isinstance(obj, list):
        for value in obj:
            yield from typed_objects(value, grants, path + "[]")


def references(obj, path=""):
    if isinstance(obj, dict):
        for key, value in obj.items():
            yield from references(value, f"{path}/{key}")
    elif isinstance(obj, list):
        for value in obj:
            yield from references(value, path + "[]")
    elif isinstance(obj, str) and obj.startswith("!bp_"):
        yield path, obj[4:]


def build(archive, output):
    fd, tmp = tempfile.mkstemp(dir=output.parent, suffix=".sqlite")
    os.close(fd)
    db = sqlite3.connect(tmp)
    try:
        db.executescript("""
            create table assets(id text, path text, kind text);
            create table components(asset text, ordinal integer, kind text, mechanic text);
            create table grants(asset text, operation text, field text, target text);
            create table typed(asset text, field text, typeid text);
            create table refs(asset text, field text, target text);
        """)
        with zipfile.ZipFile(archive) as z:
            for entry in z.infolist():
                if not entry.filename.endswith(".jbp"):
                    continue
                doc = json.loads(z.read(entry).decode("utf-8-sig"))
                key, data = doc["AssetId"], doc["Data"]
                db.execute("insert into assets values(?,?,?)", (key, entry.filename, name(data)))
                for i, item in enumerate(data.get("Components") or []):
                    if isinstance(item, dict):
                        flag = item.get("m_Feature") if name(item) == "AddMechanicsFeature" else None
                        db.execute("insert into components values(?,?,?,?)", (key, i, name(item), flag))
                grants = set()
                db.executemany("insert into typed values(?,?,?)", ((key, path, tid) for path, tid in typed_objects(data, grants) if path))
                db.executemany("insert into grants values(?,?,?,?)", ((key, *edge) for edge in sorted(grants)))
                db.executemany("insert into refs values(?,?,?)", ((key, path, target) for path, target in references(data)))
        db.executescript("""
            create index asset_ids on assets(id);
            create index owners on components(asset);
            create index flags on components(mechanic);
            create index typed_owner on typed(asset);
            create index outgoing on refs(asset);
            create index incoming on refs(target);
        """)
        for table in ("assets", "components", "refs"):
            print(table, db.execute("select count(*) from " + table).fetchone()[0])
        db.close()
        os.replace(tmp, output)
    finally:
        db.close()
        Path(tmp).unlink(missing_ok=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    build(args.archive, args.output)


