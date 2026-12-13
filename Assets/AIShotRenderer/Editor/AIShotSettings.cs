using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace AIShotRenderer
{
    /// <summary>워크플로 JSON에서 바꿀 값 하나의 위치.</summary>
    [Serializable]
    public struct NodeInput
    {
        public string nodeId;
        public string inputKey;

        public NodeInput(string nodeId, string inputKey)
        {
            this.nodeId = nodeId;
            this.inputKey = inputKey;
        }
    }

    /// <summary>프로젝트 공용 설정. ProjectSettings 폴더에 저장된다.</summary>
    [FilePath("ProjectSettings/AIShotRendererSettings.asset", FilePathAttribute.Location.ProjectFolder)]
    public class AIShotSettings : ScriptableSingleton<AIShotSettings>
    {
        [Header("ComfyUI")]
        public string serverUrl = "http://127.0.0.1:8188";
        [Min(10)] public int timeoutSeconds = 600;

        [Header("워크플로")]
        public string workflowPath = "Assets/AIShotRenderer/Workflows/workflow_api.json";
        public NodeInput imageInput = new NodeInput("91", "image");
        public NodeInput promptInput = new NodeInput("88:84", "text");
        public NodeInput negativePromptInput = new NodeInput("88:82", "text");
        public NodeInput seedInput = new NodeInput("88:106", "seed");
        public NodeInput controlStrengthInput = new NodeInput("88:87", "strength");
        public NodeInput controlStartInput = new NodeInput("88:87", "start_percent");
        public NodeInput controlEndInput = new NodeInput("88:87", "end_percent");
        public NodeInput turboInput = new NodeInput("88:115", "value");
        public string outputNodeId = "46";

        [Header("출력")]
        [Range(64, 4096)] public int width = 1360;
        [Range(64, 4096)] public int height = 768;
        [Tooltip("프로젝트 루트 기준 상대 경로 또는 절대 경로")]
        public string outputFolder = "AIShotOutput";

        [Header("깊이")]
        [Tooltip("캐릭터 뒤로 이 거리(m)까지 배경의 깊이 차이를 남긴다. 더 먼 곳은 검은색")]
        [Min(0.01f)] public float backgroundRange = 10f;

        public string OutputFolderFullPath =>
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Application.dataPath), outputFolder));

        // ScriptableSingleton은 기본이 NotEditable이라 설정 창에서 고치려면 풀어야 한다.
        void OnEnable() => hideFlags &= ~HideFlags.NotEditable;

        public void SaveToDisk() => Save(true);
    }
}
