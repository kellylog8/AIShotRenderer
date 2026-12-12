using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace AIShotRenderer
{
    public class ShotRequest
    {
        public Camera camera;
        public GameObject character;
        public string prompt;
        public long seed;
        public float controlStrength;
    }

    public class ShotResult
    {
        public string depthPath;
        public string resultPath;
    }

    /// <summary>깊이 추출부터 결과 저장까지 한 장을 만드는 전체 과정.</summary>
    public static class ShotGenerator
    {
        /// <summary>깊이 PNG만 저장한다. ComfyUI가 없어도 된다.</summary>
        public static string SaveDepth(Camera camera, GameObject character, AIShotSettings settings)
        {
            byte[] png = DepthCapture.CapturePng(camera, character, settings.width, settings.height, settings.backgroundRange);
            return SaveNew(settings.OutputFolderFullPath, BaseName(camera), "depth", png);
        }

        public static async Task<ShotResult> GenerateAsync(ShotRequest request, AIShotSettings settings,
            Action<string> onStatus, CancellationToken token)
        {
            // 오래 걸리는 단계 전에 워크플로 문제를 먼저 잡는다.
            WorkflowTemplate workflow = WorkflowTemplate.Load(settings.workflowPath);
            workflow.Set(settings.promptInput, request.prompt);
            workflow.Set(settings.seedInput, request.seed);
            workflow.Set(settings.controlStrengthInput, Math.Round(request.controlStrength, 2));
            workflow.Get(settings.imageInput);

            onStatus("깊이 추출 중");
            string folder = settings.OutputFolderFullPath;
            string baseName = BaseName(request.camera);
            byte[] depth = DepthCapture.CapturePng(request.camera, request.character, settings.width, settings.height, settings.backgroundRange);
            var result = new ShotResult { depthPath = SaveNew(folder, baseName, "depth", depth) };

            var client = new ComfyClient(settings.serverUrl);
            onStatus("깊이 이미지 업로드 중");
            // 업로드 이름은 ASCII로만 만들어 multipart 헤더의 한글 인코딩 문제를 피한다.
            string uploadName = $"depth_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png";
            string imageName = await client.UploadImageAsync(depth, uploadName, token);
            workflow.Set(settings.imageInput, imageName);

            onStatus("실행 요청 중");
            string promptId = await client.QueuePromptAsync(workflow.Root, token);
            var image = await client.WaitForImageAsync(promptId, settings.outputNodeId, settings.timeoutSeconds,
                elapsed => onStatus($"생성 중 ({elapsed:0}초)"), token);

            onStatus("결과 받는 중");
            byte[] png = await client.DownloadImageAsync(image, token);
            result.resultPath = SaveNew(folder, baseName, "result", png);
            return result;
        }

        static string BaseName(Camera camera)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            string name = new string(camera.name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
            return $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}";
        }

        /// <summary>기존 파일을 절대 덮어쓰지 않는다. 같은 이름이 있으면 번호를 붙인다.</summary>
        static string SaveNew(string folder, string baseName, string suffix, byte[] data)
        {
            Directory.CreateDirectory(folder);
            for (int i = 1; ; i++)
            {
                string path = Path.Combine(folder, i == 1 ? $"{baseName}_{suffix}.png" : $"{baseName}_{suffix}_{i}.png");
                if (File.Exists(path)) continue;
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                    stream.Write(data, 0, data.Length);
                return path;
            }
        }
    }
}
