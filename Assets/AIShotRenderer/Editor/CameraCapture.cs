using UnityEngine;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace AIShotRenderer
{
    /// <summary>원본 카메라를 건드리지 않고 같은 시점을 렌더링한다.</summary>
    public static class CameraCapture
    {
        /// <summary>target에 그리는 임시 복제 카메라. 다 쓰면 gameObject를 지워야 한다.</summary>
        internal static Camera CreateClone(Camera source, RenderTexture target)
        {
            var cameraObject = new GameObject("AIShot Camera") { hideFlags = HideFlags.HideAndDontSave };
            cameraObject.transform.SetPositionAndRotation(source.transform.position, source.transform.rotation);

            Camera camera = cameraObject.AddComponent<Camera>();
            camera.CopyFrom(source);
            camera.enabled = false;
            camera.rect = new Rect(0, 0, 1, 1);
            camera.allowMSAA = false;
            camera.targetTexture = target;
            camera.ResetAspect();

            UniversalAdditionalCameraData cameraData = camera.GetUniversalAdditionalCameraData();
            cameraData.renderType = CameraRenderType.Base;
            cameraData.renderPostProcessing = false;
            return camera;
        }

        /// <summary>카메라에 보이는 화면을 후처리까지 포함해 PNG로 만든다.</summary>
        public static byte[] CaptureColorPng(Camera source, int width, int height)
        {
            RenderTexture previousActive = RenderTexture.active;
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Camera camera = null;
            Texture2D readback = null;

            try
            {
                camera = CreateClone(source, target);
                if (source.TryGetComponent(out UniversalAdditionalCameraData sourceData))
                {
                    UniversalAdditionalCameraData cameraData = camera.GetUniversalAdditionalCameraData();
                    cameraData.renderPostProcessing = sourceData.renderPostProcessing;
                    cameraData.volumeLayerMask = sourceData.volumeLayerMask;
                    cameraData.volumeTrigger = sourceData.volumeTrigger;
                }
                camera.Render();

                RenderTexture.active = target;
                readback = new Texture2D(width, height, TextureFormat.RGB24, false);
                readback.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                return readback.EncodeToPNG();
            }
            finally
            {
                RenderTexture.active = previousActive;
                if (camera != null) Object.DestroyImmediate(camera.gameObject);
                if (readback != null) Object.DestroyImmediate(readback);
                target.Release();
                Object.DestroyImmediate(target);
            }
        }
    }
}
