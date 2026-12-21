"""Regression tests: deterministic reduction differences are not unlucky rolls."""
import importlib.util
from pathlib import Path
import unittest
import shutil
import uuid
import json
import zipfile

spec = importlib.util.spec_from_file_location('analyzer', Path(__file__).parents[1] / 'tools/analyze_diagnostics.py')
analyzer = importlib.util.module_from_spec(spec)
spec.loader.exec_module(analyzer)


class DamageAnalysisTests(unittest.TestCase):
    def test_final_primary_bonus_includes_target_related_bonus(self):
        sample = {'kind': 'damage-observation', 'hasWeaponAttack': True, 'attacker': 'a:actor',
                  'target': 't:target', 'weapon': 'w:weapon', 'recordSequence': 4442, 'rollEventId': 'r',
                  'damageTrace': {'previewComparisonStatus': 'InputsChanged', 'componentsTruncated': False,
                    'displayedInputs': {'attackLink': {'exactRuleIdentity': True},
                      'inputAtAttackBegin': {'actorId': 'a', 'targetId': 't', 'weaponId': 'w',
                        'damageComponents': [{'kind': 'Physical', 'primaryWeaponDamage': True, 'bonus': 51}]}},
                    'components': [{'kind': 'Physical', 'bonus': 31, 'bonusTargetRelated': 20}]}}
        sample['rollEventId'] = 'roll'
        roll = {'kind': 'observation', 'eventId': 'roll', 'hit': True}
        result = analyzer.weapon_primary_bonus_review([sample, roll])
        self.assertEqual(result['counts'], {'candidateTotalMatches': 1})
        self.assertEqual(result['examples'][0]['delta'], 0)
        sample['damageTrace']['components'][0]['bonus'] = 39
        result = analyzer.weapon_primary_bonus_review([sample, roll])
        self.assertEqual(result['counts'], {'candidateTotalDiffers': 1})
        self.assertEqual(result['examples'][0]['delta'], 8)
        roll['hit'] = False
        self.assertFalse(analyzer.weapon_primary_bonus_review([sample, roll])['counts'])
        roll['hit'] = True
        sample['damageTrace']['displayedInputs']['attackLink']['exactRuleIdentity'] = False
        self.assertFalse(analyzer.weapon_primary_bonus_review([sample, roll])['counts'])

    def test_same_version_requires_the_installed_module_when_requested(self):
        installed = '0759524b-0637-4b6d-8390-787030ca4539'
        old = 'f05b1e74-7ab3-4fd0-93f4-bace6ed4e48f'
        session = {'runtimeMetadataConsistent': True,
                   'runtimeMetadata': [{'modVersion': '0.5.103.0', 'modAssemblyMvid': old}]}
        result = analyzer.version_assessment(session, '0.5.103', installed)
        self.assertFalse(result['canReviewRequestedRuntime'])
        self.assertEqual(result['status'], 'RuntimeAssemblyUnverifiedOrDifferent')
        session['runtimeMetadata'][0]['modAssemblyMvid'] = installed.upper()
        result = analyzer.version_assessment(session, '0.5.103', installed)
        self.assertTrue(result['canReviewRequestedRuntime'])
        self.assertEqual(result['status'], 'RuntimeAssemblyMatched')
        del session['runtimeMetadata'][0]['modAssemblyMvid']
        self.assertFalse(analyzer.version_assessment(session, '0.5.103', installed)['canReviewRequestedRuntime'])

    def test_runtime_evidence_excludes_older_builds_and_keeps_same_dll_sessions(self):
        expected = '0759524b-0637-4b6d-8390-787030ca4539'
        other = 'f05b1e74-7ab3-4fd0-93f4-bace6ed4e48f'

        def window(session, module, **settings):
            return {'kind': 'performance-window', 'sessionId': session, 'recordSequence': 1,
                    'runtime': {'modVersion': '0.5.103.0', 'modAssemblyMvid': module},
                    'performance': {'settings': settings}}

        baseline = window('baseline', expected, traceCombatSources=False)
        traced = window('traced', expected, traceCombatSources=True)
        old = window('older-build', other, traceCombatSources=True)
        report = analyzer.runtime_evidence(analyzer.summarize_file([old, baseline, traced], '0.5.103', expected))
        self.assertEqual([s['sessionId'] for s in report['sessions']], ['baseline', 'traced'])
        self.assertTrue(all(s['performanceWindows'] == 1 for s in report['sessions']))
        self.assertTrue(all(s['attackRows'] == {} and s['framesByPreviewWork'] == [] for s in report['sessions']))
        mismatch = analyzer.runtime_evidence(analyzer.summarize_file([baseline, traced, old], '0.5.103', expected))
        self.assertEqual(mismatch['sessions'], [])
        self.assertEqual(mismatch['latestSessionId'], 'older-build')

    def test_attack_begin_damage_does_not_certify_the_previous_display(self):
        source = {'blueprintId': 'ab', 'instanceId': 'active'}
        shown = {'rowAssociation': 'PreviousDisplayedRowOnly', 'attackLink': {'exactRuleIdentity': True, 'weaponOrdinal': 0},
                 'inputAtAttackBegin': {'actorId': 'a', 'targetId': 't', 'weaponId': 'w', 'signature': 'begin',
                                        'damageKnown': True, 'damageComponents': [
                                            {'kind': 'Fire', 'rolls': 1, 'sides': 6, 'sourceFact': source}]}}
        trace = {'componentsTruncated': False, 'displayedInputs': shown, 'previewComparisonStatus': 'InputsChanged',
                 'components': [{'kind': 'Fire', 'diceBase': '1d6', 'sourceFact': source}]}
        row = {'kind': 'damage-observation', 'hasWeaponAttack': True, 'eventId': 'd', 'sessionId': 's',
               'rollEventId': 'r', 'attacker': 'a', 'target': 't', 'weapon': 'w', 'damageTrace': trace}
        self.assertEqual(analyzer.weapon_damage_source_review([row])['counts'], {'noExactComparableRow': 1})
        self.assertEqual(analyzer.weapon_damage_source_review([row], use_attack_begin=True)['counts'],
                         {'comparedRollGroups': 1, 'perHitSourceAndBaseDiceMatch': 1})

    def test_weapon_riders_use_exact_retained_row_and_base_dice(self):
        shown = {'rowAssociation': 'ComparableRow', 'attackLink': {'exactRuleIdentity': True},
                 'actorId': 'a', 'targetId': 't', 'weaponId': 'w',
                 'damageComponents': [{'kind': 'Fire', 'rolls': 1, 'sides': 6,
                     'sourceFact': {'blueprintId': 'a-b', 'instanceId': 'active'}}],
                 'firstHitMark': {'damageSourceBlueprintId': 'c-d', 'kind': 'Divine', 'dice': 9,
                                  'sides': 6, 'rowMeanIncludesDamage': False}}
        trace = {'componentsTruncated': False, 'displayedInputs': shown,
                 'previewId': 'p', 'previewRowIndex': 3, 'previewComparisonStatus': 'ComparedPartialModel',
                 'components': [{'kind': 'Fire', 'diceBase': '1D6', 'diceModified': '2d6',
                                 'sourceFact': {'id': 'ab', 'instanceId': 'active'}},
                                {'kind': 'Divine', 'diceBase': '9d6',
                                 'sourceFact': {'id': 'cd', 'instanceId': 'temporary-after-roll'}}]}
        row = {'kind': 'damage-observation', 'hasWeaponAttack': True, 'sessionId': 's', 'eventId': 'd',
               'rollEventId': 'r', 'attacker': 'a', 'target': 't', 'weapon': 'w', 'damageTrace': trace}
        follow_up = dict(row, eventId='d2', damageTrace=dict(trace, components=trace['components'][:1]))
        result = analyzer.weapon_damage_source_review([row, row, follow_up])
        self.assertEqual(result['counts'], {'comparedRollGroups': 1, 'multiPacketRollGroups': 1,
                                           'perHitSourceAndBaseDiceMatch': 1, 'firstHitMarkSourceAndBaseDiceMatch': 1})
        self.assertEqual(result['examples'][0]['observedBaseDice'], ['1D6', '1D6'])
        second_mark = dict(row, eventId='d2', damageTrace=dict(trace, components=trace['components'][1:]))
        self.assertEqual(analyzer.weapon_damage_source_review([row, second_mark])['counts']['firstHitMarkMultiplicityReview'], 1)
        redirected = dict(second_mark, target='different-target')
        redirected_counts = analyzer.weapon_damage_source_review([row, redirected])['counts']
        self.assertNotIn('firstHitMarkMultiplicityReview', redirected_counts)
        self.assertEqual(redirected_counts['differentOrUnavailableAttackIdentity'], 1)
        follow_up['damageTrace']['previewRowIndex'] = 8
        self.assertEqual(analyzer.weapon_damage_source_review([row, follow_up])['counts'],
                         {'inconsistentOrUnavailablePreviewRow': 1})
        shown['damageComponents'][0]['weaponBranch'] = 'CriticalHit'
        roll = {'kind': 'observation', 'sessionId': 's', 'eventId': 'r', 'criticalConfirmed': True,
                'rawInputs': {'fortificationNegatedCritical': True}}
        fortified = analyzer.weapon_damage_source_review([roll, row])['counts']
        self.assertEqual(fortified['perHitSourceInactiveOnObservedBranch'], 1)
        self.assertNotIn('perHitSourceMissingOrAmbiguousInRoll', fortified)
        trace['weaponHitBranch'] = 'CriticalHit'
        self.assertEqual(analyzer.weapon_damage_source_review([roll, row])['counts']['weaponHitBranchConflict'], 1)
        roll['rawInputs']['fortificationNegatedCritical'] = False
        self.assertEqual(analyzer.weapon_damage_source_review([roll, row])['counts']['perHitSourceAndBaseDiceMatch'], 1)
        shown['damageComponents'][0]['openingAttackOnly'] = True
        self.assertEqual(analyzer.weapon_damage_source_review([roll, row])['counts']['openingAttackUnavailable'], 1)
        trace['weaponOpeningAttack'] = False
        self.assertEqual(analyzer.weapon_damage_source_review([roll, row])['counts']['sourceInactiveAfterOpeningAttack'], 1)
        trace['weaponOpeningAttack'] = True
        self.assertEqual(analyzer.weapon_damage_source_review([roll, row])['counts']['perHitSourceAndBaseDiceMatch'], 1)
        trace['components'][0]['sourceFact']['instanceId'] = 'other'
        self.assertEqual(analyzer.weapon_damage_source_review([row])['counts']['perHitSourceMissingOrAmbiguousInRoll'], 1)
        trace['previewComparisonStatus'] = 'InputsChanged'
        self.assertEqual(analyzer.weapon_damage_source_review([row])['counts'], {'noExactComparableRow': 1})

    def test_weapon_health_pairs_check_observed_damage_not_expected_loss(self):
        def health(body, temporary, maximum=20):
            return {'currentHp': body, 'temporaryHp': temporary, 'maximumHp': maximum}

        def hit(event, damage, after, **flags):
            start = dict(health(20, 10), sameTarget=True, otherDamageRuleBegan=False)
            start.update(flags)
            return {'kind': 'damage-observation', 'hasWeaponAttack': True, 'sessionId': 's', 'eventId': event,
                    'reportedDamage': damage, 'damageTrace': {'healthAtBegin': start, 'healthAtCompletion': after,
                        'redirectedDamage': 0, 'minimumHPAfterDamage': None}}

        absorbed = hit('absorb', 7, health(20, 3))
        overflow = hit('overflow', 13, health(17, 0))
        lethal = hit('lethal', 50, health(0, 0))
        mismatch = hit('mismatch', 7, health(18, 5))
        nested = hit('nested', 13, health(17, 0), otherDamageRuleBegan=True)
        swapped = hit('swapped', 13, health(17, 0), sameTarget=False)
        max_changed = hit('level', 13, health(17, 0, maximum=21))
        legacy = hit('legacy', 7, health(20, 3))
        del legacy['damageTrace']['healthAtBegin']
        review = analyzer.weapon_health_event_review([absorbed, absorbed, overflow, lethal, mismatch,
                                                       nested, swapped, max_changed, legacy])
        self.assertEqual(review['counts'], {'checkedHealthPairs': 4, 'healthLossMatchesDamageResult': 3,
            'healthLossReview': 1, 'complexEvent': 2, 'healthChangedOrUnavailable': 1, 'unpairedHealth': 1})
        self.assertEqual(review['examples'][0]['observedBodyLoss'], 2)
        self.assertEqual(review['examples'][0]['expectedBodyLossFromResult'], 0)

    def test_per_frame_performance_keeps_build_work_and_trace_groups_separate(self):
        weapon = {'work': 'Weapon', 'frames': 4, 'over33ms': 2, 'over100ms': 1,
                  'frameSeconds': .2, 'maximumFrameMs': 115}
        idle = dict(weapon, work='None', frames=30, over33ms=0, over100ms=0, frameSeconds=.5, maximumFrameMs=20)

        def window(mvid, trace, *samples):
            return {'kind': 'performance-window', 'runtime': {'modAssemblyMvid': mvid},
                    'performance': {'settings': {'traceCombatSources': trace}, 'framesByPreviewWork': samples}}

        rows = [window('old', False), window('new', False, weapon, idle),
                window('new', False, weapon, dict(idle, over33ms=31)),
                window('new', True, dict(weapon, work='WeaponAndSpell')),
                window('other', False, weapon)]
        groups = {(g['modAssemblyMvid'], g['traceCombatSources'], g['previewWork']): g
                  for g in analyzer.performance_review(rows)['framesByPreviewWork']}
        self.assertEqual(set(groups), {('new', False, 'Weapon'), ('new', False, 'None'),
                                       ('new', True, 'WeaponAndSpell'), ('other', False, 'Weapon')})
        weapons = groups['new', False, 'Weapon']
        self.assertEqual((weapons['windows'], weapons['frames'], weapons['maximumFrameMs']), (2, 8, 115))
        self.assertEqual((weapons['fractionOver33ms'], weapons['fractionOver100ms'], weapons['averageFps']),
                         (.5, .25, 20))
        self.assertEqual(groups['new', False, 'None']['frames'], 30)

    def test_attack_ordinal_audit_uses_actual_weapon_and_contiguous_command_prefix(self):
        def comparison(index, weapon, ordinal, exact=True, session='s', roll=None):
            return {'kind': 'beta-comparison', 'sessionId': session, 'attacker': 'a', 'turn': 't',
                    'attackIndex': index, 'weapon': weapon, 'rollEventId': roll or f'roll-{index}',
                    'displayedInputs': {'weaponId': 'previous-preview-weapon', 'attackLink': {
                        'commandId': 'cmd', 'planIndex': index, 'globalAttackIndex': index,
                        'weaponOrdinal': ordinal, 'exactRuleIdentity': exact}}}

        bow_open = comparison(0, 'bow', 0)
        claw = comparison(1, 'claw', 0)
        bow_again = comparison(2, 'bow', 0)
        bow_third = comparison(3, 'bow', 0, exact=False)
        other_session = comparison(2, 'bow', 0, session='other')
        review = analyzer.attack_command_ordinal_review([bow_again, claw, bow_open, bow_open, bow_third, other_session])
        self.assertEqual(review['counts'], {'commandsWithIndexedRows': 2, 'checkedRows': 4, 'ordinalMatch': 2,
            'exactLinkOrdinalDifference': 1, 'rejectedLinkOrdinalDifference': 1, 'excludedIncompleteCommandPrefix': 1})
        self.assertEqual([e['observedPrefixWeaponOrdinal'] for e in review['examples']], [1, 2])
        ambiguous = analyzer.attack_command_ordinal_review(
            [bow_open, claw, comparison(1, 'claw', 0, roll='other-roll'), bow_again])
        self.assertEqual(ambiguous['counts']['checkedRows'], 1)
        self.assertEqual(ambiguous['counts']['excludedAmbiguousCommandPrefix'], 1)
        missing = analyzer.attack_command_ordinal_review([bow_open, bow_again])
        self.assertEqual(missing['counts']['checkedRows'], 1)
        self.assertEqual(missing['counts']['excludedIncompleteCommandPrefix'], 1)

    def test_actual_only_weapon_source_requires_usable_exact_preview(self):
        retained = {'rowAssociation': 'ComparableRow', 'attackLink': {'exactRuleIdentity': True},
                    'actorId': 'a', 'targetId': 't', 'weaponId': 'w', 'damageKnown': True,
                    'damageComponents': [{'sourceFact': {'blueprintId': 'ab', 'instanceId': 'old'},
                                          'weaponBranch': 'CriticalHit'}],
                    'firstHitMark': {'damageSourceBlueprintId': 'cd'}}
        observed = [
            {'diceBase': '1d6', 'sourceFact': {'id': 'a-b', 'instanceId': 'new'}},
            {'diceBase': '2d6', 'sourceFact': {'id': 'c-d', 'instanceId': 'temporary'}},
            {'kind': 'Fire', 'diceBase': '1d8', 'reduction': 3, 'finalValue': 5,
             'sourceFact': {'id': 'e-f', 'instanceId': 'missing'}},
            {'diceBase': '3d6', 'sourceFact': {'id': 'partial'}}
        ]
        trace = {'componentsTruncated': False, 'displayedInputs': retained,
                 'previewId': 'p', 'previewRowIndex': 1, 'previewComparisonStatus': 'ComparedPartialModel',
                 'components': observed}
        row = {'kind': 'damage-observation', 'hasWeaponAttack': True, 'sessionId': 's', 'eventId': 'd',
               'rollEventId': 'r', 'attacker': 'a', 'target': 't', 'weapon': 'w', 'damageTrace': trace}
        second_packet = dict(row, eventId='d2')
        review = analyzer.weapon_damage_source_review([row, second_packet])
        key = 'observedSourceMissingFromRetainedPreview'
        self.assertEqual(review['counts'][key], 1)
        self.assertEqual(len(review['observedOnlyExamples']), 1)
        example = review['observedOnlyExamples'][0]
        self.assertEqual(example['sourceBlueprintId'], 'ef')
        self.assertEqual(example['observedBaseDice'], ['1d8', '1d8'])
        self.assertEqual(example['observedComponents'][0]['reduction'], 3)
        self.assertEqual(example['observedComponents'][0]['finalValue'], 5)
        for change in ({'damageKnown': False}, {'damageComponents': None},
                       {'attackLink': {'exactRuleIdentity': False}}):
            with self.subTest(change=change):
                limited_trace = dict(trace, displayedInputs=dict(retained, **change))
                report = analyzer.weapon_damage_source_review([dict(row, damageTrace=limited_trace)])
                self.assertNotIn(key, report['counts'])
        incomplete = dict(row, damageTrace=dict(trace, componentsTruncated=True))
        self.assertNotIn(key, analyzer.weapon_damage_source_review([row, dict(second_packet, damageTrace=incomplete)])['counts'])

    def test_staged_spell_checks_conditional_probability_and_missing_inputs(self):
        outcome = {'model': 'two-saves-kill-on-second-failure', 'srPass': .8, 'firstSaveFailure': .5,
                   'secondSaveFailureIfReached': .25, 'instantDeath': .1}
        rows = [{'spellMetadata': {'stagedOutcome': dict(outcome, instantDeath=value)}} for value in (.1, .2, None)]
        result = analyzer.staged_spell_review(rows)
        self.assertEqual((result['compared'], result['differences'], result['missingInputs']), (2, 1, 1))

    def test_attack_begin_review_uses_the_real_roll_and_penalty(self):
        row = {'kind': 'beta-comparison', 'status': 'InputsChanged', 'sessionId': 's',
               'rollEventId': 'e', 'attackDurationMs': 10, 'displayedInputs': {
                   'attackLink': {'exactRuleIdentity': True, 'attackPenalty': 5},
                   'inputAtAttackBegin': {'actorId': 'a', 'targetId': 't', 'weaponId': 'w',
                                          'turnId': 'turn', 'baseAb': 25, 'ac': 16, 'fullAttack': True}}}
        roll = {'kind': 'observation', 'sessionId': 's', 'eventId': 'e', 'rolled': True, 'isFake': False,
                'hasWeaponAttack': True, 'attacker': 'a:actor', 'target': 't:target', 'weapon': 'w:weapon',
                'turn': 'turn', 'fullAttack': True, 'penalty': 5, 'ab': 20, 'ac': 17}
        result = analyzer.attack_begin_review([row, roll])
        self.assertEqual(result['counts'], {'Compared': 1, 'ABMatch': 1, 'ACDifferent': 1})
        self.assertEqual(result['differences'][0]['acDelta'], 1)
        self.assertEqual(result['differences'][0]['armorStateChanges'], {})
        row['displayedInputs']['inputAtAttackBegin']['targetArmorAtBegin'] = {'normal': 16, 'prone': False}
        roll['rawInputs'] = {'targetArmorAtCompletion': {'normal': 17, 'prone': False},
                             'armorClassRule': {'scalarFields': {'RuleCalculateAC.<IsTargetFlatFooted>k__BackingField': False},
                                                'ruleBonuses': {'entries': [{'value': 8, 'source': {'label': 'Acid Fog'}}]}}}
        case = analyzer.attack_begin_review([row, roll])['differences'][0]
        self.assertEqual(case['armorStateChanges'],
                         {'normal': {'begin': 16, 'completion': 17}})
        self.assertFalse(case['flatFootedAtRoll'])
        self.assertEqual(case['armorRuleBonuses'], [{'value': 8, 'label': 'Acid Fog'}])
        self.assertEqual(analyzer.attack_begin_review([row, dict(roll, isFake=True)])['counts'],
                         {'IncompatibleRollEvidence': 1})
        self.assertEqual(analyzer.attack_begin_review([row, roll, roll])['counts'], {'MissingExactEvidence': 1})

    def test_penetration_review_requires_complete_frozen_numeric_inputs(self):
        detail = {'checkKind': 'sr', 'association': 'TrackedInputsMatchAtFirstRule',
                  'simulationProvenance': 'D20-not-fake', 'penetration': 27, 'sr': 27,
                  'actualPenetrationBonuses': {'total': 13}, 'frozenDisplayedInputs': {
                      'checks': [{'kind': 'sr', 'status': 'Estimated', 'bonus': 27, 'threshold': 27}],
                      'penetrationSources': [], 'knownPenetrationBonus': 13}}
        cases = [detail, dict(detail, penetration=23), dict(detail, association='InputsChanged'),
                 dict(detail, actualPenetrationBonuses=None), dict(detail, hasResistanceRoll=False),
                 dict(detail, castResistanceCandidate=True)]
        result = analyzer.penetration_review([{'kind': 'spell-observation', 'details': d} for d in cases])
        self.assertEqual(result['counts'], {'TrackedTotalsMatch': 1, 'TrackedTotalsDiffer': 1,
                         'InputsChangedOrUnlinked': 1, 'InsufficientEvidence': 1, 'ResistanceRollNotRequired': 1, 'CastResistanceCandidate': 1})

    def test_penetration_skill_uses_effective_skill_and_adjusted_dc(self):
        skill = {'stat': 'SkillPersuasion', 'bonus': 22, 'dc': 32, 'originalDC': 35}
        detail = {'checkKind': 'sr', 'association': 'TrackedInputsMatchAtFirstRule',
                  'simulationProvenance': 'SkillD20-not-fake', 'penetration': 0, 'sr': 35,
                  'skillReplacement': skill, 'actualPenetrationBonuses': {'total': 4},
                  'frozenDisplayedInputs': {'checks': [{'kind': 'sr', 'status': 'Estimated',
                      'source': 'ReadOnlySkillResistance', 'bonus': 22, 'threshold': 32, 'type': 'SkillPersuasion'}],
                      'penetrationSources': [], 'knownPenetrationBonus': 4}}
        cases = [detail, dict(detail, simulationProvenance='SkillTake10'),
                 dict(detail, skillReplacement=dict(skill, stat='SkillUseMagicDevice')),
                 dict(detail, skillReplacement=dict(skill, dc=35)),
                 dict(detail, simulationProvenance='NoD20: unverified'), dict(detail, skillReplacement=None),
                 dict(detail, association='InputsChanged')]
        result = analyzer.penetration_review([{'kind': 'spell-observation', 'details': d} for d in cases])
        self.assertEqual(result['counts'], {'TrackedSkillTotalsMatch': 2, 'TrackedSkillTotalsDiffer': 2,
                                            'InsufficientEvidence': 2, 'InputsChangedOrUnlinked': 1})
        self.assertEqual(result['differences'][0]['check'], 'skill')

    def test_typed_save_and_inherited_parameter_provenance_are_not_validation(self):
        rows = [{'kind': 'spell-preview', 'checkDetails': [{'kind': 'save', 'd20Model': {
            'complete': True, 'modifiers': [{'saveBonusDescriptor': 15}]}}, {'kind': 'save', 'd20Model': {
            'complete': False, 'modifiers': [{'saveBonusDescriptor': 15}]}}, {'kind': 'attack', 'd20Model': {
            'complete': True, 'modifiers': [{'saveBonusDescriptor': 15}]}}],
            'spellMetadata': {'parameterSource': 'inherited-source-parameters'}}, {'kind': 'spell-preview'}]
        report = analyzer.conditional_save_review(rows)
        self.assertEqual(report['typedSaveChecks'], 2)
        self.assertEqual(report['completeTypedSaveChecks'], 1)
        self.assertEqual(report['incompleteTypedSaveChecks'], 1)
        self.assertEqual(report['inheritedParameterPreviews'], 1)
        self.assertEqual(report['inheritedIndependentComparisons'], 0)

    def test_parameter_comparison_coverage_excludes_missing_invalid_and_unavailable(self):
        def row(available, dc=0, cl=0, rank=0):
            return {'spellMetadata': {'readonlyParameterComparison': {'available': available,
                'dcDelta': dc, 'casterLevelDelta': cl, 'rankBonusDelta': rank}}}
        report = analyzer.parameter_comparison_review([row(True), row(True, cl=2), row(False),
            row(True, dc=None), row(True, rank=float('nan')), row(True, dc=True), {}])
        self.assertEqual(report['validComparisons'], 2)
        self.assertEqual(report['matchingNumericSamples'], 1)
        self.assertEqual(report['differentNumericSamples'], 1)
        self.assertEqual(report['invalidDeltaSamples'], 3)
        self.assertEqual(report['unavailableComparisons'], 1)
        self.assertEqual(report['noComparisonSamples'], 1)

    def test_weapon_outlier_uses_conditional_mean_and_groups_damage_events(self):
        preview = {'kind': 'beta-preview', 'sessionId': 's', 'previewId': 'p', 'betaActorId': 'a', 'betaTargetId': 't', 'betaWeaponId': 'w',
            'rows': [{'meanOnHitAfterDefense': 10, 'expectedAfterDefense': 1, 'hit': .1}]}
        roll = {'kind': 'observation', 'sessionId': 's', 'eventId': 'r', 'attacker': 'a:name', 'target': 't:name', 'weapon': 'w:name',
            'rolled': True, 'hit': True, 'criticalConfirmed': False, 'attackIndex': 0, 'ab': 20, 'ac': 20,
            'visibility': {'d20': {'result': 10, 'history': [10]}}}
        def damage(value, sequence):
            return {'kind': 'damage-observation', 'sessionId': 's', 'hasWeaponAttack': True, 'rollEventId': 'r', 'target': 't:name',
                'reportedDamage': value, 'recordSequence': sequence, 'damageTrace': {'previewId': 'p', 'previewComparisonStatus': 'InputsChanged'}}
        report = analyzer.weapon_roll_damage_review([preview, roll, damage(12, 1)])
        self.assertEqual(report['damageOutlierCandidates'], [])
        report = analyzer.weapon_roll_damage_review([preview, roll, damage(17, 1), damage(13, 2)])
        case = report['damageOutlierCandidates'][0]
        self.assertEqual(case['actualDamageSum'], 30)
        self.assertEqual(case['damageEventCount'], 2)
        self.assertEqual(case['ratioToMeanOnHit'], 3)
        self.assertEqual(case['comparisonStatuses'], ['InputsChanged'])
        self.assertEqual(case['rowAssociation'], 'AttackIndexCandidate')
        roll['criticalConfirmed'] = True
        unknown = analyzer.weapon_roll_damage_review([preview, roll, damage(100, 1)])
        self.assertEqual(unknown['damageUnavailableReasons']['EffectiveCriticalOutcomeUnavailable'], 1)
        preview['rows'][0]['meanOnNormalHitAfterDefense'] = 10
        roll['rawInputs'] = {'fortificationNegatedCritical': True}
        fortified = analyzer.weapon_roll_damage_review([preview, roll, damage(100, 1)])['damageOutlierCandidates'][0]
        self.assertEqual(fortified['meanBasis'], 'Normal')
        roll['rawInputs']['fortificationNegatedCritical'] = False
        self.assertEqual(analyzer.weapon_roll_damage_review([preview, roll, damage(100, 1)])['damageGroupsWithConditionalMean'], 0)
        preview['rows'][0]['meanOnCriticalHitAfterDefense'] = 20
        case = analyzer.weapon_roll_damage_review([preview, roll, damage(100, 1)])['damageOutlierCandidates'][0]
        self.assertEqual(case['meanBasis'], 'Critical')
        self.assertEqual(case['ratioToMeanOnHit'], 5)


    def test_first_hit_mark_is_removed_only_from_the_matching_row_comparison(self):
        preview = {'kind': 'beta-preview', 'sessionId': 's', 'previewId': 'p',
            'betaActorId': 'a', 'betaTargetId': 't', 'betaWeaponId': 'w',
            'rows': [{'meanOnNormalHitAfterDefense': 14.5}],
            'firstHitMark': {'damageSourceBlueprintId': 'ab-cd', 'dice': 8, 'sides': 6,
                             'rowMeanIncludesDamage': False, 'kind': 'Divine'}}
        roll = {'kind': 'observation', 'sessionId': 's', 'eventId': 'r', 'attacker': 'a:name',
            'target': 't:name', 'weapon': 'w:name', 'hit': True, 'attackIndex': 0}
        rider = {'kind': 'Divine', 'diceModified': '8d6', 'sourceFact': {'id': 'abcd'}, 'finalValue': 22}
        trace = {'previewId': 'p', 'componentsTruncated': False, 'difficultyModifier': 1,
            'redirectedDamage': 0, 'components': [{'kind': 'Physical', 'finalValue': 17}, rider]}
        actual = {'kind': 'damage-observation', 'sessionId': 's', 'hasWeaponAttack': True,
            'rollEventId': 'r', 'target': 't:name', 'reportedDamage': 39, 'damageTrace': trace}
        report = analyzer.weapon_roll_damage_review([preview, roll, actual])
        self.assertEqual(report['firstHitDamageExcludedTotal'], 22)
        self.assertEqual(report['damageOutlierCount'], 0)
        for field, changed in [('difficultyModifier', 2), ('redirectedDamage', 1), ('componentsTruncated', True)]:
            with self.subTest(field=field):
                self.assertEqual(analyzer.separate_first_hit_damage(preview, [
                    dict(actual, damageTrace=dict(trace, **{field: changed}))]), 0)
        self.assertEqual(analyzer.separate_first_hit_damage(preview, [actual, actual]), 0)
        rider['sourceFact']['id'] = 'other'
        self.assertEqual(analyzer.separate_first_hit_damage(preview, [actual]), 0)

    def test_actual_attack_dice_review_retains_reroll_history_and_explains_miss_gates(self):
        roll = {'kind': 'observation', 'sessionId': 's', 'eventId': 'r', 'rolled': True, 'ab': 10, 'ac': 15, 'hit': False,
                'visibility': {'d20': {'result': 7, 'history': [19, 7], 'signedRerollCount': -1}, 'concealmentPassed': False}}
        report = analyzer.weapon_roll_damage_review([roll])
        self.assertEqual(report['explainedConcealmentOrImageMisses'], 1)
        self.assertEqual(report['rollReviewCases'], [])
        roll['visibility']['concealmentPassed'] = True
        case = analyzer.weapon_roll_damage_review([roll])['rollReviewCases'][0]
        self.assertEqual(case['rollHistory'], [19, 7])
        self.assertEqual(case['status'], 'ReviewSpecialRuleOrArithmetic')

    def test_raw_coverage_reports_missing_and_partial_capture_without_validation(self):
        rows = [{'kind': 'observation', 'rawRateLimitedRecords': 2, 'rawInputs': {'version': 1,
            'armorClassRule': {'statModifiersAtTheMoment': {'entries': [], 'truncated': False}},
            'displayedInputs': {'comparisonStatus': 'InputsChanged'}}},
            {'kind': 'damage-observation', 'damageTrace': {'defenseAtCompletion': {'captureFailure': 'MissingField'}}},
            {'kind': 'spell-observation', 'details': {'frozenDisplayedInputs': {'dc': 25}}}, {'kind': 'observation'}]
        report = analyzer.raw_evidence_coverage(rows)
        self.assertEqual(report['attackRowsWithFinalRawInputs'], 1)
        self.assertEqual(report['attackRowsWithCapturedACModifiers'], 1)
        self.assertEqual(report['weaponRowsWithRetainedDisplay'], 1)
        self.assertEqual(report['spellRowsWithFrozenDisplay'], 1)
        self.assertEqual(report['maxRawDroppedCounter'], 2)
        self.assertIsNone(analyzer.raw_evidence_coverage([])['maxRawDroppedCounter'])

    def test_runtime_version_gate_is_not_accuracy_validation(self):
        old = {'runtimeMetadataConsistent': True, 'runtimeMetadata': [{'modVersion': '0.5.48.0'}]}
        self.assertFalse(analyzer.version_assessment(old, '0.5.53')['canReviewRequestedRuntime'])
        current = {'runtimeMetadataConsistent': True, 'runtimeMetadata': [{'modVersion': '0.5.53.0'}]}
        self.assertTrue(analyzer.version_assessment(current, '0.5.53')['canReviewRequestedRuntime'])
        current['runtimeMetadataConsistent'] = False
        self.assertFalse(analyzer.version_assessment(current, '0.5.53')['canReviewRequestedRuntime'])
        self.assertFalse(analyzer.version_assessment(None, '0.5.53')['canReviewRequestedRuntime'])
        with self.assertRaises(ValueError):
            analyzer.version_assessment(old, 'unknown')

    def test_shield_approximations_are_counted_separately_from_exact_and_legacy_rows(self):
        report = analyzer.summarize([
            {'kind': 'beta-preview', 'rows': [{'afterDefenseApproximate': True}, {'afterDefenseApproximate': False}, {}]},
            {'kind': 'spell-preview', 'spellMetadata': {'healthProjection': {'approximate': True}}},
            {'kind': 'spell-preview', 'spellMetadata': {'healthProjection': {'approximate': None}}}])
        self.assertEqual(report['approximateShieldWeaponRows'], 1)
        self.assertEqual(report['approximateShieldSpellPreviews'], 1)

    def test_aoe_work_timings_remain_distinct_from_frame_fps(self):
        rows = [{'kind': 'spell-preview', 'spellMetadata': {'areaScheduling': {
            'targetCount': 32, 'computeMsBeforeLogging': value, 'pendingAfterTarget': pending, 'processedThisFrame': processed}}}
            for value, pending, processed in [(1.2, 31, 1), (5.0, 30, 2), (20.0, 29, 1)]]
        rows.append({'kind': 'spell-preview', 'spellMetadata': {}})
        report = analyzer.summarize(rows)['spellAreaScheduling']
        self.assertEqual(report['samples'], 3)
        self.assertEqual(report['maxTargetComputeMs'], 20.0)
        self.assertEqual(report['targetOver4ms'], 2)
        self.assertEqual(report['targetOver16ms'], 1)
        self.assertEqual(report['maxPending'], 31)
        self.assertEqual(report['maxRecordedProcessedThisFrame'], 2)

    def test_modified_dice_are_not_mistaken_for_blueprint_base_damage(self):
        preview = {'kind': 'spell-preview', 'sessionId': 's', 'attacker': 'a', 'target': 't', 'weapon': 'spell',
                   'elapsedMs': 10, 'spellMetadata': {'blueprintId': 'bp', 'spellDamage': {'terms': [
                       {'path': 'cast', 'hpDamage': True, 'damageType': 'Fire', 'dice': 1, 'sides': 8}]}}}
        damage = {'kind': 'spell-observation', 'sessionId': 's', 'attacker': 'a', 'target': 't', 'elapsedMs': 20,
                  'details': {'checkKind': 'damage', 'castContextId': 'c', 'blueprintId': 'bp', 'abilityInstanceId': 'spell',
                              'damageTrace': {'components': [{'kind': 'Fire', 'diceBase': '1d8', 'diceModified': '3d6'}]}}}
        report = analyzer.spell_damage_candidates([preview], [damage])
        self.assertEqual(report['cases'][0]['actualDice'], (3, 6))

    def test_energy_scaling_unknowns_do_not_become_zero_percent_or_verified_matches(self):
        rows = [{'kind': 'spell-preview', 'spellMetadata': {'spellDamage': {'terms': [
            {'hpDamage': True, 'energyBonusPercent': 100, 'energyVulnerability': 1,
             'energyScalingSources': [{'component': 'EnergyDamageBonus'}, {'component': 'EnergyDamageBonus'}]},
            {'hpDamage': True, 'energyBonusPercent': None, 'energyVulnerability': 1.5,
             'targetDamageMultiplier': None, 'targetScalingUnavailableReason': 'VulnerabilityHandlerOrderUnavailable',
             'energyScalingSources': [{'component': 'AddEnergyVulnerability'}]},
            {'hpDamage': True}]}}}]
        report = analyzer.summarize(rows)['spellTargetScaling']
        self.assertEqual(report['energyBonusTerms'], 1)
        self.assertEqual(report['energyVulnerableTerms'], 1)
        self.assertEqual(report['energyHandlerOccurrences'], {'EnergyDamageBonus': 2, 'AddEnergyVulnerability': 1})
        self.assertEqual(report['unavailableReasons'], {'VulnerabilityHandlerOrderUnavailable': 1})

    def test_area_half_sources_are_distinct_from_vulnerability_and_legacy_terms(self):
        rows = [{'kind': 'spell-preview', 'spellMetadata': {'spellDamage': {'terms': [
            {'hpDamage': True, 'isAreaDamage': True, 'targetVulnerability': 1.5,
             'targetDurability': .25, 'targetDamageMultiplier': .375, 'areaHalfSources': [
                 {'component': 'HalveIncomingAreaDamage'}, {'component': 'BlinkAoEDamageResistance'}]},
            {'hpDamage': True, 'isAreaDamage': True, 'targetDurability': 1},
            {'hpDamage': True}, {'hpDamage': False, 'targetDurability': .5}]}}},
            {'kind': 'spell-preview', 'spellMetadata': {'spellDamage': None}}]
        report = analyzer.summarize(rows)['spellTargetScaling']
        self.assertEqual(report['areaDamageTerms'], 2)
        self.assertEqual(report['areaHalfTerms'], 1)
        self.assertEqual(report['handlerOccurrences'], {'HalveIncomingAreaDamage': 1, 'BlinkAoEDamageResistance': 1})

    def test_probability_review_excludes_no_damage_and_keeps_identity_boundaries(self):
        def preview(sequence, status, hp, turn='turn', damaging=True):
            return {'kind': 'spell-preview', 'sessionId': 's', 'attacker': 'a', 'target': 't', 'weapon': 'spell', 'turn': turn,
                    'recordSequence': sequence, 'elapsedMs': sequence * 100, 'spellMetadata': {
                        'parameterStatus': status, 'inputStamp': str(sequence), 'healthProjection': {'expectedHpLoss': hp},
                        'spellDamage': {'terms': [{'hpDamage': damaging}]}}}
        report = analyzer.probability_review([preview(1, 'Current', 10), preview(2, 'StateChanged', None),
            preview(3, 'Current', 11, turn='other'), preview(4, 'NotObserved', None, damaging=False)])
        self.assertEqual(report['directDamagePreviews'], 3)
        self.assertEqual(report['directDamageHpProjectionMissing'], 1)
        self.assertEqual(report['sameIdentityMissingToAvailable'], 0)
        self.assertEqual(report['sameIdentityParameterRegressions'][0], {'beforeSequence': 1, 'afterSequence': 2,
            'gapMs': 100, 'inputStampChanged': True, 'beforeHpLoss': 10, 'afterHpLoss': None})

    def test_multiple_rolls_do_not_imply_advantage_or_persistent_spell(self):
        report = analyzer.probability_review([{'kind': 'spell-observation', 'recordSequence': 8, 'details': {
            'checkKind': 'save', 'persistent': False, 'rollHistory': [20, 7], 'die': 7}},
            {'kind': 'spell-observation', 'details': {'checkKind': 'sr', 'rollHistory': [1, 20]}}])
        self.assertEqual(report['observedSaveMultiRolls'], 1)
        self.assertEqual(report['multiRollPersistentFlags'], {'False': 1})
        self.assertEqual(report['multiRollCases'][0]['keptDie'], 7)
        self.assertFalse(report['multiRollCases'][0]['rerollSourcesLogged'])

    def test_new_d20_sources_and_readiness_are_reported_without_guessing_direction(self):
        report = analyzer.probability_review([
            {'kind': 'spell-observation', 'recordSequence': 1, 'details': {'checkKind': 'save', 'rollHistory': [20, 7],
                'die': 7, 'statModifiers': {'entries': [{'source': 'Context buff', 'value': -2}]},
                'd20': {'history': [20, 7], 'result': 7, 'signedRerollCount': -1,
                    'sources': [{'source': 'Favorable Magic', 'amount': -1}]}}},
            {'kind': 'spell-preview', 'spellMetadata': {'parameterStatus': 'ReadOnlyCalculated',
                'hoverReadiness': {'firstHpProjectionReadyMs': 150}}},
            {'kind': 'spell-preview', 'spellMetadata': {'parameterFallbackReason': 'DynamicDC',
                'hoverReadiness': {'firstHpProjectionReadyMs': None}}}])
        self.assertTrue(report['multiRollCases'][0]['rerollSourcesLogged'])
        self.assertEqual(report['d20SourceKinds'], {'save': 1})
        self.assertEqual(report['d20SourceCases'][0]['signedRerollCount'], -1)
        self.assertEqual(report['maximumObservedHpReadinessMs'], 150)
        self.assertEqual(report['parameterFallbackReasons'], {'DynamicDC': 1})
        self.assertEqual(report['saveStatModifierTraces'], 1)
        self.assertEqual(report['saveStatModifierSources'], {'Context buff': 1})

    def test_spell_damage_pairs_only_recent_same_session_ability_target(self):
        preview = {'kind': 'spell-preview', 'sessionId': 's', 'attacker': 'a', 'target': 't',
                   'weapon': 'spell', 'elapsedMs': 10, 'recordSequence': 1,
                   'spellMetadata': {'blueprintId': 'bp', 'spellDamage': {'terms': [
                       {'path': 'cast', 'hpDamage': True, 'damageType': 'Fire', 'dice': 5, 'sides': 6}]}}}
        damage = {'kind': 'spell-observation', 'sessionId': 's', 'attacker': 'a', 'target': 't',
                  'elapsedMs': 20, 'recordSequence': 2,
                  'details': {'checkKind': 'damage', 'castContextId': 'c', 'blueprintId': 'bp',
                              'abilityInstanceId': 'spell', 'damageTrace': {
                                  'components': [{'kind': 'Fire', 'diceBase': '6d6'}]}}}
        result = analyzer.summarize([preview, damage, {**damage, 'sessionId': 'other'},
                                     {**damage, 'elapsedMs': 2000}])['spellDamageCandidates']
        self.assertEqual(result['statuses'], {'CandidateDiceDifference': 1, 'NoRecentPreview': 2})
        self.assertEqual(result['cases'][0]['previewDice'], [5, 6])
        timed_preview = {**preview, 'turn': 'turn'}
        timed_damage = {**damage, 'elapsedMs': 2000, 'turn': 'turn'}
        extended = analyzer.summarize([timed_preview, timed_damage, {**timed_damage, 'turn': 'other'},
                                      {**timed_damage, 'elapsedMs': 4011}])['spellDamageCandidates']
        self.assertEqual(extended['statuses'], {'CandidateDiceDifference': 1, 'NoRecentPreview': 2})
        self.assertTrue(extended['cases'][0]['sameTurn'])


    def test_reduction_difference_is_counted_without_expected_damage_comparison(self):
        base = {'schema': 2, 'sessionId': 's', 'recordSequence': 1}
        rows = [{**base, 'kind': 'damage-observation', 'eventId': 'd', 'rollEventId': 'r', 'reportedDamage': 8,
                 'damageTrace': {'previewUnmodeledAdjustments': ['componentHalf'], 'components': [
                     {'rollResult': 1, 'reconstructionMatches': True, 'previewStaticDefenseMatches': False},
                     {'rollResult': 20, 'reconstructionMatches': True, 'previewStaticDefenseMatches': True},
                     {'previewStaticDefenseMatches': None, 'replayUnavailableReason': 'unverified grouping'}]}}]
        report = analyzer.summarize(rows)
        self.assertEqual(report['staticDefenseReplayDifferences'], 1)
        self.assertEqual(report['staticDefenseReplayComparedComponents'], 2)
        self.assertEqual(report['componentArithmeticDifferences'], 0)
        self.assertEqual(report['previewUnmodeledAdjustments'], {'componentHalf': 1})
        self.assertEqual(report['staticDefenseReplayUnavailable'], {'unverified grouping': 1})

    def test_spell_checks_and_invalid_state_deltas_stay_separate(self):
        rows = [
            {'kind': 'spell-preview', 'spellMetadata': {'parameterStatus': 'Expired'}, 'checkDetails': [
                {'kind': 'attack', 'status': 'Estimated', 'probability': .7},
                {'kind': 'save', 'status': 'Unavailable', 'probability': None, 'reason': 'DC expired'}]},
            {'kind': 'spell-observation', 'details': {'checkKind': 'save', 'sourceResolved': False}},
            {'kind': 'beta-comparison', 'status': 'InputsChanged', 'abDelta': 2, 'acDelta': 0}]
        report = analyzer.summarize(rows)
        self.assertEqual(report['spellCheckStatuses'], {'attack:Estimated': 1, 'save:Unavailable': 1})
        self.assertEqual(report['spellUnavailableReasons'], {'save:DC expired': 1})
        self.assertEqual(report['spellParameterStatuses'], {'Expired': 1})
        self.assertEqual(report['spellObservedChecks'], {'save': 1})
        self.assertEqual(report['spellUnresolvedSources'], 1)
        self.assertEqual(report['weaponNumericDeltasByStatus'], {'InputsChanged': 1})
        self.assertEqual(report['betaModelDifferences'], 0)

    def test_reference_differences_require_comparable_status(self):
        differences = [{'kind': 'attack', 'bonusDelta': 2, 'thresholdDelta': 0, 'rawRollProbabilityDelta': .1}]
        report = analyzer.summarize([
            {'kind': 'beta-preview', 'hcoReference': {'status': 'StateChanged', 'differences': differences}},
            {'kind': 'spell-preview', 'spellMetadata': {'hcoReference': {'status': 'ComparablePartialModel', 'differences': differences}}}])
        self.assertEqual(report['hcoReferenceStatuses'], {'StateChanged': 1, 'ComparablePartialModel': 1})
        self.assertEqual(report['hcoRawDifferences'], {'attack:bonusDelta': 1, 'attack:rawRollProbabilityDelta': 1})

    def test_legacy_damage_records_remain_readable(self):
        report = analyzer.summarize([{'schema': 1, 'kind': 'damage-observation', 'eventId': 'd'}])
        self.assertEqual(report['damageTraceRecords'], 0)
        self.assertEqual(report['staticDefenseReplayComparedComponents'], 0)

    def test_rotation_is_read_before_current_and_sessions_stay_separate(self):
        root = (Path(__file__).resolve().parents[1] / 'obj').resolve()
        folder = (root / ('diagnostic-test-' + uuid.uuid4().hex)).resolve()
        self.assertEqual(folder.parent, root)
        folder.mkdir(parents=True)
        self.addCleanup(shutil.rmtree, folder)
        current = Path(folder) / 'CombatPreview.diagnostics.jsonl'
        old = {'schema': 2, 'sessionId': 'old', 'recordSequence': 1, 'kind': 'observation', 'eventId': '1'}
        new = {'schema': 2, 'sessionId': 'new', 'recordSequence': 1, 'kind': 'damage-observation', 'eventId': '2', 'rollEventId': '1'}
        current.write_text(json.dumps(new), encoding='utf-8')
        Path(str(current) + '.prev').write_text(json.dumps(old), encoding='utf-8')
        rows = analyzer.read_rows(current)
        self.assertEqual([r['sessionId'] for r in rows], ['old', 'new'])
        self.assertEqual(analyzer.summarize(rows)['damageWithoutRoll'], 1)
        archive_path = Path(folder) / 'logs.zip'
        with zipfile.ZipFile(archive_path, 'w') as archive:
            archive.write(current, current.name)
            archive.write(Path(str(current) + '.prev'), current.name + '.prev')
        self.assertEqual(analyzer.read_rows(archive_path), rows)

    def test_health_projection_bounds_and_unknowns_are_not_success(self):
        rows = [
            {'kind': 'beta-preview', 'healthProjection': {'currentHp': 10, 'maximumHp': 20, 'temporaryHp': 5,
                'expectedHpLoss': 2, 'expectedTemporaryHpLoss': 5, 'approximate': True, 'status': 'Computed'}},
            {'kind': 'spell-preview', 'spellMetadata': {'healthProjection': {'currentHp': 10, 'maximumHp': 20, 'temporaryHp': 5,
                'expectedHpLoss': None, 'expectedTemporaryHpLoss': None}}},
            {'kind': 'beta-preview', 'healthProjection': {'currentHp': 10, 'maximumHp': 20, 'temporaryHp': 5,
                'expectedHpLoss': 11, 'expectedTemporaryHpLoss': 6, 'status': 'Computed'}},
        ]
        review = analyzer.health_projection_review(rows)
        self.assertEqual(review['counts']['invalidProjectionRecords'], 1)
        self.assertEqual(len(review['issues'][0]['issues']), 2)
        self.assertEqual(review['counts']['mainLossUnavailable'], 1)
        self.assertEqual(review['counts']['approximate'], 1)
        self.assertEqual(review['counts']['withTemporaryHp'], 3)

    def test_retained_health_and_final_state_are_not_absorption_measurement(self):
        projection = {'currentHp': 20, 'maximumHp': 20, 'temporaryHp': 10, 'expectedHpLoss': 0, 'expectedTemporaryHpLoss': 4}
        rows = [{'kind': 'observation', 'rawInputs': {'displayedInputs': {'healthProjection': projection}}},
                {'kind': 'spell-observation', 'details': {'frozenDisplayedInputs': {'healthProjection': projection},
                 'damageTrace': {'healthAtCompletion': {'currentHp': 20, 'maximumHp': 20, 'temporaryHp': 6}}}}]
        counts = analyzer.health_projection_review(rows)['counts']
        self.assertEqual(counts['retainedWeaponDisplay'], 1)
        self.assertEqual(counts['retainedSpellDisplay'], 1)
        self.assertEqual(counts['completedWithTemporaryHp'], 1)
        self.assertNotIn('actualAbsorbedTemporaryHp', counts)

    def test_performance_activity_separates_builds_and_source_modes(self):
        def row(mvid, trace, *stages):
            return {'kind': 'performance-window', 'runtime': {'modAssemblyMvid': mvid},
                    'performance': {'settings': {'traceCombatSources': trace}, 'frames': 10, 'over33ms': 1,
                                    'stages': [{'stage': stage, 'calls': 2, 'maximumMs': 4} for stage in stages]}}
        records = [row('new', True, 'preview-update'), row('new', True, 'weapon-first-target'),
                   row('new', True, 'weapon-first-target'), row('new', False, 'weapon-first-target'),
                   row('new', True, 'weapon-refresh', 'spell-target'), row('old', None, 'weapon-first-target')]
        groups = {(g['modAssemblyMvid'], g['targetPreviewActivity'], g['traceCombatSources']): g
                  for g in analyzer.performance_review(records)['windowsByPreviewActivity']}
        self.assertEqual(len(groups), 5)
        self.assertEqual(groups['new', 'NoTargetPreviewStage', True]['targetPreviewStages'], {})
        self.assertEqual(groups['new', 'Weapon', True]['targetPreviewStages']['weapon-first-target']['calls'], 4)
        self.assertEqual(groups['new', 'Weapon', False]['frames'], 10)
        self.assertIn(('new', 'WeaponAndSpell', True), groups)
        self.assertIn(('old', 'Weapon', None), groups)

    def test_attack_numeric_results_require_exact_compared_row_and_field(self):
        shown = {'rowAssociation': 'ComparableRow', 'attackLink': {'exactRuleIdentity': True}}
        row = {'kind': 'beta-comparison', 'status': 'ComparedPartialModel', 'displayedInputs': shown,
               'abDelta': 0, 'acDelta': 2, 'comparedFields': ['AB', 'AC']}
        counts = analyzer.attack_association_review([row, dict(row, status='InputsChanged'),
                                                   dict(row, comparedFields=['AC'])])['counts']
        self.assertEqual(counts['exactABMatch'], 1)
        self.assertEqual(counts['exactACDifference'], 2)
        self.assertEqual(counts['exactRowButInputsChanged'], 1)

    def test_performance_windows_preserve_slow_scope_and_do_not_sum_nested_ms(self):
        rows = [{'kind': 'performance-window', 'performance': {'frames': 100, 'over33ms': 2, 'over100ms': 1,
            'stages': [{'stage': 'parent', 'calls': 2, 'maximumMs': 12, 'maximumFrame': 77, 'gc0AtMaximum': 1},
                       {'stage': 'child', 'calls': 2, 'maximumMs': 10}]}},
            {'kind': 'performance-window', 'performance': {'frames': 50, 'fileQueueDropped': 7,
            'stages': [{'stage': 'parent', 'calls': 3, 'maximumMs': 4}], 'settings': {'manualScenario': True}}}]
        report = analyzer.performance_review(rows)
        self.assertEqual(report['windows'], 2)
        self.assertEqual(report['frames'], 150)
        self.assertEqual(report['stagesByMaximumMs'][0]['maximumMs'], 12)
        self.assertEqual(report['stagesByMaximumMs'][0]['calls'], 5)
        self.assertEqual(report['stagesByMaximumMs'][0]['maximumFrame'], 77)
        self.assertEqual(report['manualScenarioWindows'], 1)
        self.assertEqual(report['maximumFileQueueDropped'], 7)
        self.assertEqual(analyzer.performance_review([])['windows'], 0)
        self.assertIsNone(analyzer.performance_review([])['maximumFileQueueDropped'])

    def test_persistent_hco_difference_is_not_game_truth(self):
        rows = [{'kind': 'spell-preview', 'spellMetadata': {'hcoReference': {'differences': [
            {'kind': 'save', 'localPersistentSave': True, 'probabilityEquivalenceVerified': False,
             'localD20Model': {'afterRollDirections': [-1]}, 'rawRollProbabilityDelta': .1875}]}}}]
        review = analyzer.independent_reference_review(rows)
        self.assertEqual(review['authority'], 'ReferenceOnly')
        self.assertEqual(review['counts']['localPersistentSavePairs'], 1)
        self.assertEqual(review['counts']['localAdvancedRollPairs'], 1)
        self.assertEqual(review['counts']['probabilityEquivalenceNotVerified'], 1)
        self.assertNotIn('confirmedModelErrors', review)

    def test_exact_row_association_still_rejects_changed_conditions(self):
        rows = [{'kind': 'beta-comparison', 'status': 'InputsChanged', 'displayedInputs': {
            'attackLink': {'exactRuleIdentity': True, 'status': 'ExactCommandRuleAndWeapon', 'weaponOrdinal': 0},
            'inputAtAttackBegin': {'ac': 24}}}, {'kind': 'beta-comparison', 'status': 'UnmodeledAttack'}]
        review = analyzer.attack_association_review(rows)
        self.assertEqual(review['counts']['exactRowIdentity'], 1)
        self.assertEqual(review['counts']['exactRowButInputsChanged'], 1)
        self.assertEqual(review['counts']['frozenBeginInputs'], 1)
        self.assertEqual(review['linkStatuses']['LegacyOrLinkUnavailable'], 1)
        self.assertNotIn('confirmedModelErrors', review)

    def test_retained_value_difference_does_not_override_changed_conditions(self):
        rows = [{'kind': 'observation', 'recordSequence': 1, 'rawInputs': {'finalAB': 32, 'finalAC': 24,
            'displayedInputs': {'ab': 25, 'ac': 24, 'comparisonStatus': 'InputsChanged', 'rowAssociation': 'PreviousDisplayedRowOnly'}}},
            {'kind': 'observation', 'rawInputs': {'finalAB': 25, 'finalAC': 24, 'displayedInputs': {'ab': 25, 'ac': 24}}}]
        review = analyzer.retained_input_review(rows)
        self.assertEqual(review['counts']['abAcNumericallyDifferent'], 1)
        self.assertEqual(review['counts']['abAcNumericallyEqual'], 1)
        self.assertEqual(review['examples'][0]['actualAb'], 32)
        self.assertEqual(review['examples'][0]['verdict'], 'InputDifferenceOnlyNotConfirmedModelError')


if __name__ == '__main__':
    unittest.main()
