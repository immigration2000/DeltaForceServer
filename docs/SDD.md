# DeltaForceServer — V3 서버 구조 및 구성

기준일: 2026-12-02. API metadata 1.4.0. 구현된 Backend 구조를 설명한다. 실제 UE LAN/게임플레이는 별도 연동 검증 대상이다. [검증 결과](TEST_REPORT.md), [실행·인계](HANDOFF.md), [UE 연동](UE_INTEGRATION.md).

## 실행 경계

```mermaid
flowchart LR
    Client["UE Client: UI / 프리뷰 / 캐시"] -->|"HTTP /api"| Api["DeltaForce.Api"]
    Api --> Services["Application 계약 / Infrastructure 서비스"]
    Services --> Domain["Domain: 인벤토리 / 생명주기 규칙"]
    Services --> SQL["EF Core / MSSQL"]
    Client -->|"접속 / RPC"| Raid["UE Listen Server"]
    Raid -->|"상태·결과 / Host 인증"| Api
    Contracts["OpenAPI / 정의 / 공통 벡터"] -.-> Client
    Contracts -.-> Services
```

Backend는 계정·영구 인벤토리·로비 명령·매칭·입장 승인·반입·정산 저장을 소유한다. UE 서버는 월드·실시간 인벤토리·스폰·탈출·이벤트 실행을 소유한다. 클라이언트는 의도와 프리뷰를 다루고 승인 결과를 반영한다.

실행 API와 MSSQL을 각각 하나로 시작한다. 별도 마이크로서비스·메시지 브로커·재접속/Host Migration은 추가하지 않았다. Listen 기능은 명시적으로 허용한 Development DB에 제한한다.

## 실제 솔루션 구성

```text
Server/
├─ src/
│  ├─ DeltaForce.Api/
│  │  ├─ Program.cs                 DI·인증·기존 API·실행 초기화
│  │  ├─ Sessions.cs                기존 플레이어 메모리 세션
│  │  ├─ RaidEndpoints.cs           기존 예약 API
│  │  └─ RaidSessionEndpoints.cs    매칭 조회·입장·세션·결과·holding
│  ├─ DeltaForce.Application/
│  │  ├─ Contracts.cs              기존 인벤토리·인증 DTO
│  │  ├─ PlayerContracts.cs         플레이어 통합 조회
│  │  ├─ RaidContracts.cs           기존 예약 DTO
│  │  ├─ RaidSessionContracts.cs    세션·반입·정산 DTO 및 공개 서비스 계약
│  │  └─ RaidPlanContracts.cs       UE 계획·이벤트 보고 DTO
│  ├─ DeltaForce.Domain/
│  │  ├─ Inventory.cs              배치·장착·스택·순환 규칙
│  │  └─ RaidLifecycle.cs          세션/결과 enum·이탈 정책
│  └─ DeltaForce.Infrastructure/
│     ├─ InventoryDbContext.cs      기존 모델 및 신규 모델 연결
│     ├─ Accounts.cs / PlayerData.cs / InventoryService.cs
│     ├─ RaidReservationService.cs  기존 예약·취소·재생 호환
│     ├─ MatchingService.cs         큐 순번·3인 배정·Host 선정
│     ├─ RaidSessionService.cs      공개 유스케이스·상태·요청 기록·transaction
│     ├─ RaidEntryService.cs        반입 closure·잠금·티켓
│     ├─ RaidSettlementService.cs   아이템 귀속·손실·반환·holding
│     ├─ RaidSessionData.cs         신규 EF 엔티티·DB gate·환경 제한
│     ├─ ContainerItemCatalog.cs    아이템→컨테이너 정의 매핑
│     ├─ RaidTimeoutWorker.cs       기한/Host 소실 처리
│     └─ Migrations/               기존 Migration + 증분 변경 2개
├─ tests/
│  ├─ DeltaForce.Domain.Tests/      순수 규칙·정책
│  └─ DeltaForce.IntegrationChecks/ 실제 HTTP/MSSQL·Postman
└─ tools/
   ├─ build_contract.py            기존 계약 생성 진입점
   └─ raid_contract.py             신규 계약·3인 Postman 생성 규칙
```

Api는 인증·HTTP에 집중하고 IRaidSessionService를 호출한다. RaidSessionService는 entry/settlement 서비스를 같은 DbContext와 transaction 안에서 조합한다. Domain은 HTTP/EF를 참조하지 않는다. 기존 파일을 일괄 이동하거나 기존 인벤토리를 다시 작성하지 않았다.

## 매칭과 ID

기존 RaidEntries를 큐 항목으로 재사용하고 QueueSequence identity를 추가했다. transaction-owned SQL gate 안에서 접수·순번 발급·3인 선택·배정·요청 기록을 수행한다. 클라이언트 시각을 사용하지 않는다.

| ID | 의미 |
| --- | --- |
| 예약 응답 raidId | 기존 개인 예약 ID, 과거 응답 보존 |
| entryId | 개인 예약·입장 연결 |
| assignment.raidId | 신규 공동 세션 ID |
| matchId / squadId | 같은 3인 배정·분대 |
| hostPlayerId | 최소 QueueSequence 참가자 |

RaidEntries.SessionRaidId가 개인 예약과 공동 세션을 연결한다. 별도 MatchQueueEntries/MatchAssignments 테이블 없이 기존 큐와 RaidSessions의 MatchId/SquadId로 구성했다. 기존 RequestId 재생 결과를 새 ID로 다시 쓰지 않는다.

## 상태와 확정 정책

세션은 PreparingHost → Connecting → Running → Finalizing → Finished다. 개인 Ready가 전원 충족되면 즉시 Running이 된다. 개인 결과 Pending/Extracted/Dead와 Host 관전을 별도로 표현한다.

| 상황 | 처리 |
| --- | --- |
| 배정 전 큐 취소 | 일반 취소 |
| PreparingHost의 명시적 Host 생성 실패 | 전체 Cancelled·무손실 로비 복귀 |
| 그 외 배정 후 이탈/실패/timeout | 해당 플레이어 사망 |
| 시작 전 인원 미달 또는 Host 소실 | 결과 미확정 분대원 전원 사망 |
| 정상 Host 선탈출 | Extracted 고정·관전·Listen 및 heartbeat 유지 |
| 확정 탈출 이후 Host 소실 | 확정 결과 보존·미확정자만 사망 |

사망 손실은 반입 확정 집합에 적용한다. 반입되지 않은 창고를 일괄 삭제하지 않는다. 생성 실패 예외는 host-ready 이후 사용할 수 없다. 자세한 흐름은 [RAID_LIFECYCLE](RAID_LIFECYCLE.md).

## 반입과 티켓

Host가 실제 수신 준비 상태를 등록한 뒤 각 참가자가 commit한다. Backend는 장착품과 하위 컨테이너 내용을 재귀적으로 선택하고 Revision/정의 버전을 검증하여 불변 Snapshot을 저장한다. 예약 자체는 잠금이나 Revision 변경을 만들지 않는다.

RaidItemLocks는 ItemId를 잠그며 InventoryService는 컨테이너의 OwnerItemId를 통해 잠금을 확인한다. 가방 ItemId와 ContainerId가 달라도 안팎 이동·회전·교환·스택으로 우회할 수 없다.

티켓은 플레이어·세션에 귀속되고 만료·단일 소비를 검증한다. DB에는 hash와 Data Protection으로 보호한 토큰을 저장한다. 소비 결과는 RequestId로 재생할 수 있지만 새 요청으로 같은 티켓을 재사용할 수 없다. 로그인 토큰과 입장 티켓은 별도다.

모든 참가자(Host 포함)의 반입·티켓 소비·Ready가 확인되어야 Running이 된다. entry/command 결과 조회로 응답 유실을 처리한다. 재접속 게임플레이는 구현하지 않는다.

## 정산과 아이템 귀속

Host가 개인 outcome과 최종 반환 집합을 보고하면 이를 동결한다. 세 명의 결과가 확정되면 전체 반입 closure를 제거하고 반환자의 최종 귀속·위치·컨테이너를 저장한다. 아이템·Revision·claim·정산 응답·활성 상태 변경은 하나의 transaction이다.

동일 RaidId+PlayerId 결과를 중복 저장할 수 없고 동일 RaidId+ItemId를 여러 참가자에게 지급할 수 없다. 새 GUID는 기존 아이템/tombstone/claim과 충돌할 수 없다. 같은 아이템은 이후 레이드에 다시 반입할 수 있다.

신규 가방/리그의 레이아웃은 container-items.v1.json의 서버 정의로 생성한다. 원본 inventory.v1.json 바이트와 정의 버전은 보존했다. 반환 공간 부족은 PendingReturns에 root와 내용을 함께 보관하고 최신 Revision의 claim으로 수령한다.

Listen의 월드 결과는 조작 가능한 개발 입력이다. Production에서 이 경로를 켜지 않고, Development + 명시적 옵션 + 실제 DB 이름 일치 조건을 요구한다. Dedicated 인증/정산 신뢰 경계는 후속이다.

## 레이드 계획과 이벤트

Host bootstrap은 세 참가자의 반입·아이템 정의/규칙 버전·안정된 Seed를 제공한다. UE가 실제 스폰·탈출·이벤트를 계산한다.

선택적 plan 보고는 3인 ID, 공통 스폰 그룹, 서로 다른 스폰 지점 ID, 동일 탈출 후보, Seed/아이템 버전을 확인하고 불변 JSON으로 저장한다. UE RaidDefinitionVersion은 실행 기록으로 남기며 Backend가 UE DT 원본을 대신 검증하지 않는다.

RaidEvents는 PreRaid/DuringRaid 선정과 Selected→Triggered→Completed 전이를 기록한다. 가중치·배타 조건·횟수·발동 조건·공개/Actor 실행·보상 계산은 UE 책임이다. 이벤트 기록 API 자체는 아이템을 지급하지 않는다.

## DB·동시성·장애

현재 규모에 맞춰 단일 DeltaForce.Raids gate → 정렬된 플레이어 행 잠금 순서를 사용한다. inventory 단독 경로는 기존 플레이어 잠금만 획득한다. gate는 transaction 소유라 프로세스 종료 시 해제된다.

큐 배정과 취소, 결과 확정과 Host 소실은 같은 상태/잠금 기준으로 경쟁한다. SQL 실패는 전체 rollback하고 같은 RequestId로 재시도한다. timeout worker는 세션별 transaction을 사용해 한 세션의 장애가 다른 세션을 막지 않게 한다.

세션·Snapshot·기한·요청 결과는 DB에 남는다. Backend 재시작 시 로그인은 다시 수행하고 기존 세션과 요청 결과를 재조회한다. DB 구조는 [DATABASE_SCHEMA](DATABASE_SCHEMA.md), API는 [API_REFERENCE](API_REFERENCE.md)를 따른다.

## 구현과 검증 범위

Backend HTTP/MSSQL 흐름과 로컬 Postman 검증을 구현했다. 실제 UE Listen 생성 성공 여부는 UE 통합이 보고하고, 실제 LAN 3인 접속·RPC·복제·관전·월드 이벤트는 UE 단계에서 검증한다.

안전금고/키홀더 장착 정책, 내구도 게임 규칙, 봇·총기 데미지, Dedicated 서버 실행·인증, NAT/Relay는 후속이다. 현재 테스트 결과와 명령은 [TEST_REPORT](TEST_REPORT.md)에 기록한다.
