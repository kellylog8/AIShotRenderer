using System;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace AIShotRenderer
{
    public class AIShotWindow : EditorWindow
    {
        [SerializeField] Camera sourceCamera;
        [SerializeField] GameObject character;
        [SerializeField] string prompt;
        [SerializeField] long seed;
        [SerializeField] bool randomSeed = true;
        [SerializeField] float controlStrength = 1f;
        [SerializeField] bool showSettings;
        [SerializeField] string previewPath;
        [SerializeField] Vector2 scroll;

        Texture2D preview;
        SerializedObject settingsObject;
        CancellationTokenSource running;
        string status = "";
        MessageType statusType = MessageType.None;

        [MenuItem("Tools/AI Shot Renderer")]
        static void Open() => GetWindow<AIShotWindow>("AI Shot Renderer").minSize = new Vector2(380, 480);

        void OnEnable()
        {
            settingsObject = new SerializedObject(AIShotSettings.instance);
            if (sourceCamera == null) sourceCamera = Camera.main;
            if (character == null) character = GameObject.Find("Armature");
            if (string.IsNullOrEmpty(prompt)) LoadWorkflowDefaults();
            LoadPreview(previewPath);
        }

        void OnDisable()
        {
            running?.Cancel();
            if (preview != null) DestroyImmediate(preview);
        }

        void LoadWorkflowDefaults()
        {
            try
            {
                AIShotSettings settings = AIShotSettings.instance;
                WorkflowTemplate workflow = WorkflowTemplate.Load(settings.workflowPath);
                prompt = (string)workflow.Get(settings.promptInput);
                seed = (long)workflow.Get(settings.seedInput);
                controlStrength = (float)workflow.Get(settings.controlStrengthInput);
            }
            catch (Exception e)
            {
                SetStatus(e.Message, MessageType.Warning);
            }
        }

        void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);

            using (new EditorGUI.DisabledScope(running != null))
            {
                DrawCameraPopup();
                character = (GameObject)EditorGUILayout.ObjectField("캐릭터", character, typeof(GameObject), true);

                EditorGUILayout.LabelField("프롬프트");
                prompt = EditorGUILayout.TextArea(prompt, new GUIStyle(EditorStyles.textArea) { wordWrap = true }, GUILayout.MinHeight(80));

                randomSeed = EditorGUILayout.Toggle("매번 새 시드", randomSeed);
                using (new EditorGUI.DisabledScope(randomSeed))
                    seed = Math.Max(0, EditorGUILayout.LongField("시드", seed));
                controlStrength = EditorGUILayout.Slider("깊이 제어 강도", controlStrength, 0f, 2f);

                DrawSettings();
            }

            EditorGUILayout.Space();
            DrawButtons();

            if (!string.IsNullOrEmpty(status)) EditorGUILayout.HelpBox(status, statusType);
            if (preview != null)
            {
                Rect rect = GUILayoutUtility.GetAspectRect((float)preview.width / preview.height);
                GUI.DrawTexture(rect, preview, ScaleMode.ScaleToFit);
            }

            EditorGUILayout.EndScrollView();
        }

        void DrawCameraPopup()
        {
            Camera[] cameras = FindObjectsByType<Camera>(FindObjectsSortMode.None).OrderBy(c => c.name).ToArray();
            int index = Array.IndexOf(cameras, sourceCamera);
            int selected = EditorGUILayout.Popup("카메라", index, cameras.Select(c => c.name).ToArray());
            if (selected >= 0 && selected < cameras.Length) sourceCamera = cameras[selected];
        }

        void DrawSettings()
        {
            showSettings = EditorGUILayout.Foldout(showSettings, "설정", true);
            if (!showSettings) return;

            settingsObject.Update();
            SerializedProperty property = settingsObject.GetIterator();
            for (bool enter = true; property.NextVisible(enter); enter = false)
                if (property.name != "m_Script")
                    EditorGUILayout.PropertyField(property, true);

            if (settingsObject.ApplyModifiedProperties()) AIShotSettings.instance.SaveToDisk();
        }

        void DrawButtons()
        {
            if (running != null)
            {
                if (GUILayout.Button("취소", GUILayout.Height(32))) running.Cancel();
                return;
            }

            using (new EditorGUI.DisabledScope(sourceCamera == null || character == null))
            {
                if (GUILayout.Button("생성", GUILayout.Height(32))) Generate();
                if (GUILayout.Button("깊이 이미지만 저장")) SaveDepthOnly();
            }
            if (GUILayout.Button("결과 폴더 열기"))
            {
                Directory.CreateDirectory(AIShotSettings.instance.OutputFolderFullPath);
                EditorUtility.RevealInFinder(AIShotSettings.instance.OutputFolderFullPath);
            }
        }

        void SaveDepthOnly()
        {
            try
            {
                string path = ShotGenerator.SaveDepth(sourceCamera, character, AIShotSettings.instance);
                LoadPreview(path);
                SetStatus($"저장: {Path.GetFileName(path)}", MessageType.Info);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                SetStatus(e.Message, MessageType.Error);
            }
        }

        async void Generate()
        {
            if (randomSeed) seed = NewSeed();
            var request = new ShotRequest
            {
                camera = sourceCamera,
                character = character,
                prompt = prompt,
                seed = seed,
                controlStrength = controlStrength
            };

            var cancellation = new CancellationTokenSource();
            running = cancellation;
            try
            {
                ShotResult result = await ShotGenerator.GenerateAsync(request, AIShotSettings.instance,
                    message => SetStatus(message, MessageType.None), cancellation.Token);
                LoadPreview(result.resultPath);
                SetStatus($"완료: {Path.GetFileName(result.resultPath)} (시드 {request.seed})", MessageType.Info);
            }
            catch (OperationCanceledException)
            {
                SetStatus("취소했습니다.", MessageType.Warning);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                SetStatus(e.Message, MessageType.Error);
            }
            finally
            {
                running = null;
                cancellation.Dispose();
            }
        }

        static long NewSeed()
        {
            // 다른 프로그램에서 열어도 값이 변하지 않게 2^53 미만으로 만든다.
            return (long)(new System.Random().NextDouble() * (1L << 53));
        }

        void SetStatus(string message, MessageType type)
        {
            status = message;
            statusType = type;
            if (this != null) Repaint();
        }

        void LoadPreview(string path)
        {
            // 생성 도중 창이 닫혔으면 파일만 남기고 화면은 갱신하지 않는다.
            if (this == null || string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            if (preview != null) DestroyImmediate(preview);
            preview = new Texture2D(2, 2) { hideFlags = HideFlags.HideAndDontSave };
            preview.LoadImage(File.ReadAllBytes(path));
            previewPath = path;
        }
    }
}
