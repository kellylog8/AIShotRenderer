using System;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace AIShotRenderer
{
    /// <summary>카메라 시점의 깊이를 ControlNet용 PNG(가까움 = 흰색)로 만든다.</summary>
    public static class DepthCapture
    {
        // 밝기 배분. 캐릭터가 0.2~0.9를 쓰고 나머지를 앞쪽 바닥과 배경이 나눠 쓴다.
        const float CharacterFarValue = 0.2f;
        const float CharacterNearValue = 0.9f;

        public static byte[] CapturePng(Camera source, GameObject character, int width, int height, float backgroundRange)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (character == null) throw new ArgumentNullException(nameof(character));

            float[] eyeDepth = RenderEyeDepth(source, width, height, out Matrix4x4 view, out Matrix4x4 projection);
            GetCharacterRange(character, view, projection, out float near, out float far);
            return EncodePng(eyeDepth, width, height, near, far, backgroundRange);
        }

        /// <summary>픽셀별 카메라 거리(m). 아무것도 없는 픽셀은 무한대.</summary>
        static float[] RenderEyeDepth(Camera source, int width, int height, out Matrix4x4 view, out Matrix4x4 projection)
        {
            Shader shader = Shader.Find("Hidden/AIShotRenderer/CopyRawDepth");
            if (shader == null) throw new InvalidOperationException("CopyRawDepth 셰이더를 찾을 수 없습니다.");

            GameObject cameraObject = null;
            RenderTexture depthTarget = null;
            RenderTexture floatTarget = null;
            Texture2D readback = null;
            Material material = null;
            RenderTexture previousActive = RenderTexture.active;

            try
            {
                depthTarget = new RenderTexture(width, height, 32, RenderTextureFormat.Depth) { filterMode = FilterMode.Point };
                floatTarget = new RenderTexture(width, height, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear);

                // 원본 카메라를 건드리지 않도록 복제본으로 렌더링한다.
                cameraObject = new GameObject("AIShot Depth Camera") { hideFlags = HideFlags.HideAndDontSave };
                cameraObject.transform.SetPositionAndRotation(source.transform.position, source.transform.rotation);
                Camera camera = cameraObject.AddComponent<Camera>();
                camera.CopyFrom(source);
                camera.enabled = false;
                camera.rect = new Rect(0, 0, 1, 1);
                camera.allowMSAA = false;
                camera.clearFlags = CameraClearFlags.SolidColor;
                // URP는 Depth 포맷 타깃에 깊이만 렌더링한다.
                camera.targetTexture = depthTarget;
                camera.ResetAspect();
                UniversalAdditionalCameraData cameraData = camera.GetUniversalAdditionalCameraData();
                cameraData.renderType = CameraRenderType.Base;
                cameraData.renderPostProcessing = false;

                view = camera.worldToCameraMatrix;
                projection = camera.projectionMatrix;
                camera.Render();

                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                Graphics.Blit(depthTarget, floatTarget, material);

                RenderTexture.active = floatTarget;
                readback = new Texture2D(width, height, TextureFormat.RFloat, false, true);
                readback.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                float[] depth = readback.GetRawTextureData<float>().ToArray();

                // 깊이가 제대로 읽혔다면 모든 픽셀이 같을 수 없다. 빈 이미지를 저장하지 않고 멈춘다.
                if (Array.TrueForAll(depth, value => value == depth[0]))
                    throw new InvalidOperationException($"깊이를 읽지 못했습니다. 모든 픽셀의 값이 {depth[0]}(으)로 같습니다.");

                for (int i = 0; i < depth.Length; i++)
                    depth[i] = ToEyeDepth(depth[i], camera.nearClipPlane, camera.farClipPlane, camera.orthographic);
                return depth;
            }
            finally
            {
                RenderTexture.active = previousActive;
                if (cameraObject != null) Object.DestroyImmediate(cameraObject);
                if (material != null) Object.DestroyImmediate(material);
                if (readback != null) Object.DestroyImmediate(readback);
                Release(depthTarget);
                Release(floatTarget);
            }
        }

        static void Release(RenderTexture texture)
        {
            if (texture == null) return;
            texture.Release();
            Object.DestroyImmediate(texture);
        }

        static float ToEyeDepth(float raw, float near, float far, bool orthographic)
        {
            float d = SystemInfo.usesReversedZBuffer ? 1f - raw : raw; // 0 = near, 1 = far
            if (d >= 1f) return float.PositiveInfinity;
            return orthographic
                ? Mathf.Lerp(near, far, d)
                : near * far / (far - d * (far - near));
        }

        /// <summary>현재 포즈의 정점 중 화면에 들어오는 것만으로 가장 가까운/먼 거리를 구한다.</summary>
        static void GetCharacterRange(GameObject character, Matrix4x4 view, Matrix4x4 projection, out float near, out float far)
        {
            near = float.PositiveInfinity;
            far = float.NegativeInfinity;
            var baked = new Mesh { hideFlags = HideFlags.HideAndDontSave };

            try
            {
                foreach (Renderer renderer in character.GetComponentsInChildren<Renderer>())
                {
                    if (!renderer.enabled) continue;

                    Mesh mesh = null;
                    if (renderer is SkinnedMeshRenderer skinned && skinned.sharedMesh != null)
                    {
                        skinned.BakeMesh(baked, true);
                        mesh = baked;
                    }
                    else if (renderer is MeshRenderer && renderer.TryGetComponent(out MeshFilter filter))
                    {
                        mesh = filter.sharedMesh;
                    }
                    if (mesh == null) continue;

                    Matrix4x4 toView = view * renderer.transform.localToWorldMatrix;
                    foreach (Vector3 vertex in mesh.vertices)
                    {
                        Vector3 viewPoint = toView.MultiplyPoint3x4(vertex);
                        Vector4 clip = projection * new Vector4(viewPoint.x, viewPoint.y, viewPoint.z, 1f);
                        if (clip.w <= 0f || Mathf.Abs(clip.x) > clip.w || Mathf.Abs(clip.y) > clip.w || Mathf.Abs(clip.z) > clip.w)
                            continue;

                        float distance = -viewPoint.z;
                        near = Mathf.Min(near, distance);
                        far = Mathf.Max(far, distance);
                    }
                }
            }
            finally
            {
                Object.DestroyImmediate(baked);
            }

            if (near > far)
                throw new InvalidOperationException($"'{character.name}'이(가) 이 카메라 화면에 보이지 않습니다.");
            if (far - near < 0.001f) far = near + 0.001f;
        }

        static byte[] EncodePng(float[] eyeDepth, int width, int height, float near, float far, float backgroundRange)
        {
            float sceneNear = near;
            foreach (float depth in eyeDepth) sceneNear = Mathf.Min(sceneNear, depth);

            var pixels = new Color32[eyeDepth.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                float depth = eyeDepth[i];
                float value;
                if (float.IsPositiveInfinity(depth))
                    value = 0f;
                else if (depth < near)
                    value = Mathf.Lerp(1f, CharacterNearValue, Mathf.InverseLerp(sceneNear, near, depth));
                else if (depth <= far)
                    value = Mathf.Lerp(CharacterNearValue, CharacterFarValue, Mathf.InverseLerp(near, far, depth));
                else
                    value = Mathf.Lerp(CharacterFarValue, 0f, (depth - far) / backgroundRange);

                byte gray = (byte)Mathf.RoundToInt(value * 255f);
                pixels[i] = new Color32(gray, gray, gray, 255);
            }

            var texture = new Texture2D(width, height, TextureFormat.RGB24, false, true);
            try
            {
                texture.SetPixels32(pixels);
                return texture.EncodeToPNG();
            }
            finally
            {
                Object.DestroyImmediate(texture);
            }
        }
    }
}
