# MultiPlayer

Windows용 심플 고화질 동영상 플레이어 (**Single Mode + YouTube Multi-View + Holodex 연동**).  
`.NET 10 LTS`, **WinUI 3**, **`libmpv` (D3D11 Composition)**, **`yt-dlp`**, **WebView2** 기반으로 제작되었습니다.

---

## 주요 기능

### 1. 고화질 단일 동영상 플레이어 (Single Mode)
- **광범위한 포맷 & 무손실 재생:** `libmpv` (FFmpeg 기반)로 H.264, HEVC, AV1, VP9, ProRes, FFV1, MKV/MP4/MOV/AVI/WebM/TS 및 FLAC, ALAC, WAV/PCM, DSD, TrueHD, DTS-HD MA, Opus 지원
- **D3D11 Composition 렌더링:** `vo=gpu-next` + `d3d11-output-mode=composition`을 WinUI 3 `SwapChainPanel`에 직접 바인딩하여 Airspace 충돌 없이 Acrylic 플로팅 컨트롤(OSC)과 오버레이 합성
- **하드웨어 가속 & HDR:** D3D11VA / NVDEC / 자동 / 소프트웨어 전환, `Spline36` / `EWA Lanczos` 스케일러, HDR 자동 톤매핑 및 패스스루, 1080i 방송 녹화본용 **디인터레이싱(`D`)** 지원
- **자막 & 스타일 (MPC-BE 수준):** `.smi`(컬러 `<font color>` 보존), `.sami`, `.srt`, `.ssa`, `.ass`, `.lrc`, `.vtt`, `.sub`/`.idx`, `.sup`/`.pgs` 전 포맷 지원(`FileLoaded` 이벤트 기반 무경합 자동 로드 및 CP949/UTF-8 자동 변환), **이중 자막(상단 보조 자막 `secondary-sid`) 동시 표시**, 설정에서 글꼴·굵게(Bold)·크기·테두리 두께(px)·그림자·색상·배경 박스·위치 지정, `<` / `>` 키로 재생 중단 없는 실시간 자막 싱크 조절(`±100ms`, `Ctrl+<`/`>` `±500ms`)
- **오디오 출력 장치 & 비트스트림:** 앱 내 **오디오 출력 장치(스피커/헤드셋/DAC/HDMI) 직접 선택**, **HDMI/S/PDIF 비트스트림 패스스루**(AC3/EAC3/DTS/TrueHD/DTS-HD), WASAPI Exclusive 실패 시 Shared 자동 복구
- **재생 편의 & 일반 플레이어 안정성:** **단일 인스턴스(탐색기 더블클릭 시 기존 창에서 즉시 열기)**, **재생 중 모니터 꺼짐/절전 자동 방지**, 단일 파일 열기 시 **같은 폴더 내 다음 화 자동 플레이리스트 구성(자연 정렬 `1화→2화→10화`, `PgUp`/`PgDn`)**, 시작 시 Holodex 첫 화면 표시 ON/OFF 설정, 동영상 확장자 자동 연결 및 전용 미디어 파일 아이콘(`MediaFile.ico`)·탐색기 우클릭(`MultiPlayer로 재생`), 구간 탐색, 프레임 이동(`.` / `,`), 배속(`0.25x~4.0x`, 피치 보정), A-B 구간 반복(`L`), 회전/좌우 반전/비율, 무손실 PNG 스크린샷(`S`), 마지막 위치 이어보기, 항상 위, 재생 통계 HUD(`Tab` / `Ctrl+J`)

### 2. 우클릭 그리드 피커 & 멀티뷰 (최대 9분할)
- **구글 시트형 4×4 그리드 피커:** 우클릭 메뉴의 `화면 분할 ▸`에 마우스를 올리면 우측 서브 팝업으로 4×4 매트릭스가 표시됩니다(`열 × 행 ≤ 9` 자동 검증 + 하단 `직접 입력`으로 `1×5`~`9×1` 특수 비율 지원).
- **끊김 없는 연속 전환:** 단일 재생 중 `2×2`·`3×1`·`3×3`으로 분할해도 기존 1번 셀 영상이 중단 없이 이어지며, `1×1` 선택 또는 1개 셀만 남으면 단일 모드로 자동 복귀합니다.
- **드래그&드롭 위치 변경 & 리사이즈:** 멀티뷰 셀을 다른 셀로 드래그해 재생 끊김 없이 위치를 교체할 수 있으며, 셀 경계선 스플리터로 크기 비율을 미세 조정할 수 있습니다.
- **셀 단위 제어:** 호버 시 상단 미니 툴바(URL/파일/홀로덱스, 개별 볼륨 0~200%, Mute, Solo, 100% 단독 확대/복귀, 닫기) 및 포커스 셀 액센트 테두리 제공.

### 3. YouTube 하이브리드 엔진 & 실시간 채팅 패널
- **4종 `IMediaPane` 아키텍처:** `LocalMpvPane`, `YtDlpMpvPane`, `WebView2EmbedPane`, `EmptySlotPane`
- **병목 제어 & 장애 격리:** `yt-dlp` 동시 추출 큐(최대 3개)로 HTTP 429 방지, 분할 재생 시에도 기본 최고 해상도(1080p/1440p/4K) 우선 재생(설정에서 수동 상한 선택 가능), 봇 체크/멤버십 제한/추출 실패 시 해당 셀만 공식 `WebView2` 임베드로 자동 전환(`Web` 배지 표시)
- **오른쪽 도킹 YouTube 채팅/댓글 패널 (`C`):** 영상 우측에서 실시간 채팅과 일반 영상 댓글 탭을 전환할 수 있으며, 영구 WebView2 프로필을 통한 **Google 로그인 세션 유지**를 지원합니다. 멀티뷰에서는 포커스한 셀의 채팅창으로 자동 동기화됩니다.

### 4. Holodex 연동 (API v2 + 웹 모드 하이브리드)
- **시작 화면 & 상단 빠른 전환:** 앱 실행 시 Holodex 화면이 자동으로 열리며, 좌측 상단의 **`파일`**·**`Holodex`**·**`Nijidex`** 버튼으로 언제든 로컬 파일을 열거나 Holodex(Hololive) / Nijidex(Nijisanji) 화면으로 즉시 전환할 수 있습니다(`Esc` / 마우스 뒤로가기 지원).
- **로컬 방송/방송인 숨기기:** Holodex 웹 모드 카드의 세로 **`⋮`** 메뉴(또는 API 모드 카드 우클릭)에서 특정 방송이나 방송인을 로컬로 숨기고 상단 **`숨김 관리`**에서 언제든 복원할 수 있습니다.
- **빈 스플릿 셀 3버튼 (`방송목록` / `유튜브 링크` / `로컬`):** 예를 들어 `3×3` 분할 후 5번 셀에서 `방송목록`을 누르면 마지막으로 선택한 덱스(`Holodex` 또는 `Nijidex`)가 유지된 새 창(`셀 #5 방송 선택`)이 열리고, 방송을 선택하면 정확히 5번 셀에 재생됩니다.
- **API 키 선택 지원:** [Holodex API v2](https://docs.holodex.net/)의 `X-APIKEY`를 입력하면 네이티브 카드 그리드(**API 모드**)로 동작하며, 키 없이도 **웹 모드(`holodex.net`)**로 즉시 클릭 재생이 가능합니다.
- **GitHub 신버전 자동 확인:** 앱 실행 시(또는 우클릭 `업데이트 확인`) GitHub Releases의 최신 버전을 확인하고 다운로드 팝업을 표시합니다.

### 5. 오디오 믹싱 & 프리셋
- **WASAPI 자동 전환:** 단일 모드에서는 WASAPI Exclusive(비트퍼펙트) 또는 Shared 선택 가능하며, 멀티뷰(2~9분할) 전환 시 장치 충돌 방지를 위해 자동으로 **WASAPI Shared (`Shared Mix`)**로 전환됩니다.
- **동시 음성 출력 보정:** `lavfi` **Soft Limiter**(`alimiter`) + 완만한 멀티뷰 자동 게인 보정 + 셀별 볼륨(0~200%)/Mute/Solo + 2분할 좌/우 스테레오 패닝 지원.
- **멀티뷰 프리셋:** 현재 그리드 비율, 셀별 URL/로컬 경로, 볼륨/Mute/Solo 상태를 JSON으로 저장·복원합니다.

### 6. 모바일 네이티브 앱 (Android Kotlin + iOS SwiftUI)
로컬 동영상 플레이어 기능을 제외한 **모바일 전용 YouTube / Holodex / Nijidex 멀티뷰 & 실시간 채팅 앱**을 네이티브로 함께 제공합니다.
- **Android (`mobile/android/`):** Kotlin + Jetpack Compose (Material 3 Dark) + Media3 ExoPlayer (`handleAudioFocus = false` 동시 오디오 믹싱)
- **iOS (`mobile/ios/`):** Swift + SwiftUI (Modern Dark) + `AVAudioSession(.mixWithOthers)` + 다중 `AVPlayer` 동시 오디오 믹싱 (SideStore / AltStore / TrollStore용 무서명 `.ipa` 및 선택적 Internal TestFlight 지원)
- **바형 스마트폰 (최대 2분할 상/하):** 각 방송의 **`채팅`** 버튼을 누르면 하단에 YouTube 채팅/댓글 창이 열립니다. **하단 방송의 채팅을 열면 해당 방송이 상단으로 이동**하고, **`×`** 버튼으로 닫으면 다시 하단으로 복귀하며 **상/하 어느 방송에서 채팅하든 두 방송의 음성은 끊김 없이 동시 출력**됩니다.
- **폴드 펼침 / 태블릿 (최대 4분할 2×2):** 1~3분할 시 **빈 공간에 채팅창이 자동 노출**되며, 각 방송의 `채팅` 버튼으로 채팅 대상을 즉시 전환할 수 있습니다(4분할 시 우측 도킹 채팅 패널 토글).
- **설정 → Google 로그인:** 영구 WebView 쿠키 세션으로 Google 로그인을 지원하여 실시간 채팅 및 댓글 작성이 가능합니다.
- **자동 빌드 (GitHub Actions):** `.github/workflows/build-android.yml` (`.apk`) 및 `.github/workflows/build-ios.yml` (SideStore `.ipa`)에서 자동으로 빌드·아티팩트 업로드됩니다.

---

## 단축키

| 단축키 | 동작 |
|---|---|
| `Space` / `Shift+Space` | 포커스 셀 재생·일시정지 / 전체 셀 재생·일시정지 |
| `←` / `→` (`Shift` 함께) | 구간 탐색 (기본 5초 / 크게 30초) |
| `.` / `,` | 다음 프레임 / 이전 프레임 이동 |
| `<` / `>` (`Ctrl` 함께) | 자막 싱크 `-100ms` / `+100ms` (`±500ms`, 재생 중단 없음) |
| `PgUp` / `PgDn` | 같은 폴더(재생목록) 이전 파일 / 다음 파일 |
| `D` | 디인터레이싱 켜기 / 끄기 |
| `↑` / `↓` | 포커스 셀 볼륨 조절 (0~200%) |
| `M` | 포커스 셀 음소거 토글 |
| `Enter` / 더블클릭 | 전체화면 토글 |
| `Esc` / 마우스 뒤로가기(`XButton1`) | 전체화면 해제 → 단일 재생 중 Holodex 이전 화면으로 복귀 |
| `Ctrl+O` / `Ctrl+U` / `Ctrl+H` | 로컬 파일 열기 / YouTube URL 열기 / Holodex 방송 선택 |
| `1` ~ `9` | 멀티뷰 셀 포커스 이동 (채팅창 자동 동기화) |
| `C` | 오른쪽 YouTube 채팅/댓글 패널 토글 |
| `Tab` / `Ctrl+J` | 재생 통계 오버레이 토글 |
| `L` | A-B 구간 반복 설정·해제 |
| `S` | 무손실 PNG 스크린샷 저장 |
| `[` / `]` | 재생 속도 감소 / 증가 (`0.25x ~ 4.0x`) |

---

## 프로젝트 구조

```text
multi/
├── MultiPlayer.sln
├── Directory.Build.props
├── scripts/
│   └── fetch-third-party.ps1        # libmpv-2.dll, yt-dlp.exe 다운로드 스크립트
├── third_party/
│   └── versions.json                # 고정 버전 매니페스트
├── src/
│   ├── MultiPlayer.Core/            # 도메인 모델, IMediaPane, LayoutGridModel, 오디오 정책, Holodex API v2, JSON 저장소, i18n
│   ├── MultiPlayer.Engine/          # libmpv P/Invoke 래퍼, lavfi 오디오 필터, yt-dlp 동시 추출 큐
│   └── MultiPlayer.App/             # WinUI 3 앱, 4종 패인, OSC, 그리드 피커, 멀티뷰 호스트, 채팅/Holodex 패널
├── mobile/
│   ├── android/                     # Kotlin + Jetpack Compose + Media3 ExoPlayer 멀티 오디오 앱
│   └── ios/                         # Swift + SwiftUI + AVPlayer 멀티 오디오 앱 (XcodeGen + SideStore IPA)
├── .github/workflows/
│   ├── build-android.yml            # Android APK 자동 빌드
│   └── build-ios.yml                # iOS SideStore IPA (+ 선택적 Internal TestFlight) 자동 빌드
└── tests/
    └── MultiPlayer.Core.Tests/      # xUnit 단위·통합 테스트
```

---

## 요구 사항 및 빌드 방법

### 사전 준비
- **OS:** Windows 10 (19041 이상) / Windows 11 (x64)
- **SDK:** [.NET 10 LTS SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- **런타임:** Microsoft Edge WebView2 Runtime (Windows 11 기본 내장)

### 1. 서드파티 네이티브 바이너리 준비
`libmpv-2.dll`과 `yt-dlp.exe`는 저장소에 포함되지 않습니다. 아래 스크립트를 실행해 [third_party/versions.json](third_party/versions.json)에 고정된 버전을 내려받으세요.

```powershell
pwsh -ExecutionPolicy Bypass -File .\scripts\fetch-third-party.ps1
```

### 2. 빌드 및 테스트

```powershell
dotnet restore MultiPlayer.sln -p:Platform=x64
dotnet build MultiPlayer.sln -c Release -p:Platform=x64
dotnet test tests\MultiPlayer.Core.Tests\MultiPlayer.Core.Tests.csproj -p:Platform=x64
```

빌드된 실행 파일은 다음 경로에 생성됩니다:
`src\MultiPlayer.App\bin\x64\Release\net10.0-windows10.0.22621.0\win-x64\MultiPlayer.App.exe`

---

## 라이선스 및 고지 사항

- 본 프로젝트는 **GNU General Public License v3.0 ([LICENSE](LICENSE))** 하에 배포됩니다.
- 서드파티 구성 요소의 라이선스 상세 정보는 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)를 참고하세요.
- **면책 고지:** 본 소프트웨어는 범용 미디어 재생 및 웹 임베드 뷰어 도구이며, YouTube·Google·Holodex·COVER Corp.·ANYCOLOR Inc.와 공식적인 제휴·보증·후원 관계가 없습니다. 사용자는 각 외부 서비스의 이용약관(ToS)과 관련 저작권법을 준수할 책임이 있으며, 필요 시 설정에서 **공식 WebView2 임베드 기본 모드**를 활성화할 수 있습니다.
