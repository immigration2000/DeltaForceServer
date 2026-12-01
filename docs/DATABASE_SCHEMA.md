# V3 DB 구성

EF Core Migration이 실행 스키마의 기준이다. 기존 InitialLobbyInventory, RaidReservations, PlayerData에 ListenRaidLifecycle과 RaidPlanRecords를 추가했다. 기존 데이터 삭제나 전체 초기화 Migration은 없다.

## 기존 테이블

Players, ItemInstances, ItemLocations, Containers, OperationRecords, RetiredItems, BlackSites, CraftingJobs, PlayerRuntime을 유지한다. RaidEntries에는 QueueSequence identity와 nullable SessionRaidId를 추가하고 상태 체크 제약을 확장했다. RaidRequestRecords의 기존 요청 응답은 변경하지 않는다.

## 신규 테이블/필드

| 저장 위치 | 역할·제약 |
| --- | --- |
| RaidEntries.QueueSequence | DB 접수 순번, raid gate 안에서 발급 |
| RaidEntries.SessionRaidId | 기존 개인 예약과 실제 공동 세션 연결 |
| RaidSessions | RaidId PK, MatchId/SquadId unique, Host, Map, Phase, Address/Port, 기한·Host 시각, 정의 버전, PlanJson |
| RaidMembers | RaidId+PlayerId PK, EntryId unique, PlayerId 활성 참여 filtered unique, 연결·Ready·결과·반입 Snapshot·티켓·정산 여부 |
| RaidItemLocks | ItemId PK, RaidId+PlayerId FK, 재귀 반입 잠금 |
| RaidCommands | PlayerId+RequestId PK, payload hash·HTTP 상태·결과 JSON |
| RaidSettlements | RaidId+PlayerId PK, 결과 hash·응답 JSON |
| RaidItemClaims | RaidId+ItemId PK, 반환 귀속 PlayerId. 같은 아이템을 이후 레이드에 다시 반입 가능 |
| PendingReturns | 그룹 root ItemId PK, PlayerId·RaidId·전체 반환 그룹 JSON |
| RaidEvents | RaidId+EventInstanceId PK, EventId·SelectionMode·Phase |

```mermaid
erDiagram
    Players ||--o{ RaidEntries : reserves
    RaidEntries ||--o| RaidMembers : enters
    RaidSessions ||--|{ RaidMembers : includes
    Players ||--o{ RaidMembers : participates
    RaidMembers ||--o{ RaidItemLocks : locks
    RaidMembers ||--o| RaidSettlements : settles
    RaidMembers ||--o{ RaidItemClaims : receives
    RaidSessions ||--o{ RaidEvents : records
    Players ||--o{ PendingReturns : holds
    Players ||--o{ ItemInstances : owns
    ItemInstances ||--|| ItemLocations : located
    Containers ||--o{ ItemLocations : contains
```

개인 예약 RaidId와 SessionRaidId의 연결은 애플리케이션에서 관리한다.

## 트랜잭션

임시 LAN 서버에서는 transaction-owned `sp_getapplock`의 단일 `DeltaForce.Raids` gate를 사용한다. 순서는 raid gate → PlayerId를 정렬한 플레이어 행 잠금 → 상태·아이템·결과 저장이다. 인벤토리 단독 요청은 기존 플레이어 행 잠금만 사용한다.

반입 아이템은 기존 DB 위치를 유지하면서 잠근다. 최종 정산에서 전체 반입 closure의 위치 → 컨테이너 → 아이템을 같은 트랜잭션 안에서 제거하고, 반환자의 귀속/위치로 다시 저장한다. 이 순서로 기존 플레이어 복합 FK를 지키면서 가방 내용물을 이전한다. 다른 플레이어의 창고는 정산 대상으로 포함하지 않는다.

동일 아이템의 여러 반환 claim은 결과 접수와 최종 저장 양쪽에서 막는다. 신규 아이템은 기존 item/tombstone/claim과 충돌할 수 없다. 소모·손실된 반입 GUID는 RetiredItems로 보존한다. holding에 있는 아이템은 일반 inventory 조작 대상이 아니며 claim 성공 시에만 일반 저장 모델에 배치한다.

기존 OperationRecords 및 신규 RaidCommands/정산 기록은 현재 TTL 삭제를 하지 않는다. ticket hash와 보호된 토큰을 분리하고 로그인 세션 원문은 DB에 저장하지 않는다.

## Migration 확인

Server 디렉터리에서 .NET 10 SDK로 실행한다.

```powershell
dotnet tool restore --tool-manifest .\dotnet-tools.json
dotnet tool run dotnet-ef migrations has-pending-model-changes --project .\src\DeltaForce.Infrastructure --startup-project .\src\DeltaForce.Api
```

운영 데이터에 Migration을 적용하기 전에는 별도 백업·이행 검증을 수행한다. Listen 개발 실행은 별도 DB에 적용한다.
