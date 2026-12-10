using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace VFX.Tools
{
    /// <summary>
    /// Bakes a flow map texture from particle systems. The bake area is a rectangle on the
    /// baker's local XZ plane: texture U follows local +X and V follows local +Z.
    /// Particles are simulated, their planar velocities are splatted into a grid,
    /// then blurred, filled and encoded as RG = flow, B / A = optional extra data.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("VFX/Flow Map Baker")]
    public sealed class FlowMapBaker : MonoBehaviour
    {
        private static readonly int FlowMapId = Shader.PropertyToID("_FlowMap");
        private static readonly int FlowInvertId = Shader.PropertyToID("_FlowInvert");

        // A particle brush radius covers about two standard deviations of the Gaussian.
        private const float BrushRadiusToSigma = 0.5f;
        // Extra padding texels for the bilinear splat footprint.
        private const int SplatPadding = 2;
        private const float ProcessingProgress = 0.95f;
        private const float GizmoHeightAlpha = 0.15f;

        [SerializeField] private FlowMapBakeSettings settings = new FlowMapBakeSettings();

        [Tooltip("Particle systems that drive the flow. Leave empty to use every particle system under this object.")]
        [SerializeField] private List<ParticleSystem> sources = new List<ParticleSystem>();

        [Tooltip("Renderer that shows the result (usually a quad with the VFX/FlowMap Preview material).")]
        [SerializeField] private Renderer previewRenderer;

        [Tooltip("Keep the preview renderer's transform matched to the bake area (for the generated preview quad).")]
        [SerializeField] private bool fitPreviewToArea = true;

        [Tooltip("Last saved flow map texture.")]
        [SerializeField] private Texture2D outputTexture;

        private Texture2D _bakedTexture;
        private MaterialPropertyBlock _propertyBlock;

        /// <summary>Bake parameters.</summary>
        public FlowMapBakeSettings Settings => settings;

        /// <summary>Explicit source list (may be empty, see <see cref="GetSources"/>).</summary>
        public List<ParticleSystem> Sources => sources;

        public Renderer PreviewRenderer
        {
            get => previewRenderer;
            set
            {
                previewRenderer = value;
                RefreshPreview();
            }
        }

        public bool FitPreviewToArea
        {
            get => fitPreviewToArea;
            set => fitPreviewToArea = value;
        }

        /// <summary>Saved texture asset. Setting it updates the preview.</summary>
        public Texture2D OutputTexture
        {
            get => outputTexture;
            set
            {
                outputTexture = value;
                RefreshPreview();
            }
        }

        /// <summary>Result of the last bake in this session (not serialized).</summary>
        public FlowMapResult LastResult { get; private set; }

        /// <summary>Unscaled area space to world space. Scale is ignored: the area size is explicit.</summary>
        public Matrix4x4 AreaToWorld => Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);

        /// <summary>Particle systems the bake uses: the explicit list, or all child systems if the list is empty.</summary>
        public List<ParticleSystem> GetSources()
        {
            var result = new List<ParticleSystem>();
            foreach (ParticleSystem source in sources)
            {
                if (source != null)
                    result.Add(source);
            }

            if (result.Count == 0)
                result.AddRange(GetComponentsInChildren<ParticleSystem>());
            return result;
        }

        /// <summary>
        /// Simulates the sources and builds the flow map. Returns null if cancelled.
        /// The result is kept in <see cref="LastResult"/> and shown on the preview renderer.
        /// </summary>
        public FlowMapResult Bake(FlowMapProgressCallback progress = null)
        {
            settings.Validate();
            Stopwatch stopwatch = Stopwatch.StartNew();

            Vector2Int size = settings.GetTextureSize();
            Vector2 texel = settings.GetTexelSize();
            Vector2 brushSigma = settings.brushRadius * BrushRadiusToSigma * new Vector2(1f / texel.x, 1f / texel.y);
            Vector2 smoothingSigma = settings.smoothing * BrushRadiusToSigma * new Vector2(1f / texel.x, 1f / texel.y);
            int padding = Mathf.Max(FlowMapBlur.GetExtent(brushSigma.x), FlowMapBlur.GetExtent(brushSigma.y)) + SplatPadding;

            var field = new FlowMapField(size.x, size.y, padding, settings.tileable);
            var stats = new FlowMapBakeStats();
            if (!FlowMapSimulator.Run(GetSources(), AreaToWorld.inverse, settings, field, progress, ref stats))
                return null;

            progress?.Invoke(ProcessingProgress, "Processing flow field");
            FlowMapResult result = FlowMapProcessor.Process(field, settings, brushSigma, smoothingSigma, stats);
            result.Stats.Seconds = stopwatch.Elapsed.TotalSeconds;

            LastResult = result;
            RebuildBakedTexture();
            return result;
        }

        /// <summary>Re-encodes the last bake (after output settings change) without simulating again.</summary>
        public void RebuildBakedTexture()
        {
            DestroyBakedTexture();
            if (LastResult != null)
            {
                _bakedTexture = LastResult.CreateTexture(settings, TextureFormat.RGBAHalf);
                _bakedTexture.hideFlags = HideFlags.HideAndDontSave;
            }

            RefreshPreview();
        }

        /// <summary>Texture to show: the unsaved bake if there is one, otherwise the saved asset.</summary>
        public Texture2D GetPreviewTexture() => _bakedTexture != null ? _bakedTexture : outputTexture;

        /// <summary>True when the preview shows a bake that is not saved yet.</summary>
        public bool HasUnsavedBake => _bakedTexture != null;

        /// <summary>Forgets the last bake and shows the saved texture again.</summary>
        public void ClearBake()
        {
            LastResult = null;
            ReleaseBakedTexture();
        }

        /// <summary>Drops the unsaved preview texture (for example after saving) but keeps <see cref="LastResult"/>.</summary>
        public void ReleaseBakedTexture()
        {
            DestroyBakedTexture();
            RefreshPreview();
        }

        /// <summary>Pushes the current flow map and channel convention to the preview renderer.</summary>
        public void RefreshPreview()
        {
            if (previewRenderer == null)
                return;

            _propertyBlock ??= new MaterialPropertyBlock();
            previewRenderer.GetPropertyBlock(_propertyBlock);
            Texture2D texture = GetPreviewTexture();
            if (texture != null)
                _propertyBlock.SetTexture(FlowMapId, texture);
            else
                _propertyBlock.Clear();

            // The preview shader multiplies the decoded flow by this, undoing the export inversion.
            _propertyBlock.SetVector(FlowInvertId, new Vector4(settings.invertX ? -1f : 1f, settings.invertY ? -1f : 1f, 0f, 0f));
            previewRenderer.SetPropertyBlock(_propertyBlock);
        }

        /// <summary>Places a quad preview renderer on the area: centered, lying on XZ, scaled to the area size.</summary>
        public void ApplyPreviewFit()
        {
            if (!fitPreviewToArea || previewRenderer == null || previewRenderer.transform == transform)
                return;

            Transform previewTransform = previewRenderer.transform;
            if (previewTransform.parent != transform)
                return;

            // A Unity quad lies on its local XY plane; +90 degrees around X maps its +Y onto the area's +Z.
            previewTransform.localPosition = Vector3.zero;
            previewTransform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            previewTransform.localScale = new Vector3(settings.areaSize.x, settings.areaSize.y, 1f);
        }

        private void OnEnable()
        {
            RefreshPreview();
        }

        private void OnDisable()
        {
            if (previewRenderer != null)
                previewRenderer.SetPropertyBlock(null);
            DestroyBakedTexture();
        }

        private void OnValidate()
        {
            settings ??= new FlowMapBakeSettings();
            settings.Validate();
            RefreshPreview();
        }

        private void DestroyBakedTexture()
        {
            if (_bakedTexture == null)
                return;

            if (Application.isPlaying)
                Destroy(_bakedTexture);
            else
                DestroyImmediate(_bakedTexture);
            _bakedTexture = null;
        }

        private void OnDrawGizmos()
        {
            DrawAreaGizmo(new Color(0.2f, 0.8f, 1f, 0.35f));
        }

        private void OnDrawGizmosSelected()
        {
            DrawAreaGizmo(new Color(0.2f, 0.8f, 1f, 1f));
            if (settings.captureHeight <= 0f)
                return;

            Gizmos.matrix = AreaToWorld;
            Gizmos.color = new Color(0.2f, 0.8f, 1f, GizmoHeightAlpha);
            Gizmos.DrawWireCube(Vector3.zero, new Vector3(settings.areaSize.x, settings.captureHeight * 2f, settings.areaSize.y));
            Gizmos.matrix = Matrix4x4.identity;
        }

        private void DrawAreaGizmo(Color color)
        {
            Gizmos.matrix = AreaToWorld;
            Gizmos.color = color;
            Gizmos.DrawWireCube(Vector3.zero, new Vector3(settings.areaSize.x, 0f, settings.areaSize.y));
            Gizmos.matrix = Matrix4x4.identity;
        }
    }
}
