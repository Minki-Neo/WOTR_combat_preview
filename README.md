# WotR Combat Preview — 0.5.106

턴제 전투에서 무기 공격과 주문의 명중·내성·SR 판정, 피해식과 기대 피해를 표시합니다. 복합 주문은 분기별 확률과 효과를 표로 보여주며, 모드 패널의 체력바는 본체·임시 HP와 예상 소모를 구분합니다. 추가 공격이나 주사위를 실행하지 않고 저장된 게임 상태와 독립 계산 모델을 사용합니다.

[**UMM 설치용 ZIP 다운로드**](releases/v0.5.106/CombatPreview-0.5.106-beta-UMM.zip) · [릴리즈 노트](releases/v0.5.106/RELEASE_NOTES.md) · [SHA-256](releases/v0.5.106/SHA256SUMS.txt)

Unity Mod Manager 0.33.3 이상으로 ZIP을 설치한 뒤 게임을 다시 시작하세요. 0.5.106은 최종 플레이 기록을 반영한 읽기 전용 베타입니다.

## 최신 개발 및 검증 기록

- [0.5.106 최종 로그 분석과 검증 범위](CombatPreview/docs/LOG_REVIEW_0.5.106.ko.md)
- [공통 공격 판정 설계](CombatPreview/docs/ATTACK_RULE_MIGRATION.ko.md)
- [룰 기반 재검토](CombatPreview/docs/RULE_AUDIT.ko.md)
- [0.5.79 로그 분석 및 0.5.81 반영 범위](CombatPreview/docs/LOG_REVIEW_0.5.79.ko.md)
- [개발 회고와 후속 개발 가이드 (0.5.0 → 0.5.68)](CombatPreview/docs/DEVELOPMENT_HISTORY.ko.md)
- [설치·사용 및 버전별 변경](CombatPreview/README.ko.md)
- [구현 목록과 남은 항목](CombatPreview/docs/IMPLEMENTATION_CHECKLIST.ko.md)
- [로그로 확인한 개발 항목](CombatPreview/docs/OPEN_ITEMS.ko.md)
- [검증 기록](CombatPreview/docs/VALIDATION.md)
- [한 번의 플레이로 검증하기](CombatPreview/docs/SINGLE_SESSION_REVIEW.ko.md)
- [진단 로그 구조](CombatPreview/docs/DIAGNOSTICS.ko.md)

## 이전 배포 파일

아래 링크는 이전 **0.5.0** 배포물이며 최신 개발 버전이 아닙니다.

- [0.5.0 베타 UMM ZIP](releases/v0.5.0/CombatPreview-0.5.0-beta-UMM.zip)
- [0.5.0 개발 소스 ZIP](releases/v0.5.0/CombatPreview-0.5.0-development-source.zip)
- [0.5.0 변경 설명](releases/v0.5.0/RELEASE_NOTES.md)
- [0.5.0 체크섬](releases/v0.5.0/SHA256SUMS.txt)

## 안전성과 라이선스

[안전성 감사](CombatPreview/docs/SAFETY_AUDIT.md)를 참고하세요. 게임·Unity·Harmony·UMM 참조 DLL, 원시 게임 로그, 생성된 캐시 파일은 새 커밋에 포함하지 않습니다. 기본 게임 체력바 연동은 제거되었고 모드 패널에서만 체력 미리보기를 제공합니다.

MIT 라이선스와 원본 고지는 [LICENSE](CombatPreview/LICENSE), [THIRD_PARTY](CombatPreview/THIRD_PARTY.md)에 있습니다.

