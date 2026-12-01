# 3인 매칭 흐름

```mermaid
sequenceDiagram
    participant A as Player A
    participant B as Player B
    participant C as Player C
    participant API as Backend
    participant DB as MSSQL
    A->>API: Reserve(RequestId, MapId)
    API->>DB: Gate / Player lock / QueueSequence
    API-->>A: 201 Reserved (개인 예약 ID)
    B->>API: Reserve
    API->>DB: 큐 접수
    C->>API: Reserve
    API->>DB: 같은 맵 앞선 3명 선택
    API->>DB: 세션·멤버 생성 / Matched / 원자적 commit
    A->>API: GET matching/current
    API-->>A: 공동 RaidId / 분대 / Host / 3명
```

Reserve는 항상 개인 예약 응답을 반환하고 같은 RequestId는 이 과거 결과를 재생한다. 세 번째 요청의 201 응답이 Reserved여도 실제 배정은 이미 완료될 수 있다. 현재 상태는 matching/current에서 확인한다.

접수는 SQL gate 아래에서 직렬화하고 QueueSequence를 DB가 발급한다. 가장 작은 순번을 Host로 선택한다. 클라이언트 시각과 HTTP 응답 도착 순서는 사용하지 않는다. 6인이면 앞선 3명과 다음 3명이 별도 세션에 배정된다.

기존 예약 RaidId/EntryId를 보존하고 실제 세션 ID는 assignment.raidId로 구분한다. 재전송 기록을 새 분대의 ID로 덮어쓰지 않는다.

배정 전 취소와 세 번째 접수는 같은 gate/transaction 규칙으로 경쟁한다. 취소가 먼저면 큐에서 제거하고, 배정이 먼저면 취소를 이탈 사망 정책으로 처리한다. 과거 취소 요청 재생은 새 예약을 취소하지 않는다.

실제 Listen 배정은 명시적으로 허용한 Development DB에서만 수행한다. 기존 일반 개발 서버에서는 Reserved API를 그대로 사용할 수 있다.
