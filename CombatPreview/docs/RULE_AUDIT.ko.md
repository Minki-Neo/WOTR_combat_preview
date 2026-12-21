# 기존 전투 예측의 룰 기반 재검토

0.5.78 소스 기준. 아래의 검증 범위는 판정 단위다. 입력을 주고 수식 테스트를 통과한 것과 해당 캐릭터에서 그 입력을 정확히 읽은 것은 별도로 평가한다.

| 계열 | 검토한 구현과 근거 | 판정과 개선 범위 |
|---|---|---|
| 공격·내성·주문 저항 | SpellPreviewMath, SpellPreviewTests. 기본 공격과 내성에는 자연 1·20 예외가 있고 SR은 시전자 레벨 판정이다. +20 대 SR 21은 100%, +0 대 SR 21은 0%다. | 기본 수식과 경계는 잠정 검증. Always a Chance, 재굴림, 강제 주사위와 소모 횟수는 별도의 적용 조건이다. |
| 관통 보정·신화·장비 | SpellPenetrationPreview.Bonus는 활성 fact와 구독 중인 컴포넌트를 조사한다. TryValue는 효과 원시전자의 신화 등급과 버프 랭크를 읽는다. AlliedSpellcaster의 주변 협동 조건을 읽는다. 별도 미지원 처리기는 UnknownHandler로 기록한다. | +23→+27의 원인을 이 차이만으로 특정할 수 없다. 캐릭터 창의 관통과 개별 주문의 시전자 레벨·상시 보너스·대상 조건부 보너스를 같은 시점에서 분해해야 한다. 보유 재주 이름으로 +4를 더하면 장비가 준 fact나 이미 포함된 효과를 오산한다. |
| 무기·전체 공격·AC | ReadOnlyCombatReader와 SupportedCombatRules는 강타의 BAB, 보조 공격, 양손 및 신화 분기를 가진다. NativeDefenseTests가 분기를 검사한다. WeaponFallbackTests에는 관측 차이와 크기별 무기 표를 검증하는 사례가 함께 있다. | 강타의 일반 양손 예시는 BAB +4에서 명중 −2·피해 +6. 최종 명중률은 공격 행별 페널티, 선택 AC, 은폐, 위협·확인을 함께 조사한다. 기존 무방비 AC 46→42 사례는 조건부 방어 입력 미결로 유지한다. |
| 주문 DC·주문책·로드·아이템 | SpellParameterReader, ItemSpellParameterReader, RodMetamagicRules와 메타매직 명세. 비용·유효 레벨·실제 적용 마스크는 다른 입력이다. | 같은 대상에서 슬롯 6·8의 즉사율이 같을 수 있다. Heighten, Persistent, Piercing은 각각 DC, 성공한 내성의 재굴림, SR을 바꾼다. 파생 자동 적용과 로드 조건은 선택 슬롯만으로 확정할 수 없다. |
| 주문 피해·분기·대상 | SpellDamageMath의 MeanHitPoints, MeanCappedHpLoss, MeanIndependentHitsHpLoss 모두 최대화와 강화의 결합을 최댓값 × 1.5로 취급한다. EarPiercingScreamDamage는 특정 fact·버프 ID와 액션 배열 모양을 요구한다. | 결합 메타매직의 일반 HP 피해는 설치 게임 처리기와 단발·다단·보호막 회귀값이 일치한다. 처리기와 재주 설명의 차이는 메타매직 명세에 기록했다. 특수 주문은 시전자 fact 조건, 내성 성공·실패, 후속 버프를 공통 액션 판독기로 표현할 수 있는지 검토한다. |
| 피해 감소·저항·면역·보호막 | SupportedCombatRules는 관통 특성과 강화 임계값을 처리한다. DefenseContracts, MitigationMath, ProtectedSpellSequenceMath에는 정적 감소와 잔여 풀 상태가 따로 있다. | 공격 1회, 피해 구성요소 1개, 시전 1회를 구분한다. 같은 보호막을 두 타격에 적용할 때 두 번째 타격에는 첫 타격 이후의 잔량을 전달한다. 모드별 중첩 그룹, 면역, 서로 다른 피해 유형의 순서는 제공자별 근거가 필요하다. |
| 체력 막대 | HealthProjectionSelection에는 결과별 분포와 평균 피해를 막대에 적용하는 경로가 있다. 임시 HP 10, 각 50%로 10 피해인 두 독립 타격에서 총 막대 감소는 평균 10이다(본체 HP가 충분한 경우). | 평균 피해 10을 현재 막대에 한 번 그리면 임시 10·본체 0이다. 결과별 소모량 평균은 임시 7.5·본체 2.5다. 각 표시가 어느 질문에 답하는지 명시하고, 평균 기반 근사를 분포 검증의 근거로 사용하지 않는다. |
| 버프·상태·이어지는 판정 | ConditionalSaveBonusMath는 기존 내성에 포함된 동종 보정의 차액을 계산한다. ProjectedBuffLedger, ProjectedConditionState, ConditionLifetimeTests는 적용·해제 뒤 상태를 다룬다. | 지속시간, 동일 출처 갱신, 내성에 성공했을 때만 소모되는 효과는 후속 판정의 입력을 바꾼다. 능력치용 중첩과 RuleBonusMath의 이벤트용 중첩을 별도 검증한다. |
| 범위·지속·특수 행동 | SpellTargetWindow는 게임이 알려준 대상 목록을 짧게 보관한다. PitSpellPreview, SwarmRules, Spellstrike와 ManeuverChance에 전용 경로가 있다. | 최초 낙하와 이후 턴, 단일 대상과 광역, 무기 명중과 주문 전달을 구분한다. 각 전용 코드가 현재 표시 진입점에서 실제 호출되는지와 대상 선택·면역·후속 효과까지의 지원 범위를 확인해야 한다. |
| 갱신·표시 | ScopedReadMemo는 동기 판독 범위에서만 값을 공유한다. PreviewWorkQueue와 패널에는 별도의 대기·표시 수명이 있다. | 이 캐시만으로 레벨업·장비 교체 후 표시까지 보증할 수 없다. 같은 캐릭터·대상에서 변경 전 요청이 늦게 끝나는 경우와 재선택 없이 열린 패널이 갱신되는 경우를 분리해 확인한다. |

다음 우선순위는 입력 차이가 관측된 시전자의 관통 보정과 조건부 AC, 적용 단위가 달라지는 복합 방어다. 입력 판독이 미결이면 확인된 수식까지 다시 미검증으로 돌릴 필요는 없다. 미결 항목을 닫을 때는 적용 게임 빌드, 해당 처리기와 조건, 독립 기대값, 통과한 테스트를 같은 항목에 남긴다.

기본 판정과 피해·임시 체력은 [PF1e 전투](https://legacy.aonprd.com/coreRulebook/combat.html), 주문 저항과 내성은 [PF1e 마법](https://legacy.aonprd.com/coreRulebook/magic.html), 개별 재주는 [PF1e 재주](https://legacy.aonprd.com/coreRulebook/feats.html)를 참조한다. 게임 특화 근거는 [메타매직 명세](METAMAGIC_RULES.ko.md), [방어 판독 계약](DEFENSE_ADAPTERS.ko.md), [버전별 미결 항목](OPEN_ITEMS.ko.md)에 연결되어 있다.

## 대상의 주문 저항과 시전자의 관통

환영 살인마(Blueprint 6717dbaef00c0eb4897a1c908a75dfe5)의 0.5.68 세션 bcce600db31649e9af7bb34b11707cf5에서 프리뷰 549는 CL 14, 알려진 보정 +9, 대상 SR 27, Persistent + Heighten이었다. 프리뷰 1564는 같은 시전자에서 CL 14, 알려진 보정 +13, 다른 대상 SR 13, Persistent였다. 둘 다 SomePenetrationModifiersUnavailable였고 로드의 SR 무시 플래그는 꺼져 있었다. 이 자료로는 +4의 출처나 같은 시점의 캐릭터 창과의 차이를 특정할 수 없다. 2026-11-28 확인한 설치 폴더의 현재·직전 진단 로그에는 해당 Blueprint 기록이 없었다. 이후 자연스럽게 수집되는 동일 시전·대상의 프리뷰와 실제 SR 판정에서 시전자 레벨, 활성 보정별 값, 실제 추가 관통 합계를 대조한다.

같은 설치 모듈에서 UnitPartSpellResistance.GetValue(MechanicsContext)는 IgnoreSpellResistanceForAlly가 켜진 주문이 비적대 그룹을 대상으로 할 때 등록 기본 SR 항목을 건너뛴다. 별도 보너스 합계, AllSRPenalty, Piercing은 이후 계산에 남고 최종 하한은 0이다. 예를 들어 등록 SR 22, 별도 +8, 페널티 1, Piercing이면 아군 예외 시 내부 SR 2, 일반 대상은 SR 24다. 별도의 `HasResistanceRoll`은 전달 주문의 아군 예외 플래그와 양쪽 그룹을 비교하여 비적대 대상의 최종 SR 판정을 생략한다. 미리보기는 이 관계 조건까지 적용한다. 네니오의 시전자 보정 차이는 별도 조사 대상이다.

AlliedSpellcaster.OnEventAboutToTrigger(RuleSpellResistanceCheck)는 거리·시야 범위 내의 자신 이외 비적대 유닛에게 같은 재주가 있거나 시전자에게 Solo Tactics가 있을 때 한 번만 +2(UntypedStackable)를 준다. 프리뷰에 이 조건과 관통 보정을 연결했다. [협동 주문시전 규칙과 검증](ATTACK_RULE_MIGRATION.ko.md#협동-주문시전의-주문-저항-관통) RuleSpellResistanceCheck.OnTrigger에는 특정 능력치 진행값이 CL보다 높으면 RuleSkillCheck로 대체하는 분기도 있다. 이 분기의 판독, 확률 계산 및 관측 비교를 연결했다. [주문 저항의 기술 대체](ATTACK_RULE_MIGRATION.ko.md#주문-저항의-기술-대체)

## 0.5.82 · WeaponEnergyDamageDice

PF1e의 flaming은 명중한 무기에 화염 1d6을 더한다. 설치 WotR의 동명 계열 처리기는 RuleCalculateWeaponStats.Weapon과 마법부여의 Owner가 일치할 때만 DamageDescription을 하나 추가한다. 속성과 주사위는 컴포넌트가 제공한다. 프리뷰는 현재 무기의 활성 마법부여에서 구독 중인 처리기를 읽는다. 게임의 완료된 무기 통계를 쓸 때에는 이미 들어 있는 피해 목록을 사용한다. [PF1e 무기 특수 능력](https://legacy.aonprd.com/coreRulebook/magicItems/weapons.html)

설치 데이터의 해당 컴포넌트 68개(67개 Blueprint)를 tests/Fixtures/WeaponEnergyDice.tsv에 기록했다. 각 입력에 고정 물리 피해 10, 치명 배율 3, 명중 50%, 그중 전체 공격 대비 확정 치명 10%로 계산했다. 독립적으로 주사위 눈을 열거해 저항 0·3·최대 피해, 면역 유무에서 일반·치명·공격당 평균을 대조한다. Magic 에너지의 기존 분류 누락을 수정했다. ViciousEnchantment에는 들어오는 데이터 참조 39건이 있다. WarBlessingMajorViciousBuff는 같은 식을 포함하지만 들어오는 Blueprint 참조가 0건으로, 현행 클래스의 획득·발동은 미확인이다. 추가 피해 식 단위 검사는 같은 속성 성분의 합산 순서, 공격자 반동, 일회성 보호막, 실전 발동까지 보증하지 않는다.

클래스 감사기는 레벨·재주 선택 외에 AddFacts, AddFeatureOnClassLevel, AddFeatureIfHasFact, AbilityVariants, ContextActionApplyBuff 경로를 따라간다. 선택·조건부 경로도 포함하며 실제 캐릭터의 보유 목록과 구분한다.

## 0.5.83 · 치명타 확인과 주문 속성별 내성

CriticalConfirmationBonus는 RuleAttackRoll의 확인 보정만 바꾼다. 활성·구독 상태와 검사 대상 무기의 사거리 유형을 확인한다. 고정 보정과 현재 컨텍스트 값을 더하고, OnlyPositiveValue인 경우 컨텍스트 값이 0보다 클 때만 적용한다. 위협 범위와 최초 AB에는 더하지 않는다. 기본 d20과 재굴림 경로 모두 같은 확인 보정을 쓴다. AB 22, AC 28, 위협 19–20에서 초기 명중 75%, 확인 보정 +4 후 전체 치명 확률 9.5%를 회귀 검사했다. [PF1e Critical Focus](https://legacy.aonprd.com/coreRulebook/feats.html#critical-focus)

SavingThrowBonusAgainstDescriptor의 설치본 처리기는 입력 주문 속성과의 교집합, 비활성화 재주, 현재 효과 랭크를 확인한다. 값은 컨텍스트 보정 + 고정값 × 랭크다. OnlyPositiveValue의 기준은 고정값보다 큰지 여부다. 시전자의 MythicReduceResistances는 최종값이 1보다 클 때 2로 정수 나눗셈한다. 중첩 불가 유형은 기존 내성 보정과 경합시킨다. 소모 후 후속 판정 등 결합 상태의 미지원 범위는 남아 있다.

물리+화염처럼 피해 유형이 서로 다른 무기의 체력 감소는 고정 방어 적용 후 유형별 분포를 합성하고, 같은 명중 분기에서 임시 체력과 본체 상한을 순서대로 적용한다. 동일 유형 다중 성분·소모 방어·계산 예산 초과는 기존 분포 대체 경로를 유지한다.

개발 도구 tools/run_rule_audit.ps1은 설치 경로·프리뷰 DLL·결과 디렉터리·Python을 받아 전체 색인과 보고서를 재생성하고 입력 파일 해시를 기록한다. handler-evidence.csv의 DLL 참조는 동작 증명이 아니다. repositoryFixtureScope는 이 저장소에서 독립 수식 검증을 연결한 범위다. 클래스 보고서에는 조건부 획득·선택지도 포함하며 아키타입은 추가 항목 기준이다. blueprint-component-inventory.csv는 처리기를 찾지 못한 직접 부착 컴포넌트도 포함한다.

## 0.5.84 · 아다만틴 골렘의 물리 DR 15/서사

0.5.83의 프리뷰 beta-94는 DR 크기 15를 읽고도 서사 조건을 항상 미확인으로 반환해 기대 방어 후 피해와 HP 감소를 숨겼다. 실제 아루샬레의 장궁 전력 공격은 기록 1701에서 52−15=37, 추가 화살 1702에서 50−0=50, 이후 명중 3회에서 DR 0이었다. 같은 대상의 응집 공격과 일치한다. 표시 당시 명중률은 95%였다.

설치본의 ItemEntity.IsEpic은 해당 무기의 마법부여 비용 합계가 5를 초과하는지 검사한다. CheckBypassedByEpic은 지정된 소유자 효과도 인정한다. AddDamageResistancePhysical.Hit의 OR 분기와 AND 분기는 서사 조건의 반환 방향이 반대이며, 실제 대상의 로그는 OR=False였다. 공통 판독기에 두 분기와 무기 부재를 반영했다. 계산용 게임 규칙 실행 없이 기존 마법부여 목록만 읽는다. 합계를 알 수 없고 다른 조건으로 결정할 수도 없으면 미확인을 유지한다. [PF1e 피해 감소 규칙](https://legacy.aonprd.com/bestiary/universalMonsterRules.html#damage-reduction)
