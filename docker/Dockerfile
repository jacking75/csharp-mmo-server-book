# 서버 6종과 마이그레이션 도구를 같은 방식으로 굽는다(O02).
#
# 서버마다 Dockerfile 을 따로 두지 않고 PROJECT 인자 하나로 가른다. 여섯 파일이 달라지는 곳은
# csproj 경로 한 줄뿐이고, 그것을 여섯 번 복사해 두면 빌드 방식이 조용히 갈라진다.
#
# 빌드 예)
#   docker build -f docker/Dockerfile \
#     --build-arg PROJECT=FieldServer/FieldServer.csproj --build-arg ENTRY_DLL=FieldServer.dll \
#     -t mmorpg/field .
#   (컨텍스트는 저장소 루트여야 한다. Directory.Build.props 와 공용 라이브러리가 거기 있다.)
ARG DOTNET_VERSION=10.0

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
ARG PROJECT
WORKDIR /src

# csproj 만 먼저 복사해 restore 캐시를 살리는 흔한 요령은 쓰지 않는다. 이 저장소는 공용 라이브러리 4개와
# 중앙 패키지 관리(Directory.Packages.props)를 쓰기 때문에 파일 몇 개만 골라 옮기는 규칙이 금방 어긋난다.
# 빌드가 조금 느린 대신 "왜 캐시가 안 맞지"를 쫓을 일이 없다.
COPY . .
RUN dotnet publish "${PROJECT}" --configuration Release --output /app

FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION} AS runtime
WORKDIR /app
COPY --from=build /app .
# 맵과 기획 자료(C07)는 어셈블리에 들어 있지 않다. 서버가 /app 에서 위로 올라가며 data/maps 를 찾으므로
# /app/data 에 두면 그대로 읽힌다. 마이그레이션 스크립트(O03)는 마이그레이터 컨테이너만 필요해 여기 담지 않는다.
COPY --from=build /src/data ./data

# 설정은 전부 환경변수로 넣는다(12-factor). 이미지에는 기본값(appsettings.json)만 들어 있다.
ENV DOTNET_gcServer=1

# 컨테이너를 멈출 때 도커가 SIGTERM 을 보내고 .NET 호스트가 그것으로 정상 종료(O01)를 시작한다.
# 접속자를 저장하고 lease 를 반납할 시간을 주려면 docker stop 의 기본 10초로는 모자라다 —
# compose 의 stop_grace_period 로 늘린다.
ARG ENTRY_DLL
ENV ENTRY_DLL=${ENTRY_DLL}
# exec 로 실행해야 PID 1 이 dotnet 이 되고 SIGTERM 이 셸에 먹히지 않는다.
ENTRYPOINT ["sh", "-c", "exec dotnet ${ENTRY_DLL}"]
