# MMO RPG 서버

## 서버 기술 스택
- .NET 10
- C#
- ASP.NET Core Web API
- Redis
- MySQL 8
- DB 라이브러리: SQLKata, Kata Execution, Cloud Structures. EF Core는 사용하지 말아줘.
- Log 라이브러리: Serilog

   

## 구현 핵심 원칙
- Clean Architecture
    - 구조는 Api, Application, Domain, Infrastructure 프로젝트로 분리하고, Controller는 요청/응답 처리만 담당하게 해줘. 
    - Application 계층에는 유스케이스 서비스와 포트를 두고, Infrastructure 계층에서 MySQL/Redis 구현체를 연결해줘. 
    - API 응답 DTO와 Application Result 타입은 분리해줘.
- YAGNI (You Aren't Gonna Need It) 원칙을 중요하게 지킨다. 나중에 필요할 것이라고 '미리 짐작'해서 코드를 작성하지 않는다.  
- KISS (Keep It Simple, Stupid) 원칙을 중요하게 지킨다. 코드를 작성할 때 불필요하게 장황하고 복잡하게 만드는 것을 경계한다.   
- Intention-Revealing Names (Clean Code) + Self-Documenting Code — 코드 자체가 의도를 드러내게 하라.
- 단순함을 최우선으로
    - 문제를 해결하는 최소한의 코드만 작성합니다. 추측성 코드는 없습니다.
    - 요청받은 것 이상의 기능은 없습니다. 단일 사용 코드에는 추상화를 적용하지 않습니다.
    - 점검 기준: 시니어 엔지니어가 이 코드가 과도하게 복잡하다고 말할 것인가? 그렇다면 단순화합니다.
- 동의하지 않더라도 코드베이스의 관례를 따르라
    - 코드베이스 내에서는 취향보다 일관성이 우선입니다.
    - 특정 관례가 해롭다고 진정으로 생각한다면, 명시적으로 제기합니다. 조용히 분기하지 않습니다.