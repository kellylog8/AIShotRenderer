using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AIShotRenderer
{
    /// <summary>모든 카메라에 똑같이 적용되는 생성 설정.</summary>
    public class ShotOptions
    {
        public string prompt;
        public string negativePrompt;
        public long seed;
        public float controlStrength;
        public float controlStart;
        public float controlEnd;
        public bool turbo;
    }

    /// <summary>카메라 한 대의 캡처와 저장 경로. 캡처한 뒤에는 씬이 바뀌어도 영향받지 않는다.</summary>
    public class Shot
    {
        public string cameraName;
        public string basePath;
        public string cameraPath;
        public string depthPath;
        public string resultPath;
        public byte[] cameraPng;
        public byte[] depthPng;
        public JObject cameraInfo;

        /// <summary>같은 캡처를 다른 시드로 한 번 더 생성할 때 쓴다. 파일 이름은 결과를 저장할 때 새로 정한다.</summary>
        public Shot CopyForNewSeed() => new Shot
        {
            cameraName = cameraName,
            cameraPng = cameraPng,
            depthPng = depthPng,
            cameraInfo = cameraInfo
        };
    }

    /// <summary>캡처, ComfyUI 실행, 결과 저장.</summary>
    public static class ShotGenerator
    {
        /// <summary>카메라 화면과 깊이를 저장한다. ComfyUI가 없어도 된다.</summary>
        public static Shot Capture(Camera camera, GameObject character, AIShotSettings settings)
        {
            byte[] depth = DepthCapture.CapturePng(camera, character, settings.width, settings.height, settings.backgroundRange);
            byte[] color = CameraCapture.CaptureColorPng(camera, settings.width, settings.height);

            var shot = new Shot
            {
                cameraName = camera.name,
                cameraPng = color,
                depthPng = depth,
                cameraInfo = DescribeCamera(camera, settings)
            };
            SaveCapture(shot, settings);
            return shot;
        }

        static void SaveCapture(Shot shot, AIShotSettings settings)
        {
            shot.basePath = UniqueBasePath(settings.OutputFolderFullPath, shot.cameraName);
            shot.cameraPath = shot.basePath + "_camera.png";
            shot.depthPath = shot.basePath + "_depth.png";
            SaveNew(shot.cameraPath, shot.cameraPng);
            SaveNew(shot.depthPath, shot.depthPng);
        }

        /// <summary>캡처한 샷으로 이미지를 만들고 결과 PNG와 설정 JSON을 저장한다.</summary>
        public static async Task GenerateAsync(Shot shot, ShotOptions options, AIShotSettings settings,
            Action<string> onStatus, CancellationToken token)
        {
            WorkflowTemplate workflow = WorkflowTemplate.Load(settings.workflowPath);
            workflow.Set(settings.promptInput, options.prompt);
            workflow.Set(settings.negativePromptInput, options.negativePrompt);
            workflow.Set(settings.seedInput, options.seed);
            workflow.Set(settings.controlStrengthInput, Round(options.controlStrength, 2));
            workflow.Set(settings.controlStartInput, Round(options.controlStart, 3));
            workflow.Set(settings.controlEndInput, Round(options.controlEnd, 3));
            workflow.Set(settings.turboInput, options.turbo);
            workflow.Get(settings.imageInput); // 업로드하기 전에 노드가 있는지 확인한다.

            var client = new ComfyClient(settings.serverUrl);
            onStatus("깊이 이미지 업로드 중");
            // 업로드 이름은 ASCII로만 만들어 multipart 헤더의 한글 인코딩 문제를 피한다.
            string uploadName = $"depth_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png";
            workflow.Set(settings.imageInput, await client.UploadImageAsync(shot.depthPng, uploadName, token));

            onStatus("실행 요청 중");
            string promptId = await client.QueuePromptAsync(workflow.Root, token);
            JObject image = await client.WaitForImageAsync(promptId, settings.outputNodeId, settings.timeoutSeconds,
                elapsed => onStatus($"생성 중 ({elapsed:0}초)"), token);

            onStatus("결과 받는 중");
            byte[] png = await client.DownloadImageAsync(image, token);
            if (shot.basePath == null) SaveCapture(shot, settings);
            string resultPath = shot.basePath + "_result.png";
            SaveNew(resultPath, png);
            shot.resultPath = resultPath;

            string json = DescribeShot(shot, options, settings).ToString(Formatting.Indented);
            SaveNew(shot.basePath + "_result.json", new UTF8Encoding(false).GetBytes(json));
        }

        static JObject DescribeShot(Shot shot, ShotOptions options, AIShotSettings settings) => new JObject
        {
            ["createdAt"] = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz"),
            ["prompt"] = options.prompt,
            ["negativePrompt"] = options.negativePrompt,
            ["seed"] = options.seed,
            ["controlStrength"] = Round(options.controlStrength, 2),
            ["controlStart"] = Round(options.controlStart, 3),
            ["controlEnd"] = Round(options.controlEnd, 3),
            ["turbo"] = options.turbo,
            ["workflow"] = settings.workflowPath,
            ["camera"] = shot.cameraInfo,
            ["files"] = new JObject
            {
                ["camera"] = Path.GetFileName(shot.cameraPath),
                ["depth"] = Path.GetFileName(shot.depthPath),
                ["result"] = Path.GetFileName(shot.resultPath)
            }
        };

        static JObject DescribeCamera(Camera camera, AIShotSettings settings)
        {
            var info = new JObject
            {
                ["name"] = camera.name,
                ["scene"] = camera.gameObject.scene.path,
                ["position"] = ToJson(camera.transform.position),
                ["rotation"] = ToJson(camera.transform.eulerAngles),
                ["orthographic"] = camera.orthographic
            };
            if (camera.orthographic) info["orthographicSize"] = Round(camera.orthographicSize, 4);
            else info["fieldOfView"] = Round(camera.fieldOfView, 4);
            info["nearClip"] = Round(camera.nearClipPlane, 4);
            info["farClip"] = Round(camera.farClipPlane, 4);
            info["width"] = settings.width;
            info["height"] = settings.height;
            return info;
        }

        static JObject ToJson(Vector3 v) => new JObject { ["x"] = Round(v.x, 4), ["y"] = Round(v.y, 4), ["z"] = Round(v.z, 4) };

        // float를 그대로 쓰면 1.5가 1.50000002처럼 저장될 수 있어 반올림한 double로 바꾼다.
        static double Round(float value, int digits) => Math.Round((double)value, digits);

        /// <summary>카메라이름_날짜_시간. 같은 이름의 파일이 하나라도 있으면 번호를 붙여 한 샷의 파일 이름을 맞춘다.</summary>
        static string UniqueBasePath(string folder, string cameraName)
        {
            Directory.CreateDirectory(folder);
            char[] invalid = Path.GetInvalidFileNameChars();
            string name = new string(cameraName.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
            string baseName = $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}";

            string candidate = baseName;
            for (int i = 2; Directory.EnumerateFiles(folder, candidate + "_*").Any(); i++)
                candidate = $"{baseName}_{i}";
            return Path.Combine(folder, candidate);
        }

        /// <summary>기존 파일이 있으면 덮어쓰지 않고 실패한다.</summary>
        static void SaveNew(string path, byte[] data)
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                stream.Write(data, 0, data.Length);
        }
    }
}
