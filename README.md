# DeltaForceServer

현재 활성 ASP.NET Core/MSSQL 백엔드다. 서버 구현과 공유 계약은 이 저장소에서 관리한다. Unreal 클라이언트 작업 위치는 `C:\Users\user1\Documents\Github\Before`다.

- 솔루션: `Server/DeltaForce.Server.slnx` (C# 프로젝트 6개)
- API: `http://127.0.0.1:5099/api`
- 준비 확인: `http://127.0.0.1:5099/health/ready`
- 명세: `http://127.0.0.1:5099/openapi.json`
- 개발 DB: `.\SQLEXPRESS`의 `DeltaForce_Development` (Windows 통합 인증)

## 실행과 종료

루트 `Start-Server.bat`을 실행하면 서버를 백그라운드로 시작한다. 종료는 `Stop-Server.bat`을 사용한다. 이미 실행 중이라면 중복 실행하지 않는다. PC 재시작 후에는 다시 시작해야 한다.

PowerShell에서 같은 작업:

```powershell
.\Server\Start-Server.ps1 -Background
.\Server\Stop-Server.ps1
```

전경 실행이 필요하면 `-Background` 없이 실행하고 해당 창에서 Ctrl+C로 종료한다. .NET 10 SDK와 SQL Server가 필요하다. 이 PC의 스크립트는 UE 5.8에 포함된 SDK도 찾는다.

기존 M1 DB와 아이템을 그대로 사용한다. `demo`, `demo2` / `1234`로 로그인·조회 확인을 마쳤다. 서버 재시작 시 로그인 세션이 만료되므로 클라이언트에서 다시 로그인한다.

빈 개발 DB에서 기본 계정을 만들거나 demo 비밀번호를 명시적으로 초기화할 때만 `-SeedDemoAccounts`를 사용한다. 평상시 시작 명령에는 필요하지 않다.

## 검증

```powershell
.\Server\Test-Server.ps1 -Configuration Release
```

V3 최종 검증은 빌드 경고/오류 0, 도메인 19개, 실제 HTTP/MSSQL harness 429개, Postman 44요청/52 assertion 통과다. HTTP 검사는 임시 DB를 만들고 정리하며 기존 개발 DB를 사용하지 않는다. 전체 검사에는 Postman CLI가 필요하다. [상세 결과](docs/TEST_REPORT.md).

## 현재 기능과 다음 작업

서버: 로그인·인벤토리 7개 연산·DB 저장·멱등 처리·플레이어 조회·3인 매칭·Listen 연결/반입/티켓·이탈 사망·개발용 정산·반환 holding·레이드 계획/이벤트 기록. Listen 기능은 별도 Development DB 설정에서 활성화한다.

Before 클라이언트: 로그인·인벤토리 조회·예약/취소·로그아웃. InventoryV1Json은 기존 UI용 변환에 사용한다. 아이템 이동의 서버 명령 연결과 3인 리슨 서버 레이드·파밍·탈출·사망 정산은 후속 작업이다.

Before/Server의 중복 M1 구현은 Before/Saved/ServerMigration에 보관했다. 기존 Before/Start-Server.bat 및 Before/Server의 시작·종료·검사 스크립트도 이 서버로 연결된다. Before/Contracts는 클라이언트의 참고 스냅샷이며 서버 계약의 기준은 이 저장소 Contracts다. DeltaForce_CPP의 과거 백업은 실행에 필요하지 않다.

상세: [서버 안내](Server/README.ko.md), [매칭](Server/Matching.ko.md), [계약](Contracts/README.md), [현재 인수인계](Server/HANDOFF.ko.md).

V3: [실행 및 인계](docs/HANDOFF.md), [서버 구조](docs/SDD.md), [UE 연동 순서](docs/UE_INTEGRATION.md), [검증 결과](docs/TEST_REPORT.md). Host 생성 실패만 전체 무손실 취소, 그 외 배정 후 이탈은 사망으로 처리한다. 실제 UE LAN/게임플레이 검증은 후속이다.

Listen 개발 모드는 별도 DB와 demo/demo2/demo3 계정을 사용한다. 현재 PC의 기본 MSSQL 인스턴스에서 실행하려면 다음 명령을 사용한다. 평상시 재실행은 `-SeedDemoAccounts`를 생략한다.

```powershell
.\Server\Start-Server.ps1 -ListenDevelopment -SeedDemoAccounts -Background -ConnectionString 'Server=localhost;Database=DeltaForce_ListenDevelopment;Integrated Security=True;Encrypt=True;TrustServerCertificate=True'
```
