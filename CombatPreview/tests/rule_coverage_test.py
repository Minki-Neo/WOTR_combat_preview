import csv
import json
import sys
import unittest
from pathlib import Path
from unittest.mock import patch
import shutil
import uuid

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import rule_coverage
import check_attack_migration


class CoverageTests(unittest.TestCase):
    def setUp(self):
        self.root = ROOT / "obj" / ("coverage-" + uuid.uuid4().hex)
        self.root.mkdir(parents=True)
        self.addCleanup(shutil.rmtree, self.root)
        # Run the same ownership and connection checks against the complete source tree.
        shutil.copytree(ROOT / "src", self.root / "src")
        (self.root / "rules").mkdir()
        (self.root / "tests").mkdir()
        shutil.copyfile(ROOT / "tests/Program.cs", self.root / "tests/Program.cs")
        shutil.copyfile(ROOT / "rules/coverage.json", self.root / "rules/coverage.json")
        self.registry = self.root / "rules/coverage.json"
        self.data = json.loads(self.registry.read_text())
        for path in {path for rule in self.data["rules"] for path in rule_coverage.evidence_paths(rule)}:
            destination = self.root / path
            destination.parent.mkdir(parents=True, exist_ok=True)
            if not destination.exists():
                shutil.copyfile(ROOT / path, destination)
        keys = ["typeId", "type", "event", "handler"]
        with (self.root / "blueprint-handlers.csv").open("w", newline="") as f:
            writer = csv.DictWriter(f, keys, extrasaction="ignore")
            writer.writeheader()
            writer.writerows(self.data["rules"])
            writer.writerow(dict(self.data["rules"][0], type="UnrelatedWithSameId"))
        (self.root / "handler-evidence.csv").write_text("type,event,handler\n")
        (self.root / "audit-versions.json").write_text("{}")

    def test_version_changes(self):
        original = self.data["rules"]
        delta = list(rule_coverage.changes(original, original, {}, {}))
        self.assertEqual({r["change"] for r in delta}, {"unchanged"})
        delta = list(rule_coverage.changes(original[:2], original[1:3], {}, {"gameSha256": "changed"}))
        self.assertEqual({r["change"] for r in delta}, {"removed", "added", "recheck-game-dependencies"})

    def test_collision(self):
        with patch.object(rule_coverage, "ROOT", self.root):
            rows, summary = rule_coverage.build(self.root)
        self.assertEqual(rows[-1]["review"], "needs-review")
        self.assertEqual(summary["types"], summary["typeIds"] + 1)

    def test_reader_change_detected_without_registry_change(self):
        reader = self.root / self.data["rules"][0]["reader"]
        with patch.object(rule_coverage, "ROOT", self.root):
            before, _ = rule_coverage.build(self.root)
            reader.write_bytes(reader.read_bytes() + b"\n// source change\n")
            after, _ = rule_coverage.build(self.root)
        changes = {row["type"]: row["change"] for row in rule_coverage.changes(before, after, {}, {})}
        self.assertEqual(changes[self.data["rules"][0]["type"]], "implementation-evidence-changed")
        self.assertEqual(changes["UnrelatedWithSameId"], "unchanged")
        legacy = [dict((k, v) for k, v in row.items() if k != "evidenceHashes") for row in before]
        changes = {row["type"]: row["change"] for row in rule_coverage.changes(legacy, after, {}, {})}
        self.assertEqual(changes["UnrelatedWithSameId"], "unchanged")

    def test_shared_dependency_change_lists_the_file(self):
        rule = self.data["rules"][0]
        path = rule["dependencies"][0]
        dependency = self.root / path
        with patch.object(rule_coverage, "ROOT", self.root):
            before, _ = rule_coverage.build(self.root)
            dependency.write_bytes(dependency.read_bytes() + b"\n// source change\n")
            after, _ = rule_coverage.build(self.root)
        changes = {row["type"]: row for row in rule_coverage.changes(before, after, {}, {})}
        self.assertEqual(changes[rule["type"]]["change"], "implementation-evidence-changed")
        self.assertEqual(json.loads(changes[rule["type"]]["changedEvidenceFiles"]), [path])

    def test_scoped_exclusion_not_reported_as_implementation(self):
        self.data["rules"][0]["status"] = "unsupported"
        self.data["rules"][1]["status"] = "excluded"
        self.registry.write_text(json.dumps(self.data))
        with patch.object(rule_coverage, "ROOT", self.root):
            rows, summary = rule_coverage.build(self.root)
        self.assertEqual(rows[0]["review"], "known-unsupported")
        self.assertEqual(rows[1]["review"], "scoped-exclusion")
        self.assertEqual(summary["deliveryScopesByStatus"]["unsupported"], len(self.data["rules"][0]["deliveries"]))

    def test_overlapping_scope_descriptions_do_not_allow_duplicate_owners(self):
        self.data["rules"].append(dict(self.data["rules"][0], scope="different prose"))
        self.registry.write_text(json.dumps(self.data))
        with patch.object(rule_coverage, "ROOT", self.root), self.assertRaisesRegex(ValueError, "Duplicate ownership"):
            rule_coverage.build(self.root)

    def test_lost_handler(self):
        self.data["rules"][0]["handler"] += "Changed"
        self.registry.write_text(json.dumps(self.data))
        with patch.object(rule_coverage, "ROOT", self.root), self.assertRaisesRegex(ValueError, "disappeared"):
            rule_coverage.build(self.root)

    def test_duplicate_reader(self):
        check_attack_migration.check(self.root)
        (self.root / "src/Another.cs").write_text("if (c is DistanceAttackBonus) return 1;")
        with self.assertRaisesRegex(ValueError, "ownership"):
            check_attack_migration.check(self.root)

    def test_all_registered_readers(self):
        for rule in self.data["rules"]:
            with self.subTest(component=rule["component"]):
                (self.root / "src/Another.cs").write_text("if (c is " + rule["component"] + ") return 1;")
                with self.assertRaisesRegex(ValueError, "ownership"):
                    check_attack_migration.check(self.root)

    def test_audit_hook_removed(self):
        rule = self.data["rules"][0]
        reader = self.root / rule["reader"]
        reader.write_text(reader.read_text(encoding="utf-8").replace("EffectAudit.Decide(", "Other.Record("), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "missing audit stage or decision"):
            check_attack_migration.check(self.root)

    def test_stale_runtime_index(self):
        (self.root / "src/RegisteredStages.cs").write_text("")
        with self.assertRaisesRegex(ValueError, "stale"):
            check_attack_migration.check(self.root)

    def test_lost_ray(self):
        rule = next(rule for rule in self.data["rules"] if rule["component"] == "DistanceAttackBonus")
        rule["deliveries"] = ["weapon"]
        self.registry.write_text(json.dumps(self.data))
        with self.assertRaisesRegex(ValueError, "delivery"):
            check_attack_migration.check(self.root)

    def test_distance_damage_return_or_formula_disconnected(self):
        for name, old, new in (
            ("WeaponDamageProjection.cs", "bonus = WithDistance(actor,", "var ignored = WithDistance(actor,"),
            ("BetaRuntime.cs", "targetNotes, projected.WeaponStats, projected.FirstComponent)",
             "targetNotes, projected.WeaponStats, 0)"),
            ("SpellDamagePreview.cs", "target, ref bonus, bonusSources);",
             "target, ref discarded, bonusSources);"),
        ):
            with self.subTest(source=name):
                path = self.root / "src" / name
                original = path.read_text(encoding="utf-8")
                self.assertIn(old, original)
                try:
                    path.write_text(original.replace(old, new, 1), encoding="utf-8")
                    with self.assertRaisesRegex(ValueError, "distance damage formula bridge"):
                        check_attack_migration.check(self.root)
                finally:
                    path.write_text(original, encoding="utf-8")

    def test_weapon_group_formula_disconnected(self):
        for name, old, new in (
            ("WeaponDamageProjection.cs", "bonus = WeaponGroupDamageReader.Add(actor,",
             "var ignored = WeaponGroupDamageReader.Add(actor,"),
            ("ReadOnlyCombatReader.cs", "FighterGroup, typedAttack, activeTypedAttack,",
             "FighterGroup, discarded, activeTypedAttack,"),
        ):
            with self.subTest(source=name):
                path = self.root / "src" / name
                original = path.read_text(encoding="utf-8")
                self.assertIn(old, original)
                try:
                    path.write_text(original.replace(old, new, 1), encoding="utf-8")
                    with self.assertRaisesRegex(ValueError, "weapon group formula bridge"):
                        check_attack_migration.check(self.root)
                finally:
                    path.write_text(original, encoding="utf-8")

    def test_equipment_cache_stamp_disconnected(self):
        path = self.root / "src/BetaRuntime.cs"
        original = path.read_text(encoding="utf-8")
        for signature in ('+ "|equipped:" + equipped.Stamp', '+ "|hands:" + equipped.Hands(actor).Stamp'):
            with self.subTest(signature=signature):
                self.assertIn(signature, original)
                path.write_text(original.replace(signature, ""), encoding="utf-8")
                with self.assertRaisesRegex(ValueError, "observed attack cache stamp"):
                    check_attack_migration.check(self.root)

    def test_raw_damage_cache_stamp_disconnected(self):
        path = self.root / "src/BetaRuntime.cs"
        original = path.read_text(encoding="utf-8")
        for unit in ("actor", "unit"):
            with self.subTest(cache_input=unit):
                signature = f'+ "|damage:" + WeaponGroupDamageReader.DamageStat({unit}).Stamp'
                self.assertIn(signature, original)
                try:
                    path.write_text(original.replace(signature, ""), encoding="utf-8")
                    with self.assertRaisesRegex(ValueError, "raw damage stat"):
                        check_attack_migration.check(self.root)
                finally:
                    path.write_text(original, encoding="utf-8")

    def test_linked_weapon_cannot_add_favored_enemy_twice(self):
        path = self.root / "src/BetaRuntime.cs"
        original = path.read_text(encoding="utf-8")
        selected = "stats.AttackWithWeapon == null ? FavoredEnemyReader.Read(actor, target).Damage : 0"
        self.assertIn(selected, original)
        path.write_text(original.replace(selected, "FavoredEnemyReader.Read(actor, target).Damage"), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "favored enemy attack or damage formula bridge"):
            check_attack_migration.check(self.root)

    def test_attack_ability_formula_disconnected(self):
        path = self.root / "src/BetaRuntime.cs"
        original = path.read_text(encoding="utf-8")
        self.assertIn("ab += ability;", original)
        path.write_text(original.replace("ab += ability;", ""), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "weapon attack ability not connected"):
            check_attack_migration.check(self.root)

    def test_damage_ability_formula_disconnected(self):
        path = self.root / "src/BetaRuntime.cs"
        original = path.read_text(encoding="utf-8")
        for expression, replacement in (
            ("int bonus = WeaponDamageProjection.Read(unit,", "int ignored = WeaponDamageProjection.Read(unit,"),
            ("bonus = WeaponDamageProjection.Read(actor,", "int ignored = WeaponDamageProjection.Read(actor,"),
        ):
            with self.subTest(expression=expression):
                self.assertIn(expression, original)
                path.write_text(original.replace(expression, replacement), encoding="utf-8")
                with self.assertRaisesRegex(ValueError, "missing damage ability formula bridge"):
                    check_attack_migration.check(self.root)

    def test_teamwork_penetration_disconnected(self):
        for name, expression, replacement in (
            ("SpellPenetrationPreview.cs", "value = decision.Delta;", "value = 0;"),
            ("SpellResistanceReader.cs", "checked(casterLevel + effectiveBonus)", "casterLevel"),
        ):
            with self.subTest(source=name):
                path = self.root / "src" / name
                original = path.read_text(encoding="utf-8")
                self.assertIn(expression, original)
                try:
                    path.write_text(original.replace(expression, replacement, 1), encoding="utf-8")
                    with self.assertRaisesRegex(ValueError, "teamwork penetration must reach"):
                        check_attack_migration.check(self.root)
                finally:
                    path.write_text(original, encoding="utf-8")

    def test_spell_defense_caster_or_result_disconnected(self):
        for name, expression, replacement in (
            ("SpellDamagePreview.cs", "ReadSpell(caster, target,", "ReadSpell(null, target,"),
            ("SpellSequenceProjection.cs", ".WithDefense(defense,", ".WithDefense(null,"),
            ("SpellBranchPreview.cs", ".WithDefense(defense,", ".WithDefense(null,"),
            ("OutgoingDamageReader.cs", "ReadSpell(caster, target,", "ReadSpell(target, target,"),
        ):
            with self.subTest(source=name):
                path = self.root / "src" / name
                original = path.read_text(encoding="utf-8")
                self.assertIn(expression, original)
                try:
                    path.write_text(original.replace(expression, replacement, 1), encoding="utf-8")
                    with self.assertRaisesRegex(ValueError, "spell defense path disconnected"):
                        check_attack_migration.check(self.root)
                finally:
                    path.write_text(original, encoding="utf-8")


if __name__ == "__main__":
    unittest.main()
