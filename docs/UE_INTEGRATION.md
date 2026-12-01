# UE C++ 연동 계약

기준일: 2026-12-02. 이 문서는 백엔드 호출 인계이며 UE 소스/Blueprint 구현 완료를 의미하지 않는다.

## 클래스별 연결

| 클래스 후보 | 연결 책임 |
| --- | --- |
| UBackendSubsystem | /auth/login, Bearer 인증, HTTP·RequestId 재시도, 401 재로그인 |
| UItemCatalogSubsystem | /definitions, /container-definitions, 정의 버전과 DT 확인 |
| ULobbyInventorySubsystem | /inventory 또는 /players/me, operation 명령, Delta·Revision 적용 |
| FInventoryDataBuilder | Snapshot + DT 조립, 아이템/컨테이너 인덱스 |
| FInventoryPreview | 동일 placement 벡터 기준의 빨강/초록 프리뷰 |
| URaidSessionSubsystem | 예약·매칭 조회, Host/참가자 분기, 연결·준비·결과 조회 |
| ARaidGameMode | 실제 Listen 준비 확인, 티켓 소비, 전원 Ready, 스폰·탈출·결과 보고 |
| ARaidGameState | 공개 가능한 세션/이벤트 상태 복제 |
| ARaidPlayerController | 소유자 요청, 접속 종료 보고 경로, Host 관전 |
| ARaidPlayerState | 개인 결과, 결과 동결 및 관전 상태 |
| URaidInventoryComponent | 반입 Snapshot으로 초기화, RPC 검증·소유자 복제, 최종 반환 집합 |

실제 클래스명은 UE 프로젝트에서 정한다. UI가 직접 HTTP를 호출하지 않고 Subsystem의 변경 이벤트를 구독한다.

## JSON 규칙

- 정확한 camelCase, 알 수 없는 요청 속성은 거절한다.
- GUID는 lowercase 하이픈 문자열, 정의 ID/GameplayTag는 원래 대소문자를 유지한다.
- Revision, QueueSequence, experience는 정밀도 보존용 int64 10진 문자열이다. serverSeed와 셀 좌표는 int32 JSON 숫자다.
- 시간은 UTC ISO 8601, enum은 `PreparingHost`, `Extracted` 같은 대소문자 구분 문자열이다.
- nullable 필드와 배열 형태는 OpenAPI를 따른다. Enum 정수 전송은 허용하지 않는다.
- Snapshot Delta의 updatedItems는 전체 upsert다. baseRevision이 다르면 Snapshot을 재조회한다.
- 서버 요청 최대 본문은 64 KiB다. 반환 집합은 상태 변경 내용만으로 임의 축약하지 말고 해당 플레이어의 최종 반환 아이템을 전달한다.

## 식별자 주의

예약 응답의 raidId는 기존 개인 예약 ID다. `GET /api/matching/current`의 `assignment.raidId`가 실제 공동 레이드 ID이며 `/api/raid-sessions/{raidId}`에는 이것을 사용한다. EntryId는 개인 반입/예약 연결 ID다.

## 호출 순서

1. 로그인 → inventory/players/me 조회 → 로비 명령 결과 반영.
2. `POST /raids/reservations {requestId,mapId}`. 응답 Reserved를 곧바로 접속 지시로 해석하지 않는다.
3. `GET /matching/current`를 약 2초 간격으로 조회한다. assignment의 HostPlayerId로 분기한다.
4. Host가 UE 맵을 Listen으로 열고 실제 수신 준비 후 `POST /raid-sessions/{id}/host-ready {requestId,address,port}`.
5. 생성 실패는 PreparingHost에서만 host-creation-failed를 호출한다. 나머지 연결 소실/실패는 사망 정책을 따른다.
6. 전원 `POST /raid-sessions/{id}/entry/commit {requestId,expectedRevision,definitionVersion}`. 서버가 장착품과 재귀 내용을 선택한다. 임의 전체 창고 Snapshot을 보내지 않는다.
7. 응답 snapshot으로 UE Raid 인벤토리를 초기화한다. 응답 유실 시 동일 키 재전송 또는 own entry 조회로 복구한다.
8. 각자 connection을 조회하고 자신의 입장 티켓만 전달한다. 로그인 Bearer 토큰을 Travel URL에 넣지 않는다.
9. Host는 실제 접속을 승인할 때 tickets/consume에 `{requestId,playerId,ticket}`을 제출한다. Host 본인도 같은 입장 검증을 통과한다.
10. Host는 전원 commit 이후 bootstrap에서 세 참가자의 반입 데이터·버전·Seed를 얻는다. 실제 스폰 그룹·탈출 후보·이벤트를 UE에서 계산한다.
11. 필요하면 Ready 이전 plan으로 UE 계획을 기록한다. 이 보고는 선택적이며 좌표·Actor 실행 로직을 Backend가 대신하지 않는다.
12. 각자 members/me/ready를 제출한다. 전원 연결·Ready일 때 Running이 된다.
13. Host는 약 5초 간격 heartbeat를 보낸다. 기본 Host 기한 30초, 접속 기한 120초, 최대 레이드 1800초다.
14. 탈출 시 Host가 outcomes로 개인 결과와 최종 returnedItems를 보낸다. 결과 확정 이후 해당 플레이어는 루팅·이동 연산 등 권한 행동을 중단한다.
15. 전원 결과 확정 시 Backend가 자동으로 정산한다. settlement 조회 후 최신 inventory를 조회하고 로비로 돌아간다.

## 결과와 반환 아이템

```json
{
  "requestId": "11111111-1111-4111-8111-111111111111",
  "playerId": "22222222-2222-4222-8222-222222222222",
  "outcome": "Extracted",
  "returnedItems": []
}
```

위 예시는 반환 아이템이 없는 정상 탈출이다. 실제 아이템은 itemId, definitionId, quantity, currentDurability, location을 전달한다. maxDurability·가격·PlayerId 소유권을 아이템마다 지정하지 않는다. 반입 아이템은 기존 GUID/정의를 유지하고 신규 루팅/분할 아이템은 새 GUID를 사용한다. 스택은 정의 최대 수량을 지킨다.

가방과 하위 내용을 함께 반환해야 하며, 반환하지 않는 가방 안에 아이템을 남겨둘 수 없다. 다른 참가자의 반입 아이템도 최종 획득자가 반환할 수 있지만 두 명이 동일 ItemId를 반환할 수 없다. 새 가방/리그는 container-definitions의 서버 매핑을 사용하며 ContainerId=ItemId다. 기존 가방의 ContainerId는 Snapshot 값을 유지한다.

Backend는 요청 위치에 배치할 수 없으면 창고 First Fit을 시도하고, 공간 부족은 holding에 전체 그룹을 보존한다. holding 조회 후 공간을 확보하고 최신 Revision으로 claim한다.

## Host 관전과 이탈

Host가 Extracted가 되어도 session.Phase가 Running이면 서버를 유지한다. isSpectating 상태를 UI/관전에 반영하고 heartbeat를 계속 보낸다. 다른 참가자가 종료하기 전에 OpenLevel/Disconnect/DestroySession을 호출하지 않는다.

비호스트 단절은 Host가 Dead 결과와 빈 returnedItems를 보고한다. 시작 전 단절도 Dead 보고가 가능하며 이 경우 미확정 분대원 전원을 사망 처리한다. 클라이언트가 자발적으로 나가면 members/me/leave를 사용한다. Host 프로세스가 사라지면 Backend timeout이 미확정 참가자를 사망 처리한다.

## 오류와 재시도

| 오류 | 클라이언트 대응 |
| --- | --- |
| 네트워크 timeout/503 | 같은 RequestId·같은 payload 재전송. 미기록 404는 실패 확정이 아님 |
| RequestPayloadMismatch | 새 의도에 새 RequestId 사용 |
| RevisionMismatch / DefinitionMismatch | 최신 Snapshot/정의로 재동기화하고 새 명령 |
| RaidItemLocked | 반입 아이템의 로비 조작 차단, 세션 상태 조회 |
| HostNotReady / EntryNotConnected | 상태 조회 후 올바른 단계에서 새 명령 |
| InvalidEntryTicket / TicketAlreadyConsumed | 접속 거절. 재접속 자동 복구 없음 |
| OutcomeConflict / DuplicateRaidClaim | 고정 결과 변경 금지, Host 최종 아이템 귀속 확인 |
| HoldingSpaceUnavailable | 공간 확보 후 최신 Revision과 새 RequestId로 수령 |
| ListenDevelopmentOnly | 개발용 서버/DB 설정 확인 |

새 명령 결과 조회는 `/raid-sessions/requests/{requestId}`다. 요청 결과는 과거 응답이므로 현재 세션 상태는 별도로 조회한다. settlements POST는 이미 고정된 3인 결과를 확인하는 멱등 경로이며, 일반 흐름에서는 마지막 outcomes가 자동 정산한다.
