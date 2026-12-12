# AI Shot Renderer 개발 로그

## 0단계. 준비와 계획 (2026-12-12)

### 요청한 것

- Unity용 `.gitignore` 작성과 `git init` (push 없음)
- `CLAUDE.md`, `docs/dev-log.md` 작성
- `workflow_api.json`에서 입력 이미지·긍정 프롬프트·시드·control_strength 위치 정리
- ComfyUI 접속 포트 확인 (8188 또는 8000)
- 코드 작성 전에 계획 제시

### AI가 만든 것

- `.gitignore`, `CLAUDE.md`, `docs/dev-log.md`
- 로컬 Git 저장소 (커밋 없음)
- 워크플로 값 위치 표 (`CLAUDE.md`)
- 기능 ①② 구현 계획 (대화에서 제시, 코드는 아직 없음)

### 내가 확인·수정한 것

- ComfyUI 워크플로를 직접 구성하고, 깊이 추출 노드를 빼서 깊이 이미지를 바로 받게 수정
- Unity 씬에 마네킹과 카메라 3개를 배치
- 구현 계획을 검토하고, 결과 파일이 덮어써지지 않게 이름에 날짜·시간을 붙이도록 요청

### 해결한 문제

- **포트:** 8188에서 ComfyUI 0.48.2가 응답했고 8000은 연결되지 않았다. 기본값을 8188로 정했다.
- **control_strength:** 워크플로에 같은 이름의 값이 없었다. ComfyUI의 노드 정의를 확인해 `88:87` AnimaLLLiteApply의 `strength`로 정했다.

## 1단계. 깊이 추출과 ComfyUI 연결 (2026-12-12)

상태: 완료. 업로드 오류 2건과 흰색 깊이 이미지를 수정했고, 사용자가 Unity에서 생성 버튼으로 결과 이미지 한 장이 나오는 것을 확인함.

### 요청한 것

- 기능 ① 카메라 시점의 깊이 PNG 추출
- 기능 ② ComfyUI 업로드 → 값 교체 → 실행 → 완료 확인 → 결과 받기 (비동기)
- 버튼 하나로 이미지 한 장 생성
- 결과 파일 이름에 날짜·시간을 붙여 덮어쓰기 방지

### AI가 만든 것

- `Assets/AIShotRenderer/Editor/`
  - `AIShotSettings.cs`: 서버 주소, 노드 ID, 출력 크기, 저장 폴더 설정
  - `DepthCapture.cs`, `Shaders/CopyRawDepth.shader`: 깊이 렌더링과 캐릭터 범위 정규화
  - `WorkflowTemplate.cs`: 워크플로 JSON을 메모리에서 읽고 값 교체
  - `ComfyClient.cs`: ComfyUI HTTP API 통신
  - `ShotGenerator.cs`: 전체 과정과 파일 저장
  - `AIShotWindow.cs`: 에디터 창 (`Tools > AI Shot Renderer`)
- `Packages/manifest.json`에 `com.unity.nuget.newtonsoft-json` 3.2.2 추가

AI가 확인한 것: Unity 내장 컴파일러로 Unity 밖에서 컴파일해 오류 0개. ComfyUI 실행 기록의 응답 형식이 코드가 읽는 구조와 일치.

### 내가 확인·수정한 것

- Unity에서 직접 실행해 이중 Dispose 오류, 흰색 깊이 이미지, 업로드 500 오류를 발견하고 ComfyUI 로그로 원인 추적
- 마네킹이 작게 찍혀서 카메라를 가까이 옮기고, 생성 결과에서 인물 위치·자세가 깊이 이미지와 맞는지 확인

### 해결한 문제

- **앞쪽 바닥의 밝기:** 캐릭터 범위로만 정규화하면 캐릭터보다 가까운 바닥이 모두 흰색이 된다. 밝기를 앞쪽 0.9~1.0, 캐릭터 0.2~0.9, 배경 0~0.2로 나눴다.
- **HTTP 제한:** 프로젝트의 Player 설정이 http 연결을 허용하지 않는다. 이 설정을 바꾸지 않도록 UnityWebRequest 대신 .NET HttpClient를 썼다.
- **업로드 후 NullReferenceException:** Unity에서 생성 버튼을 누르자 `MultipartContent.Dispose`에서 오류가 났다.
  - 원인: `UploadImageAsync`의 `using`과 `SendAsync`의 `HttpRequestMessage`가 같은 form을 각각 정리했다. Unity의 Mono에서는 `MultipartContent`를 두 번 Dispose하면 이 오류가 난다. 업로드 자체는 성공한 뒤였다. 사용자가 원인을 짚었고, AI가 Unity의 Mono에서 같은 오류를 재현해 확인했다.
  - 해결: `UploadImageAsync`의 `using`을 없애고 `SendAsync`만 본문을 정리하게 했다.
  - 다른 요청: `/prompt`, `/queue`, `/interrupt`의 JSON 본문은 원래 한 번만 정리되고, `/history`, `/view`는 본문이 없어 같은 문제가 없다.
  - 확인: 임시 로컬 서버로 모든 요청을 Unity의 Mono에서 실행해 통과했다. 서버가 꺼져 있을 때 이 오류에 가려지던 연결 실패 안내도 정상으로 나온다.
- **깊이 이미지가 전부 흰색(255):** `Cam_Front_20261212_231913_depth.png`의 모든 픽셀이 255였다. 사용자가 발견했다.
  - 원인: 복사 셰이더 `CopyRawDepth.shader`에 `_MainTex` 속성 선언이 없어 `Graphics.Blit`이 깊이 텍스처를 넘기지 못했다. 셰이더는 깊이 대신 값이 일정한 기본 텍스처를 읽었다(배치 모드 측정값 0.21582). 이 값을 거리로 바꾸면 약 1.4m로 캐릭터보다 가까워서 전부 흰색이 됐다.
  - 원인이 아니었던 것: PC 파이프라인 에셋의 Depth Texture(이미 켜져 있음), Reversed-Z 처리, 카메라 near/far(0.3/1000), 캐릭터 범위 계산. 프로젝트 설정은 바꾸지 않았다.
  - 해결: 셰이더에 `_MainTex` 선언을 추가했다. 모든 픽셀의 깊이가 같으면 이미지를 저장하지 않고 오류를 내게 했다.
  - 확인: 프로젝트 임시 복사본을 배치 모드로 실행해, "깊이 이미지만 저장" 버튼과 같은 함수로 세 장을 저장했다. DX12와 DX11의 측정값이 같았다.

| 카메라 | 전체 최소~최대 | 마네킹 밝기 | 마네킹 크기(px) | 윤곽선 밝기 차이(중앙값) |
|---|---|---|---|---|
| Cam_Front | 0~255 | 56~229 | 68×117 | 178 |
| Cam_Side | 0~255 | 59~229 | 67×144 | 93 |
| Cam_Low | 0~255 | 54~229 | 98×248 | 74 |

- **업로드 500 오류 (파일 이름에 따옴표):** ComfyUI가 `"depth_….png"`처럼 따옴표가 붙은 이름으로 저장하려다 `OSError: [Errno 22]`가 났다. 사용자가 ComfyUI 로그에서 원인을 짚었다.
  - 원인: `form.Add(content, name, fileName)`은 `filename` 외에 `filename*` 헤더도 자동으로 추가한다. 이름을 직접 따옴표로 감싸 넘겨서 `filename*`에는 따옴표가 글자(`%22`)로 들어갔고, ComfyUI가 그 값을 파일 이름으로 썼다.
  - 해결: 이미지의 `Content-Disposition` 헤더를 직접 만들어 `filename`만 한 번 감싸 보내고, `filename*`은 보내지 않는다.
  - `subfolder`, `type`: 파일 이름이 없는 항목이라 `filename*`이 붙지 않는다. 보낸 바이트에서 이름과 값 모두 정상임을 확인했다.
  - 확인: Unity의 Mono에서 `ComfyClient`로 실제 ComfyUI(127.0.0.1:8188)에 업로드했다. 수정 전에는 500이 재현됐고, 수정 후에는 `input\AIShotRenderer\aishot_uploadtest_after.png`로 저장됐다. 파일 내용이 원본과 같고, LoadImage 노드도 이 파일을 열었다.
  - 앞선 업로드 테스트가 놓친 이유: 임시 서버가 받은 파일 이름을 검사하지 않고 항상 성공으로 응답했다.
