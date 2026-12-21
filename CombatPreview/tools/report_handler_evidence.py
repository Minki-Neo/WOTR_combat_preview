"""Inventory every discovered handler, keeping a code reference distinct from a verified rule."""
import argparse
import csv
from collections import defaultdict
from pathlib import Path


def records(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        yield from csv.DictReader(stream)


def generate(directory, references):
    keys = ("type", "event", "handler")
    assets, roots = defaultdict(set), defaultdict(set)
    for row in records(directory / "asset-rule-paths.csv"):
        assets[tuple(row[k] for k in keys)].add(row["blueprintId"])
    for row in records(directory / "class-handler-paths.csv"):
        roots[tuple(row[k] for k in keys)].add(row["classOrArchetype"])
    direct = {r["fullName"] for r in records(references)}
    with (directory / "handler-evidence.csv").open("w", newline="", encoding="utf-8-sig") as stream:
        writer = csv.writer(stream)
        writer.writerow([*keys, "blueprints", "classOrArchetypeRoots", "dllTypeReference", "repositoryFixtureScope"])
        for key in sorted(assets, key=lambda k: (-len(roots[k]), k)):
            kind, _, method = key
            scope = ""
            if method.split("::")[-1].startswith("OnEventAboutToTrigger("):
                if kind not in direct:
                    pass
                elif kind == "Kingmaker.Designers.Mechanics.Facts.WeaponEnergyDamageDice":
                    scope = "weapon energy dice: static resistance, immunity, critical mean"
                elif kind == "Kingmaker.Designers.Mechanics.Facts.SavingThrowBonusAgainstDescriptor":
                    scope = "rank/context, positive gate, mythic reduction and typed stacking arithmetic"
                elif kind == "Kingmaker.Designers.Mechanics.Facts.CriticalConfirmationBonus":
                    scope = "confirmation-only bonus arithmetic and positive gate"
            writer.writerow([*key, len(assets[key]), len(roots[key]), kind in direct, scope])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("references", type=Path)
    args = parser.parse_args()
    generate(args.directory, args.references)
