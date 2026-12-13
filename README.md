# AI Shot Renderer

Unity 씬의 카메라 구도와 캐릭터 포즈를 깊이 이미지로 뽑아 ComfyUI로 보내고, 포즈를 유지한 AI 이미지를 받아오는 Unity 에디터 툴입니다.

![마네킹의 포즈를 바꾸고 다시 생성하는 모습](docs/images/pose_change.gif)

*마네킹이 드는 팔을 바꾸고 포즈 문구를 맞춰 다시 생성하면, 결과 인물의 팔도 바뀝니다.*

## 흐름

```mermaid
flowchart LR
    A["Unity 씬<br/>카메라 · 캐릭터 포즈"] --> B["깊이 추출<br/>캐릭터 범위로 정규화"]
    B --> C["ComfyUI API<br/>업로드 → 실행 → 완료 확인"]
    C --> D["결과 PNG · 설정 JSON 저장"]
    D --> E["에디터 창에서 비교<br/>시드 선택"]
    E -. "고른 시드로 다시 생성" .-> B
```

## 주요 기능

### 여러 카메라를 한 번에 생성

체크한 카메라를 같은 설정과 시드로 차례로 생성하고, 카메라 화면·깊이·결과를 나란히 보여줍니다. 한 대가 실패해도 나머지는 계속 진행하며, 중간에 취소할 수 있습니다.

![카메라 3대 일괄 생성](docs/images/tool_batch.png)

*`Cam_Low`는 포즈가 맞지 않은 예입니다. 이유는 [남은 한계](#남은-한계)에 적었습니다.*

### 시드 4개를 비교하고 선택

같은 캡처로 시드만 바꿔 4장을 만듭니다. 마음에 드는 결과를 고르면 그 시드가 고정되어 다음 생성에 이어집니다.

![시드 4개 생성과 선택](docs/images/tool_seeds.png)

### 그 밖의 기능

- **깊이 추출:** 가까운 곳은 흰색, 먼 곳은 검은색입니다. 캐릭터가 밝기 범위의 대부분을 쓰도록 정규화합니다.
- **생성 조절:** 프롬프트, 부정 프롬프트, 시드, 깊이 제어 강도, 적용 구간, Turbo(빠른 미리보기)를 창에서 바꿉니다.
- **기록:** 프롬프트, 시드, 강도, 카메라 위치·회전·화각을 결과마다 JSON으로 저장합니다. 파일 이름에 날짜와 시간을 붙여 기존 결과를 덮어쓰지 않습니다.
- **원본 보존:** 임시 복제 카메라로 촬영하므로 씬과 원본 카메라가 바뀌지 않습니다. 워크플로 JSON도 메모리의 복사본만 고쳐 보냅니다.

## 사용 기술

| 구분 | 내용 |
|---|---|
| 에디터 툴 | Unity 6000.3.3f1, C#, EditorWindow(IMGUI) |
| 렌더링 | URP 17.3.0, 깊이 텍스처, HLSL 셰이더 |
| 통신 | .NET HttpClient, async/await, ComfyUI HTTP API, Newtonsoft.Json |
| 이미지 생성 | ComfyUI 0.48.2, Anima base v1.0, Anima LLLite Depth, Turbo LoRA |
| 구현 도구 | Claude Code |

## 실행 방법

### 1. ComfyUI 준비

사용한 노드는 모두 ComfyUI 기본 노드라서 커스텀 노드는 필요 없습니다. 아래 모델을 ComfyUI의 `models` 폴더에 넣습니다.

| 폴더 | 파일 | 받는 곳 |
|---|---|---|
| `diffusion_models` | `anima-base-v1.0.safetensors` | [Anima](https://huggingface.co/circlestone-labs/Anima) |
| `text_encoders` | `qwen_3_06b_base.safetensors` | [Anima](https://huggingface.co/circlestone-labs/Anima) |
| `vae` | `qwen_image_vae.safetensors` | [Anima](https://huggingface.co/circlestone-labs/Anima) |
| `model_patches` | `anima-lllite-depth-1.safetensors` | [Anima-LLLite](https://huggingface.co/Comfy-Org/Anima-LLLite) |
| `loras` | `anima-turbo-lora-v0.2.safetensors` | [Anima-Official-LoRAs](https://huggingface.co/circlestone-labs/Anima-Official-LoRAs) |

모델은 저장소에 포함하지 않았습니다. Anima 모델은 비상업 라이선스이므로 사용 전에 각 페이지의 조건을 확인하세요.

### 2. 워크플로

툴이 [`workflow_api.json`](Assets/AIShotRenderer/Workflows/workflow_api.json)을 읽어 실행하므로, ComfyUI에서 따로 열 필요는 없습니다. ComfyUI 템플릿 [Anima LLLite: Depth Control to Image](https://comfy.org/hub/workflows/anima-lllite-depth-control-to-image/)를 바탕으로, 깊이 추출 노드를 빼고 Unity가 만든 깊이 이미지를 바로 받게 수정했습니다.

```mermaid
flowchart LR
    I["깊이 이미지"] --> L["Anima LLLite<br/>강도 · 적용 구간"]
    M["Anima base"] --> L
    L --> K["KSampler<br/>시드"]
    P["프롬프트 · 부정 프롬프트"] --> K
    K --> V["VAE 디코드"] --> S["이미지 저장"]
```

다른 워크플로를 쓰려면 API 형식으로 내보낸 뒤, 툴 창의 **설정**에서 파일 경로와 노드 ID를 바꿉니다.

### 3. Unity에서 실행

1. ComfyUI를 실행합니다. 기본 주소는 `http://127.0.0.1:8188`이며 툴 창의 **설정**에서 바꿀 수 있습니다.
2. Unity 6000.3.3f1로 프로젝트를 열고 `Assets/ShotScene.unity`를 엽니다.
3. **Tools > AI Shot Renderer**를 엽니다.
4. 카메라를 체크하고 캐릭터에 `Armature`를 지정합니다.
5. 프롬프트에 장면과 짧은 포즈 문구를 적습니다. 예: `anime girl standing in a park, spring afternoon, waving, raising left hand`
6. **생성** 또는 **시드 4개로 생성**을 누릅니다. 결과는 `AIShotOutput` 폴더에 저장됩니다.

RTX 4060 Ti 8GB에서 1360×768 한 장에 약 30초 걸렸습니다.

## 문제와 해결

### 1. 깊이 이미지가 전부 흰색

- **문제:** 저장한 깊이 PNG의 모든 픽셀이 255였습니다.
- **원인:** 복사 셰이더에 `_MainTex` 속성 선언이 없어 `Graphics.Blit`이 깊이 텍스처를 넘기지 못했고, 셰이더는 값이 일정한 기본 텍스처를 읽었습니다.
- **해결:** 속성 선언을 추가했습니다. 모든 픽셀의 깊이가 같으면 저장하지 않고 오류를 내게 해, 같은 문제가 조용히 지나가지 않게 했습니다.

### 2. Unity Mono의 이중 Dispose

- **문제:** 업로드는 성공했는데 직후 `MultipartContent.Dispose`에서 `NullReferenceException`이 났습니다.
- **원인:** `using`과 `HttpRequestMessage`가 같은 본문을 각각 정리했습니다. Unity의 Mono에서는 두 번 정리하면 예외가 납니다.
- **해결:** 요청을 보내는 쪽에서만 정리하게 했습니다. Unity의 Mono에서 오류를 재현한 뒤 수정을 확인했습니다.

### 3. 업로드 파일 이름에 붙은 따옴표

- **문제:** ComfyUI가 이미지 업로드에 500 오류를 냈습니다. 서버 로그를 보니 파일 이름에 따옴표가 포함돼 있었습니다.
- **원인:** .NET이 `filename`과 함께 자동으로 추가하는 `filename*` 헤더에 따옴표가 글자 그대로 들어갔고, ComfyUI가 그 값을 파일 이름으로 썼습니다.
- **해결:** `Content-Disposition` 헤더를 직접 만들어 `filename`만 보냈습니다. 처음 쓴 테스트 서버는 이름을 검사하지 않아 이 문제를 놓쳤으므로, 실제 ComfyUI에 저장된 이름과 내용까지 확인했습니다.

### 4. 포즈와 화질 사이의 균형

- **문제:** 깊이 제어가 약하면 팔이 머리카락으로 그려지고, 생성 과정 끝까지 적용하면 옷과 몸이 마네킹 윤곽을 따라 뭉개졌습니다.
- **실험 1, 강도와 구간:** 같은 깊이 이미지로 강도 2개 × 구간 끝 3개 × 시드 2개, 12장을 비교했습니다. 몸 위치를 잘 따르는 강도 1.5와, 옷과 신발이 가장 자연스러운 구간 0~0.5를 기본값으로 골랐습니다.

![강도와 적용 구간 비교](docs/images/compare_strength.jpg)

- **실험 2, 포즈 문구:** 깊이만으로는 사람이 하나 더 생기거나 손이 물건으로 바뀌었습니다. 포즈 문구를 넣자 이 문제는 사라졌지만, 시드 하나는 반대쪽 팔을 들었습니다.

<img src="docs/images/compare_pose.jpg" alt="포즈 문구를 넣은 비교" width="560">

- **실험 3, `full body`:** 카메라 각도를 바꾸자 긴 포즈 문구에서 몸이 돌아가거나 팔이 겹쳤습니다. `full body`를 넣으면 전신과 팔 포즈가 맞았지만, 시드에 따라 색이 단색으로 치우쳤습니다.

![full body 문구 비교](docs/images/compare_fullbody.jpg)

- **결정:** `full body, looking at viewer, front view`를 자동으로 붙이고 포즈 문구는 짧게 적도록 안내했습니다. 시드마다 다른 결과는 값 하나로 해결되지 않아, 시드 4개를 만들어 고르는 기능을 추가했습니다.

전체 과정은 [개발 로그](docs/dev-log.md)에 있습니다.

## 남은 한계

- **시드에 따른 차이:** 같은 설정이어도 반대쪽 팔을 들거나 포즈가 어긋나는 시드가 있습니다. 지금은 여러 장을 만들어 고르는 방식입니다.
- **단색 결과:** `full body`를 넣으면 색이 단색으로 치우칠 때가 있습니다. 한 시험에서는 4장 중 3장이 파란색 위주였습니다. 부정 프롬프트로 막아 봤지만 다른 색으로 치우쳐 적용하지 않았습니다.
- **앞뒤 구분:** 깊이 이미지만으로는 앞뒤를 알기 어렵습니다. 마네킹의 등이 보이는 `Cam_Low`에서도 결과 인물은 앞을 봅니다.
- **카메라별 프롬프트:** 일괄 생성은 모든 카메라에 같은 프롬프트를 씁니다. 각도마다 맞는 포즈 문구가 다르면 일부 카메라의 포즈가 어긋날 수 있습니다.
- **내린 팔:** 짧은 포즈 문구로는 잘 반영되지 않아, 가방끈을 잡거나 물건을 든 모습이 되기도 합니다.
- **바닥 끝선:** Plane의 끝선이 난간이나 띠로 그려질 수 있습니다.

## 내 역할

- 툴 기획과 기능 우선순위 결정
- ComfyUI 워크플로 구성: 템플릿에서 깊이 추출 노드를 빼고 Unity 깊이 이미지를 바로 받게 수정
- Unity 씬 구성: 마네킹 포즈, 카메라 배치
- Unity 실행 검증과 오류 원인 추적
- 비교 실험 결과를 보고 기본값과 다음 기능 결정

코드는 Claude Code로 구현했습니다. 단계마다 요청한 것, AI가 만든 것, 직접 확인한 것, 해결한 문제를 [docs/dev-log.md](docs/dev-log.md)에 나눠 기록했습니다.
