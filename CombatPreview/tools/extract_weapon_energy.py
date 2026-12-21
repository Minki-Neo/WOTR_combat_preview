"""Extract all directly attached WeaponEnergyDamageDice recipes from an indexed game."""
import argparse
import csv
import json
import sqlite3
import zipfile
from pathlib import Path

TYPE_ID = "85cc7fcfde33d3048b360b41182268d9"


def extract(db_path, archive, output):
    with sqlite3.connect(db_path.resolve().as_uri() + "?mode=ro", uri=True) as db:
        paths = db.execute("""select distinct a.path from typed t join assets a on a.id=t.asset
                              where t.field='/Components[]' and t.typeid=? order by a.path""", (TYPE_ID,)).fetchall()
    if not paths:
        raise ValueError("No indexed weapon energy dice")
    recipes = []
    with zipfile.ZipFile(archive) as blueprints:
        for (path,) in paths:
            data = json.loads(blueprints.read(path))["Data"]
            for c in data["Components"]:
                if c["$type"].split(",")[0] == TYPE_ID:
                    dice = c["EnergyDamageDice"]
                    sides = 1 if dice["m_Dice"] == "One" else int(dice["m_Dice"].removeprefix("D"))
                    recipes.append((path, c["Element"], dice["m_Rolls"], sides))
    with output.open("w", encoding="utf-8", newline="") as stream:
        w = csv.writer(stream, delimiter="\t", lineterminator="\n")
        w.writerow(("blueprint", "element", "rolls", "sides"))
        w.writerows(recipes)
    print(len(paths), "blueprints,", len(recipes), "components")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("database", "archive", "output"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    extract(args.database, args.archive, args.output)
