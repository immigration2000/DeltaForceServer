# V3 서버 실행 및 인계

기준일: 2026-12-02. API metadata 1.4.0, BaseUrl은 기존 `/api`다.

## 현재 구현

기존 인증·플레이어 조회·인벤토리 7개 연산에 3인 매칭, Listen 연결·반입·티켓, Host 관전 상태, 이탈 사망, timeout, 개발용 정산, 반환 holding, 레이드 계획·이벤트 기록을 추가했다. 신규 API의 계약은 `Contracts/OpenApi/backend.v1.json`이다.

구조는 [SDD](SDD.md), 호출 순서는 [UE_INTEGRATION](UE_INTEGRATION.md), 상태 정책은 [RAID_LIFECYCLE](RAID_LIFECYCLE.md)를 참고한다.

## 격리된 Listen 개발 서버 실행

저장소 루트 PowerShell:

```powershell
.\Server\Start-Server.ps1 -ListenDevelopment -SeedDemoAccounts -Background `
  -ConnectionString 'Server=localhost;Database=DeltaForce_ListenDevelopment;Integrated Security=True;Encrypt=True;TrustServerCertificate=True'
Invoke-RestMethod http://127.0.0.1:5099/health/ready
```

`-ListenDevelopment`는 연결의 DB 이름을 `DeltaForce_ListenDevelopment`로 고정하고 Listen 활성화·개발 정산 허용·정산 DB 이름을 같은 프로세스에 설정한다. 해당 별도 DB에 Migration을 적용한다. 기존 `DeltaForce_Development` 아이템을 복사하거나 초기화하지 않는다.

개발용 demo/demo2/demo3의 비밀번호는 1234다. `-SeedDemoAccounts`를 명시하면 기존 demo 계정 비밀번호도 이 값으로 맞추므로 필요한 경우에만 사용한다. 평상시 재실행에서는 이 옵션을 생략한다. 기본 `.\SQLEXPRESS`가 없는 PC는 위처럼 SQL 인스턴스를 지정한다.

```powershell
.\Server\Stop-Server.ps1
```

Stop은 관리 PID/실행 파일/시작 시각이 일치하는 API만 종료한다. Background는 새 창을 띄우지 않으며 로그·PID는 gitignore 대상 `Server/artifacts`에 저장한다.

## LAN 설정

```powershell
.\Server\Start-Server.ps1 -ListenDevelopment -Background `
  -ConnectionString 'Server=localhost;Database=DeltaForce_ListenDevelopment;Integrated Security=True;Encrypt=True;TrustServerCertificate=True' `
  -Urls 'http://0.0.0.0:5099' -AllowedHosts 'localhost;127.0.0.1;192.168.0.10'
```

예시 IP를 실제 Backend PC LAN IP로 바꾼다. UE 클라이언트 BaseUrl은 해당 IP의 `/api`다. Backend 5099 포트와 UE Listen 포트의 방화벽을 각각 확인한다. host-ready의 Address는 UE Host PC 주소이며 Backend 주소와 다를 수 있다. 실제 LAN 연결은 아직 검증하지 않았다.

## 직접 환경 설정할 경우

Listen 변경 API는 다음 조건을 모두 요구한다.

1. ASPNETCORE_ENVIRONMENT=Development
2. Raid__ListenEnabled=true
3. Raid__AllowDevelopmentSettlement=true
4. Raid__SettlementDatabase와 실제 ConnectionStrings__Inventory의 DB 이름이 정확히 일치

미설정/불일치에서는 `403 ListenDevelopmentOnly`다. 기존 예약은 Reserved 단계로 사용할 수 있으며 실제 3인 배정은 이 조건을 만족할 때 수행한다. Dedicated 서비스 인증은 아직 구현하지 않았다.

## 검증 재현

```powershell
$env:DELTAFORCE_TEST_SQL='Server=localhost;Integrated Security=True;Encrypt=True;TrustServerCertificate=True'
.\Server\Test-Server.ps1 -Configuration Release
```

테스트는 임의 이름의 별도 DB와 API 프로세스를 사용하고 종료 시 제거한다. .NET 10 SDK, SQL DB 생성/제거 권한, Postman CLI가 필요하다. 도메인만 실행하려면 `-SkipIntegration`을 사용한다.

Postman CLI 1.96.0을 공식 Windows 설치 경로로 설치하여 로컬 컬렉션을 실행했다. 계정 로그인·워크스페이스 초기화·외부 결과 발행은 사용하지 않았다.

## 다음 연동 작업

1. UE Backend/Session Subsystem에 신규 DTO·상태·요청 재시도를 연결한다.
2. Listen 준비 이후 host-ready를 호출하고 입장 티켓을 실제 접속 승인에 연결한다.
3. UE 레이드 인벤토리를 권한 상태로 유지하고 탈출 시 반환 집합을 동결한다.
4. Host 선탈출 후 관전/heartbeat를 유지하며 실제 LAN 3인 사이클을 검증한다.

안전금고/키홀더 장착 규칙, 내구도 게임 규칙, 봇/전투 데미지, Dedicated 운영 인증은 후속이다.
