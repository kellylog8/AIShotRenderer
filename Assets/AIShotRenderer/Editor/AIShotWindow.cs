using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace AIShotRenderer
{
    public class AIShotWindow : EditorWindow
    {
        // 기본값을 바꾸면 이 번호를 올린다. 이미 열려 있던 창에도 새 기본값이 한 번 적용된다.
        const int CurrentDefaultsVersion = 2;
        const float DefaultStrength = 1.5f;
        const float DefaultControlEnd = 0.5f;
        const float MaxStrength = 10f; // AnimaLLLiteApply 노드가 허용하는 최대값
        const float StrengthWarning = 2f;
        const int SeedBatchSize = 4;
        const string AutoPrompt = "full body, looking at viewer, front view";
        const string ExtraNegative = "watermark, signature, text, logo, username, " +
                                     "from behind, back view, extra fingers, deformed hands, extra person";

        /// <summary>시드 하나로 만든 결과의 진행 상태와 이미지.</summary>
        [Serializable]
        class ShotResult
        {
            public long seed;
            public string path;
            public string status = "대기 중";
            public MessageType statusType;
            public bool finished;
            public bool selected;

            [NonSerialized] public Texture2D image;

            public void Set(string message, MessageType type, bool done)
            {
                status = message;
                statusType = type;
                finished = done;
            }
        }

        /// <summary>창에 보여줄 카메라 한 대의 캡처와 결과들.</summary>
        [Serializable]
        class ShotRow
        {
            public string cameraName;
            public string status;
            public MessageType statusType;
            public string cameraPath;
            public string depthPath;
            public List<ShotResult> results = new List<ShotResult>();

            [NonSerialized] public Texture2D cameraImage;
            [NonSerialized] public Texture2D depthImage;
            [NonSerialized] public Shot shot;

            public void Set(string message, MessageType type)
            {
                status = message;
                statusType = type;
            }

            public void LoadImages()
            {
                if (cameraImage == null) cameraImage = LoadImage(cameraPath);
                if (depthImage == null) depthImage = LoadImage(depthPath);
                foreach (ShotResult result in results)
                    if (result.image == null) result.image = LoadImage(result.path);
            }

            public void ReleaseImages()
            {
                if (cameraImage != null) DestroyImmediate(cameraImage);
                if (depthImage != null) DestroyImmediate(depthImage);
                foreach (ShotResult result in results)
                    if (result.image != null) DestroyImmediate(result.image);
            }

            static Texture2D LoadImage(string path)
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                var texture = new Texture2D(2, 2) { hideFlags = HideFlags.HideAndDontSave };
                texture.LoadImage(File.ReadAllBytes(path));
                return texture;
            }
        }

        [SerializeField] List<Camera> checkedCameras = new List<Camera>();
        [SerializeField] GameObject character;
        [SerializeField] string prompt;
        [SerializeField] bool addAutoPrompt = true;
        [SerializeField] string negativePrompt;
        [SerializeField] long seed;
        [SerializeField] bool randomSeed = true;
        [SerializeField] float strength = DefaultStrength;
        [SerializeField] float controlStart;
        [SerializeField] float controlEnd = DefaultControlEnd;
        [SerializeField] bool turbo;
        [SerializeField] int defaultsVersion;
        [SerializeField] bool showSettings;
        [SerializeField] List<ShotRow> rows = new List<ShotRow>();
        [SerializeField] Vector2 scroll;

        SerializedObject settingsObject;
        CancellationTokenSource running;
        string message = "";
        MessageType messageType = MessageType.None;

        [MenuItem("Tools/AI Shot Renderer")]
        static void Open() => GetWindow<AIShotWindow>("AI Shot Renderer").minSize = new Vector2(520, 480);

        void OnEnable()
        {
            settingsObject = new SerializedObject(AIShotSettings.instance);
            checkedCameras.RemoveAll(camera => camera == null);
            if (checkedCameras.Count == 0 && Camera.main != null) checkedCameras.Add(Camera.main);
            if (character == null) character = GameObject.Find("Armature");
            if (defaultsVersion < CurrentDefaultsVersion) LoadDefaults();

            foreach (ShotRow row in rows)
            {
                // 생성 도중 스크립트가 다시 컴파일되면 진행 상태를 이어갈 수 없다.
                foreach (ShotResult result in row.results.Where(r => !r.finished))
                    result.Set("중단됨", MessageType.Warning, true);
                row.LoadImages();
            }
        }

        void OnDisable()
        {
            running?.Cancel();
            foreach (ShotRow row in rows) row.ReleaseImages();
        }

        void LoadDefaults()
        {
            try
            {
                AIShotSettings settings = AIShotSettings.instance;
                WorkflowTemplate workflow = WorkflowTemplate.Load(settings.workflowPath);
                if (string.IsNullOrEmpty(prompt)) prompt = (string)workflow.Get(settings.promptInput);
                if (seed == 0) seed = (long)workflow.Get(settings.seedInput);

                // 직접 고친 부정 프롬프트는 남기고 빠진 단어만 덧붙인다.
                if (string.IsNullOrEmpty(negativePrompt)) negativePrompt = (string)workflow.Get(settings.negativePromptInput);
                negativePrompt = AddMissingTerms(negativePrompt, ExtraNegative);
                strength = DefaultStrength;
                controlStart = 0f;
                controlEnd = DefaultControlEnd;
                defaultsVersion = CurrentDefaultsVersion;
            }
            catch (Exception e)
            {
                SetMessage(e.Message, MessageType.Warning);
            }
        }

        /// <summary>쉼표로 나눈 단어 중 아직 없는 것만 뒤에 붙인다.</summary>
        static string AddMissingTerms(string text, string terms)
        {
            string trimmed = (text ?? "").Trim().TrimEnd(',').TrimEnd();
            var existing = new HashSet<string>(trimmed.Split(',', '\n').Select(term => term.Trim()), StringComparer.OrdinalIgnoreCase);
            IEnumerable<string> missing = terms.Split(',').Select(term => term.Trim()).Where(term => !existing.Contains(term));
            return string.Join(", ", new[] { trimmed }.Concat(missing).Where(part => part.Length > 0));
        }

        void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);

            using (new EditorGUI.DisabledScope(running != null))
            {
                DrawCameraList();
                character = (GameObject)EditorGUILayout.ObjectField("캐릭터", character, typeof(GameObject), true);
                EditorGUILayout.Space();
                DrawPrompts();
                EditorGUILayout.Space();
                DrawControls();
                DrawSettings();
            }

            EditorGUILayout.Space();
            DrawButtons();
            if (!string.IsNullOrEmpty(message)) EditorGUILayout.HelpBox(message, messageType);

            foreach (ShotRow row in rows) DrawRow(row);
            EditorGUILayout.EndScrollView();
        }

        void DrawCameraList()
        {
            Camera[] cameras = FindObjectsByType<Camera>(FindObjectsSortMode.None).OrderBy(c => c.name).ToArray();
            checkedCameras.RemoveAll(camera => camera == null);

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField($"카메라 ({checkedCameras.Count}/{cameras.Length})", EditorStyles.boldLabel);
                if (GUILayout.Button("모두 선택", GUILayout.Width(80))) checkedCameras = cameras.ToList();
                if (GUILayout.Button("모두 해제", GUILayout.Width(80))) checkedCameras.Clear();
            }

            using (new EditorGUI.IndentLevelScope())
            {
                foreach (Camera camera in cameras)
                {
                    bool wasChecked = checkedCameras.Contains(camera);
                    bool isChecked = EditorGUILayout.ToggleLeft(camera.name, wasChecked);
                    if (isChecked && !wasChecked) checkedCameras.Add(camera);
                    else if (!isChecked && wasChecked) checkedCameras.Remove(camera);
                }
            }
        }

        void DrawPrompts()
        {
            var style = new GUIStyle(EditorStyles.textArea) { wordWrap = true };
            EditorGUILayout.LabelField("프롬프트");
            prompt = EditorGUILayout.TextArea(prompt, style, GUILayout.MinHeight(60));
            EditorGUILayout.LabelField(
                "포즈를 짧게 적으면 깊이와 함께 더 정확해져요 (예: waving, raising right hand). 좌우는 캐릭터 기준이에요. " +
                "팔마다 길게 설명하면 뒷모습이 되거나 팔이 겹칠 수 있어요.",
                EditorStyles.wordWrappedMiniLabel);
            addAutoPrompt = EditorGUILayout.ToggleLeft(
                new GUIContent($"전신·앞모습 문구 자동 추가 ({AutoPrompt})",
                    "생성할 때 프롬프트 뒤에 붙입니다. 뒷모습을 원하면 끄고, 부정 프롬프트의 from behind, back view도 지우세요."),
                addAutoPrompt);
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("부정 프롬프트");
            negativePrompt = EditorGUILayout.TextArea(negativePrompt, style, GUILayout.MinHeight(40));
        }

        void DrawControls()
        {
            randomSeed = EditorGUILayout.Toggle("매번 새 시드", randomSeed);
            using (new EditorGUI.DisabledScope(randomSeed))
                seed = Math.Max(0, EditorGUILayout.LongField("시드", seed));

            strength = EditorGUILayout.Slider(
                new GUIContent("깊이 제어 강도", "높을수록 깊이 이미지의 포즈와 구도를 강하게 따릅니다. 권장값은 1.5입니다."),
                strength, 0f, MaxStrength);
            if (strength > StrengthWarning)
                EditorGUILayout.HelpBox("강도가 2를 넘으면 색이 뭉치거나 인물이 흐려질 수 있습니다. 권장값은 1.5입니다.", MessageType.Warning);

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(new GUIContent("적용 구간", "생성 과정 중 깊이 제어를 적용할 구간입니다. 끝이 길수록 몸이 마네킹처럼 굳을 수 있습니다. 권장값은 0~0.5입니다."));
                controlStart = Mathf.Clamp(EditorGUILayout.DelayedFloatField(controlStart, GUILayout.Width(50)), 0f, controlEnd);
                EditorGUILayout.MinMaxSlider(ref controlStart, ref controlEnd, 0f, 1f);
                controlEnd = Mathf.Clamp(EditorGUILayout.DelayedFloatField(controlEnd, GUILayout.Width(50)), controlStart, 1f);
            }

            turbo = EditorGUILayout.Toggle(new GUIContent("Turbo", "적은 단계로 빠르게 생성합니다. 구도를 미리 볼 때 쓰세요."), turbo);
            if (turbo)
                EditorGUILayout.HelpBox("Turbo에서는 부정 프롬프트가 적용되지 않습니다. 최종 이미지는 Turbo를 끄고 생성하세요.", MessageType.Info);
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

            // 렌더링이 GUI 상태를 건드리지 않도록 OnGUI가 끝난 뒤에 실행한다.
            using (new EditorGUI.DisabledScope(checkedCameras.Count == 0 || character == null))
            {
                string label = checkedCameras.Count > 1 ? $"{checkedCameras.Count}대 일괄 생성" : "생성";
                if (GUILayout.Button(label, GUILayout.Height(32))) EditorApplication.delayCall += () => Generate(1);

                int total = checkedCameras.Count * SeedBatchSize;
                var seedLabel = new GUIContent(
                    checkedCameras.Count > 1 ? $"시드 {SeedBatchSize}개로 생성 (모두 {total}장)" : $"시드 {SeedBatchSize}개로 생성",
                    "같은 캡처와 설정으로 시드만 바꿔 만듭니다. \"매번 새 시드\"를 끄면 지금 시드 1개와 새 시드 3개를 씁니다.");
                if (GUILayout.Button(seedLabel, GUILayout.Height(32))) EditorApplication.delayCall += () => Generate(SeedBatchSize);
                if (GUILayout.Button("카메라 화면과 깊이만 저장")) EditorApplication.delayCall += CaptureOnly;
            }
            if (GUILayout.Button("결과 폴더 열기"))
            {
                Directory.CreateDirectory(AIShotSettings.instance.OutputFolderFullPath);
                EditorUtility.RevealInFinder(AIShotSettings.instance.OutputFolderFullPath);
            }
        }

        void DrawRow(ShotRow row)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(row.cameraName, EditorStyles.boldLabel);

            Texture2D sample = row.depthImage != null ? row.depthImage : row.cameraImage;
            if (sample != null)
            {
                float aspect = (float)sample.width / sample.height;
                if (row.results.Count > 1) DrawSeedGrid(row, aspect);
                else
                {
                    ShotResult result = row.results.FirstOrDefault();
                    Rect[] cells = NextCells(3, aspect, 0f);
                    DrawImage(cells[0], "카메라", row.cameraImage, row.cameraPath);
                    DrawImage(cells[1], "깊이", row.depthImage, row.depthPath);
                    DrawImage(cells[2], "결과", result?.image, result?.path);
                }
            }

            if (!string.IsNullOrEmpty(row.status)) EditorGUILayout.HelpBox(row.status, row.statusType);
            foreach (ShotResult result in row.results)
            {
                // 여러 장일 때 진행 상태는 칸 안에 표시하고, 여기에는 문제가 있는 것만 적는다.
                if (row.results.Count == 1) EditorGUILayout.HelpBox(result.status, result.statusType);
                else if (result.statusType == MessageType.Error)
                    EditorGUILayout.HelpBox($"시드 {result.seed}: {result.status}", MessageType.Error);
            }
        }

        void DrawSeedGrid(ShotRow row, float aspect)
        {
            const float buttonHeight = 22f;
            int columns = EditorGUIUtility.currentViewWidth >= 800f ? 4 : 2;

            Rect[] cells = NextCells(columns, aspect, 0f);
            DrawImage(cells[0], "카메라", row.cameraImage, row.cameraPath);
            DrawImage(cells[1], "깊이", row.depthImage, row.depthPath);

            for (int i = 0; i < row.results.Count; i++)
            {
                if (i % columns == 0) cells = NextCells(columns, aspect, buttonHeight);
                ShotResult result = row.results[i];
                Rect cell = cells[i % columns];
                var imageCell = new Rect(cell.x, cell.y, cell.width, cell.height - buttonHeight);
                if (result.selected)
                    EditorGUI.DrawRect(new Rect(cell.x - 2f, cell.y + 16f, cell.width + 4f, imageCell.height - 14f), SelectedColor);
                DrawImage(imageCell, $"시드 {result.seed}", result.image, result.path, result.status);

                var button = new Rect(cell.x, cell.yMax - buttonHeight + 3f, cell.width, buttonHeight - 4f);
                using (new EditorGUI.DisabledScope(running != null || result.image == null || result.selected))
                    if (GUI.Button(button, result.selected ? "선택됨" : "이 시드 선택")) SelectResult(row, result);
            }
        }

        static readonly Color SelectedColor = new Color(0.25f, 0.6f, 1f);

        /// <summary>창 너비에 맞춰 한 줄을 같은 크기의 칸으로 나눈다.</summary>
        static Rect[] NextCells(int columns, float aspect, float extraHeight)
        {
            const float gap = 6f;
            float width = (EditorGUIUtility.currentViewWidth - 30f - gap * (columns - 1)) / columns;
            Rect line = GUILayoutUtility.GetRect(width * columns + gap * (columns - 1), width / aspect + 18f + extraHeight, GUILayout.ExpandWidth(false));
            return Enumerable.Range(0, columns).Select(i => new Rect(line.x + (width + gap) * i, line.y, width, line.height)).ToArray();
        }

        static void DrawImage(Rect rect, string label, Texture2D image, string path, string placeholder = "")
        {
            GUI.Label(new Rect(rect.x, rect.y, rect.width, 18f), label, EditorStyles.centeredGreyMiniLabel);
            var imageRect = new Rect(rect.x, rect.y + 18f, rect.width, rect.height - 18f);
            if (image == null)
            {
                EditorGUI.DrawRect(imageRect, new Color(0f, 0f, 0f, 0.25f));
                GUI.Label(imageRect, placeholder, new GUIStyle(EditorStyles.centeredGreyMiniLabel) { wordWrap = true });
                return;
            }

            GUI.DrawTexture(imageRect, image, ScaleMode.ScaleToFit);
            if (GUI.Button(imageRect, new GUIContent("", "클릭하면 원본 크기로 엽니다."), GUIStyle.none))
                EditorUtility.OpenWithDefaultApp(path);
        }

        /// <summary>고른 결과의 시드를 고정해 다음 생성에 이어서 쓴다. 나머지 결과 파일은 그대로 둔다.</summary>
        void SelectResult(ShotRow row, ShotResult result)
        {
            foreach (ShotResult other in row.results) other.selected = other == result;
            seed = result.seed;
            randomSeed = false;
            GUI.FocusControl(null); // 시드 칸을 편집 중이면 바뀐 값이 보이지 않는다.
            SetMessage($"선택: {Path.GetFileName(result.path)}\n시드를 {seed}(으)로 고정했습니다. 새 시드를 쓰려면 \"매번 새 시드\"를 켜세요.", MessageType.Info);
        }

        void CaptureOnly()
        {
            if (this == null || running != null) return;
            CaptureAll();
            foreach (ShotRow row in rows.Where(r => r.shot != null))
                row.Set($"저장: {Path.GetFileName(row.depthPath)}", MessageType.Info);
            SetMessage($"{rows.Count(r => r.shot != null)}/{rows.Count}대 저장했습니다.", MessageType.Info);
        }

        /// <summary>체크한 카메라를 한꺼번에 캡처한다. 생성하는 동안 씬을 바꿔도 결과가 섞이지 않는다.</summary>
        void CaptureAll()
        {
            foreach (ShotRow row in rows) row.ReleaseImages();
            rows.Clear();

            foreach (Camera camera in checkedCameras.Where(c => c != null).OrderBy(c => c.name))
            {
                var row = new ShotRow { cameraName = camera.name };
                rows.Add(row);
                try
                {
                    row.shot = ShotGenerator.Capture(camera, character, AIShotSettings.instance);
                    row.cameraPath = row.shot.cameraPath;
                    row.depthPath = row.shot.depthPath;
                    row.LoadImages();
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    row.Set(e.Message, MessageType.Error);
                }
            }
        }

        /// <summary>체크한 카메라마다 시드 개수만큼 생성한다. 모든 카메라가 같은 시드를 쓴다.</summary>
        async void Generate(int seedCount)
        {
            if (this == null || running != null) return;
            List<long> seeds = PickSeeds(seedCount);
            seed = seeds[0];
            List<ShotOptions> options = seeds.Select(BuildOptions).ToList();

            var cancellation = new CancellationTokenSource();
            running = cancellation;
            try
            {
                CaptureAll();
                foreach (ShotRow row in rows.Where(row => row.shot != null))
                    row.results = seeds.Select(value => new ShotResult { seed = value }).ToList();

                int total = rows.Sum(row => row.results.Count);
                int current = 0;
                foreach (ShotRow row in rows.ToList())
                {
                    for (int i = 0; i < row.results.Count && !cancellation.IsCancellationRequested; i++)
                    {
                        SetMessage($"{++current}/{total} {row.cameraName} (시드 {seeds[i]})", MessageType.None);
                        Shot shot = i == 0 ? row.shot : row.shot.CopyForNewSeed();
                        await GenerateResult(row, row.results[i], shot, options[i], cancellation.Token);
                    }
                }

                List<ShotResult> results = rows.SelectMany(row => row.results).ToList();
                foreach (ShotResult result in results.Where(r => !r.finished)) result.Set("취소했습니다.", MessageType.Warning, true);
                int succeeded = results.Count(r => !string.IsNullOrEmpty(r.path));
                int requested = rows.Count * seeds.Count;
                SetMessage($"{requested}장 중 {succeeded}장 완료" + (seeds.Count == 1 ? $" (시드 {seeds[0]})" : ""),
                    succeeded == requested ? MessageType.Info : MessageType.Warning);
            }
            finally
            {
                running = null;
                cancellation.Dispose();
                if (this != null) Repaint();
            }
        }

        ShotOptions BuildOptions(long shotSeed) => new ShotOptions
        {
            prompt = addAutoPrompt ? AddMissingTerms(prompt, AutoPrompt) : prompt,
            negativePrompt = negativePrompt,
            seed = shotSeed,
            controlStrength = strength,
            controlStart = controlStart,
            controlEnd = controlEnd,
            turbo = turbo
        };

        /// <summary>한 장을 생성한다. 실패해도 예외를 던지지 않아 다음 장으로 넘어갈 수 있다.</summary>
        async Task GenerateResult(ShotRow row, ShotResult result, Shot shot, ShotOptions options, CancellationToken token)
        {
            try
            {
                await ShotGenerator.GenerateAsync(shot, options, AIShotSettings.instance, status =>
                {
                    result.Set(status, MessageType.None, false);
                    if (this != null) Repaint();
                }, token);
                result.Set($"완료: {Path.GetFileName(shot.resultPath)}", MessageType.Info, true);
            }
            catch (OperationCanceledException)
            {
                result.Set("취소했습니다.", MessageType.Warning, true);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                result.Set(e.Message, MessageType.Error, true);
            }

            // JSON 저장만 실패했더라도 받은 결과 이미지는 보여준다.
            result.path = shot.resultPath;
            if (this != null) row.LoadImages(); // 생성 도중 창이 닫혔으면 파일만 남긴다.
        }

        /// <summary>시드를 고정했으면 그 시드를 첫 번째로 쓰고 나머지는 새로 뽑는다.</summary>
        List<long> PickSeeds(int count)
        {
            var random = new System.Random();
            var seeds = new List<long>();
            if (!randomSeed) seeds.Add(seed);
            while (seeds.Count < count)
            {
                // 다른 프로그램에서 열어도 값이 변하지 않게 2^53 미만으로 만든다.
                long value = (long)(random.NextDouble() * (1L << 53));
                if (!seeds.Contains(value)) seeds.Add(value);
            }
            return seeds;
        }

        void SetMessage(string text, MessageType type)
        {
            message = text;
            messageType = type;
            if (this != null) Repaint();
        }
    }
}
