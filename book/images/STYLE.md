# 그림 스타일 규약

책의 모든 SVG는 이 규약을 따른다. 기존 `docs/assets/aoi-sector-movement.svg`와 같은 결이다.

## 공통

- 흰 배경 위에 둔다(다크 모드에서도 읽히도록 `<rect width="100%" height="100%" fill="#ffffff"/>`를 맨 뒤에 깐다).
- 루트: `<svg xmlns="http://www.w3.org/2000/svg" width="W" height="H" viewBox="0 0 W H" role="img" aria-labelledby="title description">` 와 `<title>`, `<desc>` 필수. 폭은 960~1440.
- 글꼴: `font-family: "Segoe UI", "Noto Sans KR", sans-serif`. 제목 28~30px 700, 본문 14~16px, 보조 12~13px `#475569`. 글자가 상자 밖으로 넘치지 않게 한다(한글 한 글자 ≈ 글자 크기의 1.0배 폭으로 계산).
- 외부 폰트·이미지·스크립트 금지. 한 파일 안에서 끝난다.
- 파일 이름: `chNN-주제.svg` (예: `ch10-admission-flow.svg`). 장 폴더 밖 `book/images/`에 둔다.

## 색 (역할별)

| 역할 | 채움 | 선/글자 |
| --- | --- | --- |
| 클라이언트 | `#e0f2fe` | `#0369a1` |
| Login / Gateway (공개 진입점) | `#dcfce7` | `#15803d` |
| Field / 게임 상태 | `#fef3c7` | `#b45309` |
| DBWorker / MySQL | `#ede9fe` | `#6d28d9` |
| Redis | `#fee2e2` | `#b91c1c` |
| 보조·일반 | `#f1f5f9` | `#475569` |
| 강조 흐름(화살표) | — | `#2563eb` |
| 실패·거절 | `#fff1f2` | `#e11d48` |

서버 색은 책 전체에서 같은 서버에 같은 색을 쓴다.

## 도형

- 서버·저장소: 둥근 사각형(rx 10), 선 2px. 이름은 굵게, 아래에 한 줄 설명.
- 화살표: `marker`로 머리를 달고 선 2px. 요청은 실선, 응답은 점선(`stroke-dasharray="6 4"`).
- 단계 번호: 지름 24px 원 안에 흰 숫자.
- 한 그림은 한 가지 이야기만 한다. 요소가 15개를 넘으면 나눈다.

## 애니메이션

- SMIL(`<animate>`, `<animateMotion>`, `<set>`)이나 CSS `@keyframes`만 쓴다. GitHub에서 `![설명](images/x.svg)`로 재생되는 것만 쓴다.
- 길이 6~12초, 무한 반복. 첫 프레임만 봐도 그림이 이해돼야 한다(정지 상태에서도 의미가 있게).
- 움직이는 것은 "시간이 핵심인 것"(패킷, 토큰, 틱 진행)만. 장식용 움직임 금지.
- 시작 시점을 `begin="0s"`로 맞추고, 반복 구간 끝에서 처음으로 자연스럽게 돌아오게 한다.

## Mermaid

- 흐름 `flowchart`, 순서 `sequenceDiagram`, 상태 `stateDiagram-v2`, 표 구조 `erDiagram`만 쓴다.
- 노드 이름에 한글을 쓴다. 줄바꿈은 `<br/>`. 한 다이어그램 노드 12개 이하.
- 렌더링 확인: 문법 오류가 있으면 GitHub에서 그림 대신 오류 상자가 보인다. 쓰고 나서 `mmdc`(mermaid-cli)가 있으면 검사하고, 없으면 문법을 직접 다시 읽는다.

## 검증

- SVG는 `python -c "import xml.dom.minidom,sys; xml.dom.minidom.parse(sys.argv[1])" 파일`로 XML 유효성을 확인한다.
- 가능하면 Chrome으로 열어 글자 넘침을 눈으로 확인한다.
