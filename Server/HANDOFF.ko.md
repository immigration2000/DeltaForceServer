# DeltaForceServer — 현재 개발 기준

## 서버 작업 인계 — 2026-12-01

서버 작업은 독립 저장소 `C:\Users\user1\Documents\Github\DeltaForceServer`의 C# 구현과 API 계약에서 진행한다. UE 서브시스템과 Blueprint 연동은 사용자가 별도 채팅에서 작업한다. 클라이언트 채팅은 [매칭 API](Matching.ko.md)와 [OpenAPI](../Contracts/OpenApi/backend.v1.json)를 기준으로 연동한다.

| 우선순위 | 개발 항목 | 현재 상태 |
| --- | --- | --- |
| 1 | 인벤토리 아이템 이동 검증 | 서버 구현. 소유권·출발 위치·컨테이너 접근·경계·충돌·슬롯·리비전을 서버에서 검사한다. 같은 자리 드롭은 빈 Delta를 반환하며 리비전을 올리지 않는다. |
| 2 | 임시 리슨 서버 3인 매칭 | 서버 구현. 같은 맵에서 본인 포함 3명에 도달하면 공통 `matchId`와 호스트를 확정한다. UE 세션 생성과 접속 연동은 후속이다. |
| 3 | 레이드 탈출·사망 시 아이템 처리 | 미구현. 레이드 반입 소유권과 종료 결과, 반환·상실 규칙, 재시도 시 중복 지급 방지를 먼저 설계한다. |

리슨 매칭은 `POST /api/raids/listen/reservations`로 참여하고 `GET /api/raids/listen/current-match`에서 `Waiting` 또는 `Ready`를 확인한다. 취소·종료 후 해제는 개인 예약의 `raidId`와 `entryId`로 기존 취소 API를 호출한다. `20261201102250_ListenMatches` 마이그레이션은 기존 개인 예약을 구분하고 배정 기록을 저장한다. 개발 서버에서 `-SeedDemoAccounts`로 `demo3`까지 준비할 수 있다. API 기본 주소는 `http://127.0.0.1:5099/api`이며 계약 버전은 1.4.1이다.

이동은 기존 `POST /api/inventory/operations`를 쓴다. 현재 스냅샷으로 `source`, `expectedRevisions`, `definitionVersion`을 만든다. 성공하면 Delta를 적용하고 `SourceMismatch`, `RevisionMismatch`, `DefinitionMismatch`는 스냅샷을 다시 받아 재동기화한다. 접근 불가나 배치 거절에서는 현재 위치를 유지한다. 요청 타임아웃은 같은 키와 본문으로 재시도하거나 결과 조회 API로 확인한다. 1.4.1에는 DB 마이그레이션이 필요 없다.

1.4.1 검증은 Release 빌드, 도메인 11개, MSSQL·HTTP 172개, Postman 14개를 통과했다. 같은 자리 드롭과 재전송, 오래된 출발 위치, 타인 컨테이너, 존재하지 않는 그리드, 장착하지 않은 가방으로의 이동이 인벤토리 또는 리비전을 바꾸지 않는지 확인했다.

Release 빌드, 도메인 테스트 10개, 임시 MSSQL·HTTP 검증 163개와 Postman 검증 14개를 통과했다. 새 테스트는 2인 대기, 3인 확정, 다른 맵과 기존 개인 예약의 분리, 동시 3·4번째 요청, 중복 요청, 저장 실패 롤백, 재시작 후 복구를 검사한다. 개발 DB는 개발 서버를 다음에 실행할 때 마이그레이션을 적용한다.

- 활성 서버: C:\Users\user1\Documents\Github\DeltaForceServer
- 클라이언트: C:\Users\user1\Documents\Github\Before
- 실행: 루트 Start-Server.bat / 종료: Stop-Server.bat
- 기본 API: http://127.0.0.1:5099/api — 기능·계약 변경으로 URL 버전을 추가하지 않는다.
- 개발 DB: .\SQLEXPRESS / DeltaForce_Development. 기존 Before 서버에서 사용한 같은 DB다.
- 이전 Before/Server 구현은 Before/Saved/ServerMigration/Detached_시각/PreviousM1Server에 보관했다. Before/Server에는 새 서버로 전달하는 스크립트만 남긴다.
- 기존 계정·아이템·Revision을 유지하며 서버 프로세스 전환으로 로그인 세션은 만료된다.

## 검증

이 저장소에서 빌드 오류·경고 0개, 도메인 테스트 10개, 실제 HTTP/MSSQL 검사 151개, Postman 검증 14개가 통과했다. 실행 위치 전환 전후 demo/demo2 인벤토리 스냅샷 해시가 동일하다. 전환 보고서는 Server/artifacts/location-switch.json이다.
이전 Before 클라이언트 자동화는 로그인·조회·매칭을 포함해 10개가 통과했다. 재실행 harness는 Before/Saved/RestoreVerification/VerifyMatching.ps1이며 현재 서버 저장소를 대상으로 한다.

## 구현 범위

인증, 영구 인벤토리 조회·검증 명령·Delta·DB 트랜잭션·중복 요청 처리, 플레이어 데이터 조회, 매칭 예약·조회·취소가 있다.
Before의 InventoryV1Json은 기존 UI용 변환으로 유지한다. 로컬 아이템 이동의 백엔드 명령 연결, 상태 기반 매칭 UI, 3인 리슨 서버 접속, 봇 전투, 파밍, 탈출·사망 정산은 후속이다. 예약만으로 아이템 잠금이나 레이드 서버 배정이 이루어지지 않는다.

## 데이터·협업

서버 코드와 Contracts는 이 저장소에서 수정한다. 아이템 정의 파일 바이트의 SHA256이 definitionVersion이므로 문서 정리를 이유로 정의 파일을 다시 저장하지 않는다. UE 원본 export 도구는 정의를 재생성할 때만 별도 클라이언트 경로가 필요하며 평상시 서버 실행에는 필요하지 않다.
기존 저장 DB GridInventoryDev와 DeltaForce_CPP 백업은 보존되며 활성 서버가 아니다. 이번 정리에서 Git 커밋·원격 push는 하지 않았다.

## Before 클라이언트 C++ 연결 갱신
Before는 최신 Snapshot/Command/Delta를 직접 사용하는 BackendInventoryJson 및 Subsystem_Network 인벤토리 전송을 구현했다. InventoryV1Json을 제거했고 실제 서버 이동·거절·재로그인·매칭을 포함한 클라이언트 19개 검사가 통과했다. 기존 BP의 수동 연결은 Before/BACKEND-BP-WIRING.ko.txt를 따른다. 프로필 집계 화면과 리슨 서버 레이드 구현은 후속이다.

