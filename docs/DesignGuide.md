# RelayTerm 디자인 가이드

테마는 **같은 자리에 있는 같은 기능**을 다르게 표현한다. 예를 들어 전술 콘솔에서는 조준선 아이콘과 레이더, 각진 버튼으로 주제를 전달한다. 사용자는 기존 위치에서 SSH에 연결하고 같은 단축키로 탭을 전환한다. 실제 명령, 접속 대상, 경고와 확인 문구는 앱이 관리한다.

## 1. 테마를 추가하고 수정하기

1. **보기 → 테마 → 테마 폴더 열기**를 누른다. 일반판은 `%APPDATA%\RelayTerm\Config\Themes`, 포터블판은 실행 파일 옆 `Themes`가 열린다.
2. [뱅가드 전술 콘솔](Vanguard.json)을 이 폴더로 복사한다. 기본 테마를 바탕으로 시작하려면 실행 파일 옆 `Themes`에서 JSON 하나를 복사하고 **파일명과 내부의 `name`을 모두** 바꾼다.
3. **보기 → 테마 → 테마 새로 고침**을 누른 후 원하는 이름을 선택한다. 실행 중 수정할 때는 저장 후 새로 고침을 누르면 현재 테마도 다시 적용된다. 시작할 때도 목록을 읽는다.
4. 삭제하려면 다른 테마를 선택한 후 사용자 JSON과 같은 이름의 PNG를 치우고 새로 고침한다. 기본 파일을 직접 수정했다면 원본을 복원하거나 해당 파일을 폴더 밖으로 옮겨 내장본으로 돌아간다.

### 최소 예제

아래 내용을 UTF-8로 `Aurora.json`에 저장한다. 매트릭스의 어두운 화면에 일반 트리와 번개 아이콘을 쓰고, 문자 비를 청록색으로 바꾼다.

```json
{
  "version": 1,
  "name": "오로라",
  "style": "Matrix",
  "appearance": {
    "uiFont": "Segoe UI",
    "treeIcons": "Classic",
    "numberedTabs": false,
    "mark": "Bolt",
    "round": 5,
    "welcome": "Rain"
  },
  "colors": {
    "AccentFill": "#66F5DE",
    "OnAccent": "#04201E",
    "RainTail": "#168D95",
    "RainBody": "#56ECE7",
    "RainHead": "#DEFFFA",
    "RainGlow": "#36D6CC"
  }
}
```

### 주제를 잡는 방법

먼저 시작 화면의 한 가지 장면, 도구 모양, 강조색의 역할을 정한다. [뱅가드](Vanguard.json)는 전술 지도에서 가져온 원과 눈금을 시작 화면에만 크게 쓰고, 평소에는 상단 조준선과 얇은 주황선, 사선 버튼으로 그 주제를 이어 간다. 밝은 폼에는 짙은 주황색 글자를 쓰고 어두운 터미널에는 밝은 주황색을 쓴다. 경고는 빨간색과 설명 문구로 구별한다.

![뱅가드 예제를 적용한 RelayTerm 시작 화면과 테스트용 세션 목록](Vanguard-preview.png)

위 그림은 미리보기다. 레이더는 앱이 그리므로 뱅가드를 설치할 때는 JSON만 복사하면 된다.

**자비스 · J.A.R.V.I.S.**는 실행 파일 옆 `Themes`의 `Jarvis.json`과 `Jarvis.png`를 함께 사용한다. 청록색 계기판과 금색 눈금의 색을 버튼과 폴더 아이콘에도 사용한다. 직접 변형할 때는 두 파일을 같은 새 이름으로 복사하고 JSON의 `name`도 바꾼다. `appearance.welcome`이 `Reactor`이면 세 링이 바깥쪽부터 시계 방향 36초, 반시계 방향 22초, 시계 방향 60초에 한 바퀴씩 돌고 중앙 빛은 4.8초 주기로 변한다. `Image`로 바꾸면 같은 그림이 정지한다.

**회전 영역**은 정사각형 PNG를 1200 × 1200으로 환산한 좌표를 쓴다. 왼쪽 위를 기준으로 중심은 (722, 539)이며 반지름 241~319, 184~241, 121~174 구간이 각각 회전한다. 숫자, 글자, 배선은 이 구간을 피해 배치한다. 직사각형 그림은 정지 상태로 표시한다. 창을 최소화하거나 탭을 열면 일시 정지하고, 테마를 바꾸면 애니메이션을 해제한다.

![자비스 테마의 원형 계기판과 세션 목록](Jarvis-preview.png)

| 기본 파일 | 바탕 스타일 | 기본 표현 |
| --- | --- | --- |
| `Enterprise.json` | `Enterprise` | 솔루션 UI, 밝은 폼, 남색 메뉴, 둥근 모서리 |
| `Cyberpunk.json` | `Cyberpunk` | 사이버펑크, 사선 모서리, 기울인 브랜드, 도시 야경 |
| `Matrix.json` | `Matrix` | 매트릭스 CLI, 고정폭 트리, 대괄호 탭 번호, 문자 비 |

## 2. JSON 파일 규칙

- 필수 항목은 숫자 `version` 1, 메뉴 표시명 `name`, 바탕 스타일 `style`이다. 키와 스타일 값의 대소문자를 지킨다. 선택 항목 `appearance`, `colors`, `ansi`는 생략할 수 있다. 빠진 값은 해당 스타일의 **실행 파일 내장본**에서 가져온다. 사용자 파일 간 참조는 없다.
- 파일명에서 `.json`을 뺀 부분이 저장 ID다. 한글을 포함한 문자, 숫자, 하이픈, 밑줄로 1~48자를 쓴다. ID를 유지하면 표시명을 바꿔도 선택이 유지된다. 표시명은 앞뒤 공백과 제어 문자 없이 한 줄 1~28자다. ID와 표시명은 대소문자를 무시하고 각각 고유해야 한다.
- 기본 파일 세 이름은 예약되어 있다. 실행 파일 옆의 기본 JSON은 같은 `style`만 받는다. 일반판도 실행 파일 옆의 추가 JSON을 읽으며 사용자 폴더의 추가 파일이 우선한다. 하위 폴더는 검색하지 않는다.
- JSON 하나는 32 KiB 이하, 기본 세 개를 제외하고 폴더당 최대 64개를 읽는다. 주석, 끝 쉼표, 중복 키, 정의되지 않은 항목, 잘못된 자료형과 연결 파일을 피한다. 편집 중에는 `.tmp`로 저장하고 검토 후 확장자를 바꾸면 불완전한 파일을 읽는 일을 줄일 수 있다.
- 포터블판을 옮길 때는 `Config\Theme.txt`와 사용자 JSON·PNG를 함께 옮긴다. 개인 배경에 민감한 정보가 있는지 확인하고 공유할 때는 배포 권한이 있는 그림만 사용한다.

### 모양과 효과 · `appearance`

| 항목 | 허용값과 적용 범위 |
| --- | --- |
| `uiFont`, `treeFont` | 각각 앱과 세션 목록에 `Segoe UI`, `Bahnschrift`, `Consolas`, `Cascadia Mono`, `Malgun Gothic` 중 하나를 사용한다. 한글에는 맑은 고딕 대체 글꼴이 적용된다. 셸 글꼴과 확대율은 그대로 유지한다. |
| `brand` | `RelayTerm`, `RELAYTERM`, `RELAYTERM  //`, `RELAYTERM  »`, `[RelayTerm]` 중 하나. 기호 앞에는 공백 두 칸을 둔다. |
| `italic`, `numberedTabs` | 각각 브랜드 기울임과 탭 번호의 대괄호 표기를 `true` 또는 `false`로 설정한다. |
| `round`, `cut` | 각각 0~8 정수. 공용 모서리 반경과 버튼·탭·브랜드의 사선 길이. 사선이 있는 컨트롤에서는 `cut`이 우선한다. |
| `scrollRadius`, `scrollCut` | 각각 0~5, 0~3 정수. 스크롤 손잡이 윤곽만 바꾼다. |
| `titleStripe` | 0~3 정수. 메뉴 바 아래 강조선 두께. 0이면 숨긴다. |
| `treeIcons` | `Classic`, `Console`, `Branch`, `Target`. `Branch`는 문자로 펼침 상태와 가지를 표시한다. |
| `mark` | 창 아이콘과 상단 로고에 `Prompt`, `Bolt`, `Aim`, `Code` 중 하나를 쓴다. 탐색기의 실행 파일 아이콘은 고정이다. |
| `welcome` | `None`은 장식 없음, `City`는 도시, `Rain`은 문자 비, `Radar`는 전술 지도, `Image`는 정적 PNG, `Reactor`는 자비스 규격의 회전 계기판이다. 트리와 독립적으로 선택한다. |

**내 그림 사용하기** — `Aurora.json`이라면 같은 폴더에 `Aurora.png`를 두고 `"welcome": "Image"`로 바꾼다. 실제 PNG 한 장만 사용하며 4 MiB 이하, 가로·세로 각각 최대 2048 px로 제작한다. 오른쪽에 주제를 배치하고 왼쪽에 여백을 둔다. 앱은 가로세로 비율을 유지하고 왼쪽을 흐리게 처리한다. 작은 창에서 글자와 겹치지 않게 그림에 안내문이나 버튼을 그리지 않는다. 외부 URL, 다른 파일 경로, XAML, 스크립트, 사용자 폰트 파일은 읽지 않는다.

### 색상 사전 · `colors`

모든 값은 불투명한 `#RRGGBB`다. 같은 행의 배경과 글자를 함께 검토한다. **자동 검사**는 아래 다섯 쌍의 명암비가 각각 4.5:1 이상인지 확인한다. 나머지는 실제 화면의 사용 상태별로 확인한다.

| 역할 | 키 |
| --- | --- |
| 기본 화면과 메뉴 · 자동 검사 | `Surface` / `Ink` |
| 메뉴 바 · 자동 검사 | `TitleBar` / `TitleInk` |
| 선택 행·메뉴 · 자동 검사 | `Selection` / `SelectedInk` |
| 주요 버튼·아이콘 · 자동 검사 | `AccentFill` / `OnAccent` |
| 실제 터미널 · 자동 검사 | `TerminalBackground` / `TerminalForeground` |
| 폼과 구분선 | `Panel`, `PaneHead`, `FieldBackground`, `Line`, 보조 글자 `Mute`, 마우스를 올린 배경 `Hover` |
| 강조와 안내 | 강조 글자·포커스 테두리 `Teal`, 링크 `Link`, 폴더 `Folder`, 오류·삭제 `Danger`, 안내 `Notice` / `NoticeInk` |
| 상단 브랜드와 하단 상태 | `Brand` / `BrandInk`, `Footer` / `FooterInk`, 연결 표시 `Signal` |
| 스크롤 손잡이 | 기본 `ScrollGrip`, 마우스를 올렸을 때 `ScrollHover`, 끌 때 `ScrollDrag` |
| 일반 탭과 분할 탭 | 띠 `TabStrip`, 숨김 `TabIdle`, 분할 표시 `TabVisible`, 글자 `TabInk` |
| 활성 탭 | `TabActive` / `TabSelectedInk`, 실행 표시 `TabActiveSignal` |
| 터미널 주변 UI | 제목·카드 `TerminalInk`, 강조 `TerminalAccent`, 경계 `TerminalLine`, 오류 `TerminalError` |
| 선택 영역과 문자 비 | 터미널 선택 배경 `TerminalSelection`, 꼬리부터 머리까지 `RainTail`, `RainBody`, `RainHead`, 빛 번짐 `RainGlow` |

`ansi`는 `colors`와 같은 깊이의 배열이다. 지정하려면 검정, 빨강, 초록, 노랑, 파랑, 자홍, 청록, 흰색 순으로 보통 8색과 같은 순서의 밝은 8색을 모두 넣는다. 터미널에서 프로그램이 직접 지정하는 RGB는 별도로 보일 수 있다.

### 오류 복구

새로 고침하면 오류가 있는 파일을 최대 다섯 건까지 표시한다. 잘못된 사용자 JSON은 목록에서 빠진다. 기본 파일이 손상되면 같은 스타일의 내장본을 사용한다. 선택 ID가 없으면 솔루션 UI로 돌아간다. 그림만 읽지 못하면 장식을 생략한다. 파일을 고친 후 새로 고침하고 원하는 이름을 다시 선택한다. 메뉴가 잘 보이지 않으면 앱을 닫고 사용자 파일을 폴더 밖으로 옮긴 뒤 다시 시작한다. 세션 파일과 키를 지울 필요가 없다.

## 3. 새 화면을 만드는 개발자 규칙

### 공통 골격과 수치

- 메인 창의 현재 기본 크기는 1320 × 860, 최소 크기는 890 × 580이다. 단위는 WPF DIP다. 위에서부터 메뉴 35, 빠른 연결 51, 가변 작업 영역, 분할선 5, 명령 창, 상태 바 27 구조를 유지한다. 새 패널을 열 때 세션 트리, 터미널, 명령 창의 크기 조절과 숨김을 보존한다.
- 새 창에는 `UiFont`, 본문 13, 보조 정보 12, 구역 제목 14와 SemiBold를 우선 적용한다. `UseLayoutRounding="True"`와 `TextOptions.TextFormattingMode="Display"`를 사용한다. 아이콘은 공용 `Glyph`, 작은 도구 버튼은 `Small`을 사용하고 이름과 도구 설명을 제공한다.
- 폼은 `SessionDialog.xaml`을 기준으로 좌우 22, 라벨 위 13·아래 6, 입력 높이 34, 버튼 간격 8, 하단 동작 영역 안쪽 22 × 13을 우선 사용한다. 긴 번역이나 배율 변화에 대응하도록 새 컨트롤에는 고정 높이보다 `MinHeight`를 권장한다.
- `Grid`의 `Auto`와 `*`로 제목·동작 영역과 가변 본문을 나눈다. 긴 본문만 세로로 스크롤하고 확인·취소는 계속 보이게 둔다. 설명·오류는 줄바꿈하고 경로나 탭 이름은 말줄임과 전체 경로 도구 설명을 함께 쓴다. 가로 `StackPanel`에 가변 길이 텍스트를 무제한 추가하지 않는다.
- 저장·연결 같은 주요 동작에 `Accent`를 사용한다. 삭제·덮어쓰기는 `Danger`와 구체적인 동작명, 대상 확인을 함께 제공한다. 색만으로 선택, 연결, 실패를 구분하지 않는다. 키보드 포커스와 Tab 순서, Enter·Esc, 비활성 상태를 검토한다.

### 리소스와 동작

`App.xaml`의 `Field`, `Accent`, `Small`, `Card`, `Glyph`와 전역 `MenuStyles.xaml`, `ScrollStyles.xaml`을 재사용한다. 폼은 창 리소스에 `DialogStyles.xaml`을 병합한다. 공용 스타일은 정적으로 참조하고 테마에 따라 달라지는 값은 동적으로 참조한다.

```xml
<Grid Background="{DynamicResource Surface}">
  <Grid.RowDefinitions>
    <RowDefinition Height="Auto"/>
    <RowDefinition Height="Auto"/>
  </Grid.RowDefinitions>
  <TextBlock Text="표시 이름" Foreground="{DynamicResource Ink}" Margin="0,13,0,6"/>
  <Border Grid.Row="1" Style="{StaticResource Field}" MinHeight="34" Padding="7,0">
    <TextBox AutomationProperties.Name="표시 이름"/>
  </Border>
</Grid>
```

- C#으로 만든 요소에는 `label.SetResourceReference(TextBlock.ForegroundProperty, "Mute")`처럼 리소스를 연결한다. 직접 그리는 탭, 아이콘, 네이티브 터미널처럼 값을 복사해야 하는 경우 테마 전환과 같은 ID 새로 고침 양쪽에서 다시 적용한다. 이전 브러시를 캐시하지 않는다.
- 테마로 창 크기, 컨트롤 순서, 클릭 범위, 명령 내용, 단축키, 포커스 이동, 인증·전송 상태를 바꾸지 않는다. 장식은 `IsHitTestVisible="False"`와 경계 잘라내기를 적용한다. 터미널 위에 장식을 덮지 않는다. 애니메이션은 탭을 열거나 최소화하거나 화면에서 사라지면 멈춘다.
- 테마 전환은 리소스와 렌더러만 갱신한다. SSH·PTY 연결, 현재 탭, 분할 배치, 터미널 확대율, 입력 중인 명령, 세션 선택을 보존한다. 숨긴 탭과 아직 준비되지 않은 렌더러도 확인한다.
- 새 색은 역할이 맞는 키가 없을 때만 추가한다. 기본 JSON 세 개에 같은 키와 안전한 값을 추가하고 이 표와 `ThemeTests.cs`를 갱신한다. 기존 사용자 파일에 없는 키는 바탕 스타일에서 채운다. 기존 이름과 자료형을 임의로 바꾸지 않는다.
- 모양 옵션은 `ThemeAppearance.cs`의 허용 목록과 범위, `ThemeManager.cs`의 리소스 연결, 필요시 `ThemeArtwork.cs`까지 함께 수정한다. JSON의 임의 키를 WPF 리소스나 실행할 코드로 해석하지 않는다. 배포 파일은 프로젝트와 배포 스크립트에서 명시적으로 지정한다.

## 4. 변경 후 점검표

- [ ] 세 기본 테마와 자비스, 뱅가드에서 최소·기본·최대 창, Windows 배율 100%·125%·150%·200%를 확인한다. 긴 한글과 영문, 빈 목록과 긴 목록, 좁은 패널에서 잘림·겹침·접근 불가 버튼을 확인한다.
- [ ] 메뉴·팝업·대화상자·SFTP·검색·명령 입력에서 기본, 마우스 올림, 누름, 선택, 비활성, 키보드 포커스와 오류 상태를 확인한다. 작은 글자는 명암비 4.5:1 이상을 목표로 한다. 스크롤 손잡이를 양방향으로 끝까지 끌어 본다.
- [ ] 탭 없음, 단일, 2분할, 4분할, 숨김 탭에서 전환한다. 실제 셸 출력과 선택 영역, ANSI 16색, 활성 탭과 다른 탭의 구분, 확대율, 명령 입력과 세션 상태를 확인한다.
- [ ] 같은 ID 수정, 파일 삭제, 잘못된 키·색·크기·이미지, 재시작, 실행 파일만 교체한 상황을 확인한다. 사용자 테마가 배포물에 섞이지 않는지 확인한다.
- [ ] Windows에서 저장소 루트 기준으로 아래 검사를 실행한다. UI 테스트는 격리된 포터블 설정과 로컬 CMD를 사용한다. 자동 테스트가 모든 배율과 장치의 시각 검사를 대신하지는 않는다.

```powershell
dotnet build RelayTerm -c Release
dotnet run --project RelayTerm.Tests -c Release
dotnet run --project RelayTerm.UiTests -c Release
```
