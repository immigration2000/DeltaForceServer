# API 1.4.0

BaseUrl `/api`. 정확한 필드·타입·Nullable·응답 코드는 [OpenAPI](../Contracts/OpenApi/backend.v1.json)를 따른다. 원본 생성기는 `Server/tools/build_contract.py`와 `raid_contract.py`다.

## 기존 API

인증, definitions, players/me, inventory 조회·operations, raids 예약·조회·취소·요청 결과를 유지한다. 예약 상태는 Reserved 외에 Matched/InRaid/Finished를 표현한다. 배정 후 취소는 사망 규칙을 따른다.

## 신규 API

| Method | 경로 | 권한/결과 |
| --- | --- | --- |
| GET | /container-definitions | 로그인, 서버 컨테이너 매핑 |
| GET | /matching/current | 본인 큐·공동 세션 배정 |
| GET | /raid-sessions/{id} | 참가자, 현재 상태 |
| GET | /raid-sessions/{id}/entry | 본인 반입 Snapshot |
| GET | /raid-sessions/{id}/bootstrap | Host, 전원 반입 이후 설정·Snapshot |
| POST | /raid-sessions/{id}/host-ready | Host, 실제 Listen 준비 완료 |
| POST | /raid-sessions/{id}/host-creation-failed | Host, 생성 단계에서만 무손실 전체 취소 |
| POST | /raid-sessions/{id}/entry/commit | 본인, Revision/정의 검증·반입 잠금 |
| GET | /raid-sessions/{id}/connection | 본인, 미소비 티켓·접속 정보 |
| POST | /raid-sessions/{id}/tickets/consume | Host, 대상자·레이드·만료·재사용 검사 |
| POST | /raid-sessions/{id}/members/me/ready | 본인, 입장 검증 후 Ready |
| POST | /raid-sessions/{id}/members/me/leave | 본인, 이탈 사망 |
| POST | /raid-sessions/{id}/heartbeat | Host, 생존 신호, 본문 없음 |
| POST | /raid-sessions/{id}/plan | Host, UE 계획 일관성 검사·불변 기록 |
| POST | /raid-sessions/{id}/events | Host, 이벤트 선정/발동/완료 기록 |
| POST | /raid-sessions/{id}/outcomes | Host, 탈출/사망 결과 동결·전원 종료 시 정산 |
| POST | /raid-sessions/{id}/settlements | Host, 기존 3인 고정 결과 확인·멱등 정산 |
| GET | /raid-sessions/{id}/settlement | 본인, 저장된 결과·Revision·holding 개수 |
| GET | /raid-sessions/requests/{requestId} | 본인, 과거 명령의 원래 HTTP 응답 재생 |
| GET | /inventory/holding | 본인, 공간 부족 반환 그룹 |
| POST | /inventory/holding/{itemId}/claim | 본인, 최신 Revision으로 그룹 수령 |

모든 변경 명령은 RequestId를 받는다. heartbeat는 새 생존 시각을 보고하는 예외다. 같은 키/같은 payload는 과거 응답, 다른 payload는 409다. 과거 결과 응답을 현재 상태로 해석하지 않는다. 신규 레이드 변경 기능은 Development 환경과 명시적으로 지정한 별도 DB를 요구한다.

기본 실패 응답은 `{errorCode,retryable}`이며 DB 장애는 503/DependencyUnavailable/retryable=true다. 유효한 인벤토리 명령의 규칙 실패는 기존 OperationResult다. 형식이 잘못된 JSON의 400은 본문이 없을 수 있다.

티켓은 로그인 토큰과 별도이며 DB에는 hash와 보호된 토큰을 저장한다. connection/entry/bootstrap을 포함한 API는 no-store 응답이다. 비밀 토큰을 로그·저장소·일반 세션 응답에 노출하지 않는다.

## 실행 가능한 요청

- `Contracts/Postman/lobby.postman_collection.json`: 기존 11 요청/14 assertion.
- `Contracts/Postman/listen.postman_collection.json`: 3인 HTTP 전체 흐름 33 요청/38 assertion.

listen 컬렉션은 서로 다른 3개 기존 계정 userA/userB/userC, password, baseUrl(예: http://127.0.0.1:5099)을 환경 변수로 사용한다. RequestId는 실행 시 생성한다. 컬렉션의 Host A 선정 검사는 다른 참가자가 대기 중이지 않은 격리 환경에서 실행한다. `--no-report-events`를 사용해 로컬에서 검증한다.
