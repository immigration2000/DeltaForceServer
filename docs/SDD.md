# DeltaForceServer — V3 서버 구조 및 구성

기준일: 2026-12-01 (Asia/Seoul)

상태: 기존 구현을 바탕으로 한 다음 단계 설계. 이 문서의 신규 서비스·테이블·API는 아직 구현되지 않았다. 기존 HTTP 계약의 기준은 `Contracts/OpenApi/backend.v1.json`이다.

## 1. 목표와 범위

로그인 → 창고/로드아웃 → 서버 검증 아이템 연산 → 3인 매칭 → Listen Server 접속 → 레이드 → 탈출/사망 → 개발용 정산 → 로비 복귀 → 재입장을 지원한다.

백엔드는 ASP.NET Core/C#/.NET 10/EF Core/MSSQL을 유지한다. UE C++ 프로젝트는 별도 개발 대상이며 이 저장소에서는 공유 계약과 연동 명세를 제공한다. 실행 API와 DB는 각각 하나로 시작한다.

설계 근거:

- [C++ 재구축 전체 아키텍처 및 개발 순서 V3](https://app.notion.com/p/42906cd2776681f0b0d0c2267b066e27)
- 사용자 제공 V3 백엔드 작업 지시서 및 2026-12-01 이탈 정책 확정
- 현재 `Server/src`, `Server/tests`, `Contracts`

## 2. 확정한 Listen Server 정책

Listen Server는 임시 개발용이다. 초기에는 한 레이드에 한 분대, 총 3명이 참여한다. 서버 접수 순번이 가장 빠른 참가자를 Host로 지정한다.

| 상황 | 처리 |
| --- | --- |
| 배정 전 큐 대기 중 취소 | 일반 매칭 취소, 사망 없음 |
| 배정 후 Host의 Listen Server 생성 실패 | 매칭 전체 취소, 전원 로비 복귀, 사망 없음 |
| 그 외 배정 후 취소·접속 실패·접속 시간 초과·연결 종료·튕김 | 해당 참가자 사망 |
| Host 연결 종료로 서버 유지 불가 | 결과 미확정 참가자 전원 사망 |
| 정상 탈출 | 탈출 결과 확정 |
| Host 정상 선탈출 | 결과 확정·인벤토리 동결 후 관전, 다른 참가자 종료까지 서버 유지 |

이미 확정된 탈출 결과는 이후 Host 단절로 사망으로 덮어쓰지 않는다. 게임플레이상의 Host 사망 판정은 봇/총기 데미지 개발 단계에서 다루고, 이번 단계의 연결 종료에 따른 사망 처리는 구현한다.

재접속, Host Migration, 인원 재충원, 자동 재큐, 진행 상태 복원은 이번 범위에서 제외한다. 일반 이탈은 복구 대기 상태를 만들지 않고 사망 결과로 확정한다. 정산 DB 오류는 같은 결과의 저장을 재시도하며, 게임 세션 재접속 기능과 구분한다.

Host 생성 실패 예외는 `PreparingHost` 단계에서만 허용한다. 서버가 Ready를 수락한 이후에는 생성 실패로 되돌릴 수 없다. 생성 실패가 확인되지 않은 연결 소실이나 일반 timeout을 임의로 생성 실패로 바꾸지 않는다.

반입 전 사망 상태 확정과 아이템 차감은 구분한다. 영구 아이템 변경은 실제 반입 확정된 집합을 기준으로 수행하며, 반입되지 않은 창고 아이템을 일괄 삭제하지 않는다. 생성 실패 시 반입 잠금이 있다면 해제하고 반입 아이템 손실 없이 취소한다.

## 3. 실행 구성과 권한

```mermaid
flowchart LR
    Client["UE Client: 로비 UI / 프리뷰 / 캐시"] -->|"인증된 HTTP /api"| Backend["ASP.NET Core Backend"]
    Backend --> DB["MSSQL: 영구 상태 / 큐 / 세션 / 정산"]
    Client -->|"UE 접속 / RPC"| Raid["UE Listen Server"]
    Raid -->|"세션 보고 / 개발용 결과"| Backend
    Contracts["Contracts: 정의 / OpenAPI / 공통 벡터"] -.-> Backend
    Contracts -.-> Client
```

| 주체 | 권한 |
| --- | --- |
| Backend | 인증, 프로필, 영구 인벤토리, 로비 연산, 매칭, 분대/Host 배정, 입장 승인, 반입 잠금, 정산 저장 |
| UE Raid Server | 스폰, 이동/전투, 월드 아이템, 레이드 인벤토리, 탈출 판정, 이벤트 선정·실행·복제 |
| UE Client | 입력, 배치 프리뷰, 요청, 확정 Snapshot/Delta와 복제 상태 표시 |

스폰 그룹·탈출 후보·이벤트 실행 알고리즘은 UE 서버가 소유한다. Backend는 식별자·정의 버전·필요 설정·결과 기록만 지원한다. 맵 Actor 좌표와 실행 클래스를 Backend에 중복 구현하지 않는다.

## 4. 솔루션과 폴더 구성

기존 4개 소스 프로젝트와 2개 테스트 프로젝트를 유지한다. 아래 트리의 `[추가]`는 구현 시 만들 파일/폴더이며, 현재 파일을 일괄 이동하지 않는다.

```text
DeltaForceServer/
├─ Server/
│  ├─ DeltaForce.Server.slnx
│  ├─ src/
│  │  ├─ DeltaForce.Api/
│  │  │  ├─ Program.cs                    DI·미들웨어·기존 API
│  │  │  ├─ Sessions.cs                   기존 플레이어 인증
│  │  │  ├─ RaidEndpoints.cs              기존 예약 API
│  │  │  ├─ MatchingEndpoints.cs          [추가] 배정 상태 조회
│  │  │  └─ RaidSessionEndpoints.cs       [추가] 연결·입장·결과 API
│  │  ├─ DeltaForce.Application/
│  │  │  ├─ Contracts.cs / PlayerContracts.cs / RaidContracts.cs
│  │  │  ├─ MatchingContracts.cs          [추가] 큐·분대 DTO/서비스 계약
│  │  │  ├─ RaidSessionContracts.cs       [추가] 연결·Ready·참가자 상태
│  │  │  ├─ RaidEntryContracts.cs         [추가] 반입·티켓
│  │  │  └─ RaidSettlementContracts.cs    [추가] 결과·정산
│  │  ├─ DeltaForce.Domain/
│  │  │  ├─ Inventory.cs                 기존 순수 인벤토리 규칙
│  │  │  └─ Raids/                       [추가] 상태 전이·이탈·결과 확정 규칙
│  │  └─ DeltaForce.Infrastructure/
│  │     ├─ InventoryDbContext.cs         기존 DbContext 확장
│  │     ├─ InventoryService.cs / Accounts.cs / PlayerData.cs
│  │     ├─ RaidReservationService.cs     기존 예약 호환 진입점
│  │     ├─ MatchingService.cs            [추가] 큐·3인 배정
│  │     ├─ RaidSessionService.cs         [추가] 연결·시작·이탈·종료
│  │     ├─ RaidEntryService.cs           [추가] 반입·잠금·티켓
│  │     ├─ RaidSettlementService.cs      [추가] 개발용 결과 반영
│  │     ├─ RaidTimeoutWorker.cs          [추가] DB 기한·Host heartbeat 검사
│  │     └─ Migrations/                  데이터 보존형 증분 변경
│  ├─ tests/
│  │  ├─ DeltaForce.Domain.Tests/         순수 규칙·상태 전이
│  │  └─ DeltaForce.IntegrationChecks/    실제 HTTP/MSSQL·경합·롤백
│  └─ tools/build_contract.py            계약 생성 원본
├─ Contracts/
│  ├─ OpenApi/backend.v1.json
│  ├─ Definitions/inventory.v1.json
│  ├─ Postman/lobby.postman_collection.json
│  └─ TestVectors/placement.v1.json
└─ docs/SDD.md                           본 문서
```

Api는 인증 주체·입력·HTTP 응답을 처리하고 Application의 서비스 계약을 호출한다. Domain은 HTTP/EF/타이머에 의존하지 않는다. Infrastructure는 기존 패턴대로 Domain 규칙을 호출하고 DB 잠금·트랜잭션을 수행한다. 각 서비스는 같은 DbContext/트랜잭션에 참여할 수 있도록 하고, 다중 플레이어 변경에서 서비스를 호출할 때 별도 중첩 트랜잭션을 만들지 않는다.

서버 할당은 RaidSessionService 안에서 Listen 방식으로 시작한다. 향후 Dedicated 기동이 추가될 때 이 부분을 할당 구현으로 분리한다. 현재 단계에서 미사용 Dedicated 실행기나 범용 플러그인 구조를 만들지 않는다.

## 5. 핵심 데이터와 ID

| 데이터 | 의미 |
| --- | --- |
| PlayerId | 인증된 플레이어 |
| EntryId | 개인의 예약/입장 식별자. 기존 예약과 연결 |
| QueueSequence | DB가 부여한 순서. 클라이언트 시각 사용 금지 |
| MatchId / SquadId | 이번 3인 배정과 분대 |
| RaidId | 실제 공동 레이드 세션 |
| HostPlayerId | 가장 앞선 QueueSequence의 참가자 |
| DefinitionVersion / RulesVersion | 반입 및 결과 검증에 사용한 정의·규칙 버전 |
| RequestId | 주체와 작업 범위 안에서 명령 재시도 식별 |

현재 ReserveAsync는 개인별 RaidId를 미리 발급한다. 기존 예약의 RaidId는 호환 식별자로 보존하고, 실제 공동 세션의 RaidId는 신규 배정 DTO 안에 구분해서 반환하는 방안을 사용한다. 기존 예약 조회·취소 경로는 예약을 대상으로 유지하고, 신규 `/raid-sessions` 경로는 실제 공동 세션만 대상으로 한다.

기존 RaidEntries에 nullable SessionRaidId 연결을 추가하고 기존 RaidId/EntryId/요청 기록을 재작성하지 않는다. 신규 계약 예: `reservation: {raidId, entryId, ...}`, `assignment: {matchId, squadId, raidId, hostPlayerId, memberIds}`. 이 이름은 OpenAPI 갱신 시 최종 확정한다.

JSON camelCase, 대소문자를 보존하는 정의 ID/GameplayTag, GUID, int64 문자열 Revision, 기존 Delta 의미를 유지한다.

## 6. DB 구성과 일관성

기존 Players, ItemInstances, ItemLocations, Containers, OperationRecords, RetiredItems, BlackSites, CraftingJobs, PlayerRuntime, RaidEntries, RaidRequestRecords를 보존한다.

| 신규/확장 테이블 | 역할과 핵심 제약 |
| --- | --- |
| MatchQueueEntries | EntryId/PlayerId/MapId/QueueSequence/상태. 플레이어당 활성 큐 하나 |
| MatchAssignments | MatchId/SquadId/RaidId/HostPlayerId. 세션당 분대 하나 |
| RaidSessions | 맵·단계·서버 종류·Host·접속 정보·기한·LastHostSeenAt·정의 버전 |
| RaidMembers | RaidId+PlayerId 유일. 접속/Ready/결과/정산 상태, 플레이어당 활성 참여 하나 |
| RaidEntries 확장 | 공동 SessionRaidId, 반입 상태·불변 Snapshot·반입 hash. 기존 예약 데이터 보존 |
| RaidItemLocks | ItemId당 활성 잠금 하나. 반입 가방과 하위 내용물까지 포함 |
| RaidEntryTickets | 토큰 hash, RaidId/PlayerId, 만료 시각, 소비 정보 |
| RaidSettlements | RaidId+PlayerId 유일, 결과 payload hash, 처리 상태, 저장 응답 |
| RaidItemClaims | RaidId+ItemId 유일. 동일 아이템 다중 지급 방지 |
| PendingPlacements | 반환 공간 부족 아이템을 유실 없이 보관. 일반 사용 제한 |

초기에는 RaidMembers를 분대 멤버와 레이드 참가자의 공통 원본으로 사용한다. 별도 파티 초대·가입 테이블은 이번 범위에 추가하지 않는다. PlayerRuntime은 이 상태의 조회용 projection이며 별도 생명주기 원본으로 사용하지 않는다.

현재 RaidEntries의 Reserved/Cancelled 전용 체크 제약은 새 생명주기에 맞춰 Migration으로 확장한다. 예약 상태만으로 반입 잠금을 만들지 않는다.

매칭은 맵별 공통 DB 직렬화 지점 아래에서 가장 앞선 3명을 선택한다. 개인 큐/참가 잠금과 배정 생성·큐 상태 변경을 같은 트랜잭션으로 처리하고, 다중 플레이어 잠금은 모든 경로에서 정한 동일 순서로 획득한다. DB의 순번은 접수 트랜잭션의 직렬화 지점에서 부여하며, 나중 순번을 앞선 미확정 접수보다 먼저 배정하지 않도록 한다.

인벤토리 연산은 기존 플레이어 잠금 아래 반입 잠금을 확인한다. 정산도 동일 잠금 순서를 따르며, 아이템·위치·소유권·컨테이너·Revision·정산 응답을 원자적으로 저장한다. 현재 플레이어 복합 FK를 유지하는 상태에서 타인 아이템 귀속 변경을 추가할 때는 전체 가방 closure와 FK 갱신 순서를 별도로 검증한다.

동일 RequestId/동일 payload는 기존 결과를 반환하고 다른 payload는 거절한다. 정산은 다른 RequestId로 다시 제출해도 RaidId+PlayerId와 결과 hash로 중복 적용을 막는다. terminal 결과는 덮어쓰지 않으며 상충 결과는 오류로 반환한다.

## 7. 상태 구성

세션 단계, 개인 결과, 정산 상태를 분리한다. Host의 탈출과 관전은 동시에 표현할 수 있어야 한다.

| 구분 | 상태 |
| --- | --- |
| 큐 | Queued / Assigned / Cancelled |
| RaidSession | PreparingHost → Connecting → Ready → Running → Finalizing → Finished, 생성 실패는 Cancelled |
| 참가자 연결 | Pending / Connected / Disconnected |
| 참가자 결과 | Pending / Extracted / Dead |
| 참가자 관전 | IsSpectating |
| 반입 | NotCommitted / Committed / Released / Settled |
| 정산 | Pending / Processing / Settled |

```mermaid
flowchart TD
    Q["Queued: 3명 충족"] --> A["분대 배정 / Host 확정"]
    A --> H["PreparingHost"]
    H -->|"Host 생성 실패"| C["전체 취소 / 잠금 해제 / 로비"]
    H -->|"Host Ready"| J["Connecting / 반입 승인 / 티켓 검증"]
    J --> R["전원 연결 및 Ready"]
    R --> G["Running"]
    A -->|"일반 이탈"| D["해당 참가자 Dead"]
    J -->|"일반 이탈 / 접속 timeout"| D
    G -->|"탈출"| E["Extracted / 조작 동결"]
    E -->|"Host"| S["관전 / Listen 서버 유지"]
    G -->|"일반 이탈"| D
    G -->|"Host 연결 소실"| X["미확정 참가자 전원 Dead"]
    D --> T{"전원 결과 확정?"}
    E --> T
    S --> T
    X --> T
    T -->|"아니오"| K["다른 참가자 플레이 / Host 관전 유지"]
    T -->|"예"| Z["Finalizing / 정산 저장 완료 / Finished / 로비"]
```

시작 전 Ready 단계는 정확히 3명 모두가 유효한 연결·반입·준비 상태일 때만 통과한다. 최소 대응을 위해 시작 전 일반 이탈로 3인 시작이 불가능해지면 결과 미확정 참가자를 사망으로 확정하고 종료 절차로 보낸다. 이를 Host 생성 실패에 따른 무손실 취소 예외로 취급하지 않는다. 도표의 다른 참가자 플레이 유지 분기는 Running 중 개별 결과 확정에 적용한다.

Running에서는 비호스트 한 명의 사망·이탈만으로 세션을 종료하지 않는다. Host 선탈출 시에도 남은 참가자는 계속 플레이한다. 세션 종료는 전원 결과 확정과 필요한 정산 저장 이후에 수행한다.

## 8. API 구성안

아래 신규 경로는 제안이며 구현된 Endpoint가 아니다. BaseUrl `/api`와 기존 인벤토리 계약은 유지한다.

| 주체 | 메서드·경로 | 역할 |
| --- | --- | --- |
| Player | 기존 `/auth/*`, `/players/me`, `/inventory*`, `/definitions` | 유지 |
| Player | 기존 `POST /raids/reservations` | 예약·큐 접수 |
| Player | 기존 예약 조회·취소·요청 결과 경로 | 기존 식별자·멱등 재생 유지 |
| Player | `GET /matching/current` | 큐·분대·실제 세션 배정 조회 |
| Host | `POST /raid-sessions/{raidId}/host-ready` | Listen 서버 접속 가능 상태 등록 |
| Host | `POST /raid-sessions/{raidId}/host-creation-failed` | 생성 실패 예외로 전체 취소 |
| Player | `POST /raid-sessions/{raidId}/entry/commit` | 본인 반입 검증·잠금·Snapshot 확정 |
| Player | `GET /raid-sessions/{raidId}/connection` | Host Ready 이후 본인 티켓·접속 정보 |
| Host | `POST /raid-sessions/{raidId}/tickets/consume` | 접속자의 일회성 입장 검증 |
| Player | `POST /raid-sessions/{raidId}/members/me/ready` | 준비 상태 보고, 서버 측 입장 검증과 함께 확인 |
| Player | `POST /raid-sessions/{raidId}/members/me/leave` | 배정 후 본인 이탈·사망 처리 |
| Host | `POST /raid-sessions/{raidId}/heartbeat` | 최소 생존 신호·연결 상태 보고 |
| Host | `POST /raid-sessions/{raidId}/outcomes` | 탈출·이탈 등 참가자 결과 확정 요청 |
| Host | `POST /raid-sessions/{raidId}/settlements` | 개발용 결과 payload 제출 |
| Player | `GET /raid-sessions/{raidId}/settlement` | 본인 정산 결과 조회 |

기존 취소 API는 배정 전에는 일반 취소로 처리한다. 배정 후에는 생명주기 서비스의 이탈 규칙으로 처리하도록 계약을 확장하며, 과거 요청 재생은 과거 결과만 반환한다. 최신 클라이언트는 배정 후 이탈에 명시적인 leave를 사용한다. 이 동작 변경은 metadata 계약 버전·에러·응답 예제와 함께 고지한다.

Host 전용 요청은 로그인 여부뿐 아니라 해당 세션의 Host 신원과 상태를 확인한다. 티켓 소비는 대상 플레이어/레이드/만료/재사용 여부를 검증하며 네트워크 재전송은 같은 RequestId로 결과를 재생한다. Listen Host 인증은 결과의 신뢰성을 보장하지 않으므로 개발용 경계는 별도로 적용한다.

Host heartbeat 소실과 접속 기한 만료는 RaidTimeoutWorker가 DB 시각/기한으로 감지한다. 비호스트 단절은 UE Host 보고로 반영하고, Host 자체가 사라지면 Backend가 미확정 참가자 결과를 사망으로 확정한다. 프로세스가 재시작해도 DB 기한을 읽어 같은 규칙을 이어 적용한다.

## 9. 정상 호출 순서와 정산

1. 로그인 후 players/me 또는 inventory Snapshot을 조회한다.
2. 로비 연산은 기존 명령 API로 보내고 Delta를 해당 baseRevision에서 한 번 적용한다.
3. 예약 접수 후 매칭 상태를 조회한다. 3명을 배정하고 최초 순번 참가자를 Host로 정한다.
4. Host가 Listen World를 생성한다. 실패하면 생성 실패를 보고하여 전원 로비로 돌아간다.
5. Host가 실제 접속 가능한 상태에서 host-ready를 등록한다.
6. 참가자마다 반입 commit으로 장비·가방 내용물을 확정하고 잠근다.
7. 연결 정보를 조회하고 Host가 티켓을 검증한다. Host 자신도 반입·입장·Ready 검증을 통과해야 한다.
8. 전원 준비 후 레이드를 시작한다. 생성 중인 동안 다른 클라이언트에 접속을 강제하지 않는다.
9. UE 서버가 월드·레이드 인벤토리·탈출을 처리한다. 이탈은 확정 정책에 따라 사망으로 처리한다.
10. Host가 선탈출하면 결과를 고정하고 관전한다. 전원 결과 확정 후 최종 정산한다.
11. 개발용 정산을 영구 저장하고 잠금/활성 참가 상태를 마감한다. 로비는 최신 Snapshot을 조회한다.

사망은 단순 잠금 해제가 아니다. 확정된 반입/레이드 아이템 집합에 대한 손실 처리를 정산한다. 보호 슬롯 정책은 미구현이므로 임의 보호 반환을 추가하지 않는다. 성공 탈출은 검증된 반환/획득/소모 내역을 적용한다. 서로 다른 참가자의 claim이 같은 ItemId를 중복 반환할 수 없다.

Listen 결과는 명시적인 ListenDevelopment 환경과 별도 개발용 DB/Mock에만 반영한다. 기본 미설정 상태에서는 결과 반영을 거절하며 플레이어 영구 계정의 실제 서비스 DB에 Listen 결과를 쓰지 않는다. 향후 Dedicated 인증 결과를 반영하는 경계와 구분한다.

## 10. 실행 환경

| 항목 | 구성 |
| --- | --- |
| SDK | .NET 10. `Server/global.json`과 Resolve-DotNet.ps1 사용 |
| DB | MSSQL, ConnectionStrings__Inventory로 환경별 지정 |
| 테스트 DB | DELTAFORCE_TEST_SQL의 서버에 임의 이름의 격리 DB 생성·제거 |
| API | 기존 `/api`, 상태 확인 `/health/live`, `/health/ready` |
| LAN | 실제 LAN 수신 주소와 AllowedHosts 설정, 필요한 방화벽 규칙 검증 |
| 클라이언트 | 서버 PC의 LAN 주소 사용. 다른 PC에서 127.0.0.1 사용 금지 |
| 실패 감지 | Host heartbeat 주기·접속 timeout을 서버 설정으로 관리 |
| 세션 인증 | 초기 단일 API의 기존 메모리 세션 유지. 재시작 후 재로그인 |
| 비밀값 | 환경 변수 또는 로컬 설정. 토큰·비밀 접속 정보 Git 저장 금지 |

현재 기본 수신 주소와 AllowedHosts는 로컬용이다. 실제 LAN 테스트 전 함께 설정한다. Host heartbeat/접속 기한의 구체적인 초 단위 값은 LAN 검증에 맞춰 정한다.

## 11. 구현 순서와 완료 조건

| 단계 | 구현 | 완료 조건 |
| --- | --- | --- |
| P0 | 현재 구조·환경·기존 검증 확인 | 기존 전체 검증 재현 및 제한 기록 |
| P1 | 기존 인벤토리 계약·공통 벡터·UE 연동 명세 | 7개 연산, 실패 보존, Delta·Revision·재시도 기준 확정 |
| P2 | 큐·분대·Host·예약 호환 Migration | 3인/6인 동시 매칭·취소 경쟁에서 중복 배정 없음 |
| P3 | 공동 세션·Host 생성/실패·접속·티켓·Ready | 생성 실패만 전체 무손실 취소, 그 외 이탈 사망, 조기 시작 차단 |
| P4 | 반입 Snapshot·재귀 잠금·레이드 정의 계약 | 잠금 우회·중복 반입 차단, 생성 실패 시 잠금 해제 |
| P5 | 개발용 정산·Host 관전·이탈 사망·세션 마감 | 중복 지급 없음, Host 단절 시 미확정자 사망, 확정 결과 보존 |
| P6 | 전체 HTTP 사이클·문서·실제 LAN 연결 | 3인 입장→탈출/사망→정산→복귀→재입장 |

P3의 반입/정산 연동은 P4/P5에서 완성한다. 이전 단계에서 DTO/상태만 준비한 기능은 실행 완료로 표시하지 않는다. UE 실제 LAN 연결 검증은 HTTP 모의 검사와 별도로 기록한다.

필수 신규 검증은 동시 6인 배정, 배정/취소 경합, Host 생성 실패 취소, 생성 이후 실패 예외 거절, 비호스트 이탈 사망, Host 단절 시 미확정자 사망, Host 선탈출 관전, 반입 잠금, 티켓 재사용, 정산 재시도/충돌, 재시작 후 timeout 처리다.

## 12. 현재 검증 기록

2026-12-01 P0 실행 결과:

- Release 빌드: 경고 0 / 오류 0.
- 도메인 테스트: 10개 통과.
- HTTP/MSSQL: Postman 호출 전 검사까지 통과. 임시 DB 정리 확인.
- 전체 스크립트: postman.exe 부재로 마지막 단계 실패, 종료 코드 1. 전체 통과로 기록하지 않음.
- 계약 생성: 임시 경로에서 재생성한 OpenAPI/Postman이 저장 파일과 바이트 단위 일치.
- 실제 UE 빌드·LAN 3인 접속·신규 매칭/레이드 기능은 이번에 검증하지 않음.

본 문서 추가 시에는 실행 코드·DB·생성 계약 파일을 변경하지 않았다.
