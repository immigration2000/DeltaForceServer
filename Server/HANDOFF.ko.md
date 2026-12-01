# DeltaForceServer — 현재 개발 기준

2026-12-02 V3 Backend 구현과 현재 실행/검증 기준은 [docs/HANDOFF.md](../docs/HANDOFF.md), [docs/TEST_REPORT.md](../docs/TEST_REPORT.md)를 따른다. 아래 내용은 이전 M1 전환 기록이다. V3 Listen은 별도 개발 DB에서 사용하고 기존 DB를 초기화하지 않는다.

- 활성 서버: C:\Users\user1\Documents\Github\DeltaForceServer
- 클라이언트: C:\Users\user1\Documents\Github\Before
- 실행: 루트 Start-Server.bat / 종료: Stop-Server.bat
- 기본 API: http://127.0.0.1:5099/api — 기능·계약 변경으로 URL 버전을 추가하지 않는다.
- 개발 DB: .\SQLEXPRESS / DeltaForce_Development. 기존 Before 서버에서 사용한 같은 DB다.
- 이전 Before/Server 구현은 Before/Saved/ServerMigration/Detached_시각/PreviousM1Server에 보관했다. Before/Server에는 새 서버로 전달하는 스크립트만 남긴다.
- 기존 계정·아이템·Revision을 유지하며 서버 프로세스 전환으로 로그인 세션은 만료된다.

## 검증

이 저장소에서 빌드 오류·경고 0개, 도메인 테스트 10개, 실제 HTTP/MSSQL 검사 151개, Postman 검증 14개가 통과했다. 실행 위치 전환 전후 demo/demo2 인벤토리 스냅샷 해시가 동일하다. 전환 보고서는 Server/artifacts/location-switch.json이다.
이전 Before 클라이언트 자동화는 로그인·조회·매칭을 포함해 10개가 통과했다. 재실행 harness는 Before/Saved/RestoreVerification/VerifyMatching.ps1이며 현재 서버 저장소를 대상으로 한다.

## 구현 범위

인증, 영구 인벤토리 조회·검증 명령·Delta·DB 트랜잭션·중복 요청 처리, 플레이어 데이터 조회, 매칭 예약·조회·취소가 있다.
Before의 InventoryV1Json은 기존 UI용 변환으로 유지한다. 로컬 아이템 이동의 백엔드 명령 연결, 상태 기반 매칭 UI, 3인 리슨 서버 접속, 봇 전투, 파밍, 탈출·사망 정산은 후속이다. 예약만으로 아이템 잠금이나 레이드 서버 배정이 이루어지지 않는다.

## 데이터·협업

서버 코드와 Contracts는 이 저장소에서 수정한다. 아이템 정의 파일 바이트의 SHA256이 definitionVersion이므로 문서 정리를 이유로 정의 파일을 다시 저장하지 않는다. UE 원본 export 도구는 정의를 재생성할 때만 별도 클라이언트 경로가 필요하며 평상시 서버 실행에는 필요하지 않다.
기존 저장 DB GridInventoryDev와 DeltaForce_CPP 백업은 보존되며 활성 서버가 아니다. 이번 정리에서 Git 커밋·원격 push는 하지 않았다.
