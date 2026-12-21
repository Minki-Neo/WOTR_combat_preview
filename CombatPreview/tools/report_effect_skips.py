"""Summarize observed skips. Counts describe diagnostic records, not attacks."""
import argparse
import collections
import csv
import json
import sys
from pathlib import Path


def summarize(paths):
    counts = collections.Counter()
    invalid = truncated = records = 0
    for path in paths:
        with path.open(encoding="utf-8-sig") as stream:
            for line in stream:
                try:
                    row = json.loads(line)
                except ValueError:
                    invalid += 1
                    continue
                if not isinstance(row, dict) or row.get("kind") != "effect-skipped":
                    continue
                records += 1
                truncated += bool(row.get("truncated"))
                for effect in row.get("effects", []):
                    source = effect.get("source") or {}
                    counts[tuple(str(value or "") for value in (
                        (row.get("runtime") or {}).get("modVersion"), row.get("channel"),
                        effect.get("status"), effect.get("stage"), effect.get("reason"),
                        effect.get("component"), source.get("blueprintId"), source.get("label")))] += 1
    return counts, records, truncated, invalid


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("logs", nargs="+", type=Path)
    counts, records, truncated, invalid = summarize(parser.parse_args().logs)
    writer = csv.writer(sys.stdout, lineterminator=chr(10))
    writer.writerow(["version", "channel", "status", "stage", "reason", "component", "blueprint", "source", "records"])
    for key, count in counts.most_common():
        writer.writerow([*key, count])
    print(f"records={records} truncated={truncated} invalid_lines={invalid}", file=sys.stderr)
