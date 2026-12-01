# Listen 레이드 생명주기

## 세션과 개인 결과

```mermaid
stateDiagram-v2
    [*] --> PreparingHost: 3인 배정
    PreparingHost --> Cancelled: 명시적인 Host 생성 실패
    PreparingHost --> Connecting: Host Ready
    Connecting --> Running: 전원 반입·연결·Ready
    PreparingHost --> Finalizing: 그 외 이탈/기한 초과
    Connecting --> Finalizing: 그 외 이탈/기한 초과
    Running --> Running: 개인 탈출/비호스트 사망, 다른 참가자 활동
    Running --> Finalizing: 전원 결과 확정 또는 Host 소실
    Finalizing --> Finished: 정산 transaction commit
    Cancelled --> [*]
    Finished --> [*]
```

개인 결과는 Pending/Extracted/Dead다. Ready는 개인 필드이며 세 명 모두 Ready면 즉시 Running으로 전이한다. 별도 Ready 세션 단계는 저장하지 않는다. Host의 isSpectating은 Extracted와 세션 미종료 상태에서 계산한다.

PreparingHost의 명시적 생성 실패만 전원 무손실 취소다. Host가 준비됐다고 등록한 이후에는 이 경로를 사용할 수 없다. 생성 실패 보고 없이 Host 프로세스가 사라지거나 기한이 지나는 경우에는 일반 이탈 사망 규칙을 따른다.

Running 중 비호스트 이탈은 해당 참가자만 Dead다. Host 단절이나 시작 전 인원 부족은 미확정자 전원을 Dead로 확정한다. 이미 Extracted인 결과는 보존한다. 반입되지 않은 창고는 손실 대상으로 삼지 않는다.

## 기본 기한

| 설정 | 기본값 |
| --- | --- |
| Host 생성/접속 준비 기한 | 각 단계 120초 |
| Host heartbeat 소실 기한 | 30초 |
| 최대 레이드 시간 | 1800초 |
| Backend 검사 주기 | 2초 |

Host는 관전 중에도 heartbeat를 약 5초 간격으로 보낸다. heartbeat는 접속 기한이나 최대 레이드 시간을 연장하지 않으며 늦은 신호가 사망/종료 상태를 되돌리지 못한다.

기한·상태·결과는 DB에 있으므로 Backend 재시작 후 worker가 처리를 이어간다. 로그인 메모리 세션은 재로그인이 필요하다. 한 세션의 정산 장애가 다른 세션의 timeout을 막지 않도록 세션별 트랜잭션으로 처리한다.

## 정산과 복귀

outcomes는 참가자 결과와 반환 집합을 동결한다. 마지막 Pending이 사라지면 전원 아이템·claim·Revision·정산 응답·활성 상태를 한 transaction에서 저장한다. 중간 DB 실패는 전체 롤백하며 같은 요청으로 재시도한다.

Host는 전원 종료·정산 완료 전 UE 서버를 닫지 않는다. Host가 갑자기 닫혀도 Backend는 저장된 탈출 결과를 유지하고 나머지 결과를 사망으로 처리할 수 있다. Finished 이후 각자 최신 영구 Snapshot을 조회하고 새 예약을 접수할 수 있다.

레이드 계획 보고는 선택적이다. Backend는 3인 식별자, 같은 스폰 그룹, 서로 다른 스폰 ID, 동일 탈출 후보와 Seed/버전만 확인한다. 이벤트는 PreRaid/DuringRaid의 선정 및 Selected→Triggered→Completed 기록을 지원하고, 확률·배타 조건·월드 실행·복제는 UE에서 처리한다.
