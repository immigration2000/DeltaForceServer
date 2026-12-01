# V3 Backend 검증 결과

검증일: 2026-12-02 (Asia/Seoul). 실제 UE 게임플레이가 아닌 Backend 실행 검증이다.

## 최종 실행 결과

| 항목 | 결과 |
| --- | --- |
| Release 전체 빌드 | 경고 0 / 오류 0 |
| xUnit | 19개 통과, 실패/건너뜀 0 |
| HTTP/MSSQL 통합 harness | 429 assertion 통과, 종료 코드 0 |
| Postman lobby | 11 요청 / 14 assertion, 실패 0 |
| Postman Listen 전체 흐름 | 33 요청 / 38 assertion, 실패 0 |
| OpenAPI syntax lint | 문제 없음 |
| EF pending model changes | 없음 |
| 계약 생성 재현 | OpenAPI·lobby·listen 3개 파일 바이트 단위 일치 |
| 테스트 정리 | 테스트 프로세스 종료 및 임시 DB 제거 |

통합 harness 숫자는 컬렉션 실행 성공 검사 2개를 포함한다. Postman 내부 52개 assertion은 별도 집계다. 최종 원본 실행 로그는 gitignore 대상 `Server/artifacts/v3-test.log`에 있다.

## 실행 환경

- .NET SDK 10.0.203, UE 포함 SDK를 Resolve-DotNet.ps1로 선택.
- Windows localhost MSSQL, 통합 인증.
- 임의 이름의 `DeltaForce_Check_<GUID>` DB에 구 스키마를 준비하고 Migration 이행부터 검증.
- 동일 DB에 API 프로세스 여러 개를 실행하여 프로세스 간 요청·상태 일관성 확인.
- Postman CLI 1.96.0, 계정 로그인 없이 로컬 컬렉션 실행, `--no-report-events` 사용.
- 기존 개발 인벤토리 DB를 테스트 대상으로 사용하지 않음.

## 확인한 동작

1. 기존 인벤토리·플레이어·예약 회귀: 소유권, 7개 연산, Revision, 재전송, 슬롯 교환, 롤백, 재로그인 복원.
2. 6인 동시 접수에서 두 분대 구성, 참가자 중복 없음, DB 순번 기준 Host.
3. 취소/세 번째 접수 경쟁 및 배정 저장 실패 시 분대·세션·요청 결과 전체 롤백.
4. Host 생성 실패만 무손실 취소, Host 준비 후 생성 실패 경로 거절, 시작 전 일반 이탈 사망.
5. Host 준비 이전 입장 차단, 반입 재전송 동일 Snapshot, 전원 Ready 이전 시작 차단.
6. 반입한 가방과 재귀 내용물 잠금, ContainerId와 ItemId가 달라도 내용물 이동 우회 차단.
7. 잘못된/재사용 티켓 거절, 동일 소비 요청 재생, 보호된 티켓의 프로세스 간 복구.
8. 활성 세션·반입 Snapshot·잠금과 완료 요청 결과의 API 재시작 복구.
9. Host 선탈출 후 Running/관전 유지, 결과 변경 거절, Host heartbeat 소실 시 확정 탈출 보존·미확정자 사망.
10. 다른 플레이어의 가방·내용물 귀속 이전, 새 가방 컨테이너 생성, 기존 스택에 루팅 수량 합산.
11. 잘못된 컨테이너 내용물과 동일 아이템 중복 반환 거절.
12. 정산 SQL 실패 주입 시 결과·아이템·claim·세션 종료 롤백, 같은 요청 재시도 성공, 중복 Revision/지급 없음.
13. 창고 공간 부족 holding 보존, 공간 확보 후 수령과 동일 요청 재생, 이후 재매칭.
14. UE 계획의 3인 공통 스폰/탈출 후보 검증, PreRaid 선정과 DuringRaid 이벤트 전이/역행 거절.
15. 실제 DB 이름과 개발 허용 설정 불일치 시 Listen 변경 API 거절 및 인벤토리 보존.

## 미검증 및 후속

- 실제 UE 빌드, LAN의 3개 클라이언트 연결, RPC/Replication, Host 관전·맵 생명주기.
- 실제 UE 스폰/탈출 좌표, 이벤트 확률·배타·Actor 실행·지도 반영.
- Dedicated 실행/인증/운영 정산, NAT/Relay/Host Migration.
- 성능·부하와 장시간 운영. 현재 gate는 임시 LAN 개발 규모 기준이다.

## 재현 명령

```powershell
$env:DELTAFORCE_TEST_SQL='Server=localhost;Integrated Security=True;Encrypt=True;TrustServerCertificate=True'
.\Server\Test-Server.ps1 -Configuration Release
postman spec lint .\Contracts\OpenApi\backend.v1.json --issueType syntax --no-report-events
```

원본 inventory.v1.json SHA-256은 `344571e032ad5ff6e5a37e7bff123978070d3bda94b94106dbfb2ed992b30997`로 보존했다. 컨테이너 매핑은 별도 정의 파일로 추가했다.
