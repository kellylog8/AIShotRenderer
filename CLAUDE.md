# AI Shot Renderer

Unity 씬의 카메라 시점에서 깊이 이미지를 뽑아 ComfyUI로 보내고, 결과 이미지를 받아오는 에디터 전용 툴.

## 환경

- Unity 6000.3.3f1, URP 17.3.0, Linear 색 공간. 활성 파이프라인은 `Assets/Settings/PC_RPAsset.asset`
- ComfyUI 0.48.2 (Comfy Desktop), 주소 `http://127.0.0.1:8188` (2026-12-12 확인, 8000은 응답 없음). 주소는 코드에 고정하지 않고 설정에서 바꿀 수 있게 한다
- 작업 씬: `Assets/ShotScene.unity` (Armature, Plane, Cam_Front, Cam_Side, Cam_Low)

## 작업 규칙

- 코드 작성 전에 계획을 먼저 보여주고 승인받는다
- `git push`는 하지 않는다
- 단계가 끝날 때마다 `docs/dev-log.md`에 기록한다. "내가 확인·수정한 것"은 사용자가 쓰는 칸이므로 `<!-- 직접 작성 -->`만 남기고 내용을 채우지 않는다
- 툴 코드는 `Assets/AIShotRenderer/` 아래에만 둔다. `Assets/Starter Assets/`와 `Assets/TutorialInfo/`는 수정하지 않는다
- 툴을 실행해도 씬과 원본 카메라 설정이 바뀌지 않아야 한다
- 결과 파일은 `카메라이름_yyyyMMdd_HHmmss_result.png` 형식으로 저장하고 기존 파일을 덮어쓰지 않는다. 같은 샷의 `_camera.png`, `_depth.png`, `_result.json`은 앞부분 이름이 같다
- Unity 에디터 화면 확인은 사용자가 직접 한다. 컴퓨터 사용(화면 제어)은 쓰지 않고, 열 메뉴·누를 버튼·확인할 내용을 순서대로 안내한다

## 워크플로 값 위치

파일: `Assets/AIShotRenderer/Workflows/workflow_api.json` (ComfyUI API 형식)

| 값 | 노드 ID | class_type | 입력 키 |
|---|---|---|---|
| 입력 이미지 | `91` | LoadImage | `image` |
| 긍정 프롬프트 | `88:84` | CLIPTextEncode | `text` |
| 부정 프롬프트 | `88:82` | CLIPTextEncode | `text` |
| 시드 | `88:106` | KSampler | `seed` |
| control_strength | `88:87` | AnimaLLLiteApply | `strength` (노드 허용 -10~10, 권장 1.5) |
| 적용 구간 | `88:87` | AnimaLLLiteApply | `start_percent`, `end_percent` (권장 0~0.5) |
| Turbo | `88:115` | PrimitiveBoolean | `value` |
| 결과 이미지 (읽기) | `46` | SaveImage | 실행 기록의 `outputs["46"].images` |

- JSON에 `control_strength`라는 키는 없다. `88:87`의 `strength`가 그 값이다. `88:109`의 `strength_model`은 LoRA 강도이므로 혼동하지 않는다
- 긍정(`88:84`)과 부정(`88:82`) 프롬프트는 class_type이 같으므로 노드 ID로 구분한다
- Turbo를 켜면 CFG가 1이 되어 부정 프롬프트가 적용되지 않는다
- 원본 JSON 파일은 수정하지 않는다. 메모리에서 복사본의 값만 바꿔 보낸다
- `77`(ImageCompare)도 출력 노드이므로, 결과는 반드시 `46`에서 받는다

## 깊이 이미지 규칙

- 가까운 곳이 흰색, 먼 곳이 검은색
- 캐릭터의 깊이 범위에 맞춰 정규화한다
