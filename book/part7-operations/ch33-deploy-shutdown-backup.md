# 33장 배포·정상 종료·백업과 복구

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 장은 서버를 **만드는 일**에서 **돌리는 일**로 넘어가는 자리다. 새 버전을 올리고, 내리고, 데이터가 망가졌을 때 되돌리는 일은 기능 하나를 구현하는 것보다 훨씬 자주, 훨씬 급하게 일어난다. 이 저장소가 그 절차를 어디까지 코드와 스크립트로 만들어 두었는지, 그 스크립트가 **정말 그렇게 동작하는지**를 직접 돌려 보며 따라간다. 이 장의 실험은 대부분 이 장을 쓰며 실제로 실행한 것이고, 실행하지 않은 것은 표시했다. 결과는 기대와 달랐던 곳이 많다. 그 차이가 이 장의 절반이다.

**먼저 알고 오면 좋은 것**: Gateway 인계와 세션 수명([11장](../part3-entry/ch11-session-lifecycle.md)), 퇴장 때의 저장과 lease 반납([18장](../part4-field/ch18-transition-leave-save.md)), `async`와 호스트 종료 순서([25장](../part6-concurrency/ch25-async-task-cancel.md)), 마이그레이션과 백업 개요([30장](ch30-db-layer-migration.md)). 로그·지표·헬스체크 자체는 [32장](ch32-observability.md)이 다룬다. 이 장은 그 신호를 **운영 절차에서 어떻게 쓰는가**만 본다. 패킷 호환성의 세부는 [4장](../part2-network/ch04-packets.md)에 있다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 이 저장소의 서버를 띄우는 길이 두 개인 이유와, 배포 체인(종료 → publish → 마이그레이션 → 자료 import → 기동 → 준비 확인) 각 걸음이 **스스로 막아 주는 것과 막지 못하는 것**.
2. 정상 종료(drain)가 서버마다 어떻게 다른지, 그리고 종료 스크립트가 "순서대로 내린다"고 말하면서 실제로는 **요청만 순서대로 보낸다**는 사실이 접속자 저장에 어떤 결과를 내는지(이 장의 실측: 접속자 4명 중 2~4명의 마지막 저장 실패).
3. 점검 공지와 접속 차단이 어떤 경로로 나가고 어디서 샐 수 있는지, 서버와 클라이언트 버전이 섞일 때 무엇이 막히는지.
4. 백업이 무엇을 담고 무엇을 담지 않는지, 복구 훈련의 숫자(RTO·RPO)가 무엇을 뜻하고 뜻하지 않는지, 복구한 뒤 영수증·lease·Redis 토큰이 어떻게 되는지.
5. 내부 키를 서비스 중단 없이 바꾸는 세 걸음과, 운영 API·GM 도구의 인증·감사가 실제로 보증하는 것.
6. 이 저장소의 운영 공백이 무엇이고, 상용은 그것을 어떻게 메우는가.

---

## 33.1 이 장에서 풀 문제

서버가 한 번 켜지면 끝나는 것이 아니다. 운영의 하루에는 이런 일이 들어 있다.

- **배포 날.** 새 버전을 올려야 한다. 접속자가 있다. 그들의 캐릭터는 저장되어야 하고, 다시 접속하면 같은 자리에 있어야 한다. 새 버전이 뜨기 전에 스키마가 먼저 바뀌어야 하고, 기획 자료도 반영되어야 한다. 순서가 틀리면 서버는 "뜬 것처럼" 보이지만 첫 요청에서 죽는다.
- **점검 날.** 사용자에게 미리 알리고, 새 접속을 막고, 이미 들어온 사람을 내보내야 한다. 알리지 않고 끊으면 장애와 구분되지 않는다.
- **새벽 3시.** 데이터가 이상해졌다. 마지막 백업으로 돌아가면 얼마를 잃는가. 돌아가는 데 얼마나 걸리는가. 돌아간 뒤 서버 메모리와 Redis는 DB와 맞는가.
- **분기마다.** 내부 서버끼리 쓰는 비밀 키를 바꿔야 한다. 그런데 서버는 여섯 종류이고, 전부를 동시에 내릴 수는 없다.
- **언제든.** GM이 아이템을 지급하거나 계정을 정지한다. 누가 무엇을 했는지 남아야 한다.

이 질문들에 대한 답은 코드 한 줄이 아니라 **절차**다. 절차는 손이 기억하지 못할 때 그대로 따라 할 수 있어야 하고, 훈련해 보지 않은 절차는 절차가 아니다. 이 저장소는 그래서 [운영 런북](../../docs/operations-runbook.md)과 `tools/deploy`·`tools/ops` 스크립트를 두었다. 이 장은 런북을 베끼지 않는다. 런북의 주장을 코드와 실행으로 하나씩 **대조**한다.

### 앞 장 요약

> **11장**: Gateway를 정상 종료하면(`DrainAsync`) 입장 기록을 Redis에 12초짜리 인계 기록으로 남기고 최대 8초 동안 lease를 밀어 주며 다른 Gateway가 집어 가길 기다린다. 못 넘기면 정식 퇴장(저장·반납)한다. 강제 종료하면 Field가 15초 뒤 걷어간다. **18장**: 퇴장은 `LeaveAsync` 한 곳으로 모이고 저장 실패는 로그에만 남는다. 종료 요청이 거의 동시에 가면 DBWorker가 먼저 닫혀 마지막 저장이 실패한다(접속자 1명, 두 번 재현). **25장**: 종료 요청을 받으면 웹 서버가 먼저 닫히고 그 뒤에 drain이 돈다. 호스트 시한은 30초다. 종료 스크립트는 순위대로 요청을 보내지만 기다림은 한꺼번에 한다. **30장**: 마이그레이션은 확장과 축소로 나뉘고 축소는 `-AllowContract` 없이는 거절된다. SQLite 백업은 `VACUUM INTO`다. **9장**: Redis는 한 대이고 재시작하면 세션·lease·티켓이 사라져 접속자가 끊긴다.

이 장은 위 사실들을 **운영자의 시점**으로 다시 엮는다. 같은 사실이 반복되는 곳에서는 해당 장 절로 링크하고 새로 확인한 것만 적는다.

---

## 33.2 큰 그림

### 33.2.1 두 가지 실행 경로

이 저장소에는 서버를 띄우는 길이 두 개 있다.

```mermaid
flowchart LR
  subgraph L["개발 실행"]
    L1["Start-Servers.ps1<br/>프로세스 목록과 환경변수가<br/>스크립트 안에 있다"] --> L2["bin/Debug/net10.0"]
  end
  subgraph D["배포 실행"]
    D1["Publish-Servers.ps1"] --> D2["artifacts/publish/서비스"]
    D3["deployment.json<br/>프로세스 목록과<br/>환경변수 이름"] --> D4["Start-Deployment.ps1"]
    D2 --> D4
  end
  L2 --> S["서버 프로세스"]
  D4 --> S
```

| | 개발 실행 | 배포 실행 |
| --- | --- | --- |
| 스크립트 | `tools/local/Start-Servers.ps1`, `Start-MinimalServers.ps1` | `tools/deploy/Start-Deployment.ps1` |
| 실행 대상 | `bin/Debug/net10.0`(Debug 빌드) | `artifacts/publish/<서비스>`(Release publish) |
| 프로세스 목록 | 스크립트 안에 하드코딩 | `tools/deploy/deployment.json` |
| 설정 주입 | 스크립트가 만든 환경변수 override(인증서·키·Redis 주소까지 스크립트가 생성) | 환경변수만. `${VAR}`는 배포 머신에서 읽는다 |
| 비밀 값 | 개발 기본값에서 유도(`MMORPG_INTERNAL_KEY` 하나) | 배포 머신 환경변수. 키는 서비스마다 그 서비스에 필요한 것만 준다 |
| 시작 전 하는 일 | 검사(`Run-Checks.ps1`), 개발 DB 초기화, 개발 인증서 생성 | **아무것도 하지 않는다**(마이그레이션·자료 import는 사람이 먼저) |
| 종료 | `Stop-Servers.ps1`(PID의 이미지·DLL 일치 확인) | `Stop-Deployment.ps1`(확인 없음, 33.4.5절) |

나눈 이유는 런북 1절이 적었다. 예전에는 "무엇을 몇 개 띄우고 각각 무엇이 다른가"가 `Start-Servers.ps1`의 환경변수 override 안에만 있었고, 배포 대상이 늘 때마다 스크립트를 고쳐야 했다. 배포 토폴로지는 코드가 아니라 **자료**여야 한다는 판단으로 `deployment.json` 하나에 모았다. 개발 실행이 **전부 해 주는** 길(DB 만들기, 인증서 만들기, 검사)이라면 배포 실행은 **아무것도 해 주지 않는** 길이다. 학습자가 배포 경로에서 가장 먼저 부딪히는 것이 이 차이다. 개발에서는 `Initialize-Development.ps1`이 마이그레이션과 자료 반영을 대신해 주어 드러나지 않던 단계가 배포에서는 사람 손으로 올라온다.

두 경로는 **같은 서버 코드**를 띄운다. 같은 코드가 다른 것은 설정뿐이므로, 개발에서 통과한 종단 검사가 배포 산출물에서도 통과한다는 보증은 없다. 이 장의 실험은 그래서 모두 **배포 경로**(publish 산출물과 `Start-Deployment.ps1`)로 했다. 컨테이너는 쓰지 않는다. 런북 5.7절과 [상용과의 차이](../../docs/production-gap.md) 1.5절이 그 결정을 적었다. 검증하지 못하는 배포 경로를 함께 두면 학습자가 어느 쪽이 맞는지 판단할 수 없어서다.

### 33.2.2 배포 체인

배포 한 번은 여섯 걸음이다. 그림은 이 장을 쓰며 잰 시간과, 각 걸음이 스스로 막아 주는 것·막지 못하는 것을 함께 담았다.

![배포 체인: 이전 종료, publish, 마이그레이션, 자료 import, 기동, 준비 확인의 여섯 걸음](../images/ch33-deploy-chain.svg)

그림에서 가장 중요한 한 줄은 주황색 상자다. **여섯 걸음을 한 번에 도는 스크립트는 없다.** 걸음마다 따로 스크립트(또는 명령)를 사람이 친다. 순서를 지키는 것은 사람이고, 순서가 틀려도 스크립트는 알아차리지 못하는 곳이 있다(33.3절에서 실험으로 확인한다).

순서를 이렇게 그린 이유도 밝혀 둔다. 런북의 순서는 publish → 마이그레이션 → 기동이고 종료(2.5절)는 따로 있다. 이 저장소의 스크립트로 **버전을 교체**하려면 종료가 가장 앞에 와야 한다. `Start-Deployment.ps1`은 PID 기록이 있으면 기동을 거부하고(33.3.4절), 포트가 고정이라 옛 프로세스와 새 프로세스가 나란히 뜰 수 없으며, `Publish-Servers.ps1`은 옛 산출물이 도는 중이면 실패한다(33.3.1절 실험). 즉 이 저장소의 배포는 **내렸다가 올리는** 배포다. 무중단인 것은 Gateway 인계 하나뿐이고 그것도 연결은 한 번 끊긴다(33.4.4절).

### 33.2.3 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **publish** | `dotnet publish`로 실행에 필요한 파일만 서비스마다 한 폴더에 모은 것. 폴더를 통째로 복사하는 것이 곧 배포다 | `tools/deploy/Publish-Servers.ps1` |
| **manifest** | 어느 프로세스를 어떤 포트·환경변수로 띄우는지 적은 자료 | `tools/deploy/deployment.json` |
| **readiness / liveness** | 손님을 받을 수 있는가 / 프로세스가 살아 있는가. 기동 확인과 종료 신호에 모두 쓰인다 | `/health/ready`, `/health/live` ([32장](ch32-observability.md)) |
| **drain** | 정상 종료의 마무리 단계. 새 일을 막고 하던 일을 저장·반납하고 내려간다 | `ServiceDrainService`([25장](../part6-concurrency/ch25-async-task-cancel.md)) |
| **RPO** (복구 시점 목표) | 사고 때 **잃어도 되는 시간 길이**. 마지막 백업부터 사고까지가 실제 손실이다 | 33.6절 |
| **RTO** (복구 시간 목표) | 사고를 알아차린 때부터 서비스가 돌아올 때까지 걸리는 시간 | 33.6절 |
| **PITR** (시점 복구) | 기준 백업에 변경 기록(WAL)을 얹어 원하는 시각까지만 되돌리는 것 | `tools/ops/Invoke-PitrDrill.ps1` |
| **쌍별 키** | 서버 쌍마다 따로 두는 비밀 키. 받는 쪽은 부르는 쪽 역할마다 꾸러미를 가진다 | `SharedProtocol/InternalKeyRing.cs` |
| **겹침 기간** | 회전 중 옛 키와 새 키를 둘 다 받아들이는 시간 | 33.7절 |
| **점검(maintenance)** | 화이트리스트 밖 계정의 로그인·입장을 막는 운영 상태 | `ops:maintenance`(Redis) |

정식 정의는 [용어집](../appendix/a-glossary.md)에 있다.

### 33.2.4 서버 여섯의 종료를 한 장으로

서버마다 종료 때 하는 일이 다르다. 같은 틀(`ServiceDrainService`)에 마무리 작업만 다르게 꽂았다. 값은 코드의 인자이고, 웹 서버가 닫히는 시점은 이 장의 관찰이다.

![서버별 종료 시퀀스: Gateway, Field, NPCServer, DBWorker, CharacterInfo, Login의 웹 서버 종료, readiness 유예, drain 작업, 이어서 멈추는 것](../images/ch33-drain-per-server.svg)

표 맨 위 숫자 0~5는 `Stop-Deployment.ps1`의 순위(`Get-DrainRank`)다. 이 순위가 고치기 전에는 **요청을 보내는 순서**일 뿐 **끝나는 순서**가 아니었고, 지금은 한 서비스가 끝나길 기다린 뒤 다음으로 넘어가는 순서가 되었다는 것이 33.4절의 핵심이다. 이 그림의 웹 서버 닫힘 시점은 서버가 단독으로 종료할 때의 모양이다.

---
## 33.3 코드 따라가기 1: 배포 체인

### 33.3.1 `Publish-Servers.ps1`: 산출물을 만든다, 폴더는 지우지 않는다

> **고친 뒤(O3).** 이 절은 책이 처음 읽은 스크립트가 출력 폴더를 지우던 때의 서술로 시작하고, 아래 실험은 **고치기 전** 스크립트로 얻은 것이다. 저장소는 그 뒤 스크립트를 고쳤다. 새 산출물을 `<출력>.staging`에 먼저 만들고, 다 만들어진 뒤에야 이전 폴더를 `<출력>.prev-<시각>`으로 옮기고 그 자리에 놓는다. 이 절 끝의 "고친 뒤" 항목과 코드 블록은 고친 스크립트를 인용한다.

```powershell
    # 지난번에 실패하고 남은 staging 만 지운다. 이것은 배포가 아니다.
    if (Test-Path -LiteralPath $stagingRoot) {
        Remove-Item -LiteralPath $stagingRoot -Recurse -Force
    }

    foreach ($entry in ($services.GetEnumerator() + $tools.GetEnumerator())) {
        $target = Join-Path $stagingRoot $entry.Key
        Write-Host "Publishing $($entry.Key) -> $target"
        dotnet publish $entry.Value --configuration $Configuration --output $target
        if ($LASTEXITCODE -ne 0) { throw "Publish failed: $($entry.Value)" }
    }

    # 마이그레이션 스크립트와 기획 자료는 어셈블리에 들어 있지 않다. 산출물 옆에 그대로 둔다.
    # 서버는 실행 파일 위치에서 위로 올라가며 data/maps 를 찾으므로 이 배치로 그대로 읽힌다.
    Copy-Item -Path (Join-Path $repositoryRoot "database") -Destination (Join-Path $stagingRoot "database") -Recurse -Force
    Copy-Item -Path (Join-Path $repositoryRoot "data") -Destination (Join-Path $stagingRoot "data") -Recurse -Force

    # 여기까지 오면 새 산출물이 온전하다. 이제 바꿔 끼운다.
    if (Test-Path -LiteralPath $OutputRoot) {
        $previous = "$OutputRoot.prev-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
        Move-Item -LiteralPath $OutputRoot -Destination $previous
        Write-Host "Previous release kept for rollback: $previous"
    }
    Move-Item -LiteralPath $stagingRoot -Destination $OutputRoot
```
*`tools/deploy/Publish-Servers.ps1:56-79`*

읽을 것이 넷이다.

- **테스트 게이트(51~54행).** 단위 테스트가 실패하면 publish를 아예 하지 않는다. 런북이 이유를 적었다. 반쯤 만들어진 산출물이 배포 디렉터리에 남는 것이 가장 나쁘다. `-SkipTests`로 건너뛸 수 있다(이 장의 실험은 건너뛰었다).
- **산출물은 서비스 6개와 도구 2개다(61~66행).** 도구는 마이그레이터와 기획 자료 파이프라인이다. 배포 절차의 처음 두 걸음이 스키마 적용과 자료 반영이라서, 개발 머신의 도구와 서버의 버전이 어긋나는 순간을 만들지 않으려고 함께 담았다. 서비스 이름 6개는 `deployment.json`의 `Services` 이름과 같다(`login`, `character-info`, `db-worker`, `field`, `gateway`, `npc`).
- **`database/`와 `data/`는 산출물 옆에 그대로 복사한다(70~71행).** 마이그레이션 SQL과 기획 CSV·맵 파일은 어셈블리에 들어 있지 않다. 서버는 실행 파일 위치에서 위로 올라가며 `data/maps`를 찾는다. **이 폴더가 없으면 Gateway가 기동하지 못한다.** 아래 실험에서 우연히 확인했다.
- **출력 폴더를 지우지 않는다(고침, 43~47행·73~85행).** 처음 읽은 스크립트는 여기서 출력 폴더를 `Remove-Item -Recurse`로 통째로 지웠고, 그것이 이 걸음에서 가장 위험한 곳이었다. 아래 실험은 그 상태를 보여 주고, 마지막에 고친 모양을 본다.

**[직접 실행] 실측.** `Publish-Servers.ps1 -SkipTests -OutputRoot <임시 폴더>`는 **23.8초**에 끝났다(Release, 서비스 6 + 도구 2, 이미 빌드된 상태, 이 장을 쓰던 개발 머신). 결과는 서비스 폴더 6개(파일 40~74개씩)와 `database-migrator`, `data-pipeline`, `database`, `data`다.

**[직접 실행, 고치기 전] 돌고 있는 배포 위에 publish하면.** 런북은 이 경우를 말하지 않는다. 배포를 띄운 채(서버 4개, PID 기록이 같은 `publish` 폴더 안에 생긴다) 같은 출력 폴더로 `Publish-Servers.ps1`을 다시 돌렸다.

```text
PUBLISH ERROR: 'db-worker-world-1-20261022.log' 파일은 다른 프로세스에서 사용 중이므로 프로세스에서 액세스할 수 없습니다.
after publish: pid file exists: True
db-worker dll exists: True
db-worker-world-1 alive=True   field-world-1-map-1 alive=True   gateway-world-1 alive=True   npc-world-1 alive=True
```
*실행 출력(`republish.ps1`). 로그 파일은 `publish\db-worker\logs\` 안에 있었다.*

`Remove-Item -Recurse`가 서버가 열어 둔 **로그 파일**에서 막혔다(서비스는 작업 폴더 아래 `logs\`에 로그를 쓴다). 스크립트는 `$ErrorActionPreference = "Stop"`이라 거기서 멈췄고 프로세스는 모두 살아 있다. 여기까지는 안전해 보인다. 그러나 폴더를 열어 보면 이미 **반쯤 지워져 있었다.** 알파벳 순으로 지우다가 `db-worker`에서 막혔으므로 `character-info`, `data`, `database`, `database-migrator`, `data-pipeline`이 사라졌다. 남은 것은 돌고 있던 서비스 폴더 다섯과 `deployment-pids.json`뿐이다.

- **PID 기록이 살아남은 것은 이름이 `db-worker`보다 뒤에 오기 때문**이다. 이름 순서가 달랐다면 PID 기록도 지워져 `Stop-Deployment.ps1`이 "No deployment PID record exists."를 말하고 프로세스는 아무도 모르게 남는다.
- 이 상태에서 `Start-Deployment.ps1`로 다시 띄우면 **`data/maps`가 없어 Gateway가 기동하지 못했다.** 같은 장 실험 중에 실제로 일어났다(`MapCatalog.ResolveDirectory`에서 예외, `field-links` 검사 실패, 30초 뒤 기동 실패).
- **서비스 로그가 산출물 폴더 안에 있으므로 publish가 성공해도 이전 배포의 로그가 사라진다.** 로그를 따로 모으는 곳이 없다면 배포할 때마다 이전 로그를 잃는다는 뜻이다(`Start-Deployment.ps1`은 서버의 표준 출력을 `artifacts/logs`에 따로 남기지만, Serilog 파일은 서비스 작업 폴더에 둔다).

런북 2.6절의 롤백은 "이전 `artifacts/publish` 사본으로 되돌린다"인데, 처음 읽은 스크립트는 **이전 산출물을 지웠다.** 사본은 사람이 publish 전에 미리 떠야 하고 스크립트는 그것을 돕지 않았다. 상용은 보통 산출물을 버전 폴더(`releases/<버전>/`)에 쌓고 `current`를 가리키는 링크만 바꾼다. 그러면 롤백이 링크 되돌리기이고, 돌고 있는 폴더를 지울 일이 없다.

**고친 뒤(O3).** 저장소는 링크 대신 더 작은 방법을 택했다. (1) 새 산출물을 `<출력>.staging`에 만들어 도중에 실패해도 돌고 있는 폴더와 이전 산출물이 그대로이게 한다(56~66행). (2) 다 만들어진 뒤에야 이전 `<출력>`을 `<출력>.prev-<시각>`으로 옮기고 staging을 그 자리에 놓는다(73~79행). 이전 폴더 안에 서비스 로그(`logs\`)도 있으므로 로그도 함께 남는다. (3) 롤백용 이전 산출물은 최근 3개(`-KeepPrevious`)만 남긴다(81~85행). (4) `deployment-pids.json`이 있으면, 즉 배포가 돌고 있으면 빌드를 시작하기 전에 거부한다(43~46행) — 서비스가 그 폴더의 파일(로그)을 열고 있어 바꿔 끼울 수 없고, 위 실험처럼 반쯤 지워진 폴더가 남지 않는다. **[직접 실행]** 임시 폴더로 `-SkipTests`를 두 번 돌리니 둘째에서 `Previous release kept for rollback: ...publish.prev-20261023-001814`가 나왔고, 폴더에는 `publish`와 `publish.prev-...`만 있었다. PID 기록을 흉내 낸 파일을 두고 다시 돌리면 `A deployment is running from ... Run Stop-Deployment.ps1 first.`로 빌드 전에 거절됐다. 남은 한계는 롤백이 두 번의 `Move-Item`이라는 손 작업이라는 것(런북 2.6절)과, 버전 폴더·링크 방식이 아니라서 `current`를 가리키는 서비스 정의를 바꿀 수 없다는 것이다.

### 33.3.2 마이그레이션과 자료 import: 서버 밖의 두 걸음

스키마 적용의 내부는 [30장 30.3.10절](ch30-db-layer-migration.md#30310-도구-셋-migrator-setup-invoke-migrations)이 읽었다. 이 장에서는 배포 체인의 한 걸음으로서의 성질만 본다.

```powershell
foreach ($database in $Databases.Keys) {
    foreach ($target in $Databases[$database]) {
        $arguments = @("--provider", $Provider, "--database", $database)
        if ($Provider -eq "Sqlite") {
            if ([string]::IsNullOrWhiteSpace($DataDirectory)) { throw "-DataDirectory is required for Sqlite." }
            $arguments += @("--connection", "Data Source=$target.db;Mode=ReadWrite;Foreign Keys=True", "--data-directory", $DataDirectory)
        }
        else {
            if ([string]::IsNullOrWhiteSpace($ConnectionPrefix)) { throw "-ConnectionPrefix is required for $Provider." }
            $arguments += @("--connection", ($ConnectionPrefix + "Database=" + ($target -replace "-", "_") + ";"))
        }

        $arguments += $(if ($Status) { "--status" } else { "--up" })
        if ($AllowContract -and -not $Status) { $arguments += "--allow-contract" }
        Write-Host "[$database -> $target]"
        dotnet $migrator @arguments
        if ($LASTEXITCODE -ne 0) { throw "Migration failed: $database -> $target" }
    }
```
*`tools/deploy/Invoke-Migrations.ps1:61-78`*

논리 DB 4벌(account, master, game, log)을 물리 DB 5개(월드 2의 `game-world-2` 포함)에 차례로 적용하고, 하나라도 실패하면 거기서 던진다. 이 스크립트는 **서버를 띄우지도 멈추지도 않는다.** 서버보다 먼저 돌려야 한다는 순서는 런북이 못 박았고 코드는 그것을 강제하지 않는다.

**[직접 실행] 빈 폴더에 적용한 결과.**

| 명령 | 결과 | 걸린 시간 |
| --- | --- | --- |
| `Invoke-Migrations.ps1 -Status` | 모든 단계가 `[ ]`(미적용). `0003_item_enhance_and_new_slots`와 `0009_npc_map_lease`(game)는 `[contract]`로 표시된다 | 1.25초 |
| `Invoke-Migrations.ps1` (`--up`) | master 6개, account 3개, log 2개, game 10개(월드 1·2 각각) 적용 | 1.8초 |
| `DataPipeline.dll --import` | `검증 통과: 아이템 194, NPC 종류 7, 스킬 10, 퀘스트 7, NPC 배치 32` → `Master 반영: 419행`, `World 1 반영: 16행`, `World 2 반영: 16행` | 0.5초 |

세 가지를 남긴다.

1. **빈 폴더에서는 축소 단계가 있어도 그냥 올라간다.** 상태에서 `0003`과 `0009`가 `[contract]`인데 `--up`이 `-AllowContract` 없이 통과했다. "빈 DB는 이 판단에서 제외한다"는 런북 7절의 규칙 그대로다. 처음부터 사다리를 올리는 중에는 깨질 앱이 없다.
2. **`-Status`가 빈 폴더에 DB 파일을 만든다.** 읽기만 하는 명령인데 5개 `.db` 파일(각 12KB, `SchemaMigration` 표만 있음)이 생겼다. 마이그레이터가 SQLite 파일을 만드는 유일한 도구라서 상태 조회에서도 같은 준비를 한다(`tools/DatabaseMigrator/Program.cs:30-33`, 30장에 인용). 이 부작용이 아래 33.3.5절의 "거짓 ready"로 이어진다.
3. **자료 import에는 감싼 스크립트가 없다.** `dotnet data-pipeline/DataPipeline.dll --import --provider Sqlite --data-directory <폴더>`를 직접 친다. MySQL·PostgreSQL이면 월드마다 `--connection-world-N`을 직접 준다(런북 2.3절). `Invoke-Migrations.ps1`의 월드 목록(`game-world-1`, `game-world-2`)이 스크립트에 박혀 있는 것과 같은 종류의 하드코딩이다. 빼먹으면 어떻게 되는지는 33.3.5절에서 본다.

### 33.3.3 `deployment.json`: 주입하는 것과 주입하지 않는 것

배포 토폴로지의 원본이다. 이 파일은 비밀 키를 **서비스별**로 나눠 둔다. 먼저 모든 프로세스가 함께 받는 공통 `Environment` 블록을 본다. Redis 주소와 데이터 폴더뿐이고 비밀 키는 하나도 없다.

```json
  "Environment": {
    "RelationalDatabase__DataDirectory": "${MMORPG_DATA_DIR}",
    "DbConfig__Redis": "${MMORPG_REDIS}",
    "Discovery__Redis": "${MMORPG_DISCOVERY_REDIS}",
    "Gateway__Redis": "${MMORPG_REDIS}",
    "DBWorker__Redis": "${MMORPG_REDIS}",
    "Field__Redis": "${MMORPG_REDIS}",
    "NPC__Redis": "${MMORPG_REDIS}",
    "CharacterInfo__Redis": "${MMORPG_REDIS}"
  },
```
*`tools/deploy/deployment.json:79-88`*

키는 `Services.<이름>.Environment`에 있다. Field와 Gateway 두 서비스의 블록이다.

```json
    "field": {
      "Assembly": "FieldServer.dll",
      "Environment": {
        "Field__DbWorkerInternalKey": "${MMORPG_KEY_FIELD_TO_DB_WORKER}",
        "Field__InternalKeys__gateway": "${MMORPG_KEY_GATEWAY_TO_FIELD}",
        "Field__InternalKeys__ops": "${MMORPG_SHUTDOWN_KEY_FIELD}"
      }
    },
    "gateway": {
      "Assembly": "GatewayServer.dll",
      "Environment": {
        "Gateway__DbWorkerInternalKey": "${MMORPG_KEY_GATEWAY_TO_DB_WORKER}",
        "Gateway__FieldInternalKey": "${MMORPG_KEY_GATEWAY_TO_FIELD}",
        "Gateway__InternalKeys__ops": "${MMORPG_SHUTDOWN_KEY_GATEWAY}",
        "ClientLink__CertificatePath": "${MMORPG_CLIENT_LINK_CERT}",
        "ClientLink__CertificatePassword": "${MMORPG_CLIENT_LINK_CERT_PASSWORD}",
        "Gateway__TicketSigningKey": "${MMORPG_KEY_TICKET_SIGNING}",
        "Gateway__OpsBusKey": "${MMORPG_KEY_OPS_BUS}",
        "Gateway__GatewayBusKey": "${MMORPG_KEY_GATEWAY_BUS}"
      }
    },
```
*`tools/deploy/deployment.json:50-70`*

- **`${VAR}`는 배포 머신의 환경변수에서 읽는다(`Start-Deployment.ps1`의 `Resolve-Value`).** 값이 하나라도 비어 있으면 기동을 멈춘다. 비밀 값은 이 파일에 없고 이름만 있다.
- **설정은 환경변수 이름으로만 들어간다.** `RelationalDatabase__DataDirectory`의 `__`는 .NET 설정의 계층 구분자(`:`)를 환경변수로 쓴 것이다. `appsettings.json`은 기본값이고 환경변수가 이긴다.
- **키는 그 키가 필요한 서비스에만 들어간다.** Field는 DBWorker를 부르는 키(`Field__DbWorkerInternalKey`), Gateway가 부르는 것을 받는 키(`Field__InternalKeys__gateway`), 종료용 키(`Field__InternalKeys__ops`) 셋만 갖는다. Gateway는 DBWorker·Field를 부르는 키 둘과 종료용 키, 그리고 Redis 값 서명 키 셋(`Gateway__TicketSigningKey`, `Gateway__OpsBusKey`, `Gateway__GatewayBusKey`)과 클라이언트 링크 인증서를 갖는다. 부르는 쪽(`Gateway__DbWorkerInternalKey`)과 받는 쪽(`DBWorker__InternalKeys__gateway`)에 같은 `${MMORPG_KEY_GATEWAY_TO_DB_WORKER}`가 들어가는 쌍별 구조는 그대로다.
- **종료(ops) 키도 서비스마다 다르다.** 여섯 서비스가 `${MMORPG_SHUTDOWN_KEY_LOGIN}`, `_CHARACTER_INFO`, `_DB_WORKER`, `_FIELD`, `_GATEWAY`, `_NPC`를 각각 받는다. 한 서비스의 종료 키가 새도 다른 서비스의 `/internal/shutdown`은 열리지 않는다. 키를 읽는 쪽인 `Stop-Deployment.ps1`이 서비스 이름으로 변수를 골라 쓴다(33.4.3절).
- **합치는 순서는 공통 → 서비스 → 프로세스다.** `Start-Deployment.ps1`이 공통 환경을 복제한 뒤 서비스 블록을, 그다음 프로세스 블록을 덮어쓴다(`Start-Deployment.ps1:106-113`). 같은 이름이 있으면 나중 것이 이긴다.

**고친 경위.** 책이 처음 읽은 `deployment.json`은 위 키를 모두 공통 `Environment` 한 블록에 두었고, `${MMORPG_INTERNAL_KEY}` 하나가 여섯 서비스의 `*__InternalKeys__ops`에 모두 들어갔다. 코드는 쌍별 키로 나눠 놓았는데 배포가 한 환경에 다 복사해서, 프로세스 하나가 뚫리면 모든 키가 같이 새는 구조였다(34장 34.4.8, 36장 S2). 저장소는 키를 서비스별 블록으로 옮기고 종료 키를 여섯으로 쪼개 이를 고쳤다. 로컬 개발 스크립트(`Get-InternalKeyEnvironment.ps1`)는 개발 편의를 위해 종료 키 하나를 쓰는 것이 그대로다.

프로세스 항목은 이름·서비스·준비 확인 주소·종료 주소·프로세스별 환경변수다.

```json
    {
      "Name": "db-worker-world-1",
      "Service": "db-worker",
      "ReadyUrl": "http://127.0.0.1:25213/health/ready",
      "ShutdownUrl": "http://127.0.0.1:25213/internal/shutdown",
      "Environment": {}
    },
    {
      "Name": "field-world-1-map-1",
      "Service": "field",
      "ReadyUrl": "http://127.0.0.1:25218/health/ready",
      "ShutdownUrl": "http://127.0.0.1:25218/internal/shutdown",
      "Environment": {
        "Field__ServedMapIds__1": "3",
        "Field__ServedMapIds__2": "4"
      }
    },
```
*`tools/deploy/deployment.json:108-124`*

DBWorker는 프로세스 블록에서 환경변수를 더하지 않아 appsettings 기본값(포트 25213)과 서비스 블록의 키로 뜬다. 맵 1 Field는 `Field__ServedMapIds__1`, `__2`로 맵 3·4도 맡는다. 순서에는 의미가 있다. `Processes` 배열의 순서가 **기동 순서**다. `login`, `character-info`, `db-worker`, `field`들, `gateway`, `npc`다. Field의 readiness가 DBWorker 도달성을, Gateway의 readiness가 Field 링크 연결을 보므로 이 순서가 곧 의존 순서다(33.3.5절). 이 의존은 어디에도 선언되어 있지 않고 **배열 순서가 암묵적으로 표현**한다.

**주입하지 않는 것**도 같은 무게로 읽는다. 아래는 책이 처음 읽은 `deployment.json`을 코드와 대조해서 찾은 것이다. **O4로 고쳤다.** 저장소는 DB 종류·연결 문자열(`MMORPG_DB_*`), 내부 링크 TLS(`MMORPG_INTERNAL_TLS_*`), 광고 주소(`MMORPG_ADVERTISE_HOST`)를 manifest에 넣었고, `Start-Deployment.ps1`이 서비스마다 필수 설정 목록과 대조하는 린트를 한다(33.3.4절). 그래서 아래 표의 첫 세 줄은 "처음 읽었을 때의 결과"다.

| 주입하지 않는 것 | 결과 | 근거 |
| --- | --- | --- |
| (고침) DB 종류와 연결 문자열(`RelationalDatabase__Provider`, `__Connections__*`) | 서버는 appsettings 기본값인 **SQLite**로 떴다. 런북은 MySQL 마이그레이션 예를 보여 주지만 이 manifest로는 MySQL을 가리킬 수 없다. 환경변수를 사람이 더해야 한다([30장](ch30-db-layer-migration.md)이 같은 한계를 적었다) | `deployment.json`에 항목 없음 |
| (고침) 서버 간 링크 TLS(`InternalTls__*`) | Gateway↔Field 링크가 **평문**이었다(기동 로그 `Field game link listening. Port=… Tls=False`). `Start-Servers.ps1`은 이 값들을 만들어 넣는다. 보안 문서는 "설정 시 TLS"라고 적었다 | `deployment.json`에 항목 없음, [보안](ch34-security-cheat.md) |
| (고침) 광고 주소(`Field__AdvertiseHost` 등) | appsettings 기본값 `127.0.0.1`이 등록소에 올라갔다. 이 manifest는 **한 머신** 전제다. `ReadyUrl`도 모두 `127.0.0.1`이다 | `FieldServer/appsettings.json` |
| 최소 클라이언트 버전(`ClientAccess__MinimumClientVersion`) | publish 때 들어간 `appsettings.json` 값(1.3.1)이 쓰인다. 올리려면 환경변수를 더하거나 다시 publish한다 | `LoginServer/appsettings.json`, 33.5.2절 |
| 월드 2의 프로세스 | 월드 목록에는 월드 2가 보여도 입장할 서버가 없다. 월드 1 항목을 복제해 번호와 포트를 바꿔야 한다 | 파일 맨 위 주석, 런북 2.1절 |

표의 첫 두 줄이 중요했다. 처음 읽은 manifest로 띄운 서버는 **개발 실행보다 덜 보호된 상태**(내부 링크 평문)로 떴다. 문서는 "설정 시"라고 정직하게 적었지만, 배포 경로의 기본값이 평문이라는 사실을 그 파일만 보고는 알 수 없었다. 상용이라면 manifest를 만드는 단계에서 이런 누락을 검사한다(필수 키 목록과 대조하는 린트).

**고친 뒤(O4).** 공통 `Environment`에 `RelationalDatabase__Provider`와 논리 DB별 연결 문자열, 세 서버의 `*__AdvertiseHost`가 들어갔고, Field와 Gateway 서비스 블록에 `InternalTls__CertificatePath/Password/Thumbprint`가 들어갔다. 값은 모두 `${MMORPG_...}`라서 배포 머신에 없으면 멈춘다. 그리고 `Start-Deployment.ps1`의 린트(95~113행)가 서비스별 필수 키 목록(`login`·`db-worker`는 DB 설정, `field`·`gateway`는 TLS, `field`·`db-worker`·`npc`는 광고 주소)을 **프로세스가 실제로 받을 환경**(공통→서비스→프로세스 병합 결과)과 대조해, 키가 manifest에서 빠졌으면 하나도 띄우기 전에 멈춘다. **[직접 실행]** `InternalTls__Thumbprint` 줄을 지운 복사본으로 돌리니 `field-world-1-map-1 needs InternalTls__Thumbprint; ... gateway-world-1 needs InternalTls__Thumbprint`로 거절됐고, 정상 manifest는 린트를 통과해 "Published assembly is missing"(산출물이 없는 빈 폴더) 단계까지 갔다. 한계: 월드 2 Game DB 연결은 프로세스별로 사람이 덧붙여야 하고(manifest 맨 위 주석), 린트의 필수 키 목록은 스크립트에 박혀 있어 새 서비스·새 설정이 생기면 사람이 갱신해야 한다. 또 보안 쪽 변경으로 앱이 평문 설정으로는 아예 기동을 거부하게 되었으므로(`Security:AllowPlaintext`), 이제 TLS 항목이 빠진 배포는 린트와 앱 양쪽에서 막힌다.

### 33.3.4 `Start-Deployment.ps1`: 순서대로 띄우고 준비될 때까지 기다린다

환경변수 치환부터 본다.

```powershell
# ${VAR} 를 배포 머신의 환경변수로 바꾼다. 값이 없으면 배포를 멈춘다 — 빈 키로 뜬 서버가 더 위험하다.
function Resolve-Value {
    param([string]$Value)
    [regex]::Replace($Value, '\$\{(\w+)\}', {
        param($match)
        $name = $match.Groups[1].Value
        $resolved = [Environment]::GetEnvironmentVariable($name)
        if ([string]::IsNullOrWhiteSpace($resolved)) { throw "Required environment variable is not set: $name" }
        $resolved
    })
}
```
*`tools/deploy/Start-Deployment.ps1:51-61`*

`${VAR}`를 정규식으로 찾아 환경변수로 바꾸고 **없거나 공백이면 던진다.** 빈 키로 뜬 서버가 뜨지 않은 서버보다 위험하다는 판단이다. 이 검사는 manifest의 **공통 환경, 서비스별 환경, 프로세스별 환경 모두**에 걸린다(`ConvertTo-Hashtable`이 모든 값을 `Resolve-Value`에 통과시킨다). 그래서 쓰지 않는 서비스의 변수(예: `MMORPG_LOGIN_CERT`)도 manifest에 항목이 있으면 배포 머신에 없을 때 첫 프로세스를 띄우기 전에 멈춘다. 키가 서비스별 블록으로 나뉜 뒤에는 `MMORPG_SHUTDOWN_KEY_*` 여섯 개와 서명 키 셋도 같은 규칙으로 배포 머신에 모두 있어야 한다. 이 장의 실험은 4개 서버만 띄우려고 manifest를 줄였는데, 처음에는 줄이다 빠뜨린 키 때문에 DBWorker가 스스로 기동을 거부했다. 이것이 두 번째 안전장치다.

```text
[17:09:26 FTL] DB 워커 서버가 예기치 않게 종료되었습니다
System.InvalidOperationException: DBWorker:InternalKeys is missing keys for: character-info.
   at SharedProtocol.InternalKeyRing.RequireCallers(...) in SharedProtocol/InternalKeyRing.cs:line 88
   at DBWorkerServer.DbWorkerOptions.Validate() in DBWorkerServer/DbWorkerOptions.cs:line 38
```
*실행 출력(`logs/db-worker-world-1.stderr.log` 발췌). 받는 쪽은 호출자 역할(gateway, field, npc, character-info, ops)이 모두 있어야 뜬다. 그 목록이 `DBWorkerServer/DbWorkerOptions.cs:38`이다.*

그런데 스크립트가 보여 준 오류 메시지는 이랬다.

```text
db-worker-world-1 exited during startup (exit code ). See ...\logs\db-worker-world-1.stderr.log
```

**종료 코드가 빈칸이다.** `Wait-Ready`가 `$Process.ExitCode`를 읽는데 PowerShell 5.1은 `Start-Process -PassThru`가 준 객체의 `Handle`을 한 번 건드려 두지 않으면 종료 코드를 잃는다. 같은 저장소의 `Invoke-GatewayHandoverCheck.ps1:42-43`이 그 요령(`$null = $check.Handle`)과 이유를 주석으로 적어 두었는데 배포 스크립트에는 적용되지 않았다. 원인은 로그에 있으므로 치명적이지는 않았다. **지금은 고쳤다.** `Start-Process` 직후에 `$null = $handle.Handle`을 읽는다(`Start-Deployment.ps1:157-158`). 같은 요령을 `Stop-Deployment.ps1`이 drain 결과(종료 코드)를 읽는 데도 쓴다(33.4.3절).

이제 준비 확인이다.

```powershell
function Wait-Ready {
    param([string]$Name, [System.Diagnostics.Process]$Process, [string]$ReadyUrl, [int]$TimeoutSeconds)

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if ($Process.HasExited) {
            throw "$Name exited during startup (exit code $($Process.ExitCode)). See $LogDirectory\$Name.stderr.log"
        }
        try {
            $response = Invoke-WebRequest -Uri $ReadyUrl -UseBasicParsing -TimeoutSec 2
            if ($response.StatusCode -eq 200) { Write-Host "$Name is ready."; return }
        }
        catch {
            # 기동 중에는 접속 거부와 503이 정상이다.
        }
        Start-Sleep -Milliseconds 500
    }

    throw "$Name did not become ready within $TimeoutSeconds seconds: $ReadyUrl"
}
```
*`tools/deploy/Start-Deployment.ps1:115-134`*

프로세스마다 `ReadyUrl`을 0.5초 간격으로 부르다가 200이 나오면 끝이고, 프로세스가 먼저 죽었거나(120~122행) 시한(기본 60초)이 지나면 던진다. "기동 중에는 접속 거부와 503이 정상이다"라는 주석대로 오류는 삼킨다. **200이 무엇을 보증하는지는 서버마다 다르다.** 33.3.5절이 따로 다룬다.

프로세스를 띄우는 부분이다.

```powershell
        $environment = Get-ProcessEnvironment $process

        $previous = @{}
        foreach ($name in $environment.Keys) {
            $previous[$name] = [Environment]::GetEnvironmentVariable($name, "Process")
            [Environment]::SetEnvironmentVariable($name, $environment[$name], "Process")
        }

        try {
            $handle = Start-Process -FilePath $dotnetPath -ArgumentList @($assembly) -WorkingDirectory $workingDirectory `
                -WindowStyle Hidden -PassThru `
                -RedirectStandardOutput (Join-Path $LogDirectory "$($process.Name).stdout.log") `
                -RedirectStandardError (Join-Path $LogDirectory "$($process.Name).stderr.log")
            # PowerShell 5.1 은 Handle 을 한 번 건드려 두지 않으면 종료 코드를 잃는다(Wait-Ready 의 오류 메시지가 빈칸이 된다).
            $null = $handle.Handle
            # 실행 파일 경로와 DLL 경로를 함께 남긴다. Stop-Deployment.ps1 이 PID 가 아직 이 서버의 것인지 확인하는 근거다.
            $started += [pscustomobject]@{
                Name = $process.Name
                ProcessId = $handle.Id
                ShutdownUrl = $process.ShutdownUrl
                Service = $process.Service
                ImagePath = $dotnetPath
                AssemblyPath = $assembly
            }
            Wait-Ready -Name $process.Name -Process $handle -ReadyUrl $process.ReadyUrl -TimeoutSeconds $ReadyTimeoutSeconds
```
*`tools/deploy/Start-Deployment.ps1:144-166`*

- **환경변수는 프로세스 환경에만 심고 곧 되돌린다(146~172행).** 공통 환경에 서비스별 환경과 프로세스별 환경을 차례로 덮어쓴 뒤(`Get-ProcessEnvironment`, 83~93행) 부모 프로세스의 환경변수에 잠깐 넣고 `Start-Process`를 부른 다음 `finally`에서 되돌린다. 비밀 값이 PowerShell 세션에 남지 않는다.
- **`ServiceIdentity__ServiceId`가 없으면 프로세스 이름이 들어간다(91행).** 로그 파일 이름과 등록소 이름이 프로세스마다 달라야 하기 때문이다.
- **한 프로세스가 ready가 될 때까지 다음을 띄우지 않는다(166행).** 그래서 기동은 직렬이고, Field가 ready가 되려면 DBWorker가 이미 떠 있어야 한다는 순서가 `Processes`의 배열 순서 하나에 걸려 있다.

마지막이 PID 기록과 실패 처리다.

```powershell
    ConvertTo-Json -InputObject ([object[]]$started) -Depth 4 | Set-Content -LiteralPath $pidFile -Encoding utf8
    Write-Host "Deployment started. PID record: $pidFile"
}
catch {
    foreach ($entry in $started) { Stop-Process -Id $entry.ProcessId -ErrorAction SilentlyContinue }
    throw
}
```
*`tools/deploy/Start-Deployment.ps1:177-183`*

**PID 기록은 맨 끝에 한 번만 쓴다.** 전부 ready가 된 뒤에야 `deployment-pids.json`이 생긴다. 그래서 두 가지가 따라온다. 하나, **중간에 실패하면** `catch`가 이미 띄운 프로세스를 `Stop-Process`로 강제 종료한다. 아직 접속자가 없으니 drain이 필요 없다는 판단이다. 실험에서 DB 파일이 없는 폴더로 띄웠을 때 DBWorker가 20초 동안 ready가 되지 않았고 `ERROR: ... did not become ready within 20 seconds`, `pid file exists: False`로 정리됐다. 둘, **스크립트가 `catch`에 닿지 못하게 끊기면**(창을 닫거나 Ctrl+C) 이미 뜬 프로세스는 PID 기록 없이 남는다. 이 둘째는 코드에서 도출한 것이고 실행하지 않았다.

PID 기록의 각 항목에는 이제 `ImagePath`(dotnet 실행 파일)와 `AssemblyPath`(서버 DLL)도 들어간다(158~165행). 종료 스크립트가 PID가 아직 그 서버의 것인지 확인하는 근거다(33.4.5절). 같은 배포를 두 번 띄우는 것은 막혀 있다(42~45행). `deployment-pids.json`이 이미 있으면 "Run Stop-Deployment.ps1 first"로 거절한다. 같은 배포를 두 번 띄우는 것이 유령 프로세스의 가장 흔한 원인이라는 것이 런북의 설명이다.

**[직접 실행] 실측.** 서버 4개(DBWorker, Field, Gateway, NPCServer)를 **5.0초**에 띄웠다. 로그에서 순서를 읽을 수 있다.

```text
17:09:54.669 db-worker-world-1    Service registry is using 1 Redis endpoint(s): 127.0.0.1:6390
17:09:55.982 field-world-1-map-1  Field game link listening. Port=6393 Tls=False
17:09:56.147 field-world-1-map-1  Skill catalog loaded. Count=10
17:09:56.183 field-world-1-map-1  Combat catalog loaded. ClassStats=30 NpcTypes=7 Drops=139
17:09:57.116 gateway-world-1      Field routes changed. Count=1 Routes=map1/ch1=field-world-1-map-1
17:09:57.123 gateway-world-1      게이트웨이 시작. Port=6394 ClientLinkEncryption=False
17:09:58.289 npc-world-1          NPC has no map to own; every map is owned by a Field. ActiveMaps=1,2,3,4
```
*실행 로그에서 발췌(포트는 이 장의 실험용으로 바꾼 값이다. `Tls=False`와 `ClientLinkEncryption=False`는 실험용 manifest에 인증서를 넣지 않았기 때문이다).*

### 33.3.5 ready는 무엇을 보증하는가

`Start-Deployment.ps1`이 믿는 것은 `/health/ready`의 200 하나다. 그 200이 서버마다 무엇을 본 결과인지 코드에서 읽는다.

| 서버 | readiness가 보는 것 | 보지 않는 것 | 근거 |
| --- | --- | --- | --- |
| Login | Redis 연결, Account DB를 **열 수 있는가**, 종료 중이 아님 | 스키마, 기획 자료. CharacterInfo는 뒤에 뜨므로 기다리지 않는다(주석) | `LoginServer/Program.cs:64-72` |
| CharacterInfo | Redis 연결, 종료 중이 아님 | DBWorker 도달 | `CharacterInfoServer/Program.cs:28-31` |
| DBWorker | Game·Master DB를 **열 수 있는가**, 종료 중이 아님 | 표가 있는가, 자료가 있는가 | `DBWorkerServer/Program.cs:33-41` |
| Field | 게임 루프 틱, DBWorker 도달(live 경로만 호출), 종료 중이 아님, **카탈로그(스킬·전투·NPC 배치)를 읽었는가**(`catalogs`, `FieldServer/Program.cs:44`) | 읽은 표가 **비어 있는가**(0행으로 적재된 표도 "읽은 것"으로 센다) | `FieldServer/Program.cs:38-46` |
| Gateway | Redis, Field 링크가 모두 연결됨, 종료 중이 아님 | DBWorker | `GatewayServer/Program.cs:61-66` |
| NPCServer | NPC 루프가 `Running`(맵 lease를 쥠), 종료 중이 아님 | 맡을 맵이 있는가 | `NPCServer/Program.cs:33-36` |

**[직접 실행] 표가 없는 DB로 띄우면.** 마이그레이션을 건너뛰고 `Invoke-Migrations.ps1 -Status`만 돌려 빈 DB 파일(`SchemaMigration` 표만 있는)을 만든 폴더로 같은 manifest를 띄웠다.

```text
db-worker-world-1 is ready.
field-world-1-map-1 is ready.
gateway-world-1 is ready.
npc-world-1 is ready.
Deployment started. PID record: ...\publish\deployment-pids.json
elapsed 5.0s
```
```text
[WRN] [db-worker-world-1] Operation receipt cleanup failed. World=1
Microsoft.Data.Sqlite.SqliteException (0x80004005): SQLite Error 1: 'no such table: OperationReceipt'.
[ERR] [db-worker-world-1] [SkillRepository.List] DB 예외 Kind: Other
Microsoft.Data.Sqlite.SqliteException (0x80004005): SQLite Error 1: 'no such table: Skill'.
[ERR] [db-worker-world-1] [CombatRepository.CatalogAsync] DB 예외 Kind: Other
Microsoft.Data.Sqlite.SqliteException (0x80004005): SQLite Error 1: 'no such table: ClassStat'.
```
*실행 출력(`Start-Deployment.ps1` 출력과 DBWorker 로그 발췌).*

**네 서버 모두 ready였고 스크립트는 "Deployment started"로 끝났다.** 로그에는 `no such table`이 쌓인다. DB가 **아예 없는** 폴더에서는 DBWorker가 ready가 되지 않아 기동이 막혔다(`ERROR: db-worker-world-1 did not become ready within 20 seconds`). 파일이 없으면 열 수 없기 때문이다. 그런데 마이그레이터가 `-Status`만 돌려도 파일을 만들어 주는 바람에, 한 번 "상태만 봤던" 폴더는 이 검사를 통과해 버린다. readiness는 "DB를 **열 수 있는가**"까지만 본다. 표가 있는지는 보지 않는다.

**[직접 실행] 마이그레이션만 하고 import를 빼먹으면.** 표는 있고 자료는 없는 폴더로 띄웠다. DBWorker와 Field는 ready가 되었고 Field 로그는 다음과 같았다.

```text
[INF] [field-world-1-map-1] Skill catalog loaded. Count=0
[INF] [field-world-1-map-1] Combat catalog loaded. ClassStats=0 NpcTypes=0 Drops=0
[INF] [field-world-1-map-1] NPC spawns loaded. Count=0 Maps=1
```
*실행 출력(Field 로그 발췌). 이 실험에서 Gateway는 다른 이유로 ready가 되지 못했다(33.3.1절에서 반쯤 지워진 `data/maps`).*

경고도 오류도 아니고 **정보 로그로** "NpcTypes=0"이 찍힌다. 몬스터가 하나도 없는 월드가 "ready"로 뜬 것이다. 위 표의 Field 행이 그 이유다. **고친 뒤**에는 `catalogs` 검사가 표를 읽었는지(실패해서 재시도 중인지)를 본다. 그래서 표를 **읽지 못한** Field는 ready가 되지 못한다. 다만 이 실험처럼 읽기는 성공했는데 결과가 0행인 표는 여전히 통과한다. 0행인지 보는 검사는 아직 없다.

정리하면 `Start-Deployment.ps1`의 "ready"는 **프로세스가 떴고 의존 대상에 연결된다**는 뜻이지 **서비스할 준비가 되었다**는 뜻이 아니다. 둘의 차이를 메우는 것은 로그인해서 입장해 보는 종단 확인인데(`tests/EndToEndChecks`, [35장](ch35-testing.md)), 배포 스크립트에는 그 단계가 없다. 스키마 버전을 readiness에 올리는 것이 가장 작은 개선이다(마이그레이션 저널의 마지막 번호가 코드가 기대하는 번호와 같을 때만 ready). 이 저장소는 하지 않았다.

---
## 33.4 코드 따라가기 2: 정상 종료

종료는 25장이 `async`와 취소의 관점에서 이미 길게 읽었고, 18장이 저장의 관점에서 한 번 읽었다. 이 장에서는 **운영자가 종료 명령을 내렸을 때 서버 여섯과 스크립트가 합쳐 만드는 결과**를 본다. 코드를 다시 인용하는 곳은 앞 장이 인용하지 않은 곳(서버별 연결 지점, 스크립트)에 한정하고, 나머지는 해당 절로 링크한다.

### 33.4.1 시작점: 종료를 밖에서 거는 법

Windows에는 밖에서 프로세스에 SIGTERM을 보낼 표준 방법이 없고 `Stop-Process`는 곧바로 죽이므로 drain이 돌지 않는다. 그래서 서버마다 `POST /internal/shutdown` 경로를 열어 두었고 운영(ops) 키만 받는다. 응답 200을 먼저 보낸 뒤 `StopApplication()`을 부른다. 이 경로의 코드와 이유는 [25장 25.3.5절](../part6-concurrency/ch25-async-task-cancel.md#2535-정상-종료-따라가기-field)에 인용되어 있다. 호출된 뒤 호스트가 하는 일은 `ServiceDrainService` 한 곳에 모여 있다.

```csharp
    public async Task StopAsync(CancellationToken token)
    {
        if (!state.BeginDrain()) return;
        logger.LogInformation("Drain started. ReadinessGraceMs={ReadinessGraceMs}", (int)readinessGrace.TotalMilliseconds);
        try
        {
            if (readinessGrace > TimeSpan.Zero) await Task.Delay(readinessGrace, token);
            if (drain is not null) await drain(token);
            logger.LogInformation("Drain finished.");
        }
        catch (OperationCanceledException)
        {
            // 종료 시한을 넘겼다. 남은 상태가 저장되지 않았을 수 있으므로 조용히 지나가지 않는다.
            logger.LogError("Drain was cut short by the shutdown timeout. Some state may not have been saved.");
        }
    }
```
*`SharedObservability/ServiceDrain.cs:44-59`*

순서는 다섯 걸음이다. `BeginDrain`(처음 부른 쪽에만 true, 종료 신호가 겹쳐도 한 번만 돈다), 유예(`readinessGrace`), 서버별 마무리(`drain`), 로그, 그리고 시한이 넘으면 `OperationCanceledException`을 잡아 **오류 로그를 남기고 지나간다.** 마지막 줄을 눈여겨본다. 시한을 넘기면 서버는 조용히 끝나지 않고 "Some state may not have been saved"라고 말한다. 다만 그 말을 듣는 것은 로그를 읽는 사람이고, 종료를 건 스크립트는 이 사실을 받지 못한다(33.4.3절).

서버마다 무엇을 꽂았는지가 앞 절의 그림(`ch33-drain-per-server.svg`)이다. Field와 DBWorker의 연결 지점을 확인한다.

```csharp
    // 마지막에 등록해야 가장 먼저 멈춘다 — 게임 루프와 DB 큐가 아직 살아 있을 때 저장해야 하기 때문이다.
    builder.Services.AddServiceDrainHandler(
        host => host.GetRequiredService<FieldRuntime>().DrainAsync,
        // Gateway가 renew 응답으로 이 Field의 이탈을 알아차릴 틈을 준다(FieldRenewIntervalSeconds보다 짧게).
        readinessGrace: TimeSpan.FromMilliseconds(500));
```
*`FieldServer/Program.cs:115-119`*

```csharp
    // Field가 종료 중에 마지막 저장을 보낸다. 그 요청이 끝날 틈을 주고 내려간다.
    builder.Services.AddServiceDrainHandler(readinessGrace: TimeSpan.FromSeconds(2));
```
*`DBWorkerServer/Program.cs:81-82`*

- **Field**는 `FieldRuntime.DrainAsync`를 꽂고 유예는 0.5초다. 주석이 이유를 적었다. Gateway가 갱신 응답으로 이 Field의 이탈을 알아차릴 틈을 준다(Gateway의 갱신 주기 5초보다 짧게).
- **DBWorker**는 마무리 함수가 없고 유예만 2초다. 주석은 "Field가 종료 중에 마지막 저장을 보낸다. 그 요청이 끝날 틈을 주고 내려간다"이다. **이 설계 의도는 웹 서버가 아직 열려 있어야 성립한다.** 아래 실측이 보여 주듯 웹 서버는 이 유예가 흐르기 전에 닫힌다.
- **Gateway, Login, CharacterInfo, NPCServer**: Gateway는 `GatewayDrainService.DrainAsync`를 꽂고 유예가 없다(`GatewayServer/Program.cs:167`). 나머지 셋은 마무리 함수 없이 0.5초 유예만 둔다(`LoginServer/Program.cs:163`, `CharacterInfoServer/Program.cs:49`, `NPCServer/Program.cs:67`). NPCServer의 실제 마무리는 `NpcLoop`의 `finally`(맵 lease 반납)이고, DBWorker는 `GameLogWriter`가 종료 직전에 큐를 한 번 더 비운다([25장 25.3.6절](../part6-concurrency/ch25-async-task-cancel.md#2536-정상-종료-따라가기-gatewaynpcserverdbworker배포-스크립트)).

### 33.4.2 서버별 종료 시퀀스

Field의 마무리가 이 장에서 가장 중요하므로 코드를 한 번 더 본다.

```csharp
    public async Task DrainAsync(CancellationToken token)
    {
        var entries = await OnLoopAsync(() => _world.Players
            .Select(player => (player.Admission.GatewayInstanceId, player.Admission.AdmissionId, player.Admission.CharacterId)).ToArray(), token);
        var failed = 0;
        foreach (var (gatewayInstanceId, admissionId, characterId) in entries)
        {
            if (await LeaveAsync(gatewayInstanceId, admissionId, token)) continue;
            failed++;
            _logger.LogError("Drain failed to save a character. Character={CharacterId} Admission={AdmissionId}", characterId, admissionId);
        }

        _logger.LogInformation("Field drained. Characters={Count} Failed={Failed}", entries.Length, failed);
    }
```
*`FieldServer/World/FieldRuntime.cs:1264-1277`*

접속자를 **한 명씩 차례로** `LeaveAsync`한다(저장 + writer lease 반납, [18장 18.4절](../part4-field/ch18-transition-leave-save.md#184-퇴장과-저장)). 한 명이 실패해도 다음으로 가고, 실패한 수만 세어 끝에 한 줄로 남긴다. "조용히 잃는 것이 가장 나쁘다"는 설계 그대로다. 그러나 이 줄에는 두 가지 한계가 있다. 접속자 수가 늘면 직렬이라 시한(30초)에 닿고(25장의 W3), `Failed=N`은 로그에만 있다.

Gateway의 마무리는 `GatewayDrainService`가 `FieldAdmissionProcessor.DrainAsync`를 부르는 한 줄이다.

```csharp
public sealed class GatewayDrainService(FieldAdmissionProcessor admissions, ClientConnectionRegistry connections)
{
    public async Task DrainAsync(CancellationToken token)
    {
        await admissions.DrainAsync(Notify, token);
        foreach (var (sessionId, _) in connections.Snapshot()) connections.Close(sessionId);
    }
```
*`GatewayServer/Handlers/GatewayDrainService.cs:20-26`*

`admissions.DrainAsync`가 접속자를 하나씩 꺼내 다른 Gateway가 이어받을 수 있으면 인계 기록을 남기고, 아니면 퇴장을 요청하고, 인계한 입장은 최대 8초 기다린 뒤 남은 반납이 0이 될 때까지 기다린다. 이 안의 코드는 [11장 11.4절](../part3-entry/ch11-session-lifecycle.md#1142-종료의-순서)과 [18장 18.4.6절](../part4-field/ch18-transition-leave-save.md#1846-정상-종료-마지막으로-모두-내보낸다)에 있다. 그 뒤 남은 연결을 모두 닫는다.

서버 하나의 일생을 상태로 그리면 다음과 같다.

```mermaid
stateDiagram-v2
  [*] --> 기동중
  기동중 --> 준비됨: readiness 200
  준비됨 --> 종료요청: POST /internal/shutdown
  종료요청 --> 유예: BeginDrain<br/>readiness 503 또는 응답 없음
  유예 --> 마무리: 서버별 drain 작업
  마무리 --> 정지: 나머지 서비스 역순 정지
  정지 --> [*]
  마무리 --> 정지: 호스트 시한 30초 경과<br/>오류 로그만 남기고 계속
```

**[직접 실행] 종료 요청 직후 readiness는 어떻게 보이는가.** 서버 4개를 띄우고 0.1초 간격으로 `/health/ready`를 불러 상태가 바뀔 때만 적었다(접속자 4명 상태에서 `Stop-Deployment.ps1` 실행).

| 서버 | 종료 요청 수락 | readiness가 바뀐 시각 | 바뀐 모양 |
| --- | --- | --- | --- |
| Field | 36.667 | 36.666 | 200 → 응답 없음 |
| Gateway | (drain 시작 36.594) | 36.680 → 39.457 | 200 → **503** → 응답 없음 |
| DBWorker | 36.761 | 36.791 | 200 → 응답 없음 |
| NPCServer | 36.720 | 37.409 | 200 → 응답 없음 |

*실행 관찰(시각은 `17:12:` 분의 초, `poll.py` 출력). 세 서버가 요청을 받자마자 응답을 멈췄고, Gateway만 503을 한동안 내보냈다.*

25장이 코드에서 도출한 그대로다. 웹 서버가 있는 서버(Field, DBWorker, NPCServer)는 종료가 시작되면 곧바로 **503이 아니라 응답 없음**이 된다. Gateway만 운영 리스너가 따로 있어 readiness가 503을 약 2.8초 내보낸 뒤 프로세스가 사라진다. 문서가 말한 "종료가 시작되면 readiness가 즉시 실패해 앞단이 후보에서 뺀다"는 Gateway에서만 문서 그대로다. 나머지 서버를 상용 앞단(로드 밸런서)에 붙이면 앞단은 "503으로 빼 달라"는 신호 대신 **연결 거부**를 받는다. 대부분의 로드 밸런서는 연결 거부도 실패로 읽으니 결과는 비슷하지만 의도한 신호는 아니다. NPCServer가 약 0.7초 늦게 응답을 멈춘 이유는 확인하지 못했다.

### 33.4.3 `Stop-Deployment.ps1`: 하나씩 요청하고, 끝나길 기다린 뒤 다음으로 간다

런북 2.5절은 "순서가 전부다. `gateway → field → 나머지` 순으로 내린다"고 쓴다. 스크립트가 그 순서를 어떻게 구현하는지 본다. 이 절은 책이 처음 읽은 스크립트(요청은 순서대로, 기다림은 한꺼번에)와 저장소가 그 뒤 고친 스크립트를 함께 다룬다. 아래 실험 숫자는 모두 **고치기 전** 스크립트로 얻은 것이다.

```powershell
# Field의 마지막 저장과 NPC의 lease 반납이 DBWorker보다 먼저 끝나야 한다.
function Get-DrainRank {
    param([string]$Service)
    switch ($Service) {
        "gateway" { 0 }
        "field"   { 1 }
        "npc"     { 2 }
        "db-worker" { 3 }
        "character-info" { 4 }
        "login" { 5 }
        default { 6 }
    }
}
```
*`tools/deploy/Stop-Deployment.ps1:53-65`*

순위는 Gateway 0, Field 1, NPCServer 2, DBWorker 3, CharacterInfo 4, Login 5다. 주석은 "Field의 마지막 저장과 NPC의 lease 반납이 DBWorker보다 먼저 끝나야 한다"고 의도를 밝힌다. 이 순위를 쓰는 곳이다.

```powershell
    # 하나를 요청하면 그 프로세스가 끝날 때까지 기다린 뒤 다음으로 넘어간다.
    # 한꺼번에 요청하면 DBWorker 가 Field 의 마지막 저장보다 먼저 닫혀 저장이 실패한다.
    foreach ($record in ($records | Where-Object { -not [string]::IsNullOrWhiteSpace($_.ShutdownUrl) } | Sort-Object { Get-DrainRank $_.Service })) {
        $process = Get-RecordedProcess $record
        if ($null -eq $process) { continue }
        $internalKey = Get-ShutdownKey $record.Service
        if ([string]::IsNullOrWhiteSpace($internalKey)) {
            $message = "Shutdown key for $($record.Service) is not set; $($record.Name) will be terminated without draining."
            Write-Warning $message
            $drainFailures.Add($message)
            continue
        }
        try {
            Invoke-WebRequest -Uri $record.ShutdownUrl -Method Post -Headers @{ "X-Internal-Key" = $internalKey; "X-Internal-Caller" = "ops" } `
                -UseBasicParsing -TimeoutSec 5 | Out-Null
        }
        catch {
            $message = "Graceful shutdown request failed for $($record.Name): $($_.Exception.Message)"
            Write-Warning $message
            $drainFailures.Add($message)
            continue
        }
        if ($process.WaitForExit($DrainTimeoutSeconds * 1000)) {
            # 프로세스가 끝났다는 것이 저장이 성공했다는 뜻은 아니다. 서버는 마무리가 실패했거나 시한에 잘리면
            # 종료 코드 2(ServiceDrainService.DrainFailedExitCode)로 끝난다. 그 코드를 읽는다.
            if ($process.ExitCode -eq 0) { Write-Host "$($record.Name) drained and exited." }
            else {
                $message = "$($record.Name) exited with code $($process.ExitCode); its drain did not finish cleanly (some characters may not have been saved)."
                Write-Warning $message
                $drainFailures.Add($message)
            }
        }
        else {
            $message = "$($record.Name) did not exit within $DrainTimeoutSeconds seconds. It will be terminated."
            Write-Warning $message
            $drainFailures.Add($message)
        }
    }
```
*`tools/deploy/Stop-Deployment.ps1:78-115`*

반복문 하나가 순위 순서로 서비스를 돈다. 살아 있는 프로세스마다 세 가지를 **차례로** 한다. (1) 서비스 이름으로 종료 키를 읽는다(`Get-ShutdownKey`, 28~31행. `db-worker`는 `MMORPG_SHUTDOWN_KEY_DB_WORKER`). (2) 종료 요청(POST)을 보낸다. (3) **같은 반복 안에서** `WaitForExit`로 그 프로세스가 끝나길 기다린다(100행). 그 뒤에야 다음 서비스로 간다. 기다리는 한도는 `-DrainTimeoutSeconds`(기본 60초)다. 스크립트가 "실패"로 세는 것은 넷이다. 종료 키가 없는 경우(84~89행), 종료 요청 자체가 실패한 경우(94~99행), 시한 안에 프로세스가 끝나지 않은 경우(110~114행), 그리고 **끝났지만 종료 코드가 0이 아닌 경우**(103~108행)다. 넷 모두 `$drainFailures`에 쌓이고, `-StrictDrain`을 주었을 때만 끝에서 예외가 된다(134~136행). 넷째가 O1로 더해진 것이다. 서버가 마무리에 실패하면(Field에서 저장하지 못한 캐릭터가 있거나 호스트 종료 시한에 잘림) 종료 코드 2로 끝나고 스크립트가 그 코드를 읽는다. 프로세스 종료 코드를 읽으려면 살아 있는 동안 핸들을 열어 두어야 해서 `Get-RecordedProcess`가 `$null = $process.Handle`을 한다(46행) — 처음에는 이것 없이 `ExitCode`가 빈칸이었다. **[직접 실행]** `MarkFailed`로 마무리 실패를 흉내 내는 임시 서버(종료 엔드포인트와 `ServiceDrainService`를 붙인 웹 앱)를 PID 기록에 올려 돌리니 실패 쪽은 `t exited with code 2; its drain did not finish cleanly`와 `-StrictDrain`의 `Strict drain failed: ...`로, 정상 쪽은 `t drained and exited.`로 갈렸다.

이 모양은 책이 처음 읽은 것과 다르다. 아래에서 그때의 코드와 실험을 본다. 그 구조의 약점은 [25장 25.3.6절](../part6-concurrency/ch25-async-task-cancel.md#2536-정상-종료-따라가기-gatewaynpcserverdbworker배포-스크립트)과 [18장 18.4.6절](../part4-field/ch18-transition-leave-save.md#1846-정상-종료-마지막으로-모두-내보낸다)이 코드와 로컬 실행에서 이미 지적했고, 이 장은 같은 질문을 **배포 경로**에서, 접속자를 늘려 다시 물었다.

#### 고치기 전: 요청은 순서대로, 기다림은 한꺼번에

책이 처음 읽은 스크립트(`b0c0135`)는 반복문이 둘이었다.

```powershell
        $draining = @()
        foreach ($record in ($records | Where-Object { -not [string]::IsNullOrWhiteSpace($_.ShutdownUrl) } | Sort-Object { Get-DrainRank $_.Service })) {
            $process = Get-Process -Id $record.ProcessId -ErrorAction SilentlyContinue
            if ($null -eq $process) { continue }
            try {
                Invoke-WebRequest -Uri $record.ShutdownUrl -Method Post -Headers @{ "X-Internal-Key" = $internalKey; "X-Internal-Caller" = "ops" } `
                    -UseBasicParsing -TimeoutSec 5 | Out-Null
                $draining += [pscustomobject]@{ Name = $record.Name; Process = $process }
            }
            catch {
                $message = "Graceful shutdown request failed for $($record.Name): $($_.Exception.Message)"
                Write-Warning $message
                $drainFailures.Add($message)
            }
        }

        foreach ($entry in $draining) {
            if ($entry.Process.WaitForExit($DrainTimeoutSeconds * 1000)) { Write-Host "$($entry.Name) drained and exited." }
            else {
                $message = "$($entry.Name) did not exit within $DrainTimeoutSeconds seconds. It will be terminated."
                Write-Warning $message
                $drainFailures.Add($message)
            }
        }
```
*고치기 전 코드(`b0c0135`의 `Stop-Deployment.ps1` 60~83행). 지금의 파일에는 없다.*

그때의 `foreach`(61~74행)는 순위 순서로 종료 **요청(POST)만** 보냈다. 요청이 200을 받으면 다음 서비스로 바로 넘어가고, 앞 서비스가 끝나길 기다리지 않았다. 기다림은 76~83행에서 `WaitForExit`로 **한꺼번에** 일어났다.

아래 그림은 **고치기 전** 스크립트의 시간순이다.

```mermaid
sequenceDiagram
  autonumber
  participant S as Stop-Deployment.ps1
  participant G as Gateway
  participant F as Field
  participant N as NPCServer
  participant D as DBWorker
  S->>G: POST /internal/shutdown
  G-->>S: 200
  S->>F: POST /internal/shutdown
  F-->>S: 200
  S->>N: POST /internal/shutdown
  S->>D: POST /internal/shutdown
  Note over S: 요청 루프가 끝났다. 이제 WaitForExit
  Note over D: 웹 서버가 닫힌다. 2초 뒤 종료
  F->>D: 접속자 저장 요청 (연결할 수 없다)
  Note over F: Final save failed (캐릭터마다 약 4초)
  S->>S: 전부 끝남: drained and exited
```

**[직접 실행, 고치기 전 스크립트] 같은 배포, 같은 접속자 4명, 두 가지로 내렸다.** 서버 4개를 띄우고 Field에 캐릭터 4명을 입장시킨(`/internal/field/join` 직접 호출) 뒤 저장소의 `Stop-Deployment.ps1 -StrictDrain`(당시 버전)으로 내렸다. 대조군은 이 장이 만든 스크립트로, **같은 순서로 요청하되 하나가 끝나길 기다린 뒤 다음에 보낸다.**

| 실행 | 방법 | 총 시간 | `Field drained.` | DB의 `OwnerId`(종료 직후) |
| --- | --- | ---: | --- | --- |
| 1회차 | `Stop-Deployment.ps1`(고치기 전) | 15.4초 | `Characters=4 Failed=2` | 4명 모두 lease가 남아 있음 |
| 3회차 | `Stop-Deployment.ps1`(고치기 전) | 19.0초 | `Characters=4 Failed=4` | 4명 모두 남아 있음 |
| 대조 | 요청 후 종료까지 기다림(Gateway → Field → NPC → DBWorker) | 6.5초 | `Characters=4 Failed=0` | 4명 모두 `NULL`(반납됨) |

*실행 결과(2026-10-22, 고치기 전 스크립트). 이 표의 `Failed=2`·`Failed=4`는 고치기 전 결과다. 고친 스크립트는 대조군과 같은 순서(요청 → 종료 대기 → 다음)로 내리므로 대조군에 가까운 결과가 나와야 하지만, 이 장은 고친 스크립트로 다시 돌리지 않았고 코드를 읽어 확인했다. 2회차는 대조 실행이다. 1회차는 `Failed`가 2였는데 DB의 `OwnerId`는 4명 모두 남아 있었다. 로그의 `Failed`와 실제 미반납 수가 다른 이유는 확인하지 못했다(3회차는 4와 4로 같았다).*

3회차(A)와 대조 실행(B)을 같은 시간축에 겹쳐 그린 것이 아래 그림이다. 세로선이 시간을 따라 움직이고, 빨간 ×가 Field의 최종 저장 실패다.

![종료 순서 실측: A는 요청만 순서대로 보내 DBWorker가 먼저 끝나고 Field의 저장 4건이 실패하며, B는 하나씩 기다려 실패 없이 6.5초에 끝난다](../images/ch33-shutdown-timeline.svg)

3회차 로그를 시간순으로 놓으면 다음과 같다(서버별 로그를 합쳐 정렬).

```text
17:15:12.483 gateway-world-1      Drain started. ReadinessGraceMs=0
17:15:12.486 gateway-world-1      Gateway admissions drained. Sessions=0 HandedOver=0 Remaining=0
17:15:12.556 field-world-1-map-1  Drain started. ReadinessGraceMs=500
17:15:12.616 npc-world-1          Drain started. ReadinessGraceMs=500
17:15:12.655 db-worker-world-1    Drain started. ReadinessGraceMs=2000
17:15:13.122 npc-world-1          Drain finished.
17:15:14.666 db-worker-world-1    Drain finished.
17:15:15.240 field-world-1-map-1  [ERR] Final save failed before release. Character=9 progress since the last periodic save is lost.
17:15:17.281 field-world-1-map-1  [ERR] Drain failed to save a character. Character=9 Admission=b546efe1...
17:15:19.394 field-world-1-map-1  [ERR] Final save failed before release. Character=10 ...
   ... (캐릭터 11, 12도 같은 모양, 약 4초 간격)
17:15:31.079 field-world-1-map-1  Field drained. Characters=4 Failed=4
```
*실행 로그 발췌(`run3`). `Stop-Deployment.ps1`이 요청을 보낸 시각은 12.22~12.65초에 몰려 있고 DBWorker는 14.67에 끝났는데 Field의 첫 저장 시도는 15.24다.*

읽는 순서는 이렇다.

1. **네 서버의 drain이 0.4초 안에 모두 시작된다.** 12.483(Gateway), 12.556(Field), 12.616(NPC), 12.655(DBWorker). 스크립트의 순위(0→3)는 시작 순서로만 남았다.
2. **DBWorker는 2초 유예 뒤 14.666에 끝난다.** 그런데 DBWorker의 웹 서버는 요청을 받은 순간 닫혔다(33.4.2절 표). Field가 저장을 시작하는 시각(유예 0.5초가 지난 13.06 이후)에는 이미 DBWorker에 연결할 수 없다. DBWorker의 유예 2초는 아무 쓸모가 없었다.
3. **Field는 캐릭터마다 약 4초를 쓰며 실패한다.** 저장 요청이 약 2초 뒤 실패하고(`Final save failed`), 이어서 lease 반납 요청도 약 2초 뒤 실패한다(`Drain failed`). 두 번 모두 Field의 HTTP 클라이언트 시한 3초(`FieldServer/Program.cs:91`) 안에서 끝났다. 접속자 4명이 19초를 만들었다.
4. **스크립트는 "drained and exited"를 네 번 말하고 성공으로 끝났다.**

```text
gateway-world-1 drained and exited.
field-world-1-map-1 drained and exited.
npc-world-1 drained and exited.
db-worker-world-1 drained and exited.
Stopped 4 deployed processes.
stop end 17:15:31.208 elapsed 18.99s
```
*실행 출력(`stop3-out.txt`). `-StrictDrain`을 주었는데도 예외가 나지 않았다.*

가장 중요한 줄이 마지막이다. **`-StrictDrain`은 이 실패를 잡지 못한다.** 고치기 전 스크립트가 "실패"로 세는 것은 두 가지뿐이었다. 종료 요청 자체가 실패한 경우(당시 69~73행)와 시한 안에 프로세스가 끝나지 않은 경우(당시 78~82행)다. 프로세스는 끝났다. 그것이 저장에 성공하고 끝났는지는 스크립트가 모른다. `Failed=4`는 Field의 로그 한 줄이고, 스크립트는 로그를 읽지 않는다. **이 한계는 고친 뒤에도 그대로다.** 종료 키가 없는 경우가 세 번째 실패로 더해졌을 뿐, 프로세스가 끝나기만 하면 스크립트는 "drained and exited"라고 말한다.

잃은 것을 정확히 적는다. 캐릭터 상태 저장은 **주기 저장(5초)** 이 계속 해 왔으므로 잃는 것은 **마지막 주기 저장 이후의 위치·HP·경험치**다([18장 18.4.4절](../part4-field/ch18-transition-leave-save.md#1844-주기-저장과-저장되는-값-안-되는-값)). 그것만이 아니다. **writer lease가 반납되지 않아** 같은 캐릭터가 다시 입장하려면 DB 시각 기준 만료(`WriterLeaseSeconds` 20초)를 기다려야 한다([27장](../part6-concurrency/ch27-single-writer-lease-epoch.md)). 종료 직후 바로 같은 배포를 올리면 일부 사용자가 처음 입장에서 거절될 수 있다(코드에서 도출, 이 장에서는 시험하지 않았다).

접속자가 더 많다면 어떻게 되는가. 실패한 캐릭터가 4초씩이므로 8명이면 32초로 **호스트 시한(Field는 30초, `FieldServer/Program.cs:46`)을 넘는다.** 그때는 `ServiceDrainService`의 시한 분기가 "Drain was cut short"를 남기고 남은 캐릭터를 시도하지 않는다. 이 장은 이것을 실행하지 않았고, 25장이 접속자 6명으로 같은 모양(4명만 시도)을 재현했다([25장 25.4.1절](../part6-concurrency/ch25-async-task-cancel.md#2541-dbworker가-멈춘-채로-종료하면-30초가-모자란다)).

**대조군은 코드를 바꾸지 않고 순서만 지켰다.** Gateway가 끝나길 기다리고, Field가 4명을 저장하고 반납하며 끝나길 기다리고(`Field drained. Characters=4 Failed=0`, 약 1초), NPCServer, 마지막으로 DBWorker를 내렸다. 총 6.5초였다. 가운데 가장 긴 것은 DBWorker의 유예 2초다. 결함의 성질은 Field의 `DrainAsync`가 아니라 **종료 오케스트레이션**에 있다는 18장의 결론이 배포 경로에서도 그대로 성립했다. 저장소의 수정은 이 대조군을 스크립트 안으로 가져온 것이다.

런북의 서술과 코드의 차이를 한 표로 적는다.

| 런북 2.5절의 서술 | 코드가 하는 일 |
| --- | --- |
| "`gateway → field → 나머지` 순으로 내린다" | 고치기 전에는 요청만 그 순서로 보내고 끝나는 순서는 보장하지 않았다. 지금은 하나가 끝나길 기다린 뒤 다음으로 간다 |
| "Field의 마지막 저장과 NPC lease 반납이 DBWorker보다 먼저 끝나야 한다" | 고치기 전에는 먼저 **시작**할 뿐이었고 DBWorker의 웹 서버는 요청을 받는 즉시 닫혔다. 지금은 Field·NPC 프로세스가 끝난 뒤에야 DBWorker에 요청을 보낸다 |
| "신규 입장·전이를 거절한다. Field는 `join`·`transfer`를 이 시점부터 거부한다" | Field에만 해당한다. Gateway에는 drain 중 새 접속을 거절하는 코드가 없다([25장 W7](../part6-concurrency/ch25-async-task-cancel.md#2573-이-장에서-찾은-약점)) |
| "성공 판정(로그): `Field drained. Characters=8 Failed=0`" | 스크립트는 이 로그를 읽지 않는다(지금도). 사람이 읽어야 한다. `-StrictDrain`도 이 줄은 보지 않는다 |
| 기본 대기 60초(`-DrainTimeoutSeconds`) | 호스트의 종료 시한은 Field·Gateway에서 30초다. 스크립트가 더 오래 기다리는 만큼 호스트가 먼저 포기한다 |

#### 고친 뒤에 남은 한계

- **(고침, O1) 저장 성공을 알게 되었다.** 예전에는 스크립트가 Field 로그의 `Failed=`를 읽지 못해 "drained and exited"가 프로세스가 끝났다는 뜻일 뿐이었다. 지금은 `FieldRuntime.DrainAsync`가 저장하지 못한 캐릭터가 있으면 `ServiceDrainState.MarkFailed()`를 부르고, `ServiceDrainService`가 호스트 종료 시한에 잘린 경우도 같은 표시를 한 뒤 프로세스 종료 코드를 2로 남긴다(`SharedObservability/ServiceDrain.cs`). 스크립트는 로그가 아니라 이 종료 코드를 읽는다. 남은 한계: 종료 코드는 "실패했다"만 알리고 몇 명이 실패했는지는 로그(`Failed=`)를 봐야 하며, Gateway의 drain은 실패 수를 세지 않아(시한에 잘린 경우만 표시) 종료 코드가 Gateway 쪽 부분 실패를 모두 잡지는 못한다.
- **요청이 실패하면 다음으로 넘어간다.** 종료 요청이 실패한 서비스는 `continue`로 건너뛰고 기다림 없이 다음 서비스의 종료가 시작된다. 그 서비스는 끝의 강제 종료 단계에서 `Stop-Process`로 죽는다. Field 요청이 실패한 채 DBWorker가 먼저 내려가는 경로가 남는다(코드에서 도출, 시험하지 않았다).
- **총 시간은 합이다.** 한 서비스씩 기다리므로 각 종료 시간이 더해진다. 이 manifest의 Field는 네 프로세스(맵 1·2 × 채널 2개)이고 모두 순위가 같아 차례로 기다린다. 스크립트의 시한(60초)과 호스트의 시한(30초)이 서로 다른 점도 그대로다.
- **(고침, O5) PID 정체를 확인한다.** 마지막 강제 종료 단계도, drain 요청 단계도 `Get-RecordedProcess`(38~50행)로 실행 파일 경로와 명령행의 DLL 경로가 기록과 둘 다 맞을 때만 그 프로세스를 다룬다(33.4.5절).

### 33.4.4 Gateway 무중단 교체

Gateway는 종료 때 접속자를 **넘겨줄** 수 있는 유일한 서버다. 인계의 전체 절차와 실측(약 0.3초, 로그인도 새 티켓도 없이 재개 토큰만으로 다른 Gateway에 이어붙음)은 [11장 11.4절](../part3-entry/ch11-session-lifecycle.md#114-코드-따라가기-2-gateway-인계)과 [11.4.7절](../part3-entry/ch11-session-lifecycle.md#1147-실제로-일어난-일)에 있다. 이 장은 그것을 **배포 절차에 놓았을 때** 무엇이 달라지는지만 적는다.

- **인계에는 받는 쪽이 필요하다.** 내려가는 Gateway는 입장 기록을 Redis에 12초 남기고 최대 8초 기다린다. 이어받을 Gateway가 없으면 기록을 지우고 정식 퇴장한다(11장 11.6절의 표). `deployment.json`의 Gateway는 `gateway-world-1` **하나**다. 이 manifest로 Gateway를 내리면 이어받을 곳이 없어 **8초를 기다린 뒤 모두 정식 퇴장**한다. 로컬 종단 검사(`Invoke-GatewayHandoverCheck.ps1`)는 Gateway B(25216)를 따로 띄워 이 경로를 검증하는데, 그 B가 배포 manifest에는 없다.
- **같은 주소에서 재기동하는 배포는 8초 조건에 걸린다.** `ForceClose(1012)`는 새 주소를 알려 주지 않는다(11장 11.4.8). 클라이언트가 같은 주소로 다시 붙으므로, 새 프로세스가 8초 안에 접속을 받기 시작해야 한다. 그런데 `Stop-Deployment.ps1` 다음에 `Start-Deployment.ps1`을 사람이 치는 절차에는 새 프로세스가 **기동 스크립트 전체(이 장의 실측 5초)** 이후에야 뜬다. 종료 스크립트가 끝나길 기다렸다가 기동하면 8초가 이미 지났다. 이 조합은 시험하지 않았고, 코드에서 도출한 한계다. 인계가 의미를 가지려면 새 Gateway가 **먼저** 떠서 같은 주소 뒤에 있어야 하고, 이것은 이 저장소의 배포 스크립트가 지원하는 모양이 아니다.
- **인계는 연결을 옮기지 않는다.** 클라이언트는 한 번 끊기고 다시 붙는다. 연결까지 매끄럽게 옮기려면 앞단(L4/L7)이 필요하다(런북 12절, [상용과의 차이](../../docs/production-gap.md) 1.3절).

그리고 순서가 의미를 가진다. Gateway를 **먼저** 내리는 이유는 Field가 저장하는 동안 새 입장이 들어오지 않게 하려는 것이다(런북 2.5절). 이 설명은 Gateway가 drain 중 새 접속을 막아야 성립한다. 그런데 Gateway에는 그 코드가 없다. 막는 것은 Gateway가 먼저 **죽는다**는 사실이고(접속자가 0명이면 drain이 0.003초에 끝난다, 위 3회차 로그), 접속자가 있으면 인계를 기다리는 8초 동안 Gateway가 새 로그인을 계속 받을 수 있다(코드에서 도출, 25장 W7). 앞단이 readiness 503을 보고 새 접속을 다른 Gateway로 보내 주리라는 기대 위에 서 있는 순서다.

### 33.4.5 PID 기록과 강제 종료

> **고친 뒤(O5).** 이 절은 책이 처음 읽은 스크립트(PID 정체를 확인하지 않던 때)의 서술이고, 절 끝에 고친 모양을 적었다. 아래 코드와 실험은 **고치기 전** 상태다.

종료 스크립트의 마지막 단계는 drain을 마친 프로세스를 정리하는 것이다. 배포용 스크립트는 이렇다(고치기 전).

```powershell
$stopped = 0
foreach ($record in $records) {
    $process = Get-Process -Id $record.ProcessId -ErrorAction SilentlyContinue
    # 정상 종료로 이미 사라졌으면 그것이 정상이다. 남아 있는 것만 멈춘다.
    if ($null -eq $process) { $stopped++; continue }
    Stop-Process -Id $record.ProcessId -ErrorAction SilentlyContinue
    if (-not $process.WaitForExit(10000)) { throw "PID $($record.ProcessId) did not stop within ten seconds." }
    $stopped++
}
```
*`tools/deploy/Stop-Deployment.ps1:90-98`(고치기 전)*

drain이 끝나 이미 사라진 프로세스는 건너뛰고(94행), 남은 것은 `Stop-Process`로 죽인 뒤 10초 기다린다. `-Force`를 주면 앞의 drain 단계 전체를 건너뛰고 이 단계만 돈다(런북 2.5절의 "장애 시에만"). 여기서 질문이 하나 생긴다. **PID 기록의 번호가 아직도 그 서버의 것인가.**

개발용 스크립트는 이 질문에 답하는 코드를 갖고 있다.

```powershell
    $processInfo = Get-CimInstance Win32_Process -Filter "ProcessId = $($record.ProcessId)" -ErrorAction SilentlyContinue
    if ($null -eq $process -or $null -eq $processInfo) { continue }

    $matchesImage = [string]::Equals($process.Path, $record.ImagePath, [StringComparison]::OrdinalIgnoreCase)
    $matchesAssembly = $record.AssemblyPath -and $processInfo.CommandLine.IndexOf([string]$record.AssemblyPath, [StringComparison]::OrdinalIgnoreCase) -ge 0
    if ($matchesImage -and $matchesAssembly) {
        Stop-Process -Id $record.ProcessId
        if (-not $process.WaitForExit(5000)) {
            throw "PID $($record.ProcessId) did not stop within five seconds."
        }
        $stoppedCount++
    }
    else {
        Write-Warning "Skipped $($record.Name) PID $($record.ProcessId): image match=$matchesImage, assembly match=$matchesAssembly."
    }
```
*`tools/local/Stop-Servers.ps1:129-143`*

`Stop-Servers.ps1`은 실행 파일 경로(`ImagePath`)와 명령행의 DLL 경로(`AssemblyPath`)가 **둘 다** 기록과 맞을 때만 종료하고, 아니면 "Skipped"를 경고로 남긴다. 사용 안내(`docs/usage.md`)도 이것을 자랑으로 적었다. 다른 `dotnet` 프로세스나 같은 포트를 쓰는 프로세스를 일괄 종료하지 않는다고. 그러나 **배포용은 그 확인이 없다.** PID 기록에 `ImagePath`와 `AssemblyPath` 필드조차 없다(`Start-Deployment.ps1:130-135`에서 `Name`, `ProcessId`, `ShutdownUrl`, `Service`만 남긴다).

**[직접 실행] PID 재사용 시뮬레이션.** 서버와 무관한 프로세스(`ping.exe -n 300`)를 띄우고 그 PID를 `gateway-world-1`의 PID로 적은 기록을 만든 뒤 `Stop-Deployment.ps1 -Force`를 실행했다.

```text
unrelated process pid=121328 name=PING alive=True
Stopped 1 deployed processes.
still running: False
```
*실행 출력(`pidreuse.ps1`). 기록의 PID가 옛 서버에서 이미 다른 프로세스에게 넘어간 상황을 흉내 낸 것이다.*

관련 없는 프로세스가 죽었다(고치기 전). 현실에서 PID는 재사용된다. 배포 기록을 몇 시간 이상 둔 뒤 종료하거나, 서버가 이미 죽었는데 기록이 남은 채로 `-Force`를 쓰면 같은 PID가 다른 프로그램에게 넘어가 있을 수 있다. `-Force` 없이도 `Stop-Deployment.ps1`의 종료 요청(`ShutdownUrl`)은 그 포트에 없으면 실패하지만, 마지막 `Stop-Process` 단계(90~98행)는 확인 없이 돈다. 고치는 방법은 개발용 스크립트가 이미 보여 주었다. PID 기록에 이미지 경로와 DLL 경로를 함께 남기고 일치할 때만 죽이는 것이다.

**고쳤다(O5).** `Start-Deployment.ps1`이 기록에 `ImagePath`·`AssemblyPath`를 남기고(158~165행), `Stop-Deployment.ps1`의 `Get-RecordedProcess`(38~50행)가 `Win32_Process`의 실행 파일 경로와 명령행에서 DLL 경로를 둘 다 대조한다. 맞지 않으면 `Skipped ... it is not the recorded server (image match=False, assembly match=False)` 경고를 내고 건드리지 않는다. 두 필드가 없는 옛 기록도 확인할 수 없으므로 건드리지 않는다. 이 확인은 drain 요청 단계(81행)와 강제 종료 단계(121행) 양쪽에 있고, `-StrictDrain`이면 건너뛴 것도 실패로 센다. **[직접 실행]** 위 실험과 같이 `ping.exe`의 PID를 `gateway-world-1`로 적은 기록에 `-Force`를 주자 `Skipped gateway-world-1 PID ...`, `Stopped 0 deployed processes.`, `ping still running: True`였다. 정상 기록(우리가 띄운 DLL)은 그대로 요청·종료되었다.

종료 키가 없는 경우도 같은 모양이다. 종료 키는 서비스마다 `MMORPG_SHUTDOWN_KEY_<서비스>`이고, 그 변수가 비어 있으면 그 서비스의 drain 요청을 **건너뛰고 경고만 남긴 채**(실패 목록에는 올린다) 위의 강제 종료로 넘어간다(`Stop-Deployment.ps1:64-70`). `-StrictDrain`을 주면 그 경고가 예외가 되지만 주지 않으면 조용히 접속자 저장 없이 죽인다. 여섯 변수를 모두 넣어야 전부 정상 종료된다. `docs/usage.md`가 이 동작을 적었다. 다른 PowerShell 창에서 내릴 때 환경변수를 먼저 넣어야 하는 이유다.

---
## 33.5 점검과 롤링: 알리고, 막고, 버전을 맞춘다

### 33.5.1 점검 공지와 접속 차단

점검은 서버를 내리기 **전**의 절차다. 런북 5.2절은 세 걸음으로 적었다. 10분 전 공지, 점검 켜기, 접속자가 빠진 뒤 정상 종료. 이 장은 첫 두 걸음이 코드에서 어떤 경로를 타는지, 그리고 그 경로가 어디서 샐 수 있는지를 따라간다.

```mermaid
flowchart TD
  A["운영자 도구<br/>POST /ops/notice"] --> B["LoginServer OpsController<br/>키와 행위자 확인"]
  M["POST /ops/maintenance"] --> B
  B --> C["OpsService<br/>상태 기록 + 감사 로그"]
  C --> D[("Redis<br/>ops:maintenance<br/>TTL 없음")]
  C --> E["Redis Pub/Sub<br/>mmorpg:ops"]
  E --> F["모든 Gateway의 OpsSubscriber"]
  F --> G["로그인을 마친 세션에<br/>ServerNotice 패킷"]
  D --> H["ServiceGate<br/>로그인과 입장에서 읽음"]
  H --> I["화이트리스트 밖 계정<br/>ServerMaintenance 32"]
```

공지와 점검은 서로 다른 길이다. 공지는 **Pub/Sub로 흘려 보낼 뿐**이고, 점검은 **Redis 키 하나에 상태를 두고 로그인과 입장이 읽는다.** 코드를 순서대로 본다. 먼저 점검을 켜는 서비스 메서드다.

```csharp
    public async Task<OpsResult> SetMaintenanceAsync(String actor, MaintenanceState state, String reason)
    {
        await _ops.SetMaintenanceAsync(state);
        // 점검을 켜면 그 사실을 접속자에게도 알린다. 알리지 않고 끊으면 장애와 구분되지 않는다.
        if (state.Enabled) await _ops.PublishAsync(new OpsCommand { Kind = OpsCommandKind.Notice, Message = MaintenanceNotice(state) });
        return await AuditAsync(actor, "maintenance", reason, $"enabled={state.Enabled} allowed={state.AllowedAccountIds.Count}", OpsResult.Ok);
    }
```
*`LoginServer/Application/Services/OpsService.cs:43-49`*

상태를 저장하고, 켜는 경우에 한해 **공지를 한 번 더 자동으로 보내고**, 감사 로그를 남긴다. 주석이 이유를 적었다. 알리지 않고 끊으면 장애와 구분되지 않는다. 이 공지는 `WorldId`가 0이라 모든 월드의 Gateway가 받는다. 점검 상태를 읽는 쪽은 로그인과 입장 두 곳이다.

```csharp
    /// <summary>계정을 알기 전에 부른다. 화이트리스트가 비어 있는 점검이면 여기서 바로 막힌다.</summary>
    public async Task<ErrorCode> CheckBeforeIdentityAsync()
    {
        var maintenance = await _ops.GetMaintenanceAsync();
        return maintenance.Enabled && maintenance.AllowedAccountIds.Count == 0 ? ErrorCode.ServerMaintenance : ErrorCode.None;
    }

    public async Task<ErrorCode> CheckAsync(Int64 accountId)
    {
        var maintenance = await _ops.GetMaintenanceAsync();
        if (!maintenance.Allows(accountId)) return ErrorCode.ServerMaintenance;

        var sanction = await _sanctions.FindAsync(accountId);
        return sanction is not null && sanction.IsActive(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            ? ErrorCode.AccountSanctioned : ErrorCode.None;
    }
```
*`LoginServer/Application/Services/ServiceGate.cs:26-41`*

- `CheckBeforeIdentityAsync`는 **계정을 알기 전에** 부른다. 화이트리스트가 **비어 있는** 점검이면 여기서 바로 `ServerMaintenance`로 막는다. 계정 DB를 읽기도 전에 끊으므로 점검 중 로그인 폭주가 DB로 가지 않는다.
- `CheckAsync`는 계정을 안 뒤에 부른다. 점검 중이면 화이트리스트에 든 계정만 통과하고, 정지(제재) 여부도 같이 본다. 로그인(`LoginService.cs:59`)과 필드 입장(`EnterFieldService.cs:43`)이 모두 이것을 부른다. 로그인만 막으면 점검 직전에 로그인해 둔 클라이언트가 그대로 들어오고, 입장만 막으면 정지된 계정이 캐릭터 목록까지 본다는 주석의 설명 그대로다.

상태를 어디서 어떻게 읽는지가 이 절차의 약한 곳이다.

```csharp
    public async Task<MaintenanceState> GetMaintenanceAsync()
    {
        lock (_cacheGate)
        {
            if (_cachedAtTimestamp != 0 && Stopwatch.GetElapsedTime(_cachedAtTimestamp) < CacheLifetime) return _cached;
        }

        MaintenanceState state;
        try
        {
            var value = await _connection.GetDatabase().StringGetAsync(MaintenanceKey);
            state = value.HasValue ? JsonSerializer.Deserialize<MaintenanceState>(value.ToString()) ?? new MaintenanceState() : new MaintenanceState();
        }
        catch (Exception e)
        {
            // Redis가 죽었을 때 점검 상태를 모른다. 여기서 "점검 중"으로 답하면 장애가 서비스 정지로 번진다.
            _logger.LogError(e, "Maintenance state lookup failed.");
            return new MaintenanceState();
        }

        Remember(state);
        return state;
    }
```
*`LoginServer/Infrastructure/Redis/OpsRedisStore.cs:47-69`*

두 가지를 읽는다. 하나, **1초 캐시**다(주석: 로그인 한 번에 두 번 읽으므로 매번 Redis를 부르지 않는다). 점검을 켠 뒤 다른 인스턴스는 최대 1초 늦게 본다. 둘, **Redis가 안 될 때의 정책이 "점검 아님"이다**(60~65행). 주석이 이유를 밝혔다. Redis가 죽었을 때 "점검 중"으로 답하면 장애가 서비스 정지로 번진다. 이것은 합리적인 선택이다. 그러나 이 키가 Redis에만 있고 Redis가 영속화 없이 재시작하면(9장 9.4.3절) **점검 상태가 사라진 채 서비스가 열린다.** 아래 실험이 그것을 보여 준다.

**[직접 실행] 점검을 켜고, Redis를 재시작해 본다.** 게시한 LoginServer 한 대(포트 6398)와 Redis(WSL, 영속화 없음)로 `/ops/*`를 호출했다. 계정 DB는 마이그레이션 직후 상태에 계정 하나를 넣은 복사본이다.

```text
GET  /ops/maintenance, 키 없음              HTTP 401
GET  /ops/maintenance, 키 있음 행위자 없음   HTTP 401
GET  /ops/maintenance                       HTTP 200 {"enabled":false,...}
POST /Login (점검 꺼짐)                     HTTP 200 {"result":7,...}      <- 없는 계정
POST /ops/maintenance enabled=true          HTTP 200 {"result":0}
POST /Login (점검 켜짐)                     HTTP 200 {"result":32,...}     <- ServerMaintenance
GET  /ops/maintenance                       HTTP 200 {"enabled":true,...}
--- Redis 재시작(shutdown nosave, 같은 포트) ---
GET  /ops/maintenance                       HTTP 200 {"enabled":false,"message":"","allowedAccountIds":[]}
POST /Login                                 HTTP 200 {"result":7,...}      <- 점검이 풀렸다
```
*실행 출력(`ops.ps1`). 로그인 응답의 `result` 7은 `LoginFailUserNotExist`(없는 계정으로 시험했다)이고 32는 `ServerMaintenance`(`LoginServer/Domain/ErrorCode.cs`)다.*

점검을 켠 상태에서 `/Login`이 32로 막히는 것은 확인했다. 그리고 Redis가 재시작하자 **같은 서버가 점검 상태를 잃고** 로그인이 다시 정상 경로(7)로 돌아갔다. 운영자가 켠 적 없이 서비스가 열린 것이다. 점검 중에 Redis가 재시작되는 일은 드물겠지만, 점검 때는 DB와 서버를 만지는 일이 겹치므로 확률이 평소보다 높다. 키에 TTL을 두지 않은 이유(점검이 저절로 풀리면 안 된다)는 맞지만, **TTL이 없다는 것이 영속이라는 뜻은 아니다.** 해법은 점검 상태를 DB(Account DB 옆의 작은 표)에도 두고 Redis를 캐시로 쓰는 것이다.

**고쳤다(O8).** Account DB에 `MaintenanceState` 표(한 줄, `Id = 1`, 상태 전체를 JSON으로)를 더하고(마이그레이션 `account/0004_maintenance_state`, 세 provider 모두) `LoginServer/Infrastructure/Ops/MaintenanceStateRepository.cs`가 읽고 쓴다. `OpsRedisStore`는 이제 (1) 켜고 끌 때 **DB를 먼저 쓰고** Redis를 쓰며, (2) 읽을 때 Redis에 키가 없으면(켠 적이 없거나 Redis가 재시작해 잃었다) DB에서 읽어 `SET NX`로 Redis 사본을 되살리고(`Maintenance state was restored from the database` 경고), (3) Redis 조회가 실패하면 DB에서 읽고, 둘 다 안 되면 "점검 아님"으로 둔다. 위 실험의 마지막 두 줄(Redis 재시작 뒤 `enabled:false`, 로그인이 다시 열림)은 이제 점검이 유지되는 것으로 바뀐다. **검증 한계:** Redis가 필요한 이 경로는 이번에 실행하지 못했다(사용자의 Redis가 없다). 마이그레이션은 SQLite로 적용해 확인했고 코드는 빌드만 했다. 남은 것: 점검 상태 키는 여전히 서명하지 않는다(보안 쪽 과제), 게임 Redis가 한 대인 점과 증설의 **실행**이 오케스트레이터 몫인 점(`Invoke-AutoScale.ps1`은 로컬 배치만 대신한다)은 저장소 범위 밖이라 그대로다.

점검에서 놓치기 쉬운 것이 하나 더 있다. **점검을 켜는 것은 이미 접속한 사람을 내보내지 않는다.** `ServiceGate`는 로그인과 필드 입장 때만 읽는다. 월드 안에서 플레이 중인 사용자는 점검이 켜진 줄도 모르고 계속 논다. 그들이 빠지는 길은 셋이다. 스스로 나가거나, 계정마다 `/ops/kick`을 하거나, 서버를 정상 종료(drain)해서 저장·반납하며 내보내는 것이다. 런북 5.2절의 "접속자가 빠진 뒤 정상 종료"의 "빠진 뒤"는 사실상 기다리거나 kick하는 일이고, 대개는 drain이 그 역할을 한다.

```mermaid
flowchart TD
  A["공지: 10분 전<br/>POST /ops/notice"] --> B["점검 켜기<br/>POST /ops/maintenance<br/>화이트리스트 = 운영 계정"]
  B --> C{"접속자가<br/>남아 있는가"}
  C -->|"예, 기다린다"| D["스스로 나가길 기다림<br/>새 로그인·입장은 막혀 있다"]
  C -->|"예, 급하다"| E["계정마다 /ops/kick<br/>또는 서버 drain"]
  C -->|"아니오"| F["배포·백업·복구 작업"]
  D --> F
  E --> F
  F --> G["점검 끄기<br/>enabled=false"]
```

공지의 전달은 **보장되지 않는다.** `OpsSubscriber`의 주석이 그렇게 적었다. 그 순간 Redis에 구독이 붙어 있지 않은 Gateway는 명령을 놓친다. 공지·강제 종료는 그래도 되는 일이고, 놓치면 안 되는 것(계정 정지)은 DB에 남아 다음 로그인에서 다시 판정된다. 이 길로 오는 명령의 **위조**는 서명이 막는다. `OpsRedisStore.PublishAsync`가 명령 본문에 HMAC-SHA256 서명(`Security:OpsBusKey`)을 붙여 방송하고(`OpsRedisStore.cs:87-92`), Gateway의 `OpsSubscriber`는 서명이 맞는 명령만 실행한다(34장). 다만 점검 상태를 담은 Redis 키(`MaintenanceKey`)는 서명 대상이 아니다. Redis에 쓸 수 있는 쪽은 그 키를 바꿀 수 있다. `receivers` 값(몇 개의 Gateway가 받았는가)이 감사 로그의 `Detail`에 들어가지만, **0이어도 결과는 `Ok`로 기록된다.** 33.8절의 실험이 그것을 보여 준다.

### 33.5.2 서버와 클라이언트 버전의 공존

롤링 배포는 "새 버전을 한 대씩 바꿔 끼우는" 배포다. 그동안 옛 버전과 새 버전이 **같이 돈다.** 이 저장소에서 버전이 맞아야 하는 곳이 네 군데 있다. 패킷 규약 자체는 [4장](../part2-network/ch04-packets.md)이 다루고, 여기서는 **운영 중 두 버전이 만났을 때 누가 누구를 막는가**만 본다.

| 어디서 | 무엇을 비교하나 | 맞지 않으면 | 근거 |
| --- | --- | --- | --- |
| 클라이언트 → Login(HTTP) | 클라이언트 빌드 버전 `ClientVersion` ≥ `MinimumClientVersion` | 계정을 확인하기도 전에 `ClientUpdateRequired`와 업데이트 주소로 거절 | `ClientAccessOptions.cs:33-40` |
| 클라이언트 → Gateway(TCP) | 패킷 헤더의 프로토콜 버전 == 서버 상수(현재 4) | `ProtocolVersionMismatch(1008)`와 `ForceClose`, 연결 종료 | `LoginHandler.cs:211-220` |
| Gateway → Field(내부 링크) | `GatewayHello.ProtocolVersion`(상수 1)과 `MapDataVersion` | 링크를 열지 않는다 | `FieldGameServer.cs:56-57` |
| 서버 → DB | 스키마 단계(확장/축소) | 축소는 `-AllowContract` 없이는 적용되지 않는다 | [30장 30.3.9절](ch30-db-layer-migration.md#3039-마이그레이션-스키마를-바꾸는-유일한-길) |

앞의 두 줄은 **클라이언트가 얼마나 낡았는가**를 서로 다른 잣대로 잰다. 프로토콜 버전은 "패킷 배치가 맞는가"이고, 빌드 버전은 "콘텐츠(맵·아이템 자료)가 맞는가"다. 패킷이 한 줄도 안 바뀌어도 자료가 바뀌면 옛 클라이언트는 틀린 화면으로 논다(`ClientBuild.cs`의 주석). 코드를 확인한다.

```csharp
    /// <summary>클라이언트가 보낸 버전이 기준을 넘는가. 기준이 없으면 늘 통과다.</summary>
    public bool AcceptsClientVersion(string clientVersion)
    {
        if (string.IsNullOrWhiteSpace(MinimumClientVersion)) return true;
        if (!Version.TryParse(MinimumClientVersion, out var minimum)) return true;
        // 버전을 못 읽으면 거절한다. 보내지 않는 클라이언트는 검사를 켜기 전의 빌드이므로 업데이트 대상이 맞다.
        return Version.TryParse(clientVersion, out var actual) && actual >= minimum;
    }
```
*`LoginServer/Application/ClientAccessOptions.cs:33-40`*

최소 버전보다 **낮거나 읽을 수 없는** 버전은 거절한다. 보내지 않는 클라이언트는 검사를 켜기 전의 빌드이므로 업데이트 대상이 맞다는 주석이다. 이 검사는 **HTTP 로그인 단계에서 한 번** 일어나고, 최소 버전은 publish 때 `appsettings.json`에 들어간 값이다(33.3.3절 표: manifest가 주입하지 않는다).

```csharp
    private bool AcceptProtocolVersion(string sessionId, NetworkPacket packet)
    {
        if (PacketHeader.ReadVersion(packet.Data) == PacketHeader.ProtocolVersion) return true;
        _logger.LogWarning("프로토콜 버전 불일치 Session={SessionId} Client={ClientVersion} Server={ServerVersion}",
            sessionId, PacketHeader.ReadVersion(packet.Data), PacketHeader.ProtocolVersion);
        Reply(sessionId, GatewayErrorCode.ProtocolVersionMismatch);
        Notify(sessionId, GatewayErrorCode.ProtocolVersionMismatch);
        _connections.Close(sessionId);
        return false;
    }
```
*`GatewayServer/Handlers/LoginHandler.cs:211-220`*

프로토콜 버전은 **정확히 같아야** 한다. 범위가 아니다. `docs/network-protocol.md`는 이것을 한계로 적었다. "같으면 통과, 다르면 거절뿐이라 하위 호환 범위를 표현할 수 없다." 서버 간 링크도 같은 모양이다.

```csharp
                var hello = PacketHeader.ReadId(session.Receive.Frame.Span) != (ushort)InternalFieldPacketId.GatewayHello
                    ? null : MemoryPackSerializer.Deserialize<GatewayHello>(session.Receive.Frame.Span);
                if (hello is null || hello.ProtocolVersion != 1 || hello.WorldId != _options.WorldId || hello.MapDataVersion != MapCatalog.MapDataVersion
                    || !_acceptedKeys.Matches("gateway", hello.InternalKey) || !Guid.TryParseExact(hello.GatewayInstanceId, "N", out _)) return;
```
*`FieldServer/Networking/FieldGameServer.cs:54-57`*

`GatewayHello`의 프로토콜 버전은 양쪽 코드에 **상수 1**로 박혀 있고(`FieldGameConnectionManager.cs:149`), 맵 자료 버전(`MapDataVersion`)은 맵 파일에서 계산된다. 둘 중 하나가 다르면 Field는 링크를 **조용히 닫는다**(`return`, 로그 없음). 그러면 Gateway의 `field-links` readiness가 실패한다(33.3.5절 표).

이 네 줄로 롤링 중의 여러 상황을 코드에서 도출하면 다음과 같다. **이 표는 실행한 것이 아니라 읽어서 도출한 것이다.**

| 롤링 중의 상황 | 결과 |
| --- | --- |
| 새 Login(최소 버전 상향), 옛 클라이언트 | 로그인에서 업데이트 안내로 거절. 사용자는 이미 접속 중이면 영향 없다(검사는 로그인 때 한 번) |
| 새 Gateway(프로토콜 5), 옛 Gateway(4)가 같은 월드에 **같이** 떠 있다 | 클라이언트는 월드마다 주소 하나(`world.csv`의 `GatewayIp`·`GatewayPort`, Master의 `World` 표)로 붙는다. 그 주소 앞에서 트래픽을 나누는 계층(이 저장소에는 없다)이 있다면 같은 사용자가 어떤 때는 되고 어떤 때는 1008로 거절된다 |
| 새 Field(맵 자료 버전 다름), 옛 Gateway | Field가 링크를 닫는다. 그 Field를 가리키는 Gateway는 ready를 잃는다 |
| 새 DBWorker(확장 마이그레이션 이후), 옛 Field | 확장은 옛 앱이 그대로 돈다(30장). 축소는 옛 앱이 모두 내려간 뒤에만 |
| 서버만 새것, 패킷에 필드 추가(끝 번호) | MemoryPack 일반 객체는 더 많은 멤버를 가진 바이트를 옛 수신자가 읽지 못한다. 프로토콜 버전을 올리고 서버·클라이언트를 **함께** 배포한다(`docs/network-protocol.md`) |

두 번째 줄이 핵심이다. **프로토콜 버전을 올리는 배포는 이 저장소에서 롤링으로 할 수 없다.** 서버와 클라이언트가 함께 바뀌어야 하고, 버전이 다른 Gateway가 섞이는 구간이 생기면 사용자 경험이 불안정하다. 이 저장소가 학습용으로 택한 단순화다. 상용은 보통 (1) 프로토콜을 **하위 호환**으로 설계해 몇 개 버전을 동시에 받거나(예: 서버가 N과 N-1을 모두 지원), (2) 월드를 새 버전 Gateway 군으로 나눠 버전 단위로 트래픽을 옮기는 블루/그린을 쓴다(33.12절). 이 저장소의 롤링 배포가 안전한 범위는 **프로토콜 버전을 올리지 않는 변경**(서버 내부 로직·마이그레이션 확장)뿐이다.

런북은 롤링 배포를 따로 다루지 않는다. 이 장이 확인한 사실은 이렇다. `Start-Deployment.ps1`은 모든 프로세스를 한꺼번에 새 산출물로 띄우는 스크립트이고, 한 대씩 바꾸는 절차는 코드에도 문서에도 없다. 위 표는 사람이 `deployment.json`을 쪼개 한 대씩 바꾼다면 부딪힐 일들이다.

---
## 33.6 코드 따라가기 3: 백업과 복구

### 33.6.1 무엇을 백업하는가

백업은 "무엇을 지키겠다"는 선언이다. 이 저장소의 자료는 네 곳에 흩어져 있고([3장](../part1-start/ch03-architecture.md)의 데이터 소유 지도), 백업 도구가 건드리는 곳은 그중 하나다.

| 자료 | 어디에 | 백업 대상인가 | 복구 방법 |
| --- | --- | --- | --- |
| 계정·캐릭터·인벤토리·영수증·writer lease | MySQL/PostgreSQL/SQLite의 account, game(월드마다), log | **예**(`Backup-Database.ps1`의 기본 목록 5벌) | `Restore-Database.ps1` |
| 기획 자료(Master 표) | master DB | **예**. 다만 원본은 `data/*.csv`이고 CSV를 다시 import하면 같은 값이 된다([23장](../part5-content/ch23-data-pipeline.md)) | 복구 또는 재import |
| 로그인 세션·티켓·계정 lease·점검 상태·파티·접속 대기열 | Redis | **아니오**. 영속화 설정도 없다([9장 9.4.4절](../part3-entry/ch09-redis-ticket.md#944-한-대뿐인-redis의-한계)) | 없음. 다시 로그인한다 |
| 접속자 상태(위치·HP·진행 중인 전투) | Field 메모리 | 아니오. 5초마다 DB에 저장한 것이 전부다 | DB에서 재구성 |
| 서버 설정·비밀 | 배포 머신 환경변수, `deployment.json` | 저장소의 몫(이 저장소는 값을 두지 않는다) | — |

**(O6으로 더한 것)** `Backup-Database.ps1`은 이제 파일마다 **SHA-256**을 `manifest.json`에 남기고, 선택으로 `-Encrypt`(AES-256-CBC + HMAC-SHA256, 키는 환경변수 `MMORPG_BACKUP_KEY`, 구현은 `tools/DatabaseBackup/BackupCrypto.cs`), `-OffsiteDirectory`(다른 디스크·공유로 복사하고 해시를 다시 검증), `-KeepLast N`(오래된 백업 정리)을 제공한다. 주기 실행은 `Register-BackupTask.ps1`이 작업 스케줄러에 등록한다. 아래 서술에서 "암호화·보관 정책·원격 복사·해시가 없다"는 처음 읽었을 때의 상태다. **백업 종류는 여전히 전체 하나다.** 증분과 로그 보관은 엔진별 아카이빙 인프라가 필요해 하지 않았다.

**백업 종류는 전체 하나다.** 증분 백업도, 로그(WAL·binlog) 보관도 `Backup-Database.ps1`에는 없다. PostgreSQL에 한해 시점 복구(PITR)를 별도 훈련 스크립트(`Invoke-PitrDrill.ps1`)가 보여 주지만 그것은 "이렇게 하면 된다"는 시연이고, 운영 백업에 연결되어 있지 않다. MySQL의 PITR은 훈련하지 않았다(런북 4.3절). 기본 목록 5벌(`account`, `master`, `game-world-1`, `game-world-2`, `log`)은 인자 `-Databases`의 기본값이다.

백업의 엔진별 방법은 [30장 30.3.12절](ch30-db-layer-migration.md#백업과-복구-개요만)이 표로 적었다. SQLite는 `VACUUM INTO`, MySQL은 `mysqldump --single-transaction --source-data=2`, PostgreSQL은 `pg_dump --format=custom`이다. 이 장은 그중 **스크립트가 실제로 어떻게 조립하는가**를 본다. SQLite만 따로 만든 작은 도구가 있는 이유(Windows PowerShell 5.1이 .NET 10 드라이버를 못 읽는다)도 30장에 있다.

```csharp
    if (arguments.ContainsKey("backup"))
    {
        var target = Required(arguments, "target");
        // VACUUM INTO 는 서비스를 멈추지 않고 일관된 사본을 만든다. 파일을 그냥 복사하면
        // WAL 에만 있는 최근 트랜잭션이 빠지거나 반쯤 쓰인 페이지를 담게 된다.
        if (File.Exists(target)) File.Delete(target);
        using var connection = Open(source, readOnly: true);
        using var command = connection.CreateCommand();
        command.CommandText = "VACUUM INTO $target;";
        command.Parameters.AddWithValue("$target", Path.GetFullPath(target));
        command.ExecuteNonQuery();
        Console.WriteLine(new FileInfo(target).Length);
        return 0;
    }

    if (arguments.ContainsKey("count"))
    {
        // 표 이름은 인자로 들어오므로 파라미터로 묶을 수 없다. 식별자 문자만 허용해 SQL 주입을 막는다.
        var table = Required(arguments, "table");
        if (!table.All(character => char.IsLetterOrDigit(character) || character == '_'))
            throw new InvalidOperationException("--table must be a plain identifier.");
        using var connection = Open(source, readOnly: true);
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM \"{table}\";";
        Console.WriteLine(Convert.ToInt64(command.ExecuteScalar()));
        return 0;
    }
```
*`tools/DatabaseBackup/Program.cs:17-43`*

- **백업은 읽기 전용 연결에서 `VACUUM INTO`를 한 번 부른다(23~27행).** 서비스를 멈추지 않고 일관된 사본을 만든다. 파일을 그냥 복사하면 WAL에만 있는 최근 트랜잭션이 빠지거나 반쯤 쓰인 페이지를 담는다. 대상 파일이 이미 있으면 **지우고** 다시 만든다(22행). 같은 경로로 두 번 부르면 앞의 백업이 사라진다는 뜻이다.
- **`--count`는 훈련의 판정 도구다(32~43행).** 표 이름은 파라미터로 묶을 수 없으므로 식별자 문자(영문·숫자·밑줄)만 허용해 SQL 주입을 막는다. 복구 훈련이 이것으로 행 수를 센다.

도구를 부르는 스크립트의 핵심 부분이다.

```powershell
$files = @()

foreach ($database in $Databases) {
    $itemStart = Get-Date
    switch ($Provider) {
        "Sqlite" {
            if ([string]::IsNullOrWhiteSpace($DataDirectory)) { throw "-DataDirectory is required for Sqlite." }
            $source = Join-Path (Resolve-Path $DataDirectory).Path "$database.db"
            if (-not (Test-Path -LiteralPath $source)) { throw "Database file is missing: $source" }
            $output = Join-Path $target "$database.db"
            # VACUUM INTO 는 서비스를 멈추지 않고 일관된 사본을 만든다. 파일을 그냥 복사하면
            # WAL 에만 있는 최근 트랜잭션이 빠지거나 반쯤 쓰인 페이지를 담게 된다.
            # Windows PowerShell 5.1 은 .NET 10 드라이버를 못 읽으므로 그 호출만 tools/DatabaseBackup 이 맡는다.
            dotnet $sqliteTool --backup --source $source --target $output | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "SQLite backup failed: $database" }
        }
```
*`tools/ops/Backup-Database.ps1:48-63`*

데이터베이스마다 **차례로** 하나씩 뜬다. 다섯 벌이 한 시점의 사본이 아니라는 뜻이다. 그 간격을 `manifest.json`이 적는다.

```powershell
    $files += [pscustomobject]@{
        Database = $database
        File = Split-Path $output -Leaf
        Bytes = (Get-Item -LiteralPath $output).Length
        Seconds = [math]::Round(((Get-Date) - $itemStart).TotalSeconds, 2)
    }
    Write-Host "backed up $database -> $(Split-Path $output -Leaf) ($([math]::Round((Get-Item -LiteralPath $output).Length / 1KB, 1)) KB)"
}

$manifest = [pscustomobject]@{
    CreatedAtUtc = $startedAt.ToUniversalTime().ToString("o")
    Provider = $Provider
    Databases = $files
    TotalSeconds = [math]::Round(((Get-Date) - $startedAt).TotalSeconds, 2)
}
$manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $target "manifest.json") -Encoding utf8
```
*`tools/ops/Backup-Database.ps1:86-101`*

`manifest.json`에는 제공자, 파일 이름, 바이트, 파일마다의 소요 초가 남는다. 복구가 이 매니페스트를 읽는다. 백업과 복구가 같은 형식을 공유해야 "어떤 백업인지"를 사람이 기억하지 않아도 된다는 런북의 설명이다. 매니페스트에는 **없는 것**이 많다. 파일의 해시가 없어 복구 전에 백업 파일이 온전한지 확인할 수단이 없고, 백업이 담은 스키마 단계(어느 마이그레이션까지 적용된 백업인가)도 없다(스키마 단계는 DB 안의 `SchemaMigration` 저널이 함께 백업되므로 복구한 뒤에 알 수 있다).

**[직접 실행] 실측.** 마이그레이션과 자료 import를 마친 5벌(총 약 0.5MB)로 돌렸다.

```text
backed up account -> account.db (24 KB)
backed up master -> master.db (92 KB)
backed up game-world-1 -> game-world-1.db (172 KB)
backed up game-world-2 -> game-world-2.db (140 KB)
backed up log -> log.db (44 KB)
Backup complete: ...\backups\20261022-171752-A (1.02s)
```
*실행 출력(`backup-A-out.txt`). 매니페스트의 파일별 `Seconds`는 0.17~0.20이었다.*

파일마다 0.2초 안팎이므로 첫 파일과 마지막 파일의 시점 차이는 **약 0.8초**다. 백업 도중에도 서버가 돌면(`VACUUM INTO`가 서비스를 멈추지 않는다는 장점의 이면) account의 한 줄과 game의 한 줄이 서로 다른 시점에서 떠질 수 있다. 계정과 캐릭터 사이에는 외래 키가 없고(DB가 나뉘어 있어서다, [30장 30.2절](ch30-db-layer-migration.md)) 월드마다 game DB도 따로이므로 **여러 DB에 걸친 일관성은 백업이 보증하지 않는다.** 이 사실은 33.6.4절의 복구 후 일관성으로 이어진다.

그 밖에 이 스크립트에서 확인한 것을 적는다.

- **SQLite 도구는 개발 빌드를 가리킨다.** `Backup-Database.ps1`은 `tools\DatabaseBackup\bin\Debug\net10.0\DatabaseBackup.dll`을 찾고(37~40행) 없으면 "dotnet build"를 안내한다. `Publish-Servers.ps1`의 도구 목록에는 DatabaseBackup이 없다. 배포 머신에서 SQLite를 백업하려면 개발 빌드를 따로 만들어야 한다. SQLite가 로컬 개발용이고 상용은 MySQL·PostgreSQL이라는 전제에서는 문제가 아니지만, 이 전제는 어디에도 적혀 있지 않다.
- **보관 위치 기본값이 `.local-data/backups`다(34행).** 서버 데이터 폴더와 같은 머신, 같은 디스크다. 디스크가 사라지면 백업도 사라진다. 원격 복사·보관 기간·삭제 정책은 코드에 없다.
- **암호화가 없다.** 백업 파일은 평문이다. 계정 이메일과 비밀번호 해시, 캐릭터와 인벤토리가 그 안에 있다. 보관 매체의 접근 통제가 암호화를 대신하는 구조이고, 이 저장소는 그 통제를 정의하지 않았다.
- **MySQL 덤프는 비밀번호를 받지 않는다.** `mysqldump`에 `--user`만 주고(70~72행) 비밀번호는 클라이언트 설정에 맡긴다. 명령행에 비밀번호를 넣지 않으려는 선택으로 읽히지만, 그 설정을 만드는 일은 사람의 몫이다.

### 33.6.2 복구: 서비스를 멈춘 뒤에만

복구 스크립트는 매니페스트를 읽고 제공자별로 되돌린다.

```powershell
    switch ($provider) {
        "Sqlite" {
            if ([string]::IsNullOrWhiteSpace($DataDirectory)) { throw "-DataDirectory is required for Sqlite." }
            $destination = Join-Path (Resolve-Path $DataDirectory).Path "$($entry.Database).db"
            # WAL·SHM 이 남아 있으면 복구한 본체보다 그쪽이 최신으로 보인다. 함께 지운다.
            foreach ($suffix in @("-wal", "-shm")) {
                $side = "$destination$suffix"
                if (Test-Path -LiteralPath $side) { Remove-Item -LiteralPath $side -Force }
            }
            Copy-Item -LiteralPath $source -Destination $destination -Force
        }
```
*`tools/ops/Restore-Database.ps1:44-54`*

SQLite는 `-wal`과 `-shm`을 **함께 지우고** 백업 파일을 복사한다. 남겨 두면 "되돌린 본체보다 그쪽이 최신으로 보인다"는 주석 그대로다. 복구하는 쪽은 아무 확인도 하지 않았다(처음 읽었을 때). 돌고 있는 서버가 있는지, 대상 파일이 열려 있는지, 복구하려는 것이 현재 상태보다 **옛것**인지를 묻지 않고 덮어썼다. **고쳤다(O6).** `Restore-Database.ps1`은 이제 (1) 개발·배포 PID 기록에 살아 있는 프로세스가 있으면 거부하고(`-IgnoreRunningServices`로만 우회), (2) manifest의 SHA-256과 대조해 변조·손상된 백업이면 DB를 건드리기 전에 거부하고, (3) 암호화된 백업이면 임시 폴더에 풀며(HMAC 불일치 시 거부), (4) **복구 직전 현재 상태를 `pre-restore-<시각>`에 보관한다**(SQLite는 `-wal`·`-shm` 포함 파일 복사, MySQL·PostgreSQL은 덤프). 아래 서술 중 "복구 직전의 현재 상태를 한 번 더 떠 두지 않는다"는 처음 읽었을 때의 상태다. MySQL은 `DROP DATABASE IF EXISTS`로 DB를 통째로 지우고 덤프를 다시 올리며, PostgreSQL도 `dropdb`와 `createdb`를 거친다(58~72행). 어느 쪽도 복구 직전의 **현재 상태를 한 번 더 떠 두지 않는다.** 복구가 잘못된 백업으로 이루어졌다면 되돌릴 방법이 없다. 서비스를 멈춰야 한다는 규칙은 런북 4.2절의 문장이고, 훈련 스크립트(`Invoke-RecoveryDrill.ps1`)만 서버 PID 기록이 있으면 시작을 거부하는 코드로 강제한다. 복구 스크립트 자체는 그렇지 않다.

### 33.6.3 복구 훈련: 숫자가 무엇을 뜻하는가

훈련하지 않은 복구 절차는 절차가 아니다. `Invoke-RecoveryDrill.ps1`은 실제로 DB를 망가뜨리고 되돌려 본다.

```powershell
# 훈련의 판정 기준. 복구 뒤 이 값들이 백업 시점과 같아야 한다.
$probes = @(
    @{ Database = "account";      Table = "Account" }
    @{ Database = "master";       Table = "Item" }
    @{ Database = "game-world-1"; Table = "Character" }
)
```
*`tools/ops/Invoke-RecoveryDrill.ps1:37-42`*

```powershell
Write-Host "=== 2. 손상 (실제로 망가뜨린다) ==="
$damaged = Join-Path (Resolve-Path $DataDirectory).Path "game-world-1.db"
foreach ($suffix in @("", "-wal", "-shm")) {
    $side = "$damaged$suffix"
    if (Test-Path -LiteralPath $side) { Remove-Item -LiteralPath $side -Force }
}
# 파일 자리에 쓰레기를 남긴다. "파일이 없다"보다 "열리지 않는다"가 실제 사고에 가깝다.
[System.IO.File]::WriteAllBytes($damaged, [byte[]](1..64))
Write-Host "game-world-1.db 를 손상시켰다."

$readable = $true
try { Get-RowCount -Database "game-world-1" -Table "Character" | Out-Null }
catch { $readable = $false }
if ($readable) { throw "손상이 반영되지 않았다. 훈련을 신뢰할 수 없다." }
Write-Host "확인: 손상된 DB는 더 이상 읽히지 않는다."
```
*`tools/ops/Invoke-RecoveryDrill.ps1:55-69`*

> **고친 뒤(O6).** 훈련 스크립트도 고쳤다. 아래는 처음 읽은 훈련의 서술이고, 이 절 끝에 고친 판정을 적었다.

흐름은 백업 → 행 수 기록 → 손상 → 복구 → 행 수 비교 → 서비스 재개 안내다. 판정은 **세 표의 행 수**뿐이다. 손상 방식은 파일 자리에 64바이트 쓰레기를 쓰는 것이다. "파일이 없다"보다 "열리지 않는다"가 실제 사고에 가깝다는 주석의 판단이다.

런북 4.4절과 코드는 **손상 방식이 다르게 적혀 있다.** 런북은 "`Account`·`Item`·`Character` 표의 행을 지운다"고 쓰고 코드는 `game-world-1.db` 파일 전체를 덮어쓴다. 훈련이 계정 DB와 마스터 DB를 손상시키지 않으므로, 판정에서 `account.Account`와 `master.Item`은 **손상된 적 없는 파일의 행 수**를 다시 센 것이다. 의미 있는 판정은 `game-world-1.Character` 하나다. 더 약한 곳도 있다. 이 장의 실험 환경에서는 계정 표가 비어 있어(`Account=0`) 그 판정은 아무것도 검증하지 못한다.

**고쳤다(O6).** `Invoke-RecoveryDrill.ps1`은 이제 (1) 훈련 대상 **DB 전부**의 파일을 손상시키고(손상시키지 않은 파일의 값을 다시 세는 일이 없다), (2) 행 수 대신 `DatabaseBackup --fingerprint`가 만든 **표별 행 수와 행 내용 SHA-256**으로 모든 표를 대조하며(`PRAGMA integrity_check` 포함), (3) 복구가 막아야 하는 것도 시험한다 — 백업 폴더를 복사해 한 바이트를 바꾼 뒤 복구를 시도해 **거부되는지, 그리고 DB가 그대로인지** 확인하고, 복구 뒤 `pre-restore-*` 보관본이 DB 수만큼 있는지 본다. `-Encrypt`로 암호화한 백업으로도 훈련한다. **[직접 실행]** 개발 DB 5벌의 복사본(표 52개, 행 없는 표 9개)에서 평문·암호화 두 번 모두 통과했다(백업 약 2초·복구 약 0.3초, 평문). 계정 표가 비어 있어도 판정이 다른 표들의 내용 지문에 의지하고, 행 없는 표 수는 "내용 판정에 기여하지 않는다"고 따로 알린다.

**[직접 실행, 고치기 전] 재실행 결과를 런북과 견준다.** 훈련을 이 장의 복사본(`-DataDirectory`·`-BackupRoot`를 임시 폴더로 지정)에서 실행했다.

```text
=== 1. 백업 ===
Backup complete: ...\backups\20261022-171810-drill (0.96s)
백업 시점 행 수: game-world-1.Character=12, account.Account=0, master.Item=194
=== 2. 손상 (실제로 망가뜨린다) ===
game-world-1.db 를 손상시켰다.
SQLite Error 26: 'file is not a database'.
확인: 손상된 DB는 더 이상 읽히지 않는다.
=== 3. 복구 ===
Restore complete from ...\20261022-171810-drill (0.05s)
=== 4. 검증 ===
account.Account = 0 (일치)
master.Item = 194 (일치)
game-world-1.Character = 12 (일치)
=== 훈련 결과 ===
백업 : 1.07s
복구 : 0.13s
합계 : 1.2s (서비스 재개 제외)
```
*실행 출력(`drill-out.txt`, 한글 부분은 콘솔 코드 페이지 때문에 깨져 보여 원문을 옮겨 적었다).*

| 항목 | 런북 4.4절의 기록 | 이 장의 재실행 | 조건 |
| --- | --- | --- | --- |
| 백업(5벌) | 1.13초 | 1.02~1.07초 | 런북: "Windows 11 / SQLite 5벌, 총 1.4MB". 이 장: 같은 5벌, 합계 약 0.5MB |
| 복구 | 0.16초 | 0.13초(훈련 스크립트), 0.08초(복구 스크립트 단독) | 같음 |
| 행 수 검증 | 3개 표 일치 | 3개 표 일치(계정은 0행) | — |

숫자는 **같은 자릿수**로 재현되었다. 같은 개발 머신 계열이라 놀랍지 않다. 이 숫자가 가리키는 것이 무엇이고 아닌지를 정리한다.

**RTO는 이 숫자가 아니다.** RTO는 사고를 알아차린 때부터 서비스가 돌아올 때까지다. 훈련이 잰 것은 그중 **백업과 복구 두 걸음**이다. 실제 RTO에 들어가는 요소를 이 장의 실측과 함께 늘어놓으면 이렇다.

| 요소 | 이 장의 실측 | 비고 |
| --- | --- | --- |
| 사고를 알아차림, 판단 | 측정 불가 | 사람. 대개 가장 길다 |
| 서버 정지 | 순서대로 기다리며 6.5초, 스크립트로 15~19초 | 서버가 이미 죽었다면 0 |
| 복구 | 0.13초 | 0.5MB 규모 |
| 서버 기동·ready | 5.0초(서버 4개) | 33.3.4절 |
| 종단 확인 | 훈련이 하지 않음(런북: "기동은 사람이 확인하고 시작하는 것이 맞다") | 사람 |

측정 가능한 부분만 더해도 정지 + 복구 + 기동이 약 12초(순서대로 정지할 때)다. 이 규모에서 RTO는 복구가 아니라 **사람의 판단과 서버를 내리고 올리는 시간**이 지배한다는 런북의 말이 맞다. 상용 규모(수십 GB)에서는 복구가 지배적이 되고, 그때는 이 표의 숫자가 아니라 **덤프 크기 대비 복구 속도**를 다시 재야 한다.

**RPO는 백업 주기에 달려 있다.** 훈련이 보여 주지 않는 것이 이것이다. 이 저장소에는 백업을 주기적으로 도는 장치(스케줄러, 서비스)가 없다. 백업은 **사람이 `Backup-Database.ps1`을 칠 때 한 번** 만들어진다. 따라서 RPO는 "마지막으로 사람이 백업한 때부터 사고까지"이고 상한이 없다. 상용이라면 RPO 목표를 정하고(예: 5분) 그에 맞춰 로그 보관(PITR)과 주기 백업을 설계한다.

두 번째 훈련인 PITR은 PostgreSQL 무설치판으로 기준 백업을 뜨고 WAL을 보관한 뒤 목표 시각까지만 재생한다.

| 항목 | 런북 4.3절 | 이 장의 재실행 |
| --- | --- | --- |
| 기준 백업 | 13.72초 | 14.9초 |
| 시점 복구(복원 + WAL 재생 + 승격) | 8.66초 | 11.88초 |
| 보관한 WAL 조각 | 3개 | 3개 |
| 결과 | 목표 이전 500행, 이후 0행 | before 500행, after 0행: "목표 시각에서 정확히 멈췄다" |

*실행: PostgreSQL 18.6 무설치판. 훈련 스크립트(`tools/ops/Invoke-PitrDrill.ps1`)의 복사본에서 작업 폴더만 임시 폴더로 바꿔 돌렸다(저장소의 `.local-data`를 건드리지 않으려고).*

복구가 3초 정도 더 걸린 것은 같은 규모의 다른 실행이라고 읽는다(조건 차이를 확인하지 않았다). 세 가지를 덧붙인다. 하나, 스크립트의 기본 포트(55451, 55452)는 이 머신의 Windows 제외 포트 범위(55446~55545, `netsh int ipv4 show excludedportrange protocol=tcp`)에 들어 있어 처음에는 `could not bind IPv4 address "127.0.0.1": Permission denied`로 기동하지 못했다. `-PrimaryPort`, `-RestorePort`를 다른 값으로 주어 통과했다. 포트가 하드코딩된 스크립트의 흔한 함정이다. 둘, 복구 중 `지정된 파일을 찾을 수 없습니다.`가 5줄 나왔다. 복구가 마지막 WAL 다음 조각을 찾는 정상 메시지로 보이지만 확인하지 않았다. 셋, 런북이 말한 **Windows에서 `copy`를 `archive_command`로 쓰면 조용히 아무것도 안 남기는 함정**이 있어 이 스크립트는 WAL 수집을 스스로 한다. 상용에서는 pgBackRest·WAL-G 같은 도구가 이 자리를 맡는다.

백업·복구 전체를 하나의 타임라인으로 그리면 아래와 같다. 훈련의 골드·소유 세대 값은 이 장이 직접 바꾼 값이다. 33.6.4절에서 설명한다.

![백업과 복구 타임라인: 백업, 백업 뒤의 쓰기, 사고, 복구, 기동과 RPO·RTO 구간, 그리고 DB·Redis·메모리가 복구 뒤 어떻게 되는지](../images/ch33-backup-timeline.svg)

### 33.6.4 복구한 뒤에 맞는 것과 맞지 않는 것

복구는 파일을 되돌리는 것이지 **세계를 되돌리는 것이 아니다.** 되돌아가는 것, 그대로인 것, 새로 어긋나는 것을 구분한다. 아래는 이 장이 복사본에서 직접 확인한 것과 코드에서 도출한 것을 구분해 적는다.

**[직접 실행] 복구가 캐릭터와 lease에 한 일.** 백업 A를 뜬 뒤 복사본 DB에서 캐릭터 1번의 골드를 1000 올리고 `OwnerEpoch`를 1에서 5로, `StateVersion`을 3에서 7로 바꿨다(백업 이후 일어난 일을 흉내 낸 값이다). 그런 다음 백업 A로 복구했다.

```text
before restore from A [(Gold 1000, OwnerEpoch 5, StateVersion 7, OwnerId 'field:ceeb55aa...', LeaseExpiresAtUnixMs 1792656773352)]
after  restore from A [(Gold 0,    OwnerEpoch 1, StateVersion 3, OwnerId 'field:ceeb55aa...', LeaseExpiresAtUnixMs 1792656773352)]
OperationReceipt 39행, SchemaMigration 마지막 0010_operation_receipt_retention
```
*실행 출력(복사본 `game-world-1.db`의 `Character`·`CharacterRuntime`).*

골드와 상태 버전과 세대가 **모두 백업 시점으로** 돌아갔다. 이것이 RPO의 모습이다. 백업 이후의 골드 1000은 어디에도 남지 않는다.

| 항목 | 위치 | 복구 뒤 | 이유 |
| --- | --- | --- | --- |
| 캐릭터 상태(골드·레벨·위치) | game DB | **백업 시점** (실측: 골드 1000 → 0) | 같은 파일 |
| writer lease(`OwnerId`·`OwnerEpoch`·`LeaseExpiresAtUnixMs`) | game DB `CharacterRuntime` | 백업 시점 값. **세대가 거꾸로 간다** (실측: 5 → 1, 상태 버전 7 → 3) | 같은 파일. `acquire`는 `OwnerEpoch+1`, `save`는 `OwnerEpoch=@epoch`를 요구한다(`DBWorkerServer/CharacterRepository.cs:167,193`) |
| 영수증(`OperationReceipt`) | game DB | 같은 시점으로 함께 돌아온다. 복구된 상태와 영수증은 서로 맞는다 | 같은 파일 ([28장](../part6-concurrency/ch28-transaction-idempotency.md)) |
| 계정(이메일·비밀번호 해시·정지) | account DB | 백업 시점. 백업 이후 가입한 계정은 사라지고 비밀번호 변경·제재 변경은 되돌아간다 | 코드에서 도출 |
| 게임 로그·운영 감사 로그 | log DB | **백업 시점.** 백업 이후의 감사 기록과 게임 이벤트가 사라진다 | 코드에서 도출 |
| 기획 자료 | master DB | 백업 시점. `DataPipeline --import`를 다시 돌리면 CSV 값으로 덮인다 | [23장](../part5-content/ch23-data-pipeline.md) |
| 로그인 세션·티켓·계정 lease·점검 상태 | Redis | **그대로**(Redis가 살아 있었다면) 또는 없음 | DB 복구와 무관 |
| 접속자 상태 | Field·Gateway 메모리 | 서버를 다시 띄우면 DB에서 재구성한다 | 메모리는 사고와 함께 사라졌다 |

표에서 세 가지가 이 절의 핵심이다.

**첫째, 세대(epoch)가 거꾸로 간다.** 27장의 펜싱 토큰은 단조 증가가 전제다. 복구는 이 전제를 파일 단위로 깬다. 모든 서버가 정지해 있으면 문제가 없다. 옛 서버 프로세스가 하나라도 살아서 세대 5를 들고 있다면, 복구된 DB에서 새 주인이 세대 2, 3, 4, 5를 차례로 받는 사이에 **옛 프로세스의 세대 5와 새 주인의 세대 5가 같아지는 순간**이 올 수 있다(코드에서 도출, 시험하지 않았다). 이것이 "복구는 서비스를 멈춘 뒤에만"의 기술적 이유다. 복구 직전에 서버가 정말 모두 내려갔는지 확인하는 코드는 훈련 스크립트의 PID 기록 확인뿐이다.

**둘째, 감사 로그와 게임 로그가 같이 되돌아간다.** 사고를 조사하는 데 가장 필요한 자료(그 사이에 누가 무엇을 했는가)가 복구로 **사라진다.** 복구하기 전에 사고가 난 상태의 `log.db`를 **따로 보관**해야 한다. 복구 스크립트는 이것을 하지 않는다(33.6.2절). 상용은 로그를 DB와 다른 곳(로그 저장소)에 쌓는다.

**셋째, DB 다섯 벌이 한 시점이 아니다.** 33.6.1절의 0.8초 간격과, PITR이 한 DB만 목표 시각으로 되돌리는 성질 때문에 account·game·log는 서로 어긋날 수 있다. 계정은 있는데 그 계정의 캐릭터가 없거나(백업 간격 안에 캐릭터를 만든 경우), 캐릭터는 있는데 계정이 없는 경우가 이론상 가능하다. 이 저장소는 그 정합성을 검사하는 도구가 없다.

복구 뒤 Redis와 서버가 맞는지도 짚는다. 서버를 다시 올리면 접속자는 모두 사라져 있고, Redis의 `online-account` lease가 남아 있으면 20초(TTL) 동안 같은 계정이 입장하지 못한다(코드에서 도출, [9장 9.3.5절](../part3-entry/ch09-redis-ticket.md#935-계정-lease-갱신하고-소유자일-때만-반납한다)). 점검 상태는 Redis에 있으므로 복구 작업 중 켜 둔 점검은 그대로 남아 있다. 복구가 끝난 뒤 **점검을 끄는 것을 잊으면** 서비스가 열리지 않는다.

이를 모아 권장 순서를 적는다. **이것은 이 장의 제안이며 저장소가 제공하는 절차가 아니다.** 코드로 있는 것은 3번뿐이다.

1. 점검을 켜고 서버를 정상 종료한다(33.4절, 순서대로 기다리며).
2. 사고가 난 DB 파일, 특히 `log.db`를 **현재 상태 그대로** 따로 복사한다.
3. `Restore-Database.ps1`로 복구한다.
4. `Invoke-Migrations.ps1 -Status`로 단계를 확인한다. 백업이 옛 스키마이면 올린다([30장](ch30-db-layer-migration.md)).
5. 서버를 띄우고(`Start-Deployment.ps1`) ready를 확인한다.
6. 로그인해서 입장해 보는 종단 확인을 한다.
7. 점검을 끈다.

### 33.6.5 Redis가 멈추거나 재시작하면

Redis는 백업 대상이 아니고 영속화도 설정하지 않았으므로 **재시작이 곧 휘발이다.** 키마다 결과가 다른 표는 [9장 9.4.3절](../part3-entry/ch09-redis-ticket.md#943-redis가-재시작했을-때)에 있다(로그인 세션·티켓·계정 lease·인스턴스 자리는 사라지고, 접속 색인과 서비스 등록은 몇 초 안에 스스로 복구되고, 파티는 복구되지 않는다). 이 장이 운영 관점에서 더한 것은 두 가지다.

- **점검 상태가 사라지던 문제(고침).** 33.5.1절의 실험이다. 처음에는 키가 `ops:maintenance` 하나뿐이고 Redis에만 있었다. 지금은 원본이 Account DB에 있고 Redis는 사본이라 재시작해도 다음 조회가 되살린다.
- **재시작은 모든 접속자의 튕김이다.** 접속 중인 모든 세션의 다음 갱신이 실패하기 때문이다. 배포 절차에서 Redis를 재시작해야 한다면 서버를 먼저 정상 종료해야 한다. 서버를 띄운 채 Redis만 재시작하면 drain 없이 전체 접속자가 끊기고, 캐릭터의 마지막 저장은 DB writer lease 만료(15~20초)가 정리한다([11장 11.6절](../part3-entry/ch11-session-lifecycle.md#116-정상-종료와-강제-종료-무엇이-다른가)).

Redis가 5초 넘게 멈추면 Field·DBWorker·NPCServer가 **스스로 내려가는** 결함은 25장이 재현했다([25장 25.4.2절](../part6-concurrency/ch25-async-task-cancel.md#2542-redis가-5초-멈추면-서버가-내려간다)). 복구 절차에 Redis 재기동이 들어갈 때는 그 사실을 미리 알아야 한다.

---

## 33.7 내부 키 회전

서버끼리 부르는 요청은 `X-Internal-Caller`(역할)와 `X-Internal-Key`(비밀)를 함께 보낸다. 받는 쪽은 **역할마다 꾸러미**를 갖고, 꾸러미에는 키가 여럿 들어갈 수 있다. 이 구조가 무중단 회전의 전부다.

```csharp
    public static InternalKeySet Parse(string? value)
        => new([.. (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]);

    public int Count => _keys.Length;

    /// <summary>부를 때 내미는 키. 회전 중이면 새 키다.</summary>
    public string Current => _keys.Length > 0 ? _keys[0] : string.Empty;

    /// <summary>
    /// 이 꾸러미의 어느 키와도 맞는가. 하나씩 상수 시간으로 비교한다 —
    /// 먼저 맞는 것이 나와도 끝내지 않아야 "몇 번째에서 맞았는가"가 시간으로 새지 않는다.
    /// </summary>
    public bool Matches(string? presented)
    {
        var matched = false;
        foreach (var key in _keys) matched |= InternalSecurity.KeyMatches(presented, key);
        return matched;
    }
```
*`SharedProtocol/InternalKeyRing.cs:21-38`*

값은 쉼표로 이은 문자열이다. `"새키,옛키"`처럼 앞의 것이 지금 쓰는 키고 나머지는 겹침 기간의 옛 키다. `Matches`는 **모든 키를 끝까지** 상수 시간으로 비교한다. 먼저 맞는 것이 나와도 멈추지 않는 이유는 주석대로 "몇 번째에서 맞았는가"가 시간으로 새지 않게 하려는 것이다. 이 꾸러미를 호출자 역할별로 모은 것이 `InternalKeyRing`이다.

```csharp
    /// <summary>이 역할이 내민 키가 맞는가. 모르는 역할이거나 키가 다르면 false 다.</summary>
    public bool Matches(string? callerRole, string? presentedKey)
        => !string.IsNullOrWhiteSpace(callerRole)
        && _byCaller.TryGetValue(callerRole, out var keys)
        && keys.Matches(presentedKey);
```
*`SharedProtocol/InternalKeyRing.cs:74-78`*

모르는 역할이거나 키가 다르면 `false`다. 받아들일 키가 하나도 없는 서버는 **기동을 멈춘다**(`RequireCallers`, 이 장의 33.3.4절 실험이 그 모습이다). 회전 절차는 이 구조 위에서 세 걸음이다.

![내부 키 무중단 회전 세 걸음: 받는 쪽에 새 키를 더하고, 부르는 쪽을 새 키로 옮기고, 받는 쪽에서 옛 키를 뺀다](../images/ch33-key-rotation.svg)

**[직접 실행] 받는 쪽 꾸러미를 세 단계로 바꾸며 두 키를 모두 내밀었다.** 게시한 DBWorker 한 대를 단계마다 다시 띄우고, 호출자 역할 `ops`의 꾸러미(`DBWorker__InternalKeys__ops`)에 같은 규칙을 적용해 `/internal/characters/defaults`를 불렀다. 옛 키와 새 키를 각각 내밀었다.

| 단계 | 받는 쪽 값 | 옛 키로 호출 | 새 키로 호출 |
| --- | --- | --- | --- |
| 0 (회전 전) | `옛키` | 200 | **401** |
| 1 (더한다) | `새키,옛키` | 200 | 200 |
| 3 (뺀다) | `새키` | **401** | 200 |

*실행 출력(`rotate-out.txt`). 단계 2는 부르는 쪽을 바꾸는 단계라 받는 쪽 값이 단계 1과 같으므로 따로 시험하지 않았다. 호출자 역할 `ops`로 시험한 것은 이 장의 도구가 이미 가진 키였기 때문이고, 쌍마다 같은 `InternalKeyRing` 코드를 쓴다.*

단계 1에서 **두 키가 모두 통과하는 구간**이 겹침 기간이고, 그 사이에 부르는 쪽 프로세스를 한 대씩 새 키로 옮길 수 있다. 단계 3이 지나면 옛 키는 거절된다. 한 대씩 재시작하는 동안에도 어느 쪽 프로세스든 자기 키가 통과하므로 서비스가 끊기지 않는다.

회전에서 사람이 하는 일과 도구가 하는 일을 구분한다.

- **2와 3 사이를 서두르지 않는다.** 런북 6절의 문장이다. 옛 키로 부르는 프로세스가 하나라도 남은 채 3으로 가면 그 프로세스가 끊긴다. 확인 방법은 받는 쪽 로그에서 **401이 사라졌는지 보는 것**이다. 도구가 대신 확인해 주지 않는다. 서버의 요청 로그(`HTTP POST ... responded 401`)가 근거다([32장](ch32-observability.md)).
- **한 대씩 재시작하는 절차는 스크립트가 없다.** `Start-Deployment.ps1`은 전체를 한 번에 띄우는 스크립트이고, 개별 프로세스를 바꿔 끼우는 명령은 없다. 환경변수를 바꾸고 해당 프로세스만 내렸다가 올리는 것은 사람이 `deployment.json`을 보며 한다.
- **운영 API 키도 같은 방식이다.** `Ops:ApiKey`(공용)와 `Ops:ActorKeys:{이름}`(사람별)이 `OpsKeys`에서 `InternalKeySet.Parse`로 읽혀 쉼표로 여러 키를 둘 수 있다(`LoginServer/Application/OpsKeys.cs`). Redis 값 서명 키도 같은 쉼표 꾸러미다(런북 6절). 새 키를 먼저 더하고, 도구를 모두 옮긴 뒤 옛 키를 뺀다.
- **로컬 개발은 회전을 흉내 내지 않는다.** `Get-InternalKeyEnvironment.ps1`이 기본 키 하나에서 쌍마다 다른 키와 Redis 값 서명 키를 HMAC으로 유도한다. 유도된 키 하나가 새도 기본 키를 되돌릴 수 없으므로 쌍 분리의 목적은 지켜지지만, 기본 키가 새면 모두 샌다. 상용은 쌍마다 독립적인 비밀을 저장소(Vault·KMS·Secrets Manager)에서 읽는다([보안](ch34-security-cheat.md) 4.5절). 이 연동은 이 저장소에 없다.

**종료용 운영 키는 서비스마다 다르다.** 책이 처음 읽은 `deployment.json`에서는 `${MMORPG_INTERNAL_KEY}` 하나가 서버 여섯의 `*__InternalKeys__ops`에 모두 들어 있어서, 이 한 키로 어느 서버든 `/internal/shutdown`을 부를 수 있었다. 서버끼리 쓰는 키로는 서로를 내릴 수 없게 한 설계(`ServiceDrain.cs:96-99`)는 지켜졌지만, **운영 키가 새면 전체 정지**였다. 저장소는 이를 고쳐 종료 키를 `MMORPG_SHUTDOWN_KEY_LOGIN|CHARACTER_INFO|DB_WORKER|FIELD|GATEWAY|NPC` 여섯으로 나누고 각 서비스에는 자기 몫만 넣었다. 이제 키 하나가 새도 그 서비스 하나의 종료만 열린다. 다만 `Stop-Deployment.ps1`을 돌리는 운영 머신은 여섯을 모두 가져야 하므로 그 머신은 여전히 가장 센 자리다. 로컬 개발 스크립트는 개발 편의상 종료 키 하나를 그대로 쓴다.

**Redis에 올라가는 값의 서명 키는 이 겹침 회전을 쓰지 못한다.** `MessageSigner`는 키를 하나만 받는다(`SharedProtocol/MessageSigner.cs`). 티켓(`MMORPG_KEY_TICKET_SIGNING`), 운영 명령(`MMORPG_KEY_OPS_BUS`), 채팅·파티 방송(`MMORPG_KEY_GATEWAY_BUS`)의 키를 바꾸려면 서명하는 쪽과 확인하는 쪽이 같은 순간에 바뀌어야 하고, 그 사이 Redis에 남은 옛 서명 값은 거절된다. 무중단 회전이 아니다(34장 남은 한계).

---

## 33.8 운영 API와 GM 도구

점검·공지·강제 종료·제재·이동·아이템 지급·계정 이관은 모두 LoginServer의 `/ops/*`다. 웹 관리자 화면은 만들지 않았다. 내부 HTTP API와 감사 로그까지가 경계다.

| 메서드 경로 | 하는 일 | 멱등 | 감사 로그 |
| --- | --- | --- | --- |
| `GET /ops/maintenance` | 점검 상태 조회 | — | 안 남는다 |
| `POST /ops/maintenance` | 점검 켜기·끄기, 화이트리스트 | 같은 값 덮어쓰기 | 남는다 |
| `POST /ops/notice` | 월드 전체 공지(최대 200자) | 아니오 | 남는다(`receivers` 포함) |
| `POST /ops/kick` | 계정 강제 접속 종료 | 사실상 | 남는다 |
| `POST /ops/ban`, `/ops/unban` | 계정 정지(기간 지정, 0이면 무기한)·해제 | 덮어쓰기 | 남는다 |
| `POST /ops/teleport` | 같은 맵 안에서 캐릭터 이동 | — | 남는다 |
| `POST /ops/item` | 아이템 지급 | `requestId`로 멱등 | 남는다 |
| `POST /ops/item/restore` | 잃은 아이템 복구(게임 로그의 "잃음" 줄이 근거) | 줄 번호로 멱등 | 남는다 |
| `POST /ops/character/transfer` | 캐릭터를 다른 계정으로 이관(접속 중이면 거절) | `requestId` | 남는다 |
| `GET /ops/character`, `/ops/account` | 캐릭터·계정 제재 조회 | — | 캐릭터 조회만 남는다 |
| `GET /ops/scaling`, `/ops/anomaly` | 증설 판단, 치팅 검토 목록 | — | 안 남는다 |
| `POST /ops/anomaly/review` | 검토 결과(`dismiss`/`sanction`) | — | 남는다 |

컨트롤러의 라우트 개수는 **15개**다(`OpsController.cs`의 `[HttpGet]`·`[HttpPost]` 15개). 런북 11절은 "현재 경로 14개 중 당시 10종"이라고 썼는데, 5.1절 표의 줄 수(14줄, ban/unban이 한 줄)를 센 것으로 보인다.

### 33.8.1 인증과 행위자

```csharp
    private bool TryAuthorize(out String actor)
    {
        actor = String.Empty;
        if (!Request.Headers.TryGetValue(KeyHeader, out var key)) return false;
        var identity = _keys.Authenticate(key.ToString());
        if (identity is null) return false;
        if (identity.Length > 0) { actor = identity; return true; }

        var claimed = ClaimedActor();
        if (String.IsNullOrWhiteSpace(claimed) || claimed.Length > OpsKeys.MaxActorLength) return false;
        actor = claimed;
        return true;
    }
```
*`LoginServer/Api/Controllers/OpsController.cs:240-252`*

**키(`X-Ops-Key`)가 있어야 하고, 공용 키면 행위자(`X-Ops-Actor`)도 있어야 한다.** 키는 `InternalKeySet`이라 쉼표로 여러 개를 둘 수 있고 상수 시간으로 비교한다. 공용 키로 부르면 행위자가 비어 있거나 64자를 넘을 때 거절한다. 사람별 키(`Ops:ActorKeys:{이름}`)로 부르면 행위자가 키 주인으로 고정된다. 행위자를 요구하는 이유는 감사 로그의 첫 칸이 "누가"이기 때문이다. 키만으로 호출할 수 있게 두면 감사 로그가 전부 같은 이름으로 남아 쓸모가 없어진다는 주석이다.

그러나 (고치기 전, 그리고 공용 키에서는 지금도) **행위자는 스스로 신고하는 값이다.** 키가 하나(공유 비밀)이고 행위자 문자열은 헤더에 적은 대로 받아들여진다. 키를 아는 누구든 다른 사람의 이름으로 호출할 수 있다. 아래 실험은 고치기 전 동작을 확인한 것이고, 사람별 키가 이를 키에 묶는다(34장 34.9.1).

### 33.8.2 감사 로그는 무엇을 보증하는가

```csharp
    private async Task<OpsResult> AuditAsync(String actor, String action, String reason, String detail, OpsResult result,
        Int64 accountId = 0, Int64 characterId = 0)
    {
        var written = await _audit.WriteAsync(new OpsAuditEntry
        {
            OccurredAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Actor = actor,
            Action = action,
            TargetAccountId = accountId,
            TargetCharacterId = characterId,
            Reason = reason,
            Detail = detail,
            Result = result.ToString(),
        });
        if (!written)
        {
            // 명령은 이미 나갔다. 감사 줄만 없는 상태이므로 운영자가 알아야 한다 - 성공 응답으로 덮지 않는다.
            _logger.LogError("[Ops] Audit write failed. Actor={Actor} Action={Action} Result={Result}", actor, action, result);
            if (result == OpsResult.Ok) result = OpsResult.AuditFailed;
        }
        _logger.LogInformation("[Ops] Actor={Actor} Action={Action} Account={AccountId} Character={CharacterId} Result={Result} Detail={Detail}",
            actor, action, accountId, characterId, result, detail);
        return result;
    }
```
*`LoginServer/Application/Services/OpsService.cs:261-284`*

모든 서비스 메서드가 끝에서 `AuditAsync`를 부른다. Log DB의 `OpsAuditLog` 표에 행위자·행위·대상 계정·대상 캐릭터·사유·상세·결과를 남기고 같은 내용을 서버 로그에도 적는다. 쓰는 쪽을 본다.

```csharp
        catch (Exception e)
        {
            // 감사 기록에 실패해도 운영 명령 자체는 이미 나갔다. 서버 로그에라도 반드시 남긴다.
            _logger.LogError(e, "[OpsAuditRepository.Write] Actor: {Actor} Action: {Action} Target: {AccountId}/{CharacterId}",
                entry.Actor, entry.Action, entry.TargetAccountId, entry.TargetCharacterId);
            return false;
        }
```
*`LoginServer/Infrastructure/Ops/OpsAuditRepository.cs:52-58`*

**감사 기록 쓰기가 실패해도 예외를 삼킨다.** 주석이 이유를 밝혔다. 운영 명령은 이미 나갔으므로 서버 로그에라도 남긴다는 것이다. 그러면 "행위는 일어났는데 감사 로그에는 없는" 경우가 가능하다. 기록은 **행위가 끝난 뒤에** 쓰이기 때문에, 행위와 기록 사이에 프로세스가 죽어도 같은 결과다. 감사 로그를 쓰는 DB가 Log DB(게임 DB와 다른 곳)인 이유(게임 트랜잭션과 함께 롤백되면 안 된다)는 맞지만, 쓰기를 행위의 일부로 묶지는 않았다.

**[직접 실행] 감사 로그에 무엇이 남는가.** 위의 점검 실험(33.5.1절)에서 호출한 요청들의 `OpsAuditLog`를 읽었다.

```text
('hb.choi',      'maintenance', 0,  'drill', 'enabled=True allowed=0', 'Ok')
('hb.choi',      'kick',        77, 'test',  'receivers=0',            'Ok')
('someone.else', 'ban',         77, 'spoof', 'minutes=5',              'Ok')
```
*실행 출력(Log DB). `/ops/*` 호출은 10개였고 감사 행은 3개다.*

| 호출 | HTTP | 감사 행 |
| --- | --- | --- |
| 키 없이 `GET /ops/maintenance` | 401 | 없다 |
| 키는 있고 행위자 없음 | 401 | 없다 |
| 정상 `GET /ops/maintenance`, `GET /ops/account` | 200 | 없다 |
| `POST /ops/maintenance` (켜기) | 200 | `maintenance` |
| `POST /ops/kick` `accountId=0` (잘못된 요청) | 200 `{"result":1}` | **없다** |
| `POST /ops/kick` `accountId=77` | 200 `{"result":0}` | `kick`, 상세 `receivers=0`, 결과 `Ok` |
| `POST /ops/ban` 행위자 `someone.else` | 200 | `ban`, 행위자가 `someone.else`로 기록됨 |

읽을 것이 여섯이다.

1. **(고치기 전) "모든 호출은 성공이든 실패든 한 줄을 남긴다"(런북 5.1절)는 서술과 달랐다. 지금은 인증 실패(`auth-denied`)·검증 거절·조회도 줄이 된다(34장 34.9.1).** 401(인증 실패)은 컨트롤러가 `Unauthorized()`로 돌려보내고 서비스를 지나지 않으니 남지 않는다. 입력 검증 실패(`InvalidRequest`)도 `AuditAsync` 앞에서 반환되어 남지 않는다(`OpsService.cs:60`, `RestoreItemAsync`는 일부만 남긴다, `:137-138` vs `:143`). 조회(`GET`)는 캐릭터 조회만 남는다.
2. **남지 않는 곳에 가장 중요한 실패가 있다.** 인증 실패의 반복은 무차별 대입의 흔적인데 어디에도 남지 않는다(요청 로그에는 상태 코드가 남는다. [32장](ch32-observability.md)).
3. **`receivers=0`인 kick이 `Ok`로 기록되었다.** 이 시점에는 Gateway가 하나도 떠 있지 않았다. 명령은 아무에게도 닿지 않았다. 응답의 `result`는 0(성공)이고 감사의 결과도 `Ok`다. `receivers`가 상세에만 들어 있어서 감사 로그를 읽는 사람이 "닿지 않았다"를 알아차려야 한다. 런북이 "`receivers`가 0이면 이상 신호"라고 적은 이유다.
4. **행위자는 사칭된다.** 같은 키로 `X-Ops-Actor: someone.else`를 보냈고 감사 로그와 계정 제재 표의 `IssuedBy`에 그 이름이 그대로 남았다. 이 이름이 진짜인지 확인할 방법이 서버에는 없다. 운영 도구가 행위자를 **인증된 신원**(사내 SSO 토큰)에서 가져오고 서버가 그것을 검증해야 감사가 의미를 가진다.
5. **존재하지 않는 계정을 정지하려 하면 500이다.** 첫 실행에서 계정 DB에 계정이 없는 상태로 `POST /ops/ban`을 불렀더니 `SQLite Error 19: 'FOREIGN KEY constraint failed'`가 처리되지 않은 예외로 올라와 HTTP 500이 되었다. 정지 기록을 쓰다가 던졌으므로 그 뒤의 `AuditAsync`에 닿지 못해 감사 행도 남지 않았을 것이다(이 첫 실행의 감사 표는 열어 보지 않았고 코드에서 도출했다). 계정을 만든 뒤 같은 호출은 200이 되었다. 운영 API가 존재하지 않는 계정을 `NotFound`로 돌려주는 검사를 하지 않는다.
6. **`ban`은 정지 기록과 접속 끊기(`kick` 방송)를 함께 한다.** 정지는 다음 로그인만 막으므로 이미 접속 중이면 끊어야 제재가 지금부터 효력을 갖는다는 주석이 코드(`OpsService.cs:90-91`)에 있다. kick은 위에서 보았듯 전달이 보장되지 않는다. 그러나 **정지 자체는 DB에 남아** 다음 로그인(과 필드 입장)에서 다시 판정되므로 방송을 놓쳐도 제재가 사라지지는 않는다.

### 33.8.3 사용 사례: 멱등한 지급과 근거 있는 복구

GM이 아이템을 지급하는 일은 **반드시 재시도된다.** 응답이 늦으면 운영 도구가 다시 누른다. 그때 아이템이 두 개 들어가면 사고다.

```csharp
    public async Task<OpsResult> GrantItemAsync(String actor, GmItemGrantRequest request, String reason)
    {
        if (request.WorldId <= 0 || request.CharacterId <= 0 || request.ItemCode <= 0 || request.Quantity is < 1 or > 100
            || !Guid.TryParseExact(request.RequestId, "N", out _))
            return await RejectedAsync(actor, "item-grant", 0, request.CharacterId);
        var response = await _gm.GrantItemAsync(request);
        var result = Map(response.Result);
        // 접속 중이면 Field가 들고 있는 인벤토리 사본을 다시 읽게 한다. 그러지 않으면 재접속 전까지 보이지 않는다.
        if (result == OpsResult.Ok)
            await _ops.PublishAsync(new OpsCommand { Kind = OpsCommandKind.Refresh, WorldId = request.WorldId, CharacterId = request.CharacterId });
        return await AuditAsync(actor, "item-grant", reason,
            $"world={request.WorldId} item={request.ItemCode} quantity={request.Quantity} requestId={request.RequestId}",
            result, 0, request.CharacterId);
    }
```
*`LoginServer/Application/Services/OpsService.cs:112-125`*

`requestId`는 GUID "N" 형식이어야 하고 수량은 1~100이다. 지급은 DBWorker의 GM 경로를 타며 같은 `requestId`는 영수증([28장](../part6-concurrency/ch28-transaction-idempotency.md))이 한 번만 처리한다. 성공하면 `Refresh` 명령을 방송한다. Field가 인벤토리 사본을 들고 있으므로 이것이 없으면 재접속 전까지 지급된 아이템이 보이지 않기 때문이다(런북 5.3절은 "실제로 그렇게 동작해서 고쳤다"고 적었다).

잃은 아이템을 되돌려 주는 `item/restore`는 운영자가 부르는 대로 지급하지 않는다. **게임 로그의 "잃음" 한 줄이 근거여야** 한다.

```csharp
    public async Task<OpsResult> RestoreItemAsync(String actor, OpsItemRestore request, String reason)
    {
        if (request.WorldId <= 0 || request.CharacterId <= 0 || request.EventId <= 0)
            return await RejectedAsync(actor, "item-restore", 0, request.CharacterId);

        var lost = await _gameEvents.FindAsync(request.EventId);
        if (lost is null || lost.EventType != GameEventType.ItemLoss
            || lost.CharacterId != request.CharacterId || lost.WorldId != request.WorldId)
            return await AuditAsync(actor, "item-restore", reason, $"event={request.EventId} — no matching loss record",
                OpsResult.NotFound, 0, request.CharacterId);

        var itemCode = (Int32)lost.IntA;
        var quantity = (Int32)lost.IntB;
        if (itemCode <= 0 || quantity is < 1 or > 100)
            return await AuditAsync(actor, "item-restore", reason, $"event={request.EventId} item={itemCode} quantity={quantity} — out of range",
                OpsResult.InvalidRequest, 0, request.CharacterId);
```
*`LoginServer/Application/Services/OpsService.cs:135-150`*

로그의 줄(`EventId`)이 존재하고, 종류가 `ItemLoss`이며, 같은 월드·같은 캐릭터의 것이어야 지급한다. 아니면 `NotFound`로 거절하고 그 사실을 **감사 로그에 남긴다**(143~144행). 근거가 없는 지급이 시간이 지나 아이템 복사 통로가 되는 것을 막는 장치다. 멱등 키도 근거에서 나온다.

```csharp
    private static String RestoreRequestId(Int32 worldId, Int64 eventId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"restore:{worldId}:{eventId}"));
        return new Guid(hash.AsSpan(0, 16)).ToString("N");
    }
```
*`LoginServer/Application/Services/OpsService.cs:166-170`*

복구의 `requestId`는 (월드, 줄 번호)를 SHA-256으로 해시해 만든 GUID다. **같은 손실 줄은 몇 번을 눌러도 한 번만 복구된다.** 운영자가 키를 만들 필요가 없고 만들 수도 없다. 이 장에서 가장 잘 만든 운영 코드로 꼽는다.

그 밖의 사용 사례는 런북에 있다. 치팅 검토(5.4절)에서 탐지는 **관찰**이고 판단은 사람이 한다. 목록의 `Occurrences`와 `LastSeenAtUnixMs`가 "한 번 튄 신호"와 "사흘 이어진 신호"를 가른다. 계정 이관은 접속 중이면 거절된다(`Busy`, 판정은 DBWorker가 writer lease로 한다). 접속 중에 주인을 바꾸면 Field가 들고 있는 사본과 DB가 갈라져 나갈 때 옛 계정으로 저장되기 때문이다. 먼저 `/ops/kick`으로 내보낸 뒤 다시 시도한다.

운영 명령이 나가는 경로를 한 번에 그리면 이렇다.

```mermaid
sequenceDiagram
  autonumber
  participant T as 운영 도구
  participant L as LoginServer /ops
  participant R as Redis
  participant G as Gateway 여럿
  participant A as Log DB
  T->>L: POST /ops/kick<br/>X-Ops-Key, X-Ops-Actor
  L->>L: 키·행위자 확인 (401이면 여기서 끝)
  L->>R: PUBLISH mmorpg:ops (Kick)
  R-->>L: receivers = 닿은 구독자 수
  R-->>G: 명령 전달 (보장 없음)
  G->>G: 대상 세션을 가진 Gateway만 실행
  L->>A: INSERT OpsAuditLog (실패하면 삼킴)
  L-->>T: 200 {result}
```

---

## 33.9 라이브 장애 대응 흐름

운영의 마지막 질문은 "지금 무슨 일이 일어나고 있는가"다. 런북 9절이 확인 순서를 적었다. 그 순서에 이 장이 확인한 것을 얹으면 다음과 같다. 신호의 정의와 읽는 법은 [32장](ch32-observability.md)이 다룬다.

```mermaid
flowchart TD
  A["증상이 보고된다"] --> B{"/health/live<br/>응답하는가"}
  B -->|"아니오"| C["프로세스 죽음 또는 drain 중<br/>로그 마지막 줄부터"]
  B -->|"예"| D{"/health/ready<br/>200인가"}
  D -->|"아니오"| E["의존 대상이 끊김<br/>또는 종료가 시작됨"]
  D -->|"예"| F["/metrics<br/>틱 지연·큐 길이·드롭"]
  F --> G["로그의 TraceId로<br/>Gateway에서 DBWorker까지"]
  C --> H["다음 단계: 33.4 종료와 33.6 복구"]
  E --> H
  G --> H
```

| 증상 | 먼저 볼 곳 | 이 장이 더한 것 |
| --- | --- | --- |
| 진행이 되돌아간다 | DBWorker 로그, Field의 `Failed=` | 접속자가 있는 종료가 `Failed>0`을 남겼는지 확인한다(33.4.3절). 스크립트는 이것을 보고하지 않는다 |
| 점검 중인데 로그인이 된다 | `GET /ops/maintenance` | Redis 재시작으로 점검 상태가 사라졌을 수 있다(33.5.1절). 점검은 1초 캐시이므로 켠 직후 1초는 통과할 수 있다 |
| 배포했는데 ready인데 몬스터가 없다 | Field 로그의 `Combat catalog loaded` | import가 빠졌을 수 있다(33.3.5절) |
| 로그가 `no such table`로 쌓인다 | DBWorker 로그 | 마이그레이션이 빠졌다. ready는 그것을 보지 않는다(33.3.5절) |
| 종료 직후 같은 캐릭터 입장이 거절된다 | Field의 writer lease | 반납되지 않은 lease가 만료(20초)될 때까지 기다린다(33.4.3절) |
| 로그인만 실패 | LoginServer 로그, Redis | Redis가 세션·점검 상태를 모두 쥐고 있다(런북 9.2절) |
| 아이템이 두 번 들어갔다 | `OperationReceipt` | 멱등 키가 빠진 경로다. 그 경로를 고칠 때까지 해당 운영 명령을 중단한다 |
| 로그가 비어 있다 | `GameLogClient.Dropped` | 적재가 밀리는 중. "로그를 지키자고 게임을 멈추지 않는다"는 정책이라 버린다 |

런북 9.3절은 Redis를 "이 시스템의 단일 실패 지점"이라 부르고 개발 환경에서 되살릴 때는 영속화를 끄고 띄우라고 안내한다(`redis-server --save "" --appendonly no`). 이 장의 실험이 쓴 Redis가 그 설정이다.

---
## 33.10 실패했을 때 일어나는 일

앞 절들에서 실험으로 만난 실패를 한곳에 모은다. 표의 마지막 칸은 **누가 그것을 알아차리는가**다. 운영에서 실패보다 무서운 것은 알아차리지 못하는 실패다.

| 사건 | 일어나는 일 | 누가 알아차리나 | 근거 |
| --- | --- | --- | --- |
| 필수 환경변수(`${VAR}`)가 비어 있다 | 첫 프로세스를 띄우기 전에 스크립트가 멈춘다 | 스크립트가 던진다(운영자) | 33.3.4절 |
| 내부 키 꾸러미가 비어 있다 | 서버가 기동 중 `RequireCallers`로 스스로 종료한다 | 스크립트가 "exited during startup"을 던진다. 종료 코드는 빈칸이다 | 33.3.4절 실험 |
| DB 파일이 없다 | DBWorker가 ready가 되지 않는다. 시한 뒤 스크립트가 이미 띄운 프로세스를 모두 강제 종료한다 | 스크립트 | 33.3.4절 실험 |
| DB 파일은 있는데 표가 없다 | **모든 서버가 ready.** 로그에 `no such table`이 쌓인다 | 로그를 읽는 사람만 | 33.3.5절 실험 |
| import를 빼먹었다 | ready. Field는 `NpcTypes=0`을 정보 로그로 찍는다 | 플레이해 본 사람만 | 33.3.5절 실험 |
| 돌고 있는 배포 위에 publish | 로그 파일이 잠겨 중간에 멈추고 폴더가 반쯤 지워진다. 이후 Gateway는 `data/maps`가 없어 못 뜬다 | 스크립트가 파일 사용 중 오류를 던진다. 반쯤 지워진 상태는 아무도 알려 주지 않는다 | 33.3.1절 실험 |
| 접속자가 있는 채 종료 | (고치기 전) DBWorker가 먼저 닫혀 Field의 최종 저장·반납이 실패했다(접속자 4명 중 2~4명). 지금은 스크립트가 Field가 끝난 뒤에 DBWorker를 내리지만, 저장이 실제로 실패했는지는 여전히 Field 로그에만 있다 | **Field 로그뿐.** 스크립트는 "drained and exited"로 성공 | 33.4.3절 실험 |
| 접속자가 많아 drain이 30초를 넘는다 | 호스트가 시한을 넘기고 "Drain was cut short" 오류 로그를 남긴 뒤 계속 내려간다. 남은 캐릭터는 시도되지 않는다 | Field 로그뿐 | 25장 25.4.1절 |
| 그 서비스의 `MMORPG_SHUTDOWN_KEY_<서비스>`가 없는 세션에서 종료 | 그 서비스의 drain 요청을 건너뛰고 경고만 남긴 채 강제 종료한다 | 경고 한 줄(`-StrictDrain`이면 예외) | 33.4.5절 |
| PID 기록의 번호가 다른 프로그램의 것이 되었다 | `Stop-Deployment.ps1`의 마지막 `Stop-Process`가 그 프로그램을 죽인다 | 아무도 | 33.4.5절 실험 |
| 점검 중 Redis 재시작 | 점검 상태가 사라지고 로그인이 열린다 | 아무도(운영자가 점검을 다시 확인해야 한다) | 33.5.1절 실험 |
| 운영 명령이 어느 Gateway에도 닿지 않았다 | 응답과 감사 모두 `Ok`, 상세에 `receivers=0` | 감사 로그의 상세를 읽는 사람만 | 33.8.2절 실험 |
| 존재하지 않는 계정 정지 | 처리되지 않은 예외로 500. 감사 행도 남지 않을 것이다(도출) | 호출한 도구 | 33.8.2절 실험 |
| 복구 파일이 손상되어 있다 | 해시가 없어 복구 전에 알 방법이 없다. 복구가 현재 DB를 이미 덮어쓴다 | 복구 뒤에 서버를 띄워 봐야 안다 | 33.6.2절(코드) |
| 복구 중 옛 서버 프로세스가 살아 있다 | 세대가 거꾸로 간 DB에서 옛 세대와 새 세대가 겹칠 수 있다 | 아무도 | 33.6.4절(도출) |
| 복구로 감사·게임 로그가 되돌아갔다 | 사고 조사 자료가 사라진다 | 아무도 | 33.6.4절(도출) |

표의 **누가** 열을 훑어보면 "스크립트가 던진다"로 끝나는 줄이 앞쪽 세 개뿐이다. 나머지는 로그를 직접 읽는 사람이 알아차리거나 아무도 알아차리지 못한다. 이 저장소의 배포·복구 스크립트가 **실패를 막는 쪽**(입력 검증, 빠른 실패)에는 신경을 썼고 **성공을 증명하는 쪽**(끝난 뒤 확인)에는 덜 썼다는 뜻이다. 상용 배포 파이프라인의 차이가 대개 여기서 난다. 배포는 "명령이 0을 돌려줬다"가 아니라 "배포 후 점검(로그인해서 입장해 본다, 지표가 정상 범위인가)을 통과했다"에서 끝난다.

---

## 33.11 이 저장소가 단순화한 것, 못 한 것, 코드에서 찾은 약점

### 33.11.1 운영 공백 총정리

아래는 이 장이 코드와 실행에서 찾은 운영 공백이다. 학습용으로 단순화한 곳과 단순히 못 한 곳을 구분하지 않고 **상용에서 비워 둘 수 없는 것**을 모두 적었다. "근거"의 `실행`은 이 장에서 직접 돌려 확인한 것이고 `코드`는 읽어서 도출한 것이다.

| # | 영역 | 공백 | 근거 | 영향 | 상용에서는 |
| --- | --- | --- | --- | --- | --- |
| 1 | 종료 | **고쳐짐.** 요청은 순위대로, 대기는 한꺼번에이던 것을 하나씩 요청하고 끝나길 기다리게 고쳤다. 고치기 전에는 Field의 저장이 DBWorker 종료 전에 끝난다는 보장이 없었다 | 실행(고치기 전) | 접속자 4명 중 2~4명의 최종 저장·반납 실패(고치기 전) | 서비스를 하나씩 기다리며 내리는 오케스트레이션, 또는 DBWorker를 마지막까지 살려 두는 종료 의존 선언 |
| 2 | 종료 | **고쳐짐(O1).** 스크립트가 저장 성공 여부를 몰랐고 `-StrictDrain`도 `Failed>0`을 보지 않던 것을, 마무리 실패·시한 초과 시 프로세스 종료 코드 2로 남기고 스크립트가 그 코드를 읽게 고쳤다. 남은 것: 몇 명이 실패했는지는 로그로만 알고, Gateway의 부분 실패는 세지 않는다 | 실행(고치기 전), 실행(고친 뒤, 임시 서버) | 고치기 전에는 실패가 성공으로 보고됨 | drain 결과를 종료 코드·지표로 노출하고 스크립트가 읽는다 |
| 3 | 종료 | **시한 불일치.** 스크립트 60초(로컬 30초) 대 호스트 30초. 접속자가 많으면 호스트가 먼저 포기한다 | 코드, 25장 | 일부 캐릭터는 저장을 시도조차 못 한다 | 시한을 한 곳에서 정하고 drain을 병렬화한다 |
| 4 | 종료 | **고쳐짐(O2).** drain 중 서버가 응답 없던 것을, drain을 `IHostedLifecycleService.StoppingAsync`로 옮겨 웹 서버가 열린 채 돌게 고쳤다. drain 내내 liveness 200·readiness 503이다. 실행으로 확인(임시 서버: `0.1s live 200 / ready 503 ... exit code: 2`). 실제 Field 프로세스로는 Redis가 없어 다시 확인하지 못했고 단위 시험(`ServiceDrainOrderTests`)으로 순서만 고정했다 | 실행(고치기 전, 고친 뒤 임시 서버) | 고치기 전에는 오케스트레이터가 마무리 중인 프로세스를 죽일 수 있었다 | — |
| 5 | 종료 | **고쳐짐(O9).** Gateway가 drain 중 새 접속을 거절하지 않던 것을, `LoginHandler`가 로그인·재개 요청에 `ServerShuttingDown`(1010)으로 답하게 고쳤다(일회용 토큰을 쓰기 전에 거절, 조회 중 종료가 시작된 경우도 입장 전에 거절). 서비스 등록도 live가 아니라 ready를 따른다(`ServiceHeartbeat`). 남은 것: 토큰 조회 직후~`_active` 등록 사이의 아주 좁은 틈은 `DrainAsync` 끝의 연결 일괄 종료가 정리한다. Gateway 단위 시험은 만들지 못했다 | 코드, 25장 | 앞단이 readiness를 보고 빼 주지 않아도 새 접속을 받지 않는다 | — |
| 6 | 종료 | **고쳐짐(O5).** PID 기록의 정체 확인이 배포 경로에 없던 것을, 기록에 `ImagePath`·`AssemblyPath`를 남기고 실행 파일·DLL 경로가 둘 다 맞을 때만 다루게 고쳤다 | 실행 | 고치기 전에는 `-Force`가 다른 프로그램을 죽일 수 있었다 | PID가 아니라 서비스 관리자·컨테이너 ID로 관리 |
| 7 | 배포 | **고쳐짐(O3).** publish가 출력 폴더를 지우던 것을 staging에 만들고 다 된 뒤 바꿔 끼우며 이전 산출물을 `.prev-<시각>`으로 남기게 고쳤다(최근 3개). 돌고 있는 배포가 있으면 빌드 전에 거부한다. 남은 것: 롤백은 손으로 하는 `Move-Item` 두 번이고 버전 폴더·링크 방식은 아니다 | 실행 | 고치기 전에는 롤백 불가, 로그 유실, 깨진 폴더 | 불변 산출물을 버전 폴더에 쌓고 링크를 바꾼다 |
| 8 | 배포 | **여섯 걸음을 잇는 스크립트가 없다.** 순서는 사람이 지키고 import에는 감싼 스크립트도 없다 | 코드 | 순서가 틀려도 모른다 | 파이프라인(CI/CD)이 단계를 강제한다 |
| 9 | 배포 | **(일부 고침)** DBWorker·Login의 ready는 이제 핵심 표의 존재까지 본다(`SchemaProbe`: 빈 DB 파일은 ready가 아니다). Field는 DBWorker의 `/health/ready`를 부르므로 이를 따라간다. **자료가 비었는지(행 수)와 스키마 버전(마이그레이션 적용 목록)은 아직 보지 않는다.** 고치기 전: **ready가 스키마·자료를 보지 않는다** | 실행 | 표가 없거나 자료가 비어도 ready | 스키마 버전을 readiness에 올리고 배포 후 종단 점검을 자동화한다 |
| 10 | 배포 | **고쳐짐(O4).** manifest가 DB 종류·내부 링크 TLS·광고 주소를 주입하지 않던 것을 모두 주입하게 하고, `Start-Deployment.ps1`이 서비스별 필수 키 목록과 대조하는 린트를 한다. 남은 것: 필수 키 목록이 스크립트에 박혀 있고 월드 2의 Game DB는 사람이 덧붙인다 | 코드(고치기 전), 실행(린트) | 고치기 전에는 기본값(SQLite, 평문, 127.0.0.1)으로 떴다 | 필수 키 목록과 대조하는 린트 |
| 11 | 배포 | **롤링 배포가 없다.** 프로세스를 한 대씩 바꾸는 절차가 코드에도 문서에도 없고, 프로토콜 버전은 정확히 같아야 한다 | 코드 | 프로토콜을 올리는 배포는 전체 정지 | 하위 호환 설계, 블루/그린, 카나리 |
| 12 | 배포 | **Start-Deployment가 끊기면 기록 없는 프로세스가 남는다**(PID 기록이 맨 끝) | 코드 | 유령 프로세스 | 프로세스를 시작하는 즉시 기록한다 |
| 13 | 점검 | **고쳐짐(O8).** 점검 상태가 Redis에만 있어 재시작하면 풀리던 것을, 원본을 Account DB(`MaintenanceState`)에 두고 Redis를 사본으로 쓰게 고쳤다(키가 없으면 DB에서 되살림, Redis 오류 시 DB 조회). Redis가 없어 실행 검증은 못 했다. 남은 것: 점검 키 서명 없음, 게임 Redis 한 대, 증설의 실행은 오케스트레이터 몫 | 실행(고치기 전) | 고치기 전에는 켠 적 없이 서비스가 열렸다 | DB에도 저장하고 Redis는 캐시로 |
| 14 | 점검 | **점검을 켜도 접속자를 내보내지 않는다.** 공지는 전달이 보장되지 않는다 | 코드 | 점검 시작 후에도 플레이가 계속된다 | 점검 시작 시 단계별 세션 종료, 전달 확인 |
| 15 | 백업 | **일부 고쳐짐(O6).** 주기가 없던 것은 `Register-BackupTask.ps1`(작업 스케줄러 등록, `-WhatIf`까지 확인)으로 고쳤다. 남은 것: 백업은 여전히 전체 하나다. 증분·로그 보관은 PostgreSQL 훈련으로만 있고 운영 백업에 연결하지 않았다(엔진별 아카이빙 인프라 필요). 작업 실패 알림은 모니터링의 몫이다 | 코드 | 마지막 백업 이후를 잃는다 | 주기 백업 + 로그 보관(PITR), RPO 목표 |
| 16 | 백업 | **고쳐짐(O6).** 암호화(`-Encrypt`), 보관 개수(`-KeepLast`), 원격 복사(`-OffsiteDirectory`, 해시 재검증), 해시(manifest의 SHA-256)를 더했다. 남은 것: 원격 저장소 자체(3-2-1, 불변 저장)와 키 관리(키를 잃으면 백업도 잃는다)는 운영 환경의 몫이다 | 코드(고치기 전), 실행(고친 뒤) | 고치기 전에는 디스크와 함께 사라지고 유출에 무방비 | 3-2-1 규칙, 암호화, 불변 저장소, 보관 기간 |
| 17 | 백업 | **DB 다섯 벌이 한 시점이 아니다.** 약 0.8초 간격으로 차례로 뜬다 | 실행 | 여러 DB에 걸친 정합이 보증되지 않는다 | 일관 스냅샷, 월드별 정합 검사 |
| 18 | 복구 | **고쳐짐(O6).** 복구 전 현재 상태 보관(`pre-restore-<시각>`), 서비스 정지 확인(PID 기록), 해시 검사를 더했다. MySQL·PostgreSQL 경로는 같은 코드로 짰지만 이번에 실행하지 못했다(SQLite만 실행) | 코드(고치기 전), 실행(SQLite) | 고치기 전에는 잘못된 복구를 되돌릴 수 없고 로그가 함께 되돌아갔다 | 복구 전 스냅샷, 정지 확인, 검증 후 복구 |
| 19 | 복구 | **고쳐짐(O6).** 훈련의 검증이 약하던 것(행 수 3개, 손상시키지 않은 파일, 0행 표)을, 전 DB 손상 + 모든 표의 행 수·내용 해시 대조 + 변조 백업 거부 + 복구 전 상태 보관 확인으로 고쳤다. 남은 것: 복구 뒤 종단 점검(로그인·입장)은 여전히 사람이 한다 | 실행 | 고치기 전에는 훈련이 통과해도 복구가 제대로 되었는지 몰랐다 | 내용 해시·불변식 검사, 복구 뒤 종단 점검 |
| 20 | 복구 | **MySQL PITR 훈련이 없다.** PostgreSQL만 훈련했다 | 문서 | 상용 엔진의 PITR은 미검증 | 엔진별 정기 복구 리허설 |
| 21 | 운영 API | **키가 하나이고 행위자는 자가 신고다** | 실행 | 사칭 가능, 감사의 "누가"를 믿을 수 없다 | SSO 신원, 역할별 권한 |
| 22 | 운영 API | **감사 로그가 401·잘못된 요청·조회를 남기지 않고, 쓰기 실패를 삼키며, 행위 뒤에 쓴다** | 실행 | "모든 호출을 남긴다"는 서술과 다르다 | 요청 단위 감사(전부 기록), 변경 불가 저장 |
| 23 | 운영 API | **명령이 닿지 않아도 `Ok`.** 존재하지 않는 계정 정지는 500 | 실행 | 운영자가 성공으로 오해한다 | 닿지 않으면 실패·경고, 입력 검사 |
| 24 | 키 | **고쳐짐(일부).** 운영 키 하나가 여섯 서버의 종료를 열던 것을 서비스별 종료 키(`MMORPG_SHUTDOWN_KEY_<서비스>`) 여섯으로 나눴다. 회전의 2→3 확인은 여전히 사람이 로그로 하고, Redis 서명 키는 겹침 회전이 없다 | 코드 | 키 하나가 새면 그 서비스 하나만 정지 | 비밀 저장소 연동, 서명 키의 겹침 회전 |
| 25 | 오케스트레이션 | **죽은 프로세스를 되살리는 감시자가 없다.** `deployment-pids.json`은 기록일 뿐이다 | 런북 12절 | 죽으면 사람이 올린다 | 서비스 관리자·Kubernetes의 재시작 정책 |

25개를 훑으면 몇 개의 큰 줄기로 모인다. 순서(1, 3, 8, 11, 12)와 성공의 증명(2, 9, 19, 22), 그리고 **한 곳에 몰려 있는 것**(13의 Redis, 16의 같은 디스크, 처음 읽은 시점의 24의 한 키)이다. 이 저장소가 "상용 품질"을 목표로 한다는 서문(저장소 루트의 `AGENTS.md`)에 비추어 가장 먼저 닫아야 했던 것은 1과 2였다. 코드 변경이 가장 작고(종료 순서를 기다리는 한 줄 루프 + 로그 결과를 종료 코드로) 잃는 것이 가장 크다(플레이어의 저장되지 않은 진행). 이 가운데 1은 저장소가 고쳤고(요청과 대기를 한 반복문으로 묶는 작은 변경이었다), 2도 뒤에 고쳤다(종료 코드). 24의 한 키도 서비스별로 나뉘었다.

### 33.11.2 문서와 코드가 다른 곳

| 문서 | 문서의 서술 | 코드·실행 |
| --- | --- | --- |
| 런북 2.5절 | "Field의 마지막 저장과 NPC lease 반납이 DBWorker보다 먼저 끝나야 한다" | 고치기 전 스크립트는 요청만 순서대로 보내 실행에서 저장이 실패했다. 지금은 하나씩 기다리므로 문장이 코드와 맞는다. `Stop-Deployment.ps1:34` 주석과 `deployment.json`의 `$shutdownOrder` 주석도 같은 의도를 말한다 |
| 런북 2.5절 | "성공 판정(로그): `Field drained. Characters=8 Failed=0`" | 스크립트는 이 로그를 읽지 않았다. **고쳐서** 런북은 종료 코드를 성공 판정으로 적고 로그는 보조로 둔다. 런북 11절 측정 기록의 조건(접속자가 Field에 있는 상태에서 어떤 방법으로 내렸는지)은 확인하지 못했다 |
| 런북 2.6절 | "이전 `artifacts/publish` 사본으로 되돌린다" | 처음에는 `Publish-Servers.ps1`이 출력 폴더를 지웠다. **고쳐서** 이전 산출물이 `publish.prev-<시각>`으로 남고 런북 2.6절도 그 이름을 쓴다 |
| 런북 4.4절 | 손상: "`Account`·`Item`·`Character` 표의 행을 지운다" | `game-world-1.db` 파일 하나를 64바이트로 덮어쓴다(`Invoke-RecoveryDrill.ps1:55-63`) |
| 런북 5.1절 | "모든 호출은 성공이든 실패든 `OpsAuditLog`에 한 줄을 남긴다" | 401, 입력 검증 실패, 대부분의 조회는 남지 않는다 |
| 런북 11절 | "운영 API (현재 경로 14개 중 당시 10종)" | 컨트롤러의 경로는 15개다 |
| `docs/operations-runbook.md#observability`·`ServiceDrain.cs` 주석 | "종료가 시작되면 readiness가 즉시 실패한다. liveness는 건드리지 않는다" | 처음에는 Field·DBWorker·NPCServer가 응답 없음, Gateway는 503 후 응답 없음이었다([25장](../part6-concurrency/ch25-async-task-cancel.md)이 지적, 이 장의 관찰 표). **고쳐서(O2)** drain이 `StoppingAsync`에서 돌아 문서대로 된다 |
| `DBWorkerServer/Program.cs:81` 주석 | "Field가 종료 중에 마지막 저장을 보낸다. 그 요청이 끝날 틈을 주고 내려간다" | 처음에는 웹 서버가 유예 전에 닫혀 틈이 없었다(실행). 고친 뒤에는 웹 서버가 drain 동안 열려 있어 유예가 실제 틈이다 |
| `Backup-Database.ps1:9` 사용 예 | `-MySqlHost -MySqlPort -MySqlUser` | 실제 매개변수 이름은 `-DatabaseHost -Port -User`(20~22행) |
| 런북 5.2절 | "접속자가 빠진 뒤 정상 종료" | 점검을 켜도 접속자는 빠지지 않는다. 빠지게 하는 것은 kick 또는 drain이다 |

### 33.11.3 코드와 테스트의 거리

이 장이 본 운영 스크립트와 종료 코드에는 **자동 테스트가 거의 없다.** 25장이 "drain·`Observe`·취소 분기 단위 테스트 0건"(W12)이라고 적었고, 이 장이 읽은 PowerShell 스크립트는 단위 테스트의 대상이 아니다. 대신 이 저장소는 **훈련 스크립트**(복구 훈련, PITR 훈련, Gateway 인계 검사)를 검증 수단으로 둔다. 훈련은 실제로 돌려 보는 테스트라는 점에서 가치가 크지만, 이 장의 실험이 보여 주었듯 **판정이 약하면 통과가 무의미**하다(33.11.1절 19번). 테스트와 검증의 구조는 [35장](ch35-testing.md)에서 다시 본다.

---

## 33.12 상용과의 거리

| 영역 | 이 저장소 | 상용에서 보통 하는 것 |
| --- | --- | --- |
| 교체 방식 | 내렸다가 올린다. 무중단은 Gateway 인계 하나이고 연결은 한 번 끊긴다 | **블루/그린**: 새 버전 군을 따로 띄워 두고 트래픽을 한꺼번에 넘긴다. 문제가 생기면 되돌린다. **카나리**: 트래픽 일부(1%, 5%)만 새 버전으로 보내고 지표를 본 뒤 넓힌다 |
| 트래픽 드레인 | readiness가 503이 되면 앞단이 빼 주리라는 기대 | 로드 밸런서가 "연결 드레이닝" 시간 동안 새 연결을 빼고 기존 연결은 끝나길 기다린다. 게임은 접속이 길어 보통 몇 분~몇 시간 걸린다. 세션 유지(L4) 앞단과 인계가 함께 쓰인다 |
| 산출물 | 폴더 복사. 롤백용 사본이 없다 | 불변 이미지(컨테이너)와 버전 태그. 롤백은 이전 태그로 되돌리기 |
| 종료 순서 | 하나씩 요청하고 끝나길 기다린다(고치기 전에는 한꺼번에 기다렸다) | 오케스트레이터가 종료 훅(`preStop`)과 유예 시간(`terminationGracePeriodSeconds`)을 서비스마다 둔다. 종료 순서가 필요하면 서비스 간 의존을 선언한다 |
| 버전 공존 | 프로토콜 정확히 일치. 롤링은 프로토콜을 안 올릴 때만 | 서버가 N과 N-1을 동시에 지원하는 하위 호환 설계. 클라이언트 업데이트 유예 기간. 월드(샤드)별 순차 배포 |
| 백업 | 사람이 부르는 전체 백업, 같은 디스크, 평문 | 자동 주기 + 연속 로그 보관(PITR). 3-2-1(사본 3개, 매체 2종, 1개는 원격). 암호화, 불변(삭제 불가) 저장, 보관 기간 정책 |
| 복구 | 사람이 서비스를 멈추고 스크립트로 덮어쓴다 | **복구 리허설을 정기 일정**으로 돌려 RTO·RPO를 매 분기 실측한다. 복구 자동화와 복구 후 일관성 검사(DB 간 정합, 로그 보존) |
| DB | 단일 DB(월드마다) | 복제본과 자동 장애 전환(HA), 읽기 복제, 정기 스냅샷 |
| Redis | 한 대, 영속화 없음 | Sentinel 또는 Cluster, 복제, 재시작이 곧 휘발이 아니게 하는 설계([9장](../part3-entry/ch09-redis-ticket.md)) |
| 키·비밀 | 환경변수, 서비스마다 필요한 키만 주입, 종료 키도 서비스별. 로컬은 유도 | Vault·KMS·Secrets Manager에서 읽고 회전을 자동화한다 |
| 운영 도구 | 공유 키 + 자가 신고 행위자 | SSO·역할 기반 권한, 요청 단위 감사 로그를 변경 불가 저장소에 |
| 점검 | Redis 한 키 | 점검 상태를 영속 저장소에 두고, 점검 시 세션을 단계적으로 내보내는 절차 |

이 차이를 한 줄로 줄이면 이렇다. **이 저장소는 "한 번 내렸다 올리는 배포"를 안전하게 만드는 것까지 갔고, "서비스가 계속 도는 채 바꾸는 배포"로는 가지 않았다.** 후자는 코드 몇 줄이 아니라 인프라(앞단 로드 밸런서, 오케스트레이터, 불변 산출물)와 프로토콜 설계(하위 호환)가 함께 필요하다. 그래서 [상용과의 차이](../../docs/production-gap.md) 1.5절이 컨테이너를 쓰지 않기로 한 것은 학습 범위의 결정으로 읽는다.

---

## 33.13 직접 해 보기

모든 실습은 **복사본과 임시 폴더**에서 한다. 저장소의 `data/`, `database/`, `.local-data/`는 건드리지 않는다. 표시는 두 가지다. **[직접 실행]**은 이 장을 쓰며 실제로 돌려 결과를 확인한 것이고, **[코드에서 도출]**은 읽어서 낸 기대값이다.

### 실습 0. 준비

Redis가 필요하다. 이 저장소의 개발 환경은 WSL의 Redis를 쓴다(기본 6379가 인증을 요구하면 다른 포트로 따로 띄운다, [프로젝트 사용 안내](../../docs/usage.md)). 포트는 다른 작업과 겹치지 않는 값을 고른다.

```powershell
# WSL 안의 Redis를 영속화 없이 새 포트로 (포트는 예시. 다른 프로세스가 쓰지 않는 값을 고른다)
wsl -d Ubuntu-24.04 -- bash -lc "redis-server --port 6390 --bind 127.0.0.1 --save '' --appendonly no --daemonize yes"
```

작업 폴더(`$work`)를 만든다. publish 산출물, 데이터, 로그가 모두 이 아래로 간다.

```powershell
$work = "$env:TEMP\ch33"; New-Item -ItemType Directory -Force $work | Out-Null
```

### 실습 1. publish → 마이그레이션 → import → 기동 [직접 실행]

```powershell
Set-Location <저장소 루트>\tools\deploy
.\Publish-Servers.ps1 -SkipTests -OutputRoot "$work\publish"        # 실측 23.8초
.\Invoke-Migrations.ps1 -Provider Sqlite -DataDirectory "$work\data" -PublishRoot "$work\publish" -Status   # 먼저 상태만
.\Invoke-Migrations.ps1 -Provider Sqlite -DataDirectory "$work\data" -PublishRoot "$work\publish"           # 실측 1.8초
Set-Location "$work\publish"
dotnet data-pipeline\DataPipeline.dll --import --provider Sqlite --data-directory "$work\data"              # 실측 0.5초
```

기대 출력은 `검증 통과: 아이템 194, NPC 종류 7, 스킬 10, 퀘스트 7, NPC 배치 32`, `Master 반영: 419행`, `World 1 반영: 16행`, `World 2 반영: 16행`이다. 기동에는 manifest가 필요한데 저장소의 `deployment.json`은 서버 9개와 인증서 변수를 요구한다. 이 장은 4개 서버만 띄우는 **최소 manifest**(저장소에 없는, 이 장의 실험용 파일)를 썼다.

```json
{
  "Services": {
    "db-worker": { "Assembly": "DBWorkerServer.dll", "Environment": {
      "DBWorker__InternalKeys__character-info": "${MMORPG_KEY_CHARACTER_INFO_TO_DB_WORKER}",
      "DBWorker__InternalKeys__gateway": "${MMORPG_KEY_GATEWAY_TO_DB_WORKER}",
      "DBWorker__InternalKeys__field": "${MMORPG_KEY_FIELD_TO_DB_WORKER}",
      "DBWorker__InternalKeys__npc": "${MMORPG_KEY_NPC_TO_DB_WORKER}",
      "DBWorker__InternalKeys__ops": "${MMORPG_SHUTDOWN_KEY_DB_WORKER}" } },
    "field": { "Assembly": "FieldServer.dll", "Environment": {
      "Field__DbWorkerInternalKey": "${MMORPG_KEY_FIELD_TO_DB_WORKER}",
      "Field__InternalKeys__gateway": "${MMORPG_KEY_GATEWAY_TO_FIELD}",
      "Field__InternalKeys__ops": "${MMORPG_SHUTDOWN_KEY_FIELD}" } },
    "gateway": { "Assembly": "GatewayServer.dll", "Environment": {
      "Gateway__DbWorkerInternalKey": "${MMORPG_KEY_GATEWAY_TO_DB_WORKER}",
      "Gateway__FieldInternalKey": "${MMORPG_KEY_GATEWAY_TO_FIELD}",
      "Gateway__InternalKeys__ops": "${MMORPG_SHUTDOWN_KEY_GATEWAY}",
      "Gateway__TicketSigningKey": "${MMORPG_KEY_TICKET_SIGNING}",
      "Gateway__OpsBusKey": "${MMORPG_KEY_OPS_BUS}",
      "Gateway__GatewayBusKey": "${MMORPG_KEY_GATEWAY_BUS}" } },
    "npc": { "Assembly": "NPCServer.dll", "Environment": {
      "NPC__InternalKey": "${MMORPG_KEY_NPC_TO_DB_WORKER}",
      "NPC__InternalKeys__ops": "${MMORPG_SHUTDOWN_KEY_NPC}" } }
  },
  "Environment": {
    "RelationalDatabase__DataDirectory": "${MMORPG_DATA_DIR}",
    "DbConfig__Redis": "${MMORPG_REDIS}",
    "Discovery__Redis": "${MMORPG_DISCOVERY_REDIS}",
    "Gateway__Redis": "${MMORPG_REDIS}",
    "DBWorker__Redis": "${MMORPG_REDIS}",
    "Field__Redis": "${MMORPG_REDIS}",
    "NPC__Redis": "${MMORPG_REDIS}"
  },
  "Processes": [
    { "Name": "db-worker-world-1", "Service": "db-worker",
      "ReadyUrl": "http://127.0.0.1:6391/health/ready", "ShutdownUrl": "http://127.0.0.1:6391/internal/shutdown",
      "Environment": { "Urls": "http://127.0.0.1:6391" } },
    { "Name": "field-world-1-map-1", "Service": "field",
      "ReadyUrl": "http://127.0.0.1:6392/health/ready", "ShutdownUrl": "http://127.0.0.1:6392/internal/shutdown",
      "Environment": { "Urls": "http://127.0.0.1:6392", "Field__GameTcpPort": "6393", "Field__DbWorkerUrl": "http://127.0.0.1:6391/" } },
    { "Name": "gateway-world-1", "Service": "gateway",
      "ReadyUrl": "http://127.0.0.1:7394/health/ready", "ShutdownUrl": "http://127.0.0.1:7394/internal/shutdown",
      "Environment": { "Gateway__Port": "6394", "Gateway__DbWorkerUrl": "http://127.0.0.1:6391/" } },
    { "Name": "npc-world-1", "Service": "npc",
      "ReadyUrl": "http://127.0.0.1:6395/health/ready", "ShutdownUrl": "http://127.0.0.1:6395/internal/shutdown",
      "Environment": { "Urls": "http://127.0.0.1:6395", "NPC__DbWorkerUrl": "http://127.0.0.1:6391/" } }
  ]
}
```
*이 장의 실험용 manifest(저장소에 없다). 이 장의 실험은 키가 공통 `Environment`에 있던 형태로 했고, 여기에는 저장소가 서비스별 블록으로 고친 뒤의 모양으로 옮겨 적었다(Gateway가 Redis 값 서명 키 셋을 필수로 요구하므로 그것도 더했다). Gateway의 운영 리스너 포트는 게임 포트 + 1000이라 7394다. 포트는 모두 예시이며 다른 프로세스와 겹치지 않는 값으로 바꿔 쓴다.*

환경변수는 저장소의 `Get-InternalKeyEnvironment.ps1`이 기본 키 하나에서 쌍별 키를 유도해 주는 것을 쓴다(개발용 편의이고 상용 방식이 아니다).

```powershell
$k = & <저장소 루트>\tools\local\Get-InternalKeyEnvironment.ps1 -BaseKey ([Guid]::NewGuid().ToString("N"))
$env:MMORPG_DATA_DIR = "$work\data"; $env:MMORPG_REDIS = "127.0.0.1:6390"; $env:MMORPG_DISCOVERY_REDIS = "127.0.0.1:6390"
# 종료 키는 서비스마다 따로 둔다(실험에서는 편의상 같은 값을 여섯 변수에 넣는다). 서명 키 셋은 Gateway가 필수로 요구한다.
foreach ($s in "DB_WORKER","FIELD","GATEWAY","NPC") { Set-Item "env:MMORPG_SHUTDOWN_KEY_$s" $k["Field__InternalKeys__ops"] }
$env:MMORPG_KEY_TICKET_SIGNING = $k["Gateway__TicketSigningKey"]
$env:MMORPG_KEY_OPS_BUS = $k["Gateway__OpsBusKey"]
$env:MMORPG_KEY_GATEWAY_BUS = $k["Gateway__GatewayBusKey"]
$env:MMORPG_KEY_GATEWAY_TO_DB_WORKER = $k["Gateway__DbWorkerInternalKey"]
$env:MMORPG_KEY_GATEWAY_TO_FIELD = $k["Gateway__FieldInternalKey"]
$env:MMORPG_KEY_FIELD_TO_DB_WORKER = $k["Field__DbWorkerInternalKey"]
$env:MMORPG_KEY_NPC_TO_DB_WORKER = $k["NPC__InternalKey"]
$env:MMORPG_KEY_CHARACTER_INFO_TO_DB_WORKER = $k["CharacterInfo__Worlds__0__InternalKey"]
<저장소 루트>\tools\deploy\Start-Deployment.ps1 -Manifest "$work\deployment-mini.json" -PublishRoot "$work\publish" -LogDirectory "$work\logs"
```

**확인할 것**은 네 서버의 `is ready`와 `Deployment started`, 약 5초의 소요, 그리고 `$work\publish\deployment-pids.json`에 4줄이다. 이 스크립트를 **파이프(`| tee` 등)로 이으면 끝나지 않는다.** 자식 프로세스가 표준 출력 핸들을 물려받아 파이프가 닫히지 않기 때문이다(이 장을 쓰다 겪었다).

### 실습 2. 종료를 두 방식으로 비교하기 [직접 실행]

접속자를 만들려면 Gateway 클라이언트 대신 **Field에 직접 입장 요청**을 보낸다(이 장이 쓴 방법). 캐릭터를 DBWorker에 만들고 Field `join`을 부른다. 아래는 이 장의 실험용 코드다(저장소에 없다).

```powershell
function Api($url, $caller, $key, $body) {
  Invoke-RestMethod -Uri $url -Method Post -ContentType "application/json" `
    -Headers @{ "X-Internal-Key" = $key; "X-Internal-Caller" = $caller } -Body ($body | ConvertTo-Json -Depth 6)
}
$ci = $k["CharacterInfo__Worlds__0__InternalKey"]; $gw = $k["Gateway__FieldInternalKey"]
$d = (Api "http://127.0.0.1:6391/internal/characters/defaults" "character-info" $ci @{ WorldId = 1 }).data
foreach ($n in 1..4) {
  $c = @{ Nickname = "drain$n"; BodyType = $d.bodyType; ClassCode = $d.classCode; Eye = $d.eye; HairStyle = $d.hairStyle; Mustache = $d.mustache
          Cloak = $d.cloak; Pants = $d.pants; Dress = $d.dress; Armor = $d.armor; Helmet = $d.helmet }
  $id = (Api "http://127.0.0.1:6391/internal/characters/create" "character-info" $ci `
         @{ WorldId = 1; AccountId = 100 + $n; RequestId = [Guid]::NewGuid().ToString("N"); Character = $c }).data
  Api "http://127.0.0.1:6392/internal/field/join" "gateway" $gw @{ GatewayInstanceId = [Guid]::NewGuid().ToString("N"); SessionId = "s$n"
    AdmissionId = [Guid]::NewGuid().ToString("N"); AccountId = 100 + $n; CharacterId = $id; NickName = "drain$n"; WorldId = 1; ChannelId = 1; MapId = 1
    AccountAdmissionId = [Guid]::NewGuid().ToString("N"); RouteEpoch = 1 } | Out-Null
}
```

그 직후 **A. 저장소 스크립트**로 내린다. (이 실습의 숫자는 고치기 전 스크립트로 얻은 것이다. 고친 스크립트는 B와 같은 순서로 내리므로 아래 "관찰한 것"의 실패 숫자는 재현되지 않아야 한다.)

```powershell
<저장소 루트>\tools\deploy\Stop-Deployment.ps1 -PublishRoot "$work\publish" -StrictDrain
Select-String -Path "$work\publish\field\logs\*.log" -Pattern "Field drained|Final save failed|Drain failed"
```

고치기 전 스크립트에서 관찰한 것은 33.4.3절의 표와 같다. `Field drained. Characters=4 Failed=4`(또는 2), 종료에 15~19초, 스크립트는 오류 없이 끝남. 고친 스크립트로 돌리면 `Failed=0`에 가깝고 `OwnerId`가 `None`이어야 한다(도출, 이 장은 확인하지 않았다). DB에서도 확인한다. `CharacterRuntime`의 `OwnerId`가 남아 있다.

```powershell
python -c "import sqlite3; c=sqlite3.connect('file:$work/data/game-world-1.db?mode=ro',uri=True); print(c.execute('select CharacterId,OwnerId from CharacterRuntime').fetchall())"
```

**B. 대조.** 같은 상태를 다시 만들고(서버 기동, 다른 닉네임으로 입장) 이번에는 하나씩 기다리며 내린다.

```powershell
$records = Get-Content "$work\publish\deployment-pids.json" -Raw | ConvertFrom-Json
foreach ($name in "gateway-world-1","field-world-1-map-1","npc-world-1","db-worker-world-1") {
  $r = $records | Where-Object Name -eq $name
  $p = Get-Process -Id $r.ProcessId
  Invoke-WebRequest -Uri $r.ShutdownUrl -Method Post -UseBasicParsing `
    -Headers @{ "X-Internal-Key" = (Get-Item ("env:MMORPG_SHUTDOWN_KEY_" + $r.Service.ToUpperInvariant().Replace("-", "_"))).Value; "X-Internal-Caller" = "ops" } | Out-Null
  $p.WaitForExit(60000) | Out-Null
}
Remove-Item "$work\publish\deployment-pids.json"
```

기대(이 장 실측): `Field drained. Characters=4 Failed=0`, 총 6.5초, `OwnerId`가 `None`. 고치기 전 스크립트의 결과와 B를 나란히 놓고, 스크립트의 어느 줄을 고치면 A가 B처럼 되는지 적어 보자(힌트: 고치기 전 코드의 61~83행 두 반복문). 그다음 고친 스크립트(59~87행)가 그 일을 어떻게 했는지 비교한다.

### 실습 3. ready의 한계 [직접 실행]

(a) **표가 없는 DB.** 새 폴더에 `Invoke-Migrations.ps1 -Status`만 돌려 빈 파일을 만들고 `MMORPG_DATA_DIR`을 그 폴더로 바꿔 기동한다. 네 서버가 모두 ready인지, DBWorker 로그에 `no such table`이 쌓이는지 본다. 폴더를 **아예 비우고** 같은 일을 하면 DBWorker가 ready가 되지 않는지도 본다(`-ReadyTimeoutSeconds 20`으로 줄이면 빠르다).

(b) **import 빠뜨리기.** 마이그레이션만 하고 import를 건너뛴 폴더로 기동해 Field 로그에서 `Combat catalog loaded. ClassStats=0 NpcTypes=0 Drops=0`을 찾는다. 같은 줄이 import한 폴더에서는 `ClassStats=30 NpcTypes=7 Drops=139`로 나온다.

(c) **반쯤 지워진 publish.** (선택, 파괴적이다.) 서버를 띄운 채 같은 출력 폴더로 `Publish-Servers.ps1 -SkipTests -OutputRoot "$work\publish"`를 다시 돌려 어떤 폴더가 남는지 본다. 끝나면 `Stop-Deployment.ps1`로 내리고 폴더를 지운 뒤 실습 1을 다시 한다.

### 실습 4. 백업 → 파괴 → 복구, 그리고 복구가 되돌린 것 [직접 실행]

```powershell
Copy-Item "$work\data" "$work\data-drill" -Recurse
Set-Location <저장소 루트>\tools\ops
.\Backup-Database.ps1 -Provider Sqlite -DataDirectory "$work\data-drill" -BackupRoot "$work\backups" -Label A   # 실측 1.0초
```

백업 뒤에 값을 바꿔 "백업 이후의 쓰기"를 만든다.

```powershell
python -c "import sqlite3; c=sqlite3.connect('$work/data-drill/game-world-1.db'); c.execute('update Character set Gold=Gold+1000 where CharacterId=1'); c.execute('update CharacterRuntime set OwnerEpoch=5, StateVersion=StateVersion+4 where CharacterId=1'); c.commit()"
```

훈련 스크립트로 백업·손상·복구·검증을 한 번에 돌린다(`.local-data\server-pids.json`이 있으면 거절한다. 로컬 서버를 내린 상태에서 한다).

```powershell
.\Invoke-RecoveryDrill.ps1 -DataDirectory "$work\data-drill" -BackupRoot "$work\backups"
```

기대(이 장 실측): 백업 1.0초 안팎, 복구 0.1초 안팎, 세 표 일치. 그다음 **더 옛 백업 A로** 복구해 골드와 세대가 어떻게 되는지 읽는다.

```powershell
.\Restore-Database.ps1 -BackupPath (Get-ChildItem "$work\backups" -Directory | Where-Object Name -like "*-A").FullName -DataDirectory "$work\data-drill"
python -c "import sqlite3; c=sqlite3.connect('$work/data-drill/game-world-1.db'); print(c.execute('select c.Gold,r.OwnerEpoch,r.StateVersion from Character c join CharacterRuntime r using(CharacterId) where c.CharacterId=1').fetchall())"
```

기대: `[(0, 1, 3)]`(이 장 실측). 33.6.4절의 표에서 이 값이 무엇을 뜻하는지 설명해 보자. **도전**: 훈련이 판정하는 3개 표 중 계정 표가 0행일 때 훈련이 무엇을 검증하지 못하는지, 판정을 더 강하게 만들려면 어떤 값을 비교하겠는가.

### 실습 5. 키 회전 [직접 실행]

DBWorker 하나를 `DBWorker__InternalKeys__ops`만 바꿔 세 번 다시 띄우고, 호출자 역할 `ops`로 `/internal/characters/defaults`를 옛 키와 새 키로 부른다.

```powershell
# 단계마다 DBWorker를 새 값으로 다시 띄운 뒤 (옛키 / "새키,옛키" / 새키)
Invoke-WebRequest -Uri "http://127.0.0.1:6391/internal/characters/defaults" -Method Post -ContentType "application/json" `
  -Body '{"WorldId":1}' -Headers @{ "X-Internal-Key" = $key; "X-Internal-Caller" = "ops" } -UseBasicParsing
```

기대는 33.7절의 표다(옛 → 200/200/401, 새 → 401/200/200). 401은 `Invoke-WebRequest`가 예외로 던지므로 `try/catch`로 상태 코드를 읽는다.

### 실습 6. 점검, 감사 로그, Redis 재시작 [직접 실행]

LoginServer 한 대를 `ServerAddress=http://127.0.0.1:<포트>`(LoginTls 없이)와 `Ops__ApiKey`, `Login__InternalKeys__ops`, `CharacterInfo__InternalKey`, `DbConfig__Redis` 환경변수로 띄운다. 계정 DB에 계정 하나(`AccountId=77`)를 넣어 둔다. 호출 순서는 33.5.1절과 33.8.2절의 표와 같다. 확인할 것은 다섯 가지다.

1. 점검을 켠 뒤 `POST /Login`(비밀번호는 8자 이상)이 `result=32`를 돌려주는가.
2. `X-Ops-Actor`를 바꿔 `ban`을 호출하면 `OpsAuditLog`와 `AccountSanction.IssuedBy`에 그 이름이 남는가.
3. 잘못된 요청(`accountId=0`)과 401이 `OpsAuditLog`에 남지 않는가.
4. Gateway가 하나도 없을 때 `kick`의 감사 상세가 `receivers=0`인가.
5. Redis를 `shutdown nosave`로 내렸다 같은 포트로 다시 띄운 뒤 `GET /ops/maintenance`가 `enabled:false`가 되는가.

### 실습 7. PITR 훈련 [직접 실행]

PostgreSQL 무설치판이 있는 머신에서 한다. 저장소의 스크립트는 `.local-data` 아래에 작업 폴더를 만들므로, 이 장은 **스크립트를 복사해 `$localData` 한 줄만 임시 폴더로 바꿔** 돌렸다. 기본 포트가 Windows 제외 범위에 걸리면 다른 포트를 준다.

```powershell
.\pitr-copy.ps1 -PostgreSqlBin <postgres 폴더>\pgsql\bin -PrimaryPort 6398 -RestorePort 6399
```

기대: `before 500행, after 0행: 목표 시각에서 정확히 멈췄다`, 기준 백업 14.9초, 시점 복구 11.9초(이 장 실측).

### 실습 8. 읽어서 확인하는 것 [코드에서 도출, 실행하지 않음]

1. **`Start-Deployment.ps1`을 중간에 Ctrl+C로 끊으면** 이미 띄운 프로세스가 PID 기록 없이 남는가. 코드에서 PID 기록이 어디서 쓰이는지(145행) 읽고 예측해 보자.
2. **복구 중 옛 Field 프로세스를 살려 두면** 세대가 어떻게 겹치는가. `CharacterRepository.cs:167`(`acquire`)과 `:193`(`save`)을 읽고 시나리오를 만들어 보자.
3. **접속자 8명으로 `Stop-Deployment.ps1`을 돌리면** 호스트 시한 30초 안에 끝나는가(4초 × 8 = 32초). 25장의 6명 실험과 견줘 보자.
4. **Gateway를 이 manifest로 내리면** 접속자가 인계되는가. 11장 11.4.8절과 이 장 33.4.4절을 읽고 8초 규칙에 걸리는 이유를 설명해 보자.

### 끝낸 뒤

띄운 프로세스를 모두 정리한다. 서버는 `Stop-Deployment.ps1`로 내렸다면 이미 정리되어 있다. Redis는 다음으로 내린다.

```powershell
wsl -d Ubuntu-24.04 -- bash -lc "redis-cli -p 6390 shutdown nosave"
Remove-Item "$work" -Recurse -Force    # 임시 폴더
```

### 도전 과제

1. 저장소는 `Stop-Deployment.ps1`의 두 반복문을 **요청 직후 그 프로세스가 끝나길 기다리는** 한 반복문으로 합쳤다. 이 변경이 Gateway의 8초 인계 대기와 Field의 4초×접속자 수에서 생기는 총 종료 시간에 주는 영향을 계산해 보자. 이 manifest처럼 Field가 네 프로세스일 때 총 시간은 어떻게 되는가.
2. 종료 스크립트가 **Field의 `Failed=`를 읽어 종료 코드로 돌려주게** 하려면 어떤 방법이 있는가(로그 파싱, 종료 엔드포인트가 결과를 응답으로 돌려줌, 지표). 각각의 장단점은 무엇인가.
3. `Publish-Servers.ps1`이 `releases\<시각>\` 폴더에 쌓고 `current` 링크를 바꾸도록 하려면 `Start-Deployment.ps1`과 PID 기록 위치는 어떻게 달라져야 하는가. 로그 위치는 어디가 좋은가.
4. 점검 상태를 DB에 함께 두려면 어느 DB의 어느 표가 좋은가? 그 값을 읽는 `ServiceGate`의 캐시와 Redis의 역할은 어떻게 나뉘는가.
5. 복구 훈련의 판정을 **내용 해시** 기반으로 바꾸려면 무엇을 비교할 것인가. 백업 시점에 서버가 쓰고 있을 때도 같은 해시가 나오는가.

---

## 33.14 정리와 다음 장 연결

- **이 저장소의 배포는 "내렸다가 올리는" 배포다.** 서버를 띄우는 길이 둘(개발·배포)이고, 배포 경로는 아무것도 해 주지 않는다. 체인 여섯 걸음(종료 → publish → 마이그레이션 → import → 기동 → 확인)을 이어 주는 것은 사람이다.
- **readiness의 200은 "서비스할 준비가 되었다"가 아니다.** 프로세스가 떴고 의존 대상에 연결된다는 뜻이다. 표가 없거나 자료가 비어도 ready다. 배포가 끝나는 지점은 종단 확인이어야 한다.
- **종료 스크립트의 순서는 한때 요청 순서일 뿐이었다.** 같은 접속자 4명을 두고 고치기 전 스크립트로 내리면 2~4명의 최종 저장이 실패했고(19초), 하나씩 기다리며 내리면 실패 0건이었다(6.5초). 그런데 스크립트는 둘 다 성공으로 끝났다. 결함의 성질은 Field의 `DrainAsync`가 아니라 종료 오케스트레이션에 있었고, 저장소는 하나씩 기다리게 고쳤다. 남은 것은 스크립트가 `Failed=`를 읽지 못해 "drained and exited"가 저장 성공을 뜻하지 않는다는 점과 PID 정체를 확인하지 않는 점이다.
- **점검은 Redis 키 하나이고 재시작하면 풀린다.** 접속자를 내보내지도 않는다. 알리고(공지) 막고(점검) 내보내는(kick·drain) 세 일이 서로 다른 길이다.
- **서버와 클라이언트의 버전은 정확히 같아야 하는 곳이 많다.** 프로토콜을 올리는 배포는 롤링이 안 된다. 롤링이 안전한 범위는 프로토콜을 올리지 않는 변경뿐이다.
- **백업은 전체 하나, 주기는 사람이다.** 복구 훈련의 숫자(백업 1.0초, 복구 0.13초, PITR 14.9초와 11.9초)는 이 규모의 RTO가 아니라 복구 두 걸음이다. 복구는 파일을 되돌릴 뿐 세계를 되돌리지 않는다. 골드와 세대가 되돌아가고, 감사 로그도 함께 사라진다.
- **키 회전은 세 걸음이고 어느 걸음에도 전부 동시 재시작이 없다.** 겹침 기간이 그것을 가능하게 한다. 2와 3 사이를 확인하는 것은 사람이다. 배포 키는 이제 서비스별로 나뉘어 한 키가 새도 한 서비스만 열린다. Redis 값 서명 키는 겹침 회전을 쓰지 못한다.
- **운영 API는 키와 행위자를 요구하지만 행위자는 신고하는 값이고, 감사 로그는 "모든 호출"을 담지 않는다.** 근거가 있어야만 복구하는 `item/restore`와 같은 손실 줄은 한 번만 복구하는 멱등 키는 이 저장소의 좋은 운영 코드다.

이 장에서 가장 큰 교훈은 코드가 아니라 태도다. **런북의 문장은 주장이고, 실행이 증거다.** 이 장의 실험 대부분이 문서의 한 줄과 스크립트가 한 곳에서 어긋난다는 사실을 보여 주었고, 그것은 스크립트를 돌려 보지 않았다면 찾지 못했을 것이다. 훈련하지 않은 절차는 절차가 아니고, **판정이 약한 훈련은 통과해도 아무것도 증명하지 못한다.**

다음 [34장](ch34-security-cheat.md)은 같은 운영 관점에서 **신뢰 경계와 치팅 대응**을 본다. 이 장이 본 운영 API의 인증(공유 키, 자가 신고 행위자)과 서버 간 키 구조가 그 장의 신뢰 경계도에서 어디에 놓이는지, 입력 검증과 속도 제한, 치팅 탐지가 무엇을 막고 무엇을 막지 않는지를 이어서 확인한다. 배포된 서버가 실제로 안전한지는 [35장](ch35-testing.md)의 검증 구조가 마지막으로 묻는다.
