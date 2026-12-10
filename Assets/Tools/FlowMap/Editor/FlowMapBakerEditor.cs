using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace VFX.Tools.Editor
{
    /// <summary>Inspector and Scene View tools for <see cref="FlowMapBaker"/>.</summary>
    [CustomEditor(typeof(FlowMapBaker))]
    public sealed class FlowMapBakerEditor : UnityEditor.Editor
    {
        private enum PreviewChannel
        {
            Flow,
            Blue,
            Alpha
        }

        private const string PrefsPrefix = "VFX.FlowMap.";
        private const string ShowArrowsKey = PrefsPrefix + "ShowArrows";
        private const string ArrowDensityKey = PrefsPrefix + "ArrowDensity";
        private const string PreviewChannelKey = PrefsPrefix + "PreviewChannel";
        private const int DefaultArrowDensity = 32;
        private const int MinArrowDensity = 4;
        private const int MaxArrowDensity = 96;

        private const float PreviewMaxSize = 256f;
        private const float BakeButtonHeight = 30f;
        private const float HandleSizeFactor = 0.08f;
        private const float MinArrowLength = 0.02f;
        private const float ArrowCellFill = 0.9f;
        private const float ArrowHeadLength = 0.35f;
        private const float ArrowHeadAngle = 25f;
        // Lifts arrows slightly above the preview quad to avoid z-fighting.
        private const float ArrowLift = 0.02f;
        private const int ArrowColorBuckets = 4;

        private static readonly int[] ResolutionOptions = { 64, 128, 256, 512, 1024, 2048, 4096 };
        private static readonly GUIContent[] ResolutionLabels =
        {
            new GUIContent("64"), new GUIContent("128"), new GUIContent("256"), new GUIContent("512"),
            new GUIContent("1024"), new GUIContent("2048"), new GUIContent("4096")
        };
        private static readonly Color SlowArrowColor = new Color(0.2f, 0.6f, 1f, 1f);
        private static readonly Color FastArrowColor = new Color(1f, 0.85f, 0.2f, 1f);
        private static readonly Color AreaHandleColor = new Color(0.2f, 0.8f, 1f, 1f);

        private SerializedProperty _settings;
        private SerializedProperty _sources;
        private SerializedProperty _previewRenderer;
        private SerializedProperty _fitPreviewToArea;
        private SerializedProperty _outputTexture;

        private FlowMapBaker Baker => (FlowMapBaker)target;

        private void OnEnable()
        {
            _settings = serializedObject.FindProperty("settings");
            _sources = serializedObject.FindProperty("sources");
            _previewRenderer = serializedObject.FindProperty("previewRenderer");
            _fitPreviewToArea = serializedObject.FindProperty("fitPreviewToArea");
            _outputTexture = serializedObject.FindProperty("outputTexture");
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            if (Foldout("Area", true))
                DrawAreaSection();
            if (Foldout("Sources", true))
                DrawSourcesSection();
            if (Foldout("Simulation", false))
                DrawSimulationSection();
            if (Foldout("Brush & Processing", true))
                DrawProcessingSection();
            if (Foldout("Output", true))
                DrawOutputSection();
            if (Foldout("Preview", true))
                DrawPreviewSection();

            serializedObject.ApplyModifiedProperties();

            EditorGUILayout.Space();
            DrawBakeButtons();
            DrawStats();
            DrawPreviewImage();
        }

        /// <summary>Bakes with a cancellable progress bar, optionally saving the result. Returns false if cancelled.</summary>
        public static bool BakeWithProgress(FlowMapBaker baker, bool save)
        {
            FlowMapResult result;
            try
            {
                result = baker.Bake((progress, info) => !EditorUtility.DisplayCancelableProgressBar("Flow Map Baker", info, progress));
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            if (result == null)
            {
                Debug.Log("Flow Map Baker: bake cancelled.", baker);
                return false;
            }

            if (result.Stats.SystemCount == 0)
                Debug.LogWarning("Flow Map Baker: no active particle systems found. Add sources or child particle systems.", baker);
            else if (result.Stats.ParticleSamples == 0)
                Debug.LogWarning("Flow Map Baker: no particles reached the bake area. Check source positions, Capture Height and Warmup Time.", baker);

            if (save)
                FlowMapExporter.Save(baker, result);

            SceneView.RepaintAll();
            return true;
        }

        private void DrawAreaSection()
        {
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.PropertyField(Setting("areaSize"));
            EditorGUILayout.PropertyField(Setting("captureHeight"));

            SerializedProperty resolution = Setting("resolution");
            EditorGUILayout.IntPopup(resolution, ResolutionLabels, ResolutionOptions,
                new GUIContent("Resolution", resolution.tooltip));
            EditorGUILayout.PropertyField(Setting("matchAreaAspect"));
            EditorGUILayout.PropertyField(Setting("tileable"));
            bool areaChanged = EditorGUI.EndChangeCheck();

            Vector2Int size = Baker.Settings.GetTextureSize();
            Vector2 texel = Baker.Settings.GetTexelSize();
            EditorGUILayout.LabelField(" ", $"Texture {size.x} x {size.y}, texel {texel.x:0.###} x {texel.y:0.###} m",
                EditorStyles.miniLabel);

            if (areaChanged)
            {
                serializedObject.ApplyModifiedProperties();
                FitPreview(Baker);
            }
        }

        private void DrawSourcesSection()
        {
            EditorGUILayout.PropertyField(_sources);
            EditorGUILayout.PropertyField(Setting("includeChildSystems"));

            List<ParticleSystem> systems = FlowMapSimulator.CollectSystems(Baker.GetSources(), Baker.Settings.includeChildSystems);
            if (systems.Count == 0)
            {
                EditorGUILayout.HelpBox("No particle systems. Add a source below, or assign systems to the list.", MessageType.Warning);
            }
            else
            {
                string origin = HasExplicitSources() ? "from the list" : "found under this object";
                EditorGUILayout.LabelField(" ", $"{systems.Count} particle system(s) {origin}", EditorStyles.miniLabel);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                Vector2 area = Baker.Settings.areaSize;
                if (GUILayout.Button(new GUIContent("Add Source", "Particle emitter at the near edge of the area, flowing along +Z.")))
                    PingCreated(FlowMapFactory.CreateSource(Baker, new Vector3(0f, 0f, -area.y * 0.5f + 0.5f), 0f).gameObject);
                if (GUILayout.Button(new GUIContent("Add Vortex", "Force field that swirls particles around its Y axis.")))
                    PingCreated(FlowMapFactory.CreateVortex(Baker, Vector3.zero).gameObject);
                if (GUILayout.Button(new GUIContent("Add Obstacle", "Cylinder collider that particles flow around.")))
                    PingCreated(FlowMapFactory.CreateObstacle(Baker, Vector3.zero, 2f));
            }
        }

        private void DrawSimulationSection()
        {
            EditorGUILayout.PropertyField(Setting("warmupTime"));
            EditorGUILayout.PropertyField(Setting("captureTime"));
            EditorGUILayout.PropertyField(Setting("sampleRate"));
            SerializedProperty deterministic = Setting("deterministic");
            EditorGUILayout.PropertyField(deterministic);
            if (deterministic.boolValue)
            {
                using (new EditorGUI.IndentLevelScope())
                    EditorGUILayout.PropertyField(Setting("randomSeed"));
            }

            FlowMapBakeSettings settings = Baker.Settings;
            int steps = Mathf.CeilToInt((settings.warmupTime + settings.captureTime) * settings.sampleRate);
            EditorGUILayout.LabelField(" ", $"{steps} simulation steps", EditorStyles.miniLabel);
        }

        private void DrawProcessingSection()
        {
            EditorGUILayout.PropertyField(Setting("brushRadius"));
            EditorGUILayout.PropertyField(Setting("weightByAlpha"));
            EditorGUILayout.PropertyField(Setting("weightBySize"));
            EditorGUILayout.Space(2f);
            EditorGUILayout.PropertyField(Setting("emptyAreas"));
            EditorGUILayout.PropertyField(Setting("coverageThreshold"));
            EditorGUILayout.PropertyField(Setting("smoothing"));
            EditorGUILayout.Space(2f);

            SerializedProperty magnitude = Setting("magnitude");
            EditorGUILayout.PropertyField(magnitude);
            EditorGUILayout.PropertyField(Setting("maxSpeed"), new GUIContent("Max Speed (0 = Auto)", Setting("maxSpeed").tooltip));
            EditorGUILayout.PropertyField(Setting("strength"));
        }

        private void DrawOutputSection()
        {
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.PropertyField(Setting("blueChannel"));
            EditorGUILayout.PropertyField(Setting("alphaChannel"));
            EditorGUILayout.PropertyField(Setting("invertX"), new GUIContent("Invert Red (X)", Setting("invertX").tooltip));
            EditorGUILayout.PropertyField(Setting("invertY"), new GUIContent("Invert Green (Y)", Setting("invertY").tooltip));
            EditorGUILayout.PropertyField(Setting("fileFormat"));
            bool encodingChanged = EditorGUI.EndChangeCheck();

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PropertyField(Setting("outputPath"));
                if (GUILayout.Button(new GUIContent("...", "Choose the output file."), EditorStyles.miniButton, GUILayout.Width(28f)))
                    PickOutputPath();
            }

            using (new EditorGUI.DisabledScope(true))
                EditorGUILayout.PropertyField(_outputTexture, new GUIContent("Saved Texture"));

            if (encodingChanged)
            {
                serializedObject.ApplyModifiedProperties();
                // Output settings only change the encoding: re-encode without simulating again.
                if (Baker.LastResult != null)
                    Baker.RebuildBakedTexture();
                else
                    Baker.RefreshPreview();
            }
        }

        private void DrawPreviewSection()
        {
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.PropertyField(_previewRenderer);
            EditorGUILayout.PropertyField(_fitPreviewToArea);
            if (EditorGUI.EndChangeCheck())
            {
                serializedObject.ApplyModifiedProperties();
                Baker.RefreshPreview();
                FitPreview(Baker);
            }

            if (_previewRenderer.objectReferenceValue == null && GUILayout.Button("Create Preview Quad"))
                FlowMapFactory.CreatePreviewQuad(Baker);

            EditorGUI.BeginChangeCheck();
            bool showArrows = EditorGUILayout.Toggle(new GUIContent("Scene Arrows", "Draw the last bake as arrows in the Scene View."),
                EditorPrefs.GetBool(ShowArrowsKey, true));
            int density = showArrows
                ? EditorGUILayout.IntSlider(new GUIContent("Arrow Density", "Arrows along the longer side of the area."),
                    EditorPrefs.GetInt(ArrowDensityKey, DefaultArrowDensity), MinArrowDensity, MaxArrowDensity)
                : EditorPrefs.GetInt(ArrowDensityKey, DefaultArrowDensity);
            if (EditorGUI.EndChangeCheck())
            {
                EditorPrefs.SetBool(ShowArrowsKey, showArrows);
                EditorPrefs.SetInt(ArrowDensityKey, density);
                SceneView.RepaintAll();
            }
        }

        private void DrawBakeButtons()
        {
            FlowMapResult result = Baker.LastResult;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("Bake", "Simulate the sources and preview the result without saving."), GUILayout.Height(BakeButtonHeight)))
                    BakeWithProgress(Baker, false);
                if (GUILayout.Button(new GUIContent("Bake & Save", "Simulate, then save to the output path."), GUILayout.Height(BakeButtonHeight)))
                    BakeWithProgress(Baker, true);
            }

            using (new EditorGUILayout.HorizontalScope())
            using (new EditorGUI.DisabledScope(result == null))
            {
                if (GUILayout.Button("Save"))
                    FlowMapExporter.Save(Baker, result);
                if (GUILayout.Button("Save As..."))
                    FlowMapExporter.SaveAs(Baker, result);
                if (GUILayout.Button(new GUIContent("Clear", "Forget the last bake and show the saved texture again.")))
                {
                    Baker.ClearBake();
                    SceneView.RepaintAll();
                }
            }

            if (Baker.HasUnsavedBake)
                EditorGUILayout.HelpBox("The preview shows an unsaved bake.", MessageType.Info);
        }

        private void DrawStats()
        {
            FlowMapResult result = Baker.LastResult;
            if (result == null)
                return;

            FlowMapBakeStats stats = result.Stats;
            EditorGUILayout.HelpBox(
                $"{result.Width} x {result.Height}, baked in {stats.Seconds:0.00} s\n" +
                $"Systems: {stats.SystemCount}, capture steps: {stats.CaptureSteps}, particle samples: {stats.ParticleSamples:N0}\n" +
                $"Covered area: {stats.CoveredFraction:P0}, reference speed: {stats.ReferenceSpeed:0.##} m/s",
                stats.ParticleSamples == 0 ? MessageType.Warning : MessageType.None);
        }

        private void DrawPreviewImage()
        {
            Texture2D texture = Baker.GetPreviewTexture();
            if (texture == null)
                return;

            EditorGUILayout.Space();
            var channel = (PreviewChannel)EditorPrefs.GetInt(PreviewChannelKey, (int)PreviewChannel.Flow);
            EditorGUI.BeginChangeCheck();
            channel = (PreviewChannel)GUILayout.Toolbar((int)channel, new[] { "Flow (RG)", "Blue", "Alpha" });
            if (EditorGUI.EndChangeCheck())
                EditorPrefs.SetInt(PreviewChannelKey, (int)channel);

            float width = Mathf.Min(EditorGUIUtility.currentViewWidth - 40f, PreviewMaxSize);
            float height = width * texture.height / texture.width;
            Rect rect = GUILayoutUtility.GetRect(width, height, GUILayout.ExpandWidth(false));
            rect.x = (EditorGUIUtility.currentViewWidth - rect.width) * 0.5f;

            switch (channel)
            {
                case PreviewChannel.Flow:
                    EditorGUI.DrawPreviewTexture(rect, texture, null, ScaleMode.ScaleToFit, 0f, 0f,
                        ColorWriteMask.Red | ColorWriteMask.Green);
                    break;
                case PreviewChannel.Blue:
                    EditorGUI.DrawPreviewTexture(rect, texture, null, ScaleMode.ScaleToFit, 0f, 0f, ColorWriteMask.Blue);
                    break;
                default:
                    EditorGUI.DrawTextureAlpha(rect, texture, ScaleMode.ScaleToFit);
                    break;
            }
        }

        private void OnSceneGUI()
        {
            FlowMapBaker baker = Baker;
            DrawAreaHandles(baker);
            if (EditorPrefs.GetBool(ShowArrowsKey, true) && baker.LastResult != null)
                DrawFlowArrows(baker, baker.LastResult, EditorPrefs.GetInt(ArrowDensityKey, DefaultArrowDensity));
        }

        /// <summary>Four edge handles that resize the area symmetrically.</summary>
        private static void DrawAreaHandles(FlowMapBaker baker)
        {
            Matrix4x4 areaToWorld = baker.AreaToWorld;
            Vector2 size = baker.Settings.areaSize;
            Vector3 center = areaToWorld.MultiplyPoint3x4(Vector3.zero);
            Vector3[] axes = { Vector3.right, Vector3.left, Vector3.forward, Vector3.back };

            Handles.color = AreaHandleColor;
            foreach (Vector3 localAxis in axes)
            {
                bool alongX = Mathf.Abs(localAxis.x) > 0f;
                float half = (alongX ? size.x : size.y) * 0.5f;
                Vector3 worldAxis = areaToWorld.MultiplyVector(localAxis);
                Vector3 position = center + worldAxis * half;
                float handleSize = HandleUtility.GetHandleSize(position) * HandleSizeFactor;

                EditorGUI.BeginChangeCheck();
                Vector3 moved = Handles.Slider(position, worldAxis, handleSize, Handles.CubeHandleCap, 0f);
                if (!EditorGUI.EndChangeCheck())
                    continue;

                float newSize = Mathf.Max(0.01f, Vector3.Dot(moved - center, worldAxis) * 2f);
                Undo.RecordObject(baker, "Resize Flow Map Area");
                if (alongX)
                    baker.Settings.areaSize.x = newSize;
                else
                    baker.Settings.areaSize.y = newSize;
                EditorUtility.SetDirty(baker);
                FitPreview(baker);
            }
        }

        private static void DrawFlowArrows(FlowMapBaker baker, FlowMapResult result, int density)
        {
            Vector2 size = baker.Settings.areaSize;
            float cell = Mathf.Max(size.x, size.y) / density;
            int countX = Mathf.Max(1, Mathf.RoundToInt(size.x / cell));
            int countY = Mathf.Max(1, Mathf.RoundToInt(size.y / cell));
            Matrix4x4 areaToWorld = baker.AreaToWorld;
            Quaternion headLeft = Quaternion.Euler(0f, ArrowHeadAngle, 0f);
            Quaternion headRight = Quaternion.Euler(0f, -ArrowHeadAngle, 0f);

            // Arrows are grouped by length into color buckets, one draw call per bucket.
            var buckets = new List<Vector3>[ArrowColorBuckets];
            for (int b = 0; b < ArrowColorBuckets; b++)
                buckets[b] = new List<Vector3>();

            for (int y = 0; y < countY; y++)
            {
                float v = (y + 0.5f) / countY;
                for (int x = 0; x < countX; x++)
                {
                    float u = (x + 0.5f) / countX;
                    Vector2 flow = result.SampleFlow(u, v);
                    float length = flow.magnitude;
                    if (length < MinArrowLength)
                        continue;

                    var center = new Vector3((u - 0.5f) * size.x, ArrowLift, (v - 0.5f) * size.y);
                    var direction = new Vector3(flow.x, 0f, flow.y) / length;
                    float arrowLength = cell * ArrowCellFill * length;
                    Vector3 tail = center - direction * (arrowLength * 0.5f);
                    Vector3 tip = center + direction * (arrowLength * 0.5f);
                    Vector3 back = -direction * (arrowLength * ArrowHeadLength);

                    int bucket = Mathf.Min(ArrowColorBuckets - 1, Mathf.FloorToInt(length * ArrowColorBuckets));
                    List<Vector3> lines = buckets[bucket];
                    AddLine(lines, areaToWorld, tail, tip);
                    AddLine(lines, areaToWorld, tip, tip + headLeft * back);
                    AddLine(lines, areaToWorld, tip, tip + headRight * back);
                }
            }

            for (int b = 0; b < ArrowColorBuckets; b++)
            {
                if (buckets[b].Count == 0)
                    continue;
                Handles.color = Color.Lerp(SlowArrowColor, FastArrowColor, b / (float)(ArrowColorBuckets - 1));
                Handles.DrawLines(buckets[b].ToArray());
            }
        }

        private static void AddLine(List<Vector3> lines, Matrix4x4 areaToWorld, Vector3 from, Vector3 to)
        {
            lines.Add(areaToWorld.MultiplyPoint3x4(from));
            lines.Add(areaToWorld.MultiplyPoint3x4(to));
        }

        private static void FitPreview(FlowMapBaker baker)
        {
            Renderer preview = baker.PreviewRenderer;
            if (preview == null || !baker.FitPreviewToArea)
                return;

            Undo.RecordObject(preview.transform, "Fit Flow Map Preview");
            baker.ApplyPreviewFit();
        }

        private void PickOutputPath()
        {
            FlowMapBakeSettings settings = Baker.Settings;
            string directory = System.IO.Path.GetDirectoryName(settings.outputPath);
            string path = EditorUtility.SaveFilePanelInProject("Flow Map Output", System.IO.Path.GetFileNameWithoutExtension(settings.outputPath),
                settings.FileExtension.TrimStart('.'), "Choose where Bake & Save writes the flow map.",
                string.IsNullOrEmpty(directory) ? "Assets" : directory);
            if (string.IsNullOrEmpty(path))
                return;

            Undo.RecordObject(Baker, "Set Flow Map Output");
            settings.outputPath = path;
            EditorUtility.SetDirty(Baker);
            GUIUtility.ExitGUI();
        }

        private bool HasExplicitSources()
        {
            foreach (ParticleSystem source in Baker.Sources)
            {
                if (source != null)
                    return true;
            }

            return false;
        }

        private void PingCreated(GameObject created)
        {
            EditorGUIUtility.PingObject(created);
        }

        private SerializedProperty Setting(string name) => _settings.FindPropertyRelative(name);

        private static bool Foldout(string title, bool defaultState)
        {
            string key = PrefsPrefix + "Foldout." + title;
            bool state = SessionState.GetBool(key, defaultState);
            bool newState = EditorGUILayout.BeginFoldoutHeaderGroup(state, title);
            EditorGUILayout.EndFoldoutHeaderGroup();
            if (newState != state)
                SessionState.SetBool(key, newState);
            return newState;
        }
    }
}
