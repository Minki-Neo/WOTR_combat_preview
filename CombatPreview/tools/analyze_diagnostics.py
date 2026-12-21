"""Summarize local diagnostic logs without exposing unit/weapon names or raw rows."""
import math
import argparse
from collections import Counter
import json
from pathlib import Path
import zipfile


def spell_target_scaling(previews):
    terms = [term for row in previews
             for term in (((row.get('spellMetadata') or {}).get('spellDamage') or {}).get('terms') or [])
             if term.get('hpDamage') is True]
    scaled = [term for term in terms if isinstance(term.get('targetDurability'), (int, float))
              and term['targetDurability'] < 1]
    return {
        'areaDamageTerms': sum(term.get('isAreaDamage') is True for term in terms),
        'areaHalfTerms': len(scaled),
        'handlerOccurrences': dict(Counter(source.get('component', 'unknown') for term in scaled
                                          for source in term.get('areaHalfSources') or [])),
        'energyBonusTerms': sum(type(term.get('energyBonusPercent')) is int and term['energyBonusPercent'] != 0 for term in terms),
        'energyVulnerableTerms': sum(isinstance(term.get('energyVulnerability'), (int, float))
                                    and term['energyVulnerability'] > 1 for term in terms),
        'energyHandlerOccurrences': dict(Counter(source.get('component', 'unknown') for term in terms
                                                 for source in term.get('energyScalingSources') or [])),
        'unavailableReasons': dict(Counter(term['targetScalingUnavailableReason'] for term in terms
                                           if term.get('targetScalingUnavailableReason'))),
        'warning': 'Preview handler counts are repeated samples, not unique effects or verified damage matches.'
    }


def parameter_comparison_review(previews):
    valid = matching = different = invalid = unavailable = missing = 0
    for row in previews:
        comparison = (row.get('spellMetadata') or {}).get('readonlyParameterComparison')
        if not isinstance(comparison, dict):
            missing += 1
        elif comparison.get('available') is not True:
            unavailable += 1
        else:
            values = [comparison.get(key) for key in ('dcDelta', 'casterLevelDelta', 'rankBonusDelta')]
            if not all(type(value) in (int, float) and -float('inf') < value < float('inf') for value in values):
                invalid += 1
            else:
                valid += 1
                if all(value == 0 for value in values):
                    matching += 1
                else:
                    different += 1
    return {'validComparisons': valid, 'matchingNumericSamples': matching, 'differentNumericSamples': different,
            'invalidDeltaSamples': invalid, 'unavailableComparisons': unavailable, 'noComparisonSamples': missing,
            'warning': 'Repeated tracked-state parameter comparisons only. Matching DC/CL/rank does not validate complete spell outcomes, expected damage or all game handlers.'}


def conditional_save_review(previews):
    models = [check.get('d20Model') or {} for row in previews for check in row.get('checkDetails') or []
              if check.get('kind') == 'save']
    typed = [model for model in models if any(type(modifier.get('saveBonusDescriptor')) is int
             for modifier in model.get('modifiers') or [])]
    metadata = [row.get('spellMetadata') or {} for row in previews]
    return {'typedSaveChecks': len(typed), 'completeTypedSaveChecks': sum(model.get('complete') is True for model in typed),
            'incompleteTypedSaveChecks': sum(model.get('complete') is not True for model in typed),
            'inheritedParameterPreviews': sum(data.get('parameterSource') == 'inherited-source-parameters' for data in metadata),
            'inheritedIndependentComparisons': sum((data.get('readonlyParameterComparison') or {}).get('source')
                 == 'inherited-source-parameters' for data in metadata),
            'warning': 'Repeated preview/check samples. Typed bonus presence and parameter provenance do not validate actual save odds or damage.'}


def area_scheduling(previews):
    entries = [(row.get('spellMetadata') or {}).get('areaScheduling') for row in previews]
    entries = [entry for entry in entries if isinstance(entry, dict)
               and type(entry.get('targetCount')) is int and entry['targetCount'] > 1]
    times = sorted(entry['computeMsBeforeLogging'] for entry in entries
                   if type(entry.get('computeMsBeforeLogging')) in (int, float)
                   and 0 <= entry['computeMsBeforeLogging'] < float('inf'))
    return {
        'samples': len(entries), 'timedSamples': len(times),
        'maxTargetComputeMs': max(times, default=None),
        'meanTargetComputeMs': sum(times) / len(times) if times else None,
        'targetOver4ms': sum(value > 4 for value in times),
        'targetOver16ms': sum(value > 16 for value in times),
        'maxPending': max((entry.get('pendingAfterTarget', 0) for entry in entries), default=0),
        'maxRecordedProcessedThisFrame': max((entry.get('processedThisFrame', 0) for entry in entries), default=0),
        'warning': 'Rate-limited preview samples; target timing excludes logging and is not full-frame CPU or FPS.'
    }


def read_rows(path):
    if zipfile.is_zipfile(path):
        with zipfile.ZipFile(path) as archive:
            candidates = [i for i in archive.infolist() if i.filename.lower().endswith('/combatpreview.diagnostics.jsonl')
                          or i.filename.lower() == 'combatpreview.diagnostics.jsonl']
            if len(candidates) != 1:
                raise ValueError('Expected exactly one current diagnostics JSONL file in the ZIP')
            current = candidates[0]
            previous = [i for i in archive.infolist() if i.filename.lower() == current.filename.lower() + '.prev']
            if len(previous) > 1:
                raise ValueError('Duplicate rotated diagnostic files')
            selected = previous + [current]
            if sum(i.file_size for i in selected) > 33554432:
                raise ValueError('Diagnostic input exceeds the 32 MiB analysis limit')
            content = '\n'.join(archive.read(i).decode('utf-8-sig') for i in selected)
    else:
        previous = Path(str(path) + '.prev')
        selected = ([previous] if previous.exists() else []) + [path]
        if sum(p.stat().st_size for p in selected) > 33554432:
            raise ValueError('Diagnostic input exceeds the 32 MiB analysis limit')
        content = '\n'.join(p.read_text(encoding='utf-8-sig') for p in selected)
    rows = [json.loads(line) for line in content.splitlines() if line.strip()]
    if not rows:
        raise ValueError('No diagnostic records; an empty log is not a successful observation test')
    if any(not isinstance(r, dict) or r.get('schema') not in (1, 2) for r in rows):
        raise ValueError('Unsupported diagnostic schema')
    return rows


def spell_damage_candidates(previews, observations):
    """Pair nearby records for review, retaining the uncertainty of timing-based matches."""
    from bisect import bisect_right
    import re

    by_identity = {}
    for preview in previews:
        metadata = preview.get('spellMetadata') or {}
        identity = tuple(preview.get(k) for k in ('sessionId', 'attacker', 'target', 'weapon'))
        if all(identity) and isinstance(preview.get('elapsedMs'), int) and metadata.get('spellDamage'):
            by_identity.setdefault(identity, []).append(preview)
    for records in by_identity.values():
        records.sort(key=lambda row: row['elapsedMs'])

    statuses = Counter()
    cases = []
    casts = set()
    for observation in observations:
        detail = observation.get('details') or {}
        if detail.get('checkKind') != 'damage':
            continue
        identity = tuple(observation.get(k) for k in ('sessionId', 'attacker', 'target')) + (detail.get('abilityInstanceId'),)
        timestamp = observation.get('elapsedMs')
        if not all(identity) or not detail.get('castContextId') or not isinstance(timestamp, int):
            statuses['MissingCastIdentity'] += 1
            continue
        casts.add((identity[0], detail['castContextId'], identity[2]))
        records = by_identity.get(identity, [])
        index = bisect_right(records, timestamp, key=lambda row: row['elapsedMs']) - 1
        # Projectile travel can exceed the tight hover window. Allow up to 4s
        # only when the same turn is independently identified on both records.
        same_turn = (index >= 0 and observation.get('turn') not in (None, '', 'none', 'unknown')
                     and observation.get('turn') == records[index].get('turn'))
        if index < 0 or timestamp - records[index]['elapsedMs'] > (4000 if same_turn else 1500):
            statuses['NoRecentPreview'] += 1
            continue
        preview = records[index]
        metadata = preview['spellMetadata']
        if not detail.get('blueprintId') or metadata.get('blueprintId') != detail['blueprintId']:
            statuses['BlueprintMismatch'] += 1
            continue
        damage = metadata['spellDamage']
        trace = detail.get('damageTrace') or {}
        terms = damage.get('terms', [])
        parts = trace.get('components', [])
        if (damage.get('scanTruncated') or trace.get('componentsTruncated')
                or len(terms) != 1 or len(parts) != 1
                or terms[0].get('branchCandidate') or terms[0].get('path') != 'cast'
                or terms[0].get('hpDamage') is not True
                or terms[0].get('unavailableReason')):
            statuses['ComplexDamageShape'] += 1
            continue
        term, part = terms[0], parts[0]
        if term.get('damageType') != part.get('kind'):
            statuses['DamageKindMismatch'] += 1
            continue
        match = re.fullmatch(r'(\d+)d(\d+)', str(part.get('diceModified') or part.get('diceBase')), re.IGNORECASE)
        if not match or type(term.get('dice')) is not int or type(term.get('sides')) is not int:
            statuses['DiceNotComparable'] += 1
            continue
        actual_dice = tuple(map(int, match.groups()))
        status = 'CandidateDiceMatch' if actual_dice == (term['dice'], term['sides']) else 'CandidateDiceDifference'
        statuses[status] += 1
        if len(cases) < 32:
            cases.append({
                'status': status, 'previewSequence': preview.get('recordSequence'),
                'observationSequence': observation.get('recordSequence'), 'sessionId': identity[0],
                'castContextId': detail['castContextId'], 'ageMs': timestamp - preview['elapsedMs'],
                'sameTurn': same_turn,
                'previewDice': [term['dice'], term['sides']], 'actualDice': actual_dice,
                'previewBonus': term.get('bonus'), 'actualBonus': part.get('bonus'),
                'actualTargetRelatedBonus': part.get('bonusTargetRelated'),
                'actualTotalStoredBonus': part['bonus'] + part['bonusTargetRelated']
                    if type(part.get('bonus')) is int and type(part.get('bonusTargetRelated')) is int else None,
                'previewDamageSources': term.get('additionalDamageSources'),
                'actualDamageModifiers': part.get('damageModifiers'),
                'observedReduction': part.get('reduction'), 'observedFinal': part.get('finalValue')
            })
    return {'statuses': dict(statuses), 'castTargetGroups': len(casts), 'cases': cases,
            'warning': 'Nearby previews are candidates. Dice differences do not establish a model error.'}


def probability_review(rows):
    """Readiness and observed rerolls; no inference of advantage from a buff name."""
    previews = [r for r in rows if r.get('kind') == 'spell-preview']
    damage_previews = [r for r in previews if any(
        term.get('hpDamage') is True for term in ((r.get('spellMetadata') or {}).get('spellDamage') or {}).get('terms', []))]
    groups = {}
    for row in previews:
        key = tuple(row.get(k) for k in ('sessionId', 'attacker', 'target', 'weapon', 'turn'))
        if all(key) and type(row.get('elapsedMs')) is int:
            groups.setdefault(key, []).append(row)
    regressions, recoveries = [], 0
    for group in groups.values():
        group.sort(key=lambda row: row['elapsedMs'])
        for previous, current in zip(group, group[1:]):
            before, after = previous.get('spellMetadata') or {}, current.get('spellMetadata') or {}
            left = (before.get('healthProjection') or {}).get('expectedHpLoss')
            right = (after.get('healthProjection') or {}).get('expectedHpLoss')
            recoveries += left is None and right is not None
            if before.get('parameterStatus') in ('Current', 'ReadOnlyCalculated') and after.get('parameterStatus') == 'StateChanged':
                regressions.append({'beforeSequence': previous.get('recordSequence'), 'afterSequence': current.get('recordSequence'),
                    'gapMs': current['elapsedMs'] - previous['elapsedMs'], 'inputStampChanged': before.get('inputStamp') != after.get('inputStamp'),
                    'beforeHpLoss': left, 'afterHpLoss': right})
    saves = [r for r in rows if r.get('kind') == 'spell-observation' and (r.get('details') or {}).get('checkKind') == 'save']
    multiple = [r for r in saves if len((r.get('details') or {}).get('rollHistory') or []) > 1]
    dice_traces = []
    for row in rows:
        if row.get('kind') == 'spell-observation':
            details = row.get('details') or {}
            trace = details.get('d20') or (details.get('visibility') or {}).get('d20')
            kind = details.get('checkKind')
        elif row.get('kind') in ('observation', 'unassociated-observation'):
            trace = (row.get('visibility') or {}).get('d20')
            kind = 'weapon'
        else:
            continue
        if trace:
            dice_traces.append({'recordSequence': row.get('recordSequence'), 'kind': kind, **trace})
    timelines = [r.get('spellMetadata', {}).get('hoverReadiness') for r in previews]
    timelines = [timeline for timeline in timelines if timeline]
    latency = [timeline['firstHpProjectionReadyMs'] for timeline in timelines
               if type(timeline.get('firstHpProjectionReadyMs')) in (int, float)]
    parameter_differences = [r for r in previews if (r.get('spellMetadata', {}).get('readonlyParameterComparison') or {}).get('available')
                             and any((r['spellMetadata']['readonlyParameterComparison'].get(key) or 0) != 0
                                     for key in ('dcDelta', 'casterLevelDelta', 'rankBonusDelta'))]
    return {
        'directDamagePreviews': len(damage_previews),
        'directDamageHpProjectionMissing': sum((r.get('spellMetadata', {}).get('healthProjection') or {}).get('expectedHpLoss') is None for r in damage_previews),
        'sameIdentityMissingToAvailable': recoveries,
        'sameIdentityParameterRegressions': regressions[:16],
        'observedSaveRolls': len(saves), 'observedSaveMultiRolls': len(multiple),
        'saveStatModifierTraces': sum((r.get('details') or {}).get('statModifiers') is not None for r in saves),
        'saveStatModifierSources': dict(Counter(entry.get('source') or 'unlabelled' for r in saves
            for entry in ((r.get('details') or {}).get('statModifiers') or {}).get('entries', []))),
        'multiRollPersistentFlags': dict(Counter(str(r['details'].get('persistent')) for r in multiple)),
        'multiRollCases': [{'recordSequence': r.get('recordSequence'), 'rollHistory': r['details'].get('rollHistory'),
                          'keptDie': r['details'].get('die'), 'persistent': r['details'].get('persistent'),
                          'rerollSourcesLogged': bool(r['details'].get('rerolls') or (r['details'].get('d20') or {}).get('sources'))} for r in multiple[:16]],
        'd20SourceTraces': len(dice_traces),
        'd20SourceKinds': dict(Counter(trace['kind'] for trace in dice_traces)),
        'd20SourceCases': [trace for trace in dice_traces if trace.get('sources') or trace.get('replaceOneWithMax')][:16],
        'hoverTimelineSamples': len(timelines),
        'maximumObservedHpReadinessMs': max(latency, default=None),
        'readonlyParameterDifferenceCases': [{'recordSequence': r.get('recordSequence'),
            **r['spellMetadata']['readonlyParameterComparison']} for r in parameter_differences[:16]],
        'parameterFallbackReasons': dict(Counter(r.get('spellMetadata', {}).get('parameterFallbackReason') for r in previews
                                                if r.get('spellMetadata', {}).get('parameterFallbackReason'))),
        'warning': 'Unavailable HP is not zero damage. Roll history alone does not identify the source or certify advantage. Refresh transitions are sampled logs, not a cursor-event trace.'
    }


def separate_first_hit_damage(preview, events):
    mark = preview.get('firstHitMark') or {}
    if mark.get('rowMeanIncludesDamage') is not False:
        return 0
    normalize = lambda value: str(value or '').replace('-', '').lower()
    source = normalize(mark.get('damageSourceBlueprintId'))
    dice, sides = mark.get('dice'), mark.get('sides')
    if not source or type(dice) is not int or dice < 1 or type(sides) is not int or sides < 1:
        return 0
    matches = []
    for event in events:
        trace = event.get('damageTrace') or {}
        parts = trace.get('components') or []
        values = [part.get('finalValue') for part in parts]
        if (trace.get('componentsTruncated') is not False or trace.get('difficultyModifier') != 1
                or trace.get('redirectedDamage') != 0 or any(type(value) is not int or value < 0 for value in values)
                or sum(values) != event.get('reportedDamage')):
            continue
        for part in parts:
            if (part.get('kind') == mark.get('kind') and part.get('diceModified') == f'{dice}d{sides}'
                    and normalize((part.get('sourceFact') or {}).get('id')) == source):
                matches.append(part['finalValue'])
    return matches[0] if len(matches) == 1 else 0


def effective_weapon_hit_branch(roll):
    if roll.get('criticalConfirmed') is False:
        return 'NormalHit'
    if roll.get('criticalConfirmed') is not True:
        return None
    negated = (roll.get('rawInputs') or {}).get('fortificationNegatedCritical')
    if type(negated) is bool:
        return 'NormalHit' if negated else 'CriticalHit'
    return None


def observed_weapon_hit_branches(roll, traces):
    branches = {trace.get('weaponHitBranch') for trace in traces} & {'NormalHit', 'CriticalHit'}
    observed = effective_weapon_hit_branch(roll)
    if observed is not None:
        branches.add(observed)
    return branches


def weapon_roll_damage_review(rows):
    def number(value):
        return type(value) in (int, float) and -float('inf') < value < float('inf')
    def identity(value):
        return str(value).split(':', 1)[0] if value is not None else None
    previews = {(row.get('sessionId'), row.get('previewId')): row for row in rows if row.get('kind') == 'beta-preview'}
    rolls = {(row.get('sessionId'), str(row.get('eventId'))): row for row in rows if row.get('kind') == 'observation'}
    grouped = {}
    for row in rows:
        if row.get('kind') == 'damage-observation' and row.get('hasWeaponAttack') is True and row.get('rollEventId'):
            key = (row.get('sessionId'), str(row['rollEventId']), identity(row.get('target')))
            grouped.setdefault(key, []).append(row)
    checked = explained = roll_review_count = 0
    roll_cases = []
    for row in rolls.values():
        visibility = row.get('visibility') or {}
        d20 = visibility.get('d20') or {}
        die, ab, ac = d20.get('result'), row.get('ab'), row.get('ac')
        if row.get('isFake') is True or type(row.get('hit')) is not bool or row.get('rolled') is not True or type(die) is not int or not 1 <= die <= 20 or not number(ab) or not number(ac):
            continue
        checked += 1
        ac_pass = die == 20 or die > 1 and die + ab >= ac
        if ac_pass == row.get('hit'):
            continue
        known_miss = visibility.get('concealmentPassed') is False or (visibility.get('hitMirrorImageIndex') or 0) > 0
        if ac_pass and known_miss:
            explained += 1
            continue
        roll_review_count += 1
        if len(roll_cases) < 16:
            roll_cases.append({'sessionId': row.get('sessionId'), 'recordSequence': row.get('recordSequence'),
                'eventId': row.get('eventId'), 'die': die, 'ab': ab, 'ac': ac, 'hit': row.get('hit'),
                'acOnlyPass': ac_pass, 'rollHistory': d20.get('history'), 'signedRerollCount': d20.get('signedRerollCount'),
                'resultOverride': d20.get('resultOverride'), 'attackResult': visibility.get('attackResult'),
                'status': 'ReviewSpecialRuleOrArithmetic'})
    damage_cases = []
    unavailable = Counter()
    compared = outlier_count = adjusted_count = excluded_total = 0
    for (session, roll_id, target), events in grouped.items():
        roll = rolls.get((session, roll_id))
        if not roll or identity(roll.get('target')) != target or roll.get('hit') is not True:
            unavailable['NoAssociatedLandedRoll'] += 1
            continue
        traces = [event.get('damageTrace') or {} for event in events]
        ids = {trace.get('previewId') for trace in traces}
        preview = previews.get((session, next(iter(ids)))) if len(ids) == 1 else None
        if not preview or identity(preview.get('betaActorId')) != identity(roll.get('attacker')) or identity(preview.get('betaTargetId')) != target or identity(preview.get('betaWeaponId')) != identity(roll.get('weapon')):
            unavailable['NoAssociatedPreviewIdentity'] += 1
            continue
        indices = {trace.get('previewRowIndex') for trace in traces}
        index = next(iter(indices)) if len(indices) == 1 else None
        exact_index = type(index) is int
        if not exact_index:
            index = roll.get('attackIndex')
        model_rows = preview.get('rows') or []
        if type(index) is not int or index < 0 or index >= len(model_rows):
            unavailable['PreviewRowUnavailable'] += 1
            continue
        model = model_rows[index]
        branches = observed_weapon_hit_branches(roll, traces)
        if len(branches) > 1:
            unavailable['EffectiveCriticalOutcomeConflict'] += 1
            continue
        effective = next(iter(branches), None)
        if effective is None and roll.get('criticalConfirmed') is True:
            unavailable['EffectiveCriticalOutcomeUnavailable'] += 1
            continue
        critical = effective == 'CriticalHit'
        mean_basis = 'Critical' if critical else 'Normal'
        mean = model.get('meanOnCriticalHitAfterDefense' if critical else 'meanOnNormalHitAfterDefense')
        if mean is None:
            if critical:
                unavailable['CriticalMeanNotLogged'] += 1
                continue
            mean = model.get('meanOnHitAfterDefense')
            mean_basis = 'LegacyConditionalIncludingCriticalChance'
        actuals = [event.get('reportedDamage') for event in events]
        if not number(mean) or mean < 0 or not all(number(value) and value >= 0 for value in actuals):
            unavailable['DamageOrConditionalMeanUnavailable'] += 1
            continue
        compared += 1
        actual = sum(actuals)
        separately_modeled = separate_first_hit_damage(preview, events)
        if separately_modeled:
            adjusted_count += 1
            excluded_total += separately_modeled
        row_damage = actual - separately_modeled
        outlier = row_damage > 0 if mean == 0 else row_damage > 2 * mean or row_damage < .25 * mean
        if outlier:
            outlier_count += 1
        if outlier and len(damage_cases) < 24:
            damage_cases.append({'sessionId': session, 'rollEventId': roll_id, 'previewId': next(iter(ids)),
                'recordSequences': [event.get('recordSequence') for event in events], 'damageEventCount': len(events),
                'actualDamageSum': actual, 'rowComparableDamage': row_damage,
                'separatelyModeledFirstHitDamage': separately_modeled, 'previewMeanOnHit': mean, 'meanBasis': mean_basis, 'previewChanceWeightedExpected': model.get('expectedAfterDefense'),
                'previewHitChance': model.get('hit'), 'ratioToMeanOnHit': row_damage / mean if mean else None,
                'previewDamageComponents': preview.get('damageComponents'),
                'actualComponentTraces': [{'recordSequence': event.get('recordSequence'), 'eventId': event.get('eventId'),
                    'difficultyModifier': (event.get('damageTrace') or {}).get('difficultyModifier'),
                    'components': [{key: part.get(key) for key in ('kind', 'diceBase', 'diceModified', 'bonus', 'rollResult',
                        'valueWithoutReduction', 'reduction', 'finalValue', 'precision', 'sneak', 'criticalApplied')}
                        for part in (event.get('damageTrace') or {}).get('components') or []]} for event in events],
                'previewRowIndex': index, 'rowAssociation': 'RecordedRow' if exact_index else 'AttackIndexCandidate',
                'comparisonStatuses': sorted({str(trace.get('previewComparisonStatus')) for trace in traces}),
                'd20': (roll.get('visibility') or {}).get('d20'), 'status': 'OutlierCandidateNotConfirmedError'})
    return {'checkedActualRolls': checked, 'explainedConcealmentOrImageMisses': explained,
        'rollReviewCaseCount': roll_review_count, 'rollReviewCases': roll_cases, 'damageGroupsWithConditionalMean': compared,
        'firstHitDamageAdjustedGroups': adjusted_count, 'firstHitDamageExcludedTotal': excluded_total,
        'damageUnavailableReasons': dict(unavailable), 'damageOutlierCount': outlier_count, 'damageOutlierCandidates': damage_cases,
        'warning': 'Damage events are grouped by attack roll and target; outliers use conditional hit mean, not hit-weighted expectation. Critical means and unmatched identities are excluded. Candidate row/state changes, variance, extra damage and difficulty require review; a single outlier or roll does not validate or invalidate a probability.'}


def weapon_primary_bonus_review(rows):
    """A final damage event exposes target-related bonuses omitted by WeaponStats."""
    counts, cases = Counter(), []
    rolls = {(row.get('sessionId'), row.get('eventId')): row for row in rows
             if row.get('kind') == 'observation'}
    for row in rows:
        if row.get('kind') != 'damage-observation' or row.get('hasWeaponAttack') is not True:
            continue
        roll = rolls.get((row.get('sessionId'), row.get('rollEventId')))
        if not roll or roll.get('hit') is not True:
            continue
        trace = row.get('damageTrace') or {}
        shown = trace.get('displayedInputs') or {}
        begin = shown.get('inputAtAttackBegin') or {}
        if (shown.get('attackLink') or {}).get('exactRuleIdentity') is not True:
            continue
        if any(str(row.get(key) or '').split(':', 1)[0] != str(begin.get(other) or '')
               for key, other in (('attacker', 'actorId'), ('target', 'targetId'), ('weapon', 'weaponId'))):
            continue
        predicted = begin.get('damageComponents') or []
        actual = trace.get('components') or []
        if not predicted or not actual or trace.get('componentsTruncated'):
            continue
        before, after = predicted[0], actual[0]
        if before.get('primaryWeaponDamage') is False or before.get('kind') != after.get('kind'):
            continue
        if not all(type(value) is int for value in (before.get('bonus'), after.get('bonus'), after.get('bonusTargetRelated'))):
            continue
        total = after['bonus'] + after['bonusTargetRelated']
        delta = total - before['bonus']
        status = 'candidateTotalMatches' if delta == 0 else 'candidateTotalDiffers'
        counts[status] += 1
        if len(cases) < 48:
            cases.append({'recordSequence': row.get('recordSequence'), 'rollEventId': row.get('rollEventId'),
                          'previewComparisonStatus': trace.get('previewComparisonStatus'),
                          'predictedBonus': before['bonus'], 'actualWeaponStatsBonus': after['bonus'],
                          'actualTargetRelatedBonus': after['bonusTargetRelated'], 'actualTotalBonus': total, 'delta': delta})
    return {'counts': dict(counts), 'examples': cases,
            'warning': 'Attack-begin candidate versus completed primary component; later state and packet changes remain possible.'}


def weapon_damage_source_review(rows, use_attack_begin=False):
    """Compare retained packets under one exactly associated weapon roll."""
    def source_identity(source):
        blueprint = str(source.get('blueprintId') or source.get('id') or '').replace('-', '').lower()
        return blueprint, source.get('instanceId')

    def entity_identity(value):
        return str(value).split(':', 1)[0] if value else None

    counts, examples, observed_only = Counter(), [], []
    seen, groups = set(), {}
    rolls = {(row.get('sessionId'), row.get('eventId')): row for row in rows if row.get('kind') == 'observation'}
    for row in rows:
        if row.get('kind') != 'damage-observation' or row.get('hasWeaponAttack') is not True:
            continue
        key = (row.get('sessionId'), row.get('eventId'))
        if key[1] is None or key in seen:
            continue
        seen.add(key)
        roll_id = row.get('rollEventId')
        if not roll_id:
            counts['rollIdUnavailable'] += 1
            continue
        # Redirected or follow-up damage can carry the original roll ID.
        group = (key[0], roll_id, *(entity_identity(row.get(field)) for field in ('attacker', 'target', 'weapon')))
        groups.setdefault(group, []).append(row)

    for (session, roll_id, actor, target, weapon), events in groups.items():
        traces = [row.get('damageTrace') or {} for row in events]
        shown = [trace.get('displayedInputs') or {} for trace in traces]
        if use_attack_begin:
            begin = [d.get('inputAtAttackBegin') or {} for d in shown]
            if any((d.get('attackLink') or {}).get('exactRuleIdentity') is not True or b.get('damageKnown') is not True
                   or not isinstance(b.get('damageComponents'), list) for d, b in zip(shown, begin)):
                counts['noExactAttackBeginDamage'] += 1
                continue
            traces = [dict(t, previewId='attack-begin:' + str(roll_id),
                           previewRowIndex=d['attackLink'].get('weaponOrdinal')) for t, d in zip(traces, shown)]
            shown = [dict(b, inputSignature=b.get('signature')) for b in begin]
        elif any(trace.get('previewComparisonStatus') != 'ComparedPartialModel'
                 or display.get('rowAssociation') != 'ComparableRow'
                 or (display.get('attackLink') or {}).get('exactRuleIdentity') is not True
                 for trace, display in zip(traces, shown)):
            counts['noExactComparableRow'] += 1
            continue
        if not all((actor, target, weapon)) or any(
                tuple(entity_identity(display.get(field)) for field in ('actorId', 'targetId', 'weaponId'))
                != (actor, target, weapon) for display in shown):
            counts['differentOrUnavailableAttackIdentity'] += 1
            continue
        references = {(trace.get('previewId'), trace.get('previewRowIndex'), display.get('inputSignature'))
                      for trace, display in zip(traces, shown)}
        preview, index, _ = next(iter(references))
        if len(references) != 1 or not preview or type(index) is not int:
            counts['inconsistentOrUnavailablePreviewRow'] += 1
            continue
        if any(trace.get('componentsTruncated') is not False or not trace.get('components') for trace in traces):
            counts['componentTraceIncomplete'] += 1
            continue
        counts['comparedRollGroups'] += 1
        if len(events) > 1:
            counts['multiPacketRollGroups'] += 1
        packets_by_source = {}
        for packet, trace in enumerate(traces):
            for part in trace['components']:
                source = source_identity(part.get('sourceFact') or {})
                if all(source):
                    packets_by_source.setdefault(source, {}).setdefault(packet, []).append(part)

        def record(status, blueprint, expected, matched, observed_only_source=False):
            counts[status] += 1
            destination = observed_only if observed_only_source else examples
            if len(destination) >= 20:
                return
            example = {'sessionId': session, 'rollEventId': roll_id,
                'recordSequences': [row.get('recordSequence') for row in events],
                'previewId': preview, 'previewRowIndex': index, 'sourceBlueprintId': blueprint, 'status': status,
                'previewBaseDice': expected, 'observedBaseDice': [p.get('diceBase') for p in matched]}
            if observed_only_source:
                fields = ('kind', 'diceModified', 'valueWithoutReduction', 'reduction', 'finalValue')
                example['observedComponents'] = [{field: part.get(field) for field in fields} for part in matched]
            destination.append(example)

        recorded_branches = observed_weapon_hit_branches(rolls.get((session, roll_id), {}), traces)
        if len(recorded_branches) > 1:
            counts['weaponHitBranchConflict'] += 1
            continue
        actual_branch = next(iter(recorded_branches), None)
        opening_states = {trace.get('weaponOpeningAttack') for trace in traces
                          if type(trace.get('weaponOpeningAttack')) is bool}
        if len(opening_states) > 1:
            counts['openingAttackStateConflict'] += 1
            continue
        opening_attack = next(iter(opening_states), None)
        display = shown[0]
        preview_parts = {}
        traced_preview_sources = False
        for component in display.get('damageComponents') or []:
            source = source_identity(component.get('sourceFact') or {})
            if not all(source):
                continue
            traced_preview_sources = True
            if (component.get('hitCycleThreshold') or 0) > 0 and source not in packets_by_source:
                counts['hitCycleSourceNotObservedOrNotDue'] += 1
                continue
            if component.get('firstHitOnly') is True and opening_attack is not True and source not in packets_by_source:
                counts['firstHitSourceNotObservedOrAlreadySpent'] += 1
                continue
            if component.get('openingAttackOnly') is True and opening_attack is not True:
                counts['openingAttackUnavailable' if opening_attack is None else 'sourceInactiveAfterOpeningAttack'] += 1
                continue
            gate = component.get('weaponBranch', 'AnyHit')
            if gate != 'AnyHit':
                if actual_branch is None or gate not in ('NormalHit', 'CriticalHit'):
                    counts['weaponHitBranchUnavailable'] += 1
                    continue
                if gate != actual_branch:
                    counts['perHitSourceInactiveOnObservedBranch'] += 1
                    continue
            preview_parts.setdefault(source, []).append(component)
        for (blueprint, instance), components in preview_parts.items():
            packets = packets_by_source.get((blueprint, instance), {})
            if len(components) != 1 or not packets or any(len(parts) != 1 for parts in packets.values()):
                counts['perHitSourceMissingOrAmbiguousInRoll'] += 1
                continue
            model = components[0]
            formula = f"{model['rolls']}d{model['sides']}" if type(model.get('rolls')) is int and type(model.get('sides')) is int else None
            matched = [parts[0] for parts in packets.values()]
            if formula is None or not all(isinstance(part.get('diceBase'), str) and part['diceBase'] for part in matched):
                counts['perHitBaseDiceUnavailable'] += 1
                continue
            identical = all(part['diceBase'].lower() == formula and part.get('kind') == model.get('kind') for part in matched)
            record('perHitSourceAndBaseDiceMatch' if identical else 'perHitBaseDiceReview', blueprint, formula, matched)
        mark = display.get('firstHitMark') or {}
        blueprint, _ = source_identity({'id': mark.get('damageSourceBlueprintId')})
        if all(isinstance(d.get('damageComponents'), list) and d.get('damageKnown') is True for d in shown):
            # Include conditional sources even if inactive in this branch. Do not
            # count a changed instance of a known blueprint as a missing effect.
            modeled_blueprints = {
                source_identity(component.get('sourceFact') or {})[0]
                for displayed in shown for component in displayed['damageComponents']
            }
            modeled_blueprints.add(blueprint)
            for (observed_blueprint, _), packets in packets_by_source.items():
                if observed_blueprint in modeled_blueprints:
                    continue
                matched = [part for parts in packets.values() for part in parts]
                record('observedSourceMissingFromRetainedPreview', observed_blueprint, None, matched,
                       observed_only_source=True)
        if blueprint and mark.get('rowMeanIncludesDamage') is False:
            matched = [part for trace in traces for part in trace['components']
                       if source_identity(part.get('sourceFact') or {})[0] == blueprint]
            if len(matched) > 1:
                record('firstHitMarkMultiplicityReview', blueprint, None, matched)
            elif (len(matched) == 1 and type(mark.get('dice')) is int and type(mark.get('sides')) is int
                  and isinstance(matched[0].get('diceBase'), str) and matched[0]['diceBase']):
                formula = f"{mark['dice']}d{mark['sides']}"
                identical = matched[0]['diceBase'].lower() == formula and matched[0].get('kind') == mark.get('kind')
                record('firstHitMarkSourceAndBaseDiceMatch' if identical else 'firstHitMarkBaseDiceReview', blueprint, formula, matched)
            else:
                counts['firstHitMarkNotObservedInRetainedRoll'] += 1
        if not traced_preview_sources and not blueprint:
            counts['noTracedPreviewSources'] += 1
    return {'counts': dict(counts), 'examples': examples, 'observedOnlyExamples': observed_only,
            'scope': (('Attack-start model; changes during attack callbacks may alter damage. '
                       if use_attack_begin else 'Retained displayed model. ') +
                      'Exact retained rolls grouped by attacker, target and weapon. Matches cover source and base dice/kind. '
                      'Observed-only sources are review candidates; they can represent triggered effects or missing source metadata. '
                      'Unseen or rate-limited packets remain unknown.')}


def raw_evidence_coverage(rows):
    attacks = [row.get('rawInputs') or {} for row in rows if row.get('kind') == 'observation']
    traces = [row.get('damageTrace') or {} for row in rows if row.get('kind') == 'damage-observation']
    spells = [row.get('details') or {} for row in rows if row.get('kind') == 'spell-observation']
    traces += [detail.get('damageTrace') or {} for detail in spells if detail.get('checkKind') == 'damage']
    raw_counters = [row.get('rawRateLimitedRecords') for row in rows if type(row.get('rawRateLimitedRecords')) is int]
    return {'attackRowsWithFinalRawInputs': sum(raw.get('version') == 1 for raw in attacks),
        'attackRowsWithCapturedACModifiers': sum(isinstance((raw.get('armorClassRule') or {}).get('statModifiersAtTheMoment'), dict) for raw in attacks),
        'damageRowsWithCompletionDefense': sum(isinstance(trace.get('defenseAtCompletion'), dict) for trace in traces),
        'weaponRowsWithRetainedDisplay': sum(isinstance(raw.get('displayedInputs'), dict) for raw in attacks),
        'spellRowsWithFrozenDisplay': sum(isinstance(detail.get('frozenDisplayedInputs'), dict) for detail in spells),
        'rowsWithRawBudgetCounter': len(raw_counters), 'maxRawDroppedCounter': max(raw_counters, default=None),
        'warning': 'Coverage is per retained row and can include the same event in multiple logs. Nonzero coverage is not exhaustive provenance or numerical correctness; inspect captureFailure, omitted/truncated fields and raw rate-limit counters.'}


def health_projection_review(rows):
    """Review bounds/coverage, never compare a full-sequence mean to one hit."""
    def finite(value):
        return type(value) in (int, float) and math.isfinite(value)
    counts, issues, bases = Counter(), [], Counter()
    def review(value, row, source):
        if not isinstance(value, dict):
            return
        counts[source] += 1
        bases[value.get('basis', 'unspecified')] += 1
        hp, maximum, temp = (value.get(k) for k in ('currentHp', 'maximumHp', 'temporaryHp'))
        body, absorbed = value.get('expectedHpLoss'), value.get('expectedTemporaryHpLoss')
        problems = []
        if finite(temp) and temp > 0:
            counts['withTemporaryHp'] += 1
        if value.get('approximate') is True:
            counts['approximate'] += 1
        if body is None:
            counts['mainLossUnavailable'] += 1
        if absorbed is None:
            counts['temporaryLossUnavailable'] += 1
        for name, number, cap in [('expectedHpLoss', body, min(hp, maximum) if finite(hp) and finite(maximum) else None),
                                  ('expectedTemporaryHpLoss', absorbed, temp)]:
            if number is not None and (not finite(number) or number < -1e-8 or finite(cap) and number > max(0, cap) + 1e-8):
                problems.append(name + '-outside-resource-bounds')
        if value.get('status') == 'Computed' and (body is None or absorbed is None):
            problems.append('computed-projection-missing-loss')
        if problems:
            counts['invalidProjectionRecords'] += 1
            if len(issues) < 20:
                issues.append({'sessionId': row.get('sessionId'), 'recordSequence': row.get('recordSequence'),
                               'source': source, 'issues': problems, 'healthProjection': value})
    for row in rows:
        if row.get('kind') == 'beta-preview':
            review(row.get('healthProjection'), row, 'weaponPreview')
        if row.get('kind') == 'spell-preview':
            review((row.get('spellMetadata') or {}).get('healthProjection'), row, 'spellPreview')
        if row.get('kind') == 'observation':
            review((((row.get('rawInputs') or {}).get('displayedInputs') or {}).get('healthProjection')), row, 'retainedWeaponDisplay')
        if row.get('kind') == 'spell-observation':
            detail = row.get('details') or {}
            review((detail.get('frozenDisplayedInputs') or {}).get('healthProjection'), row, 'retainedSpellDisplay')
        traces = [row.get('damageTrace'), (row.get('details') or {}).get('damageTrace')]
        for trace in traces:
            if isinstance(trace, dict) and isinstance(trace.get('healthAtCompletion'), dict):
                counts['completedHealthRecords'] += 1
                if (trace['healthAtCompletion'].get('temporaryHp') or 0) > 0:
                    counts['completedWithTemporaryHp'] += 1
    return {'counts': dict(counts), 'bases': dict(bases), 'issues': issues,
            'warning': 'Counts are per retained record, not unique casts/attacks. Bounds only; a valid record is not proof of prediction accuracy. Whole-sequence HP loss must not be compared to one hit. Final HP alone does not reveal absorbed temporary HP or intervening effects.'}


def weapon_health_event_review(rows):
    counts, examples, seen = Counter(), [], set()
    for row in rows:
        if row.get('kind') != 'damage-observation' or row.get('hasWeaponAttack') is not True:
            continue
        key = (row.get('sessionId'), row.get('eventId'))
        if not all(key) or key in seen:
            continue
        seen.add(key)
        trace = row.get('damageTrace') or {}
        before, after = trace.get('healthAtBegin'), trace.get('healthAtCompletion')
        if not isinstance(before, dict) or not isinstance(after, dict):
            counts['unpairedHealth'] += 1
            continue
        if (before.get('sameTarget') is not True or before.get('otherDamageRuleBegan') is not False
                or trace.get('redirectedDamage') != 0 or trace.get('minimumHPAfterDamage') is not None):
            counts['complexEvent'] += 1
            continue
        fields = ('currentHp', 'maximumHp', 'temporaryHp')
        hp, max_hp, temp = (before.get(field) for field in fields)
        hp_after, max_after, temp_after = (after.get(field) for field in fields)
        damage = row.get('reportedDamage')
        if (not all(type(value) is int and value >= 0 for value in (hp, max_hp, temp, hp_after, max_after, temp_after, damage))
                or max_hp == 0 or max_hp != max_after or hp > max_hp or hp_after > max_after):
            counts['healthChangedOrUnavailable'] += 1
            continue
        expected_temp = min(temp, damage)
        expected_body = min(hp, damage - expected_temp)
        observed_temp, observed_body = temp - temp_after, hp - hp_after
        counts['checkedHealthPairs'] += 1
        if (expected_temp, expected_body) == (observed_temp, observed_body):
            counts['healthLossMatchesDamageResult'] += 1
            continue
        counts['healthLossReview'] += 1
        if len(examples) < 20:
            examples.append({'sessionId': key[0], 'eventId': key[1], 'recordSequence': row.get('recordSequence'),
                             'reportedDamage': damage, 'observedTemporaryLoss': observed_temp,
                             'observedBodyLoss': observed_body, 'expectedTemporaryLossFromResult': expected_temp,
                             'expectedBodyLossFromResult': expected_body})
    return {'counts': dict(counts), 'examples': examples,
            'scope': ('Before/after health versus the actual damage event result, bounded by available health. '
                      'Other effects within rule callbacks can change health. This does not test expected damage or hit probability.')}


def performance_review(rows):
    records = [r for r in rows if r.get('kind') == 'performance-window' and isinstance(r.get('performance'), dict)]
    windows = [r['performance'] for r in records]
    stages, activity_groups, frame_groups = {}, {}, {}
    work_types = {'None', 'Weapon', 'Spell', 'WeaponAndSpell'}
    weapon_stages = {'weapon-first-target', 'weapon-refresh'}
    spell_stages = {'spell-first-target', 'spell-refresh', 'spell-target'}
    for record in records:
        window = record['performance']
        metrics = [metric for metric in window.get('stages') or [] if isinstance(metric, dict)]
        called = {metric['stage'] for metric in metrics if isinstance(metric.get('stage'), str)
                  and type(metric.get('calls')) is int and metric['calls'] > 0}
        weapon, spell = bool(called & weapon_stages), bool(called & spell_stages)
        activity = 'WeaponAndSpell' if weapon and spell else 'Weapon' if weapon else 'Spell' if spell else 'NoTargetPreviewStage'
        source_trace = (window.get('settings') or {}).get('traceCombatSources')
        if type(source_trace) is not bool:
            source_trace = None
        mvid = (record.get('runtime') or {}).get('modAssemblyMvid')
        for sample in window.get('framesByPreviewWork') or []:
            if not isinstance(sample, dict) or sample.get('work') not in work_types:
                continue
            frames, slow, very_slow = (sample.get(field) for field in ('frames', 'over33ms', 'over100ms'))
            if not all(type(x) is int for x in (frames, slow, very_slow)) or not 0 <= very_slow <= slow <= frames or frames == 0:
                continue
            seconds, maximum = sample.get('frameSeconds'), sample.get('maximumFrameMs')
            if not all(type(x) in (int, float) and math.isfinite(x) and x > 0 for x in (seconds, maximum)):
                continue
            work = sample['work']
            frame_group = frame_groups.setdefault((mvid, source_trace, work), {
                'modAssemblyMvid': mvid, 'traceCombatSources': source_trace, 'previewWork': work,
                'windows': 0, 'frames': 0, 'slowFramesOver33ms': 0, 'slowFramesOver100ms': 0,
                'frameSeconds': 0.0, 'maximumFrameMs': 0.0})
            frame_group['windows'] += 1
            frame_group['frames'] += frames
            frame_group['slowFramesOver33ms'] += slow
            frame_group['slowFramesOver100ms'] += very_slow
            frame_group['frameSeconds'] += seconds
            frame_group['maximumFrameMs'] = max(frame_group['maximumFrameMs'], maximum)
        key = (mvid, activity, source_trace)
        group = activity_groups.setdefault(key, {
            'modAssemblyMvid': key[0], 'targetPreviewActivity': activity, 'traceCombatSources': source_trace,
            'windows': 0, 'frames': 0, 'slowFramesOver33ms': 0, 'slowFramesOver100ms': 0,
            'targetPreviewStages': {}})
        group['windows'] += 1
        for output, field in (('frames', 'frames'), ('slowFramesOver33ms', 'over33ms'), ('slowFramesOver100ms', 'over100ms')):
            value = window.get(field)
            if type(value) is int and value >= 0:
                group[output] += value
        for metric in metrics:
            if not isinstance(metric, dict) or not isinstance(metric.get('stage'), str):
                continue
            stage = stages.setdefault(metric['stage'], {'stage': metric['stage'], 'calls': 0, 'maximumMs': 0, 'over4ms': 0, 'over16ms': 0})
            for key in ('calls', 'over4ms', 'over16ms'):
                value = metric.get(key)
                if type(value) is int and value >= 0:
                    stage[key] += value
            maximum = metric.get('maximumMs')
            if type(maximum) in (int, float) and math.isfinite(maximum) and maximum >= stage['maximumMs']:
                stage.update({'maximumMs': maximum, 'maximumFrame': metric.get('maximumFrame'), 'sessionId': record.get('sessionId'), 'gc0AtMaximum': metric.get('gc0AtMaximum'),
                              'allocatedMaximumBytes': metric.get('allocatedMaximumBytes')})
            if metric['stage'] in weapon_stages | spell_stages | {'weapon-model-build', 'weapon-additional-damage'}:
                split = group['targetPreviewStages'].setdefault(metric['stage'],
                    {'calls': 0, 'over16ms': 0, 'maximumMs': None})
                for field in ('calls', 'over16ms'):
                    value = metric.get(field)
                    if type(value) is int and value >= 0:
                        split[field] += value
                if (type(maximum) in (int, float) and math.isfinite(maximum) and maximum >= 0
                        and (split['maximumMs'] is None or maximum > split['maximumMs'])):
                    split['maximumMs'] = maximum
    return {'windows': len(windows), 'frames': sum(w.get('frames', 0) for w in windows),
            'slowFramesOver33ms': sum(w.get('over33ms', 0) for w in windows),
            'slowFramesOver100ms': sum(w.get('over100ms', 0) for w in windows),
            'maximumFileQueueDropped': max((w['fileQueueDropped'] for w in windows
                                            if type(w.get('fileQueueDropped')) is int and w['fileQueueDropped'] >= 0),
                                           default=None),
            'stagesByMaximumMs': sorted(stages.values(), key=lambda m: m['maximumMs'], reverse=True)[:30],
            'manualScenarioWindows': sum((w.get('settings') or {}).get('manualScenario') is True for w in windows),
            'windowsByPreviewActivity': list(activity_groups.values()),
            'framesByPreviewWork': [{
                **group, 'averageFps': group['frames'] / group['frameSeconds'],
                'fractionOver33ms': group['slowFramesOver33ms'] / group['frames'],
                'fractionOver100ms': group['slowFramesOver100ms'] / group['frames'],
            } for group in frame_groups.values()],
            'frameWorkScope': ('Each duration follows one observed frame, classified by weapon/spell target calculations. '
                               'No target calculation can still include panel drawing, logging and other mod/game work. '
                               'Old windows have no per-frame classification. Groups do not establish causation.'),
            'activityScope': 'Classification uses measured target preview calls. Frame counts include every frame in each window and do not attribute delays to those calls.',
            'warning': 'No windows means performance is unmeasured. All-game frame times include engine/other mods; nested stages overlap and must not be summed. Frame numbers are local to each session.'}


def retained_input_review(rows):
    counts, examples = Counter(), []
    for row in rows:
        if row.get('kind') != 'observation':
            continue
        raw = row.get('rawInputs') or {}
        shown = raw.get('displayedInputs') or {}
        if not isinstance(shown, dict) or shown.get('ab') is None or shown.get('ac') is None:
            continue
        counts['retainedRows'] += 1
        actual_ab, actual_ac = raw.get('finalAB'), raw.get('finalAC')
        if actual_ab is None or actual_ac is None:
            counts['actualInputsUnavailable'] += 1
            continue
        same = actual_ab == shown['ab'] and actual_ac == shown['ac']
        counts['abAcNumericallyEqual' if same else 'abAcNumericallyDifferent'] += 1
        if not same and len(examples) < 20:
            examples.append({'sessionId': row.get('sessionId'), 'recordSequence': row.get('recordSequence'),
                'previewId': shown.get('previewId'), 'shownAb': shown['ab'], 'actualAb': actual_ab,
                'shownAc': shown['ac'], 'actualAc': actual_ac,
                'association': shown.get('rowAssociation'), 'comparisonStatus': shown.get('comparisonStatus'),
                'verdict': 'InputDifferenceOnlyNotConfirmedModelError'})
    return {'counts': dict(counts), 'examples': examples,
            'warning': 'Exact input values, not sampled hit rates. A retained previous row or changed conditions do not certify that the actual attack used the displayed conditions. Equal values alone do not validate all roll semantics.'}


def penetration_review(rows):
    counts = {}
    examples = []
    for row in rows:
        detail = row.get('details') or {}
        if row.get('kind') != 'spell-observation' or detail.get('checkKind') != 'sr':
            continue
        frozen = detail.get('frozenDisplayedInputs') or {}
        checks = [c for c in frozen.get('checks', []) if c.get('kind') == 'sr']
        actual = detail.get('actualPenetrationBonuses')
        skill = detail.get('skillReplacement')
        if detail.get('castResistanceCandidate') is True:
            status = 'CastResistanceCandidate'
        elif detail.get('association') != 'TrackedInputsMatchAtFirstRule':
            status = 'InputsChangedOrUnlinked'
        elif len(checks) != 1 or checks[0].get('status') != 'Estimated':
            status = 'NoNumericPrediction'
        elif detail.get('hasResistanceRoll') is False:
            status = 'ResistanceRollNotRequired'
        elif isinstance(skill, dict) or checks[0].get('source') == 'ReadOnlySkillResistance':
            if (checks[0].get('source') != 'ReadOnlySkillResistance' or not isinstance(skill, dict)
                    or detail.get('simulationProvenance') not in ('SkillD20-not-fake', 'SkillTake10')
                    or detail.get('ignoreSR') or detail.get('targetImmune') or not isinstance(actual, dict)
                    or 'penetrationSources' not in frozen):
                status = 'InsufficientEvidence'
            else:
                expected = (checks[0].get('type'), checks[0].get('bonus'), checks[0].get('threshold'),
                            frozen.get('knownPenetrationBonus'))
                observed = (skill.get('stat'), skill.get('bonus'), skill.get('dc'), actual.get('total'))
                if not all(isinstance(values[0], str) and all(type(n) is int for n in values[1:])
                           for values in (expected, observed)):
                    status = 'InsufficientEvidence'
                elif expected == observed:
                    status = 'TrackedSkillTotalsMatch'
                else:
                    status = 'TrackedSkillTotalsDiffer'
                    if len(examples) < 20:
                        examples.append({'sessionId': row.get('sessionId'), 'recordSequence': row.get('recordSequence'),
                                         'expected': expected, 'observed': observed, 'check': 'skill'})
        elif (detail.get('simulationProvenance') != 'D20-not-fake' or detail.get('ignoreSR')
              or detail.get('targetImmune') or not isinstance(actual, dict)
              or 'penetrationSources' not in frozen):
            status = 'InsufficientEvidence'
        else:
            expected = (checks[0].get('bonus'), checks[0].get('threshold'), frozen.get('knownPenetrationBonus'))
            observed = (detail.get('penetration'), detail.get('sr'), actual.get('total'))
            if not all(type(n) is int for n in expected + observed):
                status = 'InsufficientEvidence'
            else:
                status = 'TrackedTotalsMatch' if expected == observed else 'TrackedTotalsDiffer'
                if status == 'TrackedTotalsDiffer' and len(examples) < 20:
                    examples.append({'sessionId': row.get('sessionId'), 'recordSequence': row.get('recordSequence'),
                                     'expected': expected, 'observed': observed})
        counts[status] = counts.get(status, 0) + 1
    return {'counts': counts, 'differences': examples}


def attack_begin_modifier_sources(collection):
    return [{key: value for key, value in {
        'value': entry.get('value'),
        'descriptor': entry.get('descriptor'),
        'label': (entry.get('source') or {}).get('label'),
        'blueprintId': (entry.get('source') or {}).get('blueprintId'),
        'component': entry.get('sourceComponent'),
    }.items() if value is not None} for entry in (collection or {}).get('entries') or []]


def attack_begin_review(rows):
    rolls = {}
    for row in rows:
        if (row.get('kind') in ('observation', 'unassociated-observation')
                and row.get('sessionId') and row.get('eventId')):
            rolls.setdefault((row['sessionId'], row['eventId']), []).append(row)
    counts, differences = Counter(), []
    for row in rows:
        if row.get('kind') != 'beta-comparison':
            continue
        shown = row.get('displayedInputs') or {}
        link = shown.get('attackLink') or {}
        begin = shown.get('inputAtAttackBegin') or {}
        matches = rolls.get((row.get('sessionId'), row.get('rollEventId')), [])
        if (link.get('exactRuleIdentity') is not True or len(matches) != 1
                or not all(begin.get(k) for k in ('actorId', 'targetId', 'weaponId', 'turnId'))):
            counts['MissingExactEvidence'] += 1
            continue
        roll = matches[0]
        penalty = link.get('attackPenalty')
        duration = row.get('attackDurationMs')
        if (roll.get('rolled') is not True or roll.get('isFake') is not False
                or roll.get('hasWeaponAttack') is not True or type(duration) is not int or not 0 <= duration <= 10000
                or any(str(roll.get(k) or '').split(':', 1)[0] != begin.get(field)
                       for k, field in (('attacker', 'actorId'), ('target', 'targetId'), ('weapon', 'weaponId')))
                or roll.get('turn') != begin['turnId'] or roll.get('fullAttack') != begin.get('fullAttack')
                or type(penalty) is not int or penalty != roll.get('penalty')
                or not all(type(v) is int for v in (begin.get('baseAb'), begin.get('ac'), roll.get('ab'), roll.get('ac')))):
            counts['IncompatibleRollEvidence'] += 1
            continue
        delta_ab = roll['ab'] - (begin['baseAb'] - penalty)
        delta_ac = roll['ac'] - begin['ac']
        counts['Compared'] += 1
        counts['ABMatch' if delta_ab == 0 else 'ABDifferent'] += 1
        counts['ACMatch' if delta_ac == 0 else 'ACDifferent'] += 1
        if (delta_ab or delta_ac) and len(differences) < 20:
            example = {'sessionId': row['sessionId'], 'recordSequence': row.get('recordSequence'),
                       'abDelta': delta_ab, 'acDelta': delta_ac, 'displayedStatus': row.get('status')}
            raw = roll.get('rawInputs') or {}
            example['attack'] = {key: roll.get(key) for key in ('attacker', 'target', 'weapon')}
            if delta_ab:
                example['attackSourceAtBegin'] = begin.get('source')
                example['attackPenalty'] = penalty
                example['attackBonusAtBegin'] = begin['baseAb'] - penalty
                example['attackBonusAtRoll'] = roll['ab']
                example['weaponEnhancementAtRoll'] = raw.get('weaponEnhancement')
                example['weaponExtraEnhancementSources'] = attack_begin_modifier_sources(raw.get('weaponExtraEnhancementModifiers'))
                example['attackStatModifiersAtRoll'] = attack_begin_modifier_sources(
                    (raw.get('baseAttackRule') or {}).get('statModifiersAtTheMoment'))
                example['attackRuleBonusesAtRoll'] = attack_begin_modifier_sources(
                    (raw.get('baseAttackRule') or {}).get('ruleBonuses'))
            if delta_ac:
                before = begin.get('targetArmorAtBegin') or {}
                after = raw.get('targetArmorAtCompletion') or {}
                armor = raw.get('armorClassRule') or {}
                fields_at_roll = armor.get('scalarFields') or {}
                example['armorAtBegin'] = begin['ac']
                example['armorAtRoll'] = roll['ac']
                example['flatFootedAtRoll'] = fields_at_roll.get('RuleCalculateAC.<IsTargetFlatFooted>k__BackingField')
                example['armorRuleBonuses'] = attack_begin_modifier_sources(armor.get('ruleBonuses'))
                example['armorStatModifiersAtRoll'] = attack_begin_modifier_sources(armor.get('statModifiersAtTheMoment'))
                fields = ('normal', 'touch', 'flatFooted', 'flatFootedTouch', 'prone', 'gettingUp', 'helpless',
                          'canActInCombat', 'remembersAttacker', 'stunned', 'loseDexterityToAC')
                example['armorStateChanges'] = {
                    key: {'begin': before[key], 'completion': after[key]}
                    for key in fields if key in before and key in after and before[key] != after[key]
                }
            differences.append(example)
    return {'counts': dict(counts), 'differences': differences,
            'scope': 'Frozen attack-start model versus real roll. Displayed preview validation is reported separately.'}


def attack_association_review(rows):
    counts, statuses, examples = Counter(), Counter(), []
    for row in rows:
        if row.get('kind') != 'beta-comparison':
            continue
        shown = row.get('displayedInputs') or {}
        link = shown.get('attackLink') or {}
        counts['comparisonRecords'] += 1
        statuses[link.get('status') or 'LegacyOrLinkUnavailable'] += 1
        for field in ('ruleObjectMatched', 'planSlotMatched', 'planWeaponMatched', 'planPenaltyMatched'):
            if field in link:
                counts[field + {True: 'Yes', False: 'No', None: 'Unavailable'}.get(link[field], 'Unavailable')] += 1
        if link.get('exactRuleIdentity') is True:
            counts['exactRowIdentity'] += 1
            if row.get('status') == 'InputsChanged':
                counts['exactRowButInputsChanged'] += 1
            elif row.get('status') == 'ComparedPartialModel' and shown.get('rowAssociation') == 'ComparableRow':
                fields = row.get('comparedFields') or []
                for stat in ('AB', 'AC'):
                    delta = row.get(stat.lower() + 'Delta')
                    if stat in fields and type(delta) is int:
                        counts['exact' + stat + ('Match' if delta == 0 else 'Difference')] += 1
        if isinstance(shown.get('inputAtAttackBegin'), dict):
            counts['frozenBeginInputs'] += 1
        if len(examples) < 20 and (not link.get('exactRuleIdentity') or row.get('status') != 'ComparedPartialModel'):
            examples.append({'sessionId': row.get('sessionId'), 'recordSequence': row.get('recordSequence'),
                'comparisonStatus': row.get('status'), 'attackLink': link,
                'inputChanges': row.get('inputChanges') or []})
    return {'counts': dict(counts), 'linkStatuses': dict(statuses), 'examples': examples,
            'warning': 'Exact rule identity certifies row association only. Changed conditions still invalidate numerical accuracy comparisons.'}


def attack_command_ordinal_review(rows):
    commands = {}
    for row in rows:
        if row.get('kind') != 'beta-comparison':
            continue
        link = (row.get('displayedInputs') or {}).get('attackLink') or {}
        key = (row.get('sessionId'), row.get('attacker'), row.get('turn'), link.get('commandId'))
        index = link.get('planIndex')
        weapon, roll = row.get('weapon'), row.get('rollEventId')
        if (not all(key) or not weapon or not roll or type(index) is not int or index < 0
                or index != link.get('globalAttackIndex') or index != row.get('attackIndex')):
            continue
        signature = (roll, weapon, link.get('weaponOrdinal'), link.get('exactRuleIdentity'))
        commands.setdefault(key, {}).setdefault(index, {}).setdefault(signature, (row, link))

    counts, examples = Counter(), []
    for entries in commands.values():
        by_weapon = Counter()
        counts['commandsWithIndexedRows'] += 1
        for prefix_index, (index, entries_at_index) in enumerate(sorted(entries.items())):
            if len(entries_at_index) != 1:
                counts['excludedAmbiguousCommandPrefix'] += 1
                break
            if index != prefix_index:
                counts['excludedIncompleteCommandPrefix'] += 1
                break
            row, link = next(iter(entries_at_index.values()))
            weapon = row['weapon']
            expected = by_weapon[weapon]
            by_weapon[weapon] += 1
            ordinal = link.get('weaponOrdinal')
            if type(ordinal) is not int or ordinal < 0:
                counts['ordinalUnavailable'] += 1
                continue
            exact = link.get('exactRuleIdentity') is True
            counts['checkedRows'] += 1
            if ordinal == expected:
                counts['ordinalMatch'] += 1
                continue
            status = 'exactLinkOrdinalDifference' if exact else 'rejectedLinkOrdinalDifference'
            counts[status] += 1
            if len(examples) < 20:
                examples.append({'sessionId': row['sessionId'], 'recordSequence': row.get('recordSequence'),
                                 'commandId': link['commandId'], 'status': status, 'planIndex': index,
                                 'weaponOrdinal': ordinal, 'observedPrefixWeaponOrdinal': expected})
    return {'counts': dict(counts), 'examples': examples,
            'scope': 'Only a contiguous observed command prefix from index zero, using the actual weapon per attack. '
                     'A rejected link can contain a default ordinal. Prefix checks do not certify equal combat inputs.'}


def independent_reference_review(rows):
    counts = Counter()
    for row in rows:
        reference = row.get('hcoReference') if row.get('kind') == 'beta-preview' else (row.get('spellMetadata') or {}).get('hcoReference') if row.get('kind') == 'spell-preview' else None
        if not isinstance(reference, dict):
            continue
        counts['referenceRecords'] += 1
        for difference in reference.get('differences') or []:
            counts['checkPairs'] += 1
            model = difference.get('localD20Model') or {}
            if difference.get('localPersistentSave') is True:
                counts['localPersistentSavePairs'] += 1
            if model.get('modifiers') or model.get('afterRollDirections') or model.get('replaceOneWithMax'):
                counts['localAdvancedRollPairs'] += 1
            if difference.get('probabilityEquivalenceVerified') is False:
                counts['probabilityEquivalenceNotVerified'] += 1
    return {'counts': dict(counts), 'authority': 'ReferenceOnly',
            'warning': 'HCO is an independent implementation, not ground truth. Persistent/favorable/reroll and multi-save probabilities must be verified against completed game inputs or independent enumeration, not forced to match HCO. Raw differences remain evidence only.'}


def staged_spell_review(rows):
    compared = missing = different = 0
    examples = []
    for row in rows:
        meta = row.get('spellMetadata') or {}
        outcome = meta.get('stagedOutcome') or {}
        if outcome.get('model') != 'two-saves-kill-on-second-failure':
            continue
        values = [outcome.get(k) for k in ('srPass', 'firstSaveFailure', 'secondSaveFailureIfReached', 'instantDeath')]
        if any(type(v) not in (int, float) or not math.isfinite(v) for v in values):
            missing += 1
            continue
        sr, first, second, shown = values
        expected = sr * first * second
        compared += 1
        if any(not 0 <= v <= 1 for v in values) or not math.isclose(expected, shown, rel_tol=1e-9, abs_tol=1e-12):
            different += 1
            if len(examples) < 20:
                examples.append({'sessionId': row.get('sessionId'), 'recordSequence': row.get('recordSequence'),
                                 'expected': expected, 'shown': shown, 'levelInputs': meta.get('selectedSpellLevelInputs')})
    return {'compared': compared, 'missingInputs': missing, 'differences': different, 'examples': examples,
            'scope': 'Arithmetic of displayed conditional probabilities only; actual DC, SR and metamagic require game evidence.'}


def summarize(rows):
    observations = [r for r in rows if r.get('kind') in ('observation', 'unassociated-observation')]
    damage = [r for r in rows if r.get('kind') == 'damage-observation']
    def key(r, field='eventId'):
        # Legacy records cannot prove identity across process restarts. Schema 2
        # explicitly namespaces event IDs; do not link equal IDs across sessions.
        return r.get('sessionId', 'legacy-no-session'), r.get(field)
    rolls = {key(r): r for r in observations}
    associated = [r for r in observations if r.get('hasWeaponAttack', r.get('fullAttack') is not None and r.get('attackIndex', -1) >= 0)]
    damage_keys = {key(r, 'rollEventId') for r in damage}
    ids = [key(r) for r in rows if r.get('eventId') is not None]
    versions = sorted({r.get('runtime', {}).get('gameVersion') for r in rows if r.get('runtime', {}).get('gameVersion')})
    beta_previews = {(r.get('sessionId'), r.get('previewId')) for r in rows if r.get('kind') == 'beta-preview'}
    beta_comparisons = [r for r in rows if r.get('kind') == 'beta-comparison']
    spell_previews = [r for r in rows if r.get('kind') == 'spell-preview']
    spell_observations = [r for r in rows if r.get('kind') == 'spell-observation']
    hco = [ref for r in rows for ref in [r.get('hcoReference') if r.get('kind') == 'beta-preview'
        else (r.get('spellMetadata') or {}).get('hcoReference') if r.get('kind') == 'spell-preview' else None] if isinstance(ref, dict)]
    hco_deltas = [d for ref in hco if ref.get('status') == 'ComparablePartialModel' for d in ref.get('differences', [])]
    traces = [r['damageTrace'] for r in damage if isinstance(r.get('damageTrace'), dict)]
    trace_parts = [p for t in traces for p in t.get('components', [])]
    return {
        'records': len(rows), 'kinds': dict(Counter(r.get('kind') for r in rows)),
        'probabilityReview': probability_review(rows),
        'observedRolls': len(observations), 'associatedWeaponRolls': len(associated),
        'unassociatedRolls': len(observations) - len(associated),
        'fullAttackRolls': sum(r.get('fullAttack') is True for r in associated),
        'confirmedCriticalRolls': sum(r.get('criticalConfirmed') is True for r in associated),
        'associatedHits': sum(r.get('hit') is True for r in associated), 'damageRecords': len(damage),
        'damageWithoutRoll': sum(key(r, 'rollEventId') not in rolls for r in damage),
        'associatedHitsWithoutDamage': sum(r.get('hit') is True and key(r) not in damage_keys for r in associated),
        'duplicateEventIdsWithinSession': len(ids) - len(set(ids)),
        'truncatedLegacyDefenseEvidence': sum('[truncated]' in r.get('defenseEvidence', '') for r in damage),
        'legacyRecordsWithoutSessionId': sum(not r.get('sessionId') for r in rows),
        'gameVersions': versions,
        'comparisons': dict(Counter(r.get('status') for r in observations)),
        'betaComparisons': dict(Counter(r.get('status') for r in beta_comparisons)),
        'betaModelDifferences': sum(r.get('status') == 'ComparedPartialModel' and bool(r.get('differentFields')) for r in beta_comparisons),
        'betaComparisonsWithoutPreview': sum((r.get('sessionId'), r.get('previewId')) not in beta_previews for r in beta_comparisons),
        'betaComparisonsWithoutRoll': sum(key(r, 'rollEventId') not in rolls for r in beta_comparisons),
        'weaponNumericDeltasByStatus': dict(Counter(r.get('status') for r in beta_comparisons
            if (r.get('abDelta') is not None and r['abDelta'] != 0) or (r.get('acDelta') is not None and r['acDelta'] != 0))),
        'hcoReferenceStatuses': dict(Counter(ref.get('status') for ref in hco)),
        'hcoRawDifferences': dict(Counter(str(d.get('kind')) + ':' + field for d in hco_deltas
            for field in ('bonusDelta', 'thresholdDelta', 'rawRollProbabilityDelta')
            if d.get(field) is not None and abs(d[field]) > 1e-9)),
        'hcoReferenceWarning': 'HCO is a correlated reference model, not verified game truth; combined effect percent differs from basic roll odds.',
        'spellParameterStatuses': dict(Counter((r.get('spellMetadata') or {}).get('parameterStatus', 'legacy-unknown') for r in spell_previews)),
        'spellCheckStatuses': dict(Counter(str(c.get('kind')) + ':' + str(c.get('status'))
            for r in spell_previews for c in (r.get('checkDetails') or []))),
        'spellUnavailableReasons': dict(Counter(str(c.get('kind')) + ':' + str(c.get('reason'))
            for r in spell_previews for c in (r.get('checkDetails') or []) if c.get('probability') is None)),
        'spellDamageCandidates': spell_damage_candidates(spell_previews, spell_observations),
        'spellTargetScaling': spell_target_scaling(spell_previews),
        'spellAreaScheduling': area_scheduling(spell_previews),
        'conditionalSaveReview': conditional_save_review(spell_previews),
        'weaponRollDamageReview': weapon_roll_damage_review(rows),
        'rawEvidenceCoverage': raw_evidence_coverage(rows),
        'retainedInputReview': retained_input_review(rows),
        'attackAssociationReview': attack_association_review(rows),
        'attackCommandOrdinalReview': attack_command_ordinal_review(rows),
        'weaponDamageSourceReview': weapon_damage_source_review(rows),
        'attackBeginDamageSourceReview': weapon_damage_source_review(rows, use_attack_begin=True),
        'weaponPrimaryBonusReview': weapon_primary_bonus_review(rows),
        'attackBeginReview': attack_begin_review(rows),
        'penetrationReview': penetration_review(rows),
        'stagedSpellReview': staged_spell_review(spell_previews),
        'independentReferenceReview': independent_reference_review(rows),
        'healthProjectionReview': health_projection_review(rows),
        'weaponHealthEventReview': weapon_health_event_review(rows),
        'performanceReview': performance_review(rows),
        'parameterComparisonReview': parameter_comparison_review(spell_previews),
        'secondaryTargetPreviewSamples': sum(((row.get('spellMetadata') or {}).get('secondaryTargetEffects') or {}).get('status')
            == 'Unmodeled' for row in spell_previews),
        'approximateShieldWeaponRows': sum(row.get('afterDefenseApproximate') is True for preview in rows
                                          if preview.get('kind') == 'beta-preview' for row in preview.get('rows', [])),
        'approximateShieldSpellPreviews': sum(((preview.get('spellMetadata') or {}).get('healthProjection') or {}).get('approximate') is True
                                             for preview in spell_previews),
        'shieldApproximationWarning': 'Mean-state protection estimates are labeled approximations, not exact distribution or observed-damage validation.',
        'spellObservedChecks': dict(Counter((r.get('details') or {}).get('checkKind') for r in spell_observations)),
        'spellUnresolvedSources': sum((r.get('details') or {}).get('sourceResolved') is not True for r in spell_observations),
        'spellComparisonWarning': 'Spell observations and numeric deltas do not verify cast-to-preview conditions or validate probabilities from single rolls.',
        'damageTraceRecords': len(traces),
        'damageTraceComponents': len(trace_parts),
        'componentArithmeticDifferences': sum(p.get('reconstructionMatches') is False for p in trace_parts),
        'staticDefenseReplayDifferences': sum(p.get('previewStaticDefenseMatches') is False for p in trace_parts),
        'staticDefenseReplayComparedComponents': sum(type(p.get('previewStaticDefenseMatches')) is bool for p in trace_parts),
        'staticDefenseReplayUnavailable': dict(Counter(p.get('replayUnavailableReason') for p in trace_parts if p.get('replayUnavailableReason'))),
        'previewUnmodeledAdjustments': dict(Counter(a for t in traces for a in t.get('previewUnmodeledAdjustments', []))),
        'truncatedDamageTraces': sum(t.get('componentsTruncated') is True for t in traces),
        'damageTraceWarning': 'Static replay starts AFTER observed multipliers/immunity. Agreement does not validate preview halving, immunity or expected damage.',
        'damageTraceCases': [
            {'sessionId': r.get('sessionId'), 'recordSequence': r.get('recordSequence'),
             'eventId': r.get('eventId'), 'rollEventId': r.get('rollEventId'),
             'reportedDamage': r.get('reportedDamage'), 'beforeDifficulty': r.get('beforeDifficulty'),
             'previewId': r['damageTrace'].get('previewId'),
             'unmodeledAdjustments': r['damageTrace'].get('previewUnmodeledAdjustments', []),
             'missing': r['damageTrace'].get('missing', []),
             'components': [{k: p.get(k) for k in (
                 'index', 'kind', 'rollResult', 'rollAndBonusValue', 'valueWithoutReduction',
                 'reduction', 'finalValue', 'reconstructedFinal', 'previewStaticDefenseReplay',
                 'previewStaticDefenseMatches', 'replayUnavailableReason')}
                 for p in r['damageTrace'].get('components', [])]}
            for r in damage if isinstance(r.get('damageTrace'), dict)
            and (r['damageTrace'].get('previewUnmodeledAdjustments')
                 or any(p.get('previewStaticDefenseMatches') is False or p.get('reconstructionMatches') is False
                        for p in r['damageTrace'].get('components', [])))][:32],
        'warning': 'Legacy unassociated rolls are not proven fake; these counts do not validate preview accuracy or state/RNG preservation.'
    }


def version_assessment(latest_session, expected_version, expected_mvid=None):
    import re
    def normalized(value):
        if not isinstance(value, str) or not re.fullmatch(r'\d+\.\d+\.\d+(?:\.\d+)?', value):
            return None
        return tuple(map(int, value.split('.'))) + ((0,) if value.count('.') == 2 else ())
    expected = normalized(expected_version)
    if expected is None:
        raise ValueError('Expected version must be numeric major.minor.patch[.revision]')
    runtimes = (latest_session or {}).get('runtimeMetadata') or []
    versions = [runtime.get('modVersion') for runtime in runtimes]
    consistent = (latest_session or {}).get('runtimeMetadataConsistent') is True
    version_matched = consistent and len(versions) == 1 and normalized(versions[0]) == expected
    result = {'expectedVersion': expected_version, 'latestRuntimeVersions': versions,
              'status': 'RuntimeVersionMatched' if version_matched else 'RuntimeVersionUnverifiedOrDifferent',
              'canReviewRequestedRuntime': version_matched,
              'warning': 'Runtime identity does not establish correctness or FPS improvement without comparable observations.'}
    if expected_mvid is not None:
        from uuid import UUID

        def assembly_id(value):
            try:
                return UUID(value) if isinstance(value, str) else None
            except ValueError:
                return None

        expected_id = assembly_id(expected_mvid)
        if expected_id is None:
            raise ValueError('Expected MVID must be a UUID')
        mvids = [runtime.get('modAssemblyMvid') for runtime in runtimes]
        matched = version_matched and assembly_id(mvids[0]) == expected_id
        result.update(expectedMvid=str(expected_id), latestRuntimeMvids=mvids, canReviewRequestedRuntime=matched)
        if version_matched and not matched:
            result['status'] = 'RuntimeAssemblyUnverifiedOrDifferent'
        elif matched:
            result['status'] = 'RuntimeAssemblyMatched'
    return result


def summarize_file(rows, expected_version=None, expected_mvid=None):
    # A game restart appends to the existing file. Report each identified session
    # separately so legacy failures are not attributed to the latest mod build.
    groups = {}
    for row in rows:
        groups.setdefault(row.get('sessionId'), []).append(row)
    sessions = []
    runtime_keys = ('modVersion', 'modAssemblyMvid', 'gameVersion', 'gameAssemblyMvid', 'ummVersion', 'harmonyVersion', 'tttAssemblyDetected')
    for session_id, group in groups.items():
        variants = {}
        for row in group:
            runtime = {k: row.get('runtime', {}).get(k) for k in runtime_keys if k in row.get('runtime', {})}
            if runtime:
                variants.setdefault(json.dumps(runtime, sort_keys=True), runtime)
        sequence = [r.get('recordSequence') for r in group]
        contiguous = None if not session_id else (
            all(type(n) is int and n > 0 for n in sequence)
            and all(b == a + 1 for a, b in zip(sequence, sequence[1:])))
        sessions.append({
            'sessionId': session_id, 'summary': summarize(group),
            'runtimeMetadata': list(variants.values()),
            'runtimeMetadataConsistent': bool(variants) and len(variants) == 1,
            'recordSequenceContiguous': contiguous,
        })
    latest_id = next((r.get('sessionId') for r in reversed(rows) if r.get('sessionId')), None)
    latest = next((s for s in sessions if s['sessionId'] == latest_id), None) if latest_id else None
    result = {**summarize(rows), 'sessions': sessions, 'latestIdentifiedSession': latest}
    if expected_version is not None:
        result['versionAssessment'] = version_assessment(latest, expected_version, expected_mvid)
    return result


def runtime_evidence(report):
    assessment = report['versionAssessment']
    evidence = {'runtime': assessment, 'latestSessionId': (report['latestIdentifiedSession'] or {}).get('sessionId'),
                'sessions': []}
    if not assessment['canReviewRequestedRuntime']:
        return evidence
    for session in report['sessions']:
        if not session['sessionId'] or not version_assessment(
                session, assessment['expectedVersion'], assessment['expectedMvid'])['canReviewRequestedRuntime']:
            continue
        summary = session['summary']
        evidence['sessions'].append({
            'sessionId': session['sessionId'],
            'recordSequenceContiguous': session['recordSequenceContiguous'],
            'attackRows': summary['attackAssociationReview']['counts'],
            'attackOrdinals': summary['attackCommandOrdinalReview']['counts'],
            'damageSources': summary['weaponDamageSourceReview']['counts'],
            'attackBeginDamageSources': summary['attackBeginDamageSourceReview']['counts'],
            'weaponHealth': summary['weaponHealthEventReview']['counts'],
            'performanceWindows': summary['performanceReview']['windows'],
            'maximumFileQueueDropped': summary['performanceReview']['maximumFileQueueDropped'],
            'framesByPreviewWork': summary['performanceReview']['framesByPreviewWork'],
        })
    return evidence


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('input', type=Path)
    parser.add_argument('--expected-version', help='Require this runtime identity when reviewing a release')
    parser.add_argument('--expected-mvid', help='Also require the expected DLL module identity in the latest session')
    parser.add_argument('--require-runtime', action='store_true', help='Exit with status 1 if the expected runtime was not observed')
    parser.add_argument('--runtime-evidence', action='store_true',
                        help='Report attack rows, damage and frame evidence for the expected DLL only')
    args = parser.parse_args()
    if args.runtime_evidence and (not args.expected_version or not args.expected_mvid):
        parser.error('--runtime-evidence requires --expected-version and --expected-mvid')
    if (args.require_runtime or args.expected_mvid) and not args.expected_version:
        parser.error('--require-runtime and --expected-mvid require --expected-version')
    report = summarize_file(read_rows(args.input), args.expected_version, args.expected_mvid)
    print(json.dumps(runtime_evidence(report) if args.runtime_evidence else report, ensure_ascii=False, indent=2))
    if args.require_runtime and not report['versionAssessment']['canReviewRequestedRuntime']:
        raise SystemExit(1)
