using UnityEngine;

namespace VFX.Tools
{
    /// <summary>Numbers that describe one bake, shown in the inspector.</summary>
    public struct FlowMapBakeStats
    {
        public int SystemCount;
        public int CaptureSteps;
        public long ParticleSamples;
        public float ReferenceSpeed;
        public float CoveredFraction;
        public double Seconds;
    }

    /// <summary>
    /// Processed flow field. Flow vectors are in texture space: +X goes along U (area +X),
    /// +Y goes along V (area +Z). Rows are stored bottom to top, like <see cref="Texture2D.SetPixels(Color[])"/>.
    /// </summary>
    public sealed class FlowMapResult
    {
        private const float EncodeScale = 0.5f;
        private const float EncodeBias = 0.5f;

        public int Width { get; }
        public int Height { get; }

        /// <summary>Signed flow per texel, length 0..1.</summary>
        public Vector2[] Flow { get; }

        /// <summary>Average particle speed per texel, 0..1 relative to the reference speed.</summary>
        public float[] Speed { get; }

        /// <summary>How well particles covered each texel, 0..1.</summary>
        public float[] Coverage { get; }

        public FlowMapBakeStats Stats;

        public FlowMapResult(int width, int height)
        {
            Width = width;
            Height = height;
            int count = width * height;
            Flow = new Vector2[count];
            Speed = new float[count];
            Coverage = new float[count];
        }

        /// <summary>Bilinear flow lookup at a UV in 0..1.</summary>
        public Vector2 SampleFlow(float u, float v)
        {
            float fx = Mathf.Clamp(u * Width - 0.5f, 0f, Width - 1);
            float fy = Mathf.Clamp(v * Height - 0.5f, 0f, Height - 1);
            int x0 = Mathf.FloorToInt(fx);
            int y0 = Mathf.FloorToInt(fy);
            int x1 = Mathf.Min(x0 + 1, Width - 1);
            int y1 = Mathf.Min(y0 + 1, Height - 1);
            float tx = fx - x0;
            float ty = fy - y0;

            Vector2 bottom = Vector2.Lerp(Flow[y0 * Width + x0], Flow[y0 * Width + x1], tx);
            Vector2 top = Vector2.Lerp(Flow[y1 * Width + x0], Flow[y1 * Width + x1], tx);
            return Vector2.Lerp(bottom, top, ty);
        }

        /// <summary>Packs the result into texture colors following the output settings.</summary>
        public Color[] Encode(FlowMapBakeSettings settings)
        {
            float signX = settings.invertX ? -1f : 1f;
            float signY = settings.invertY ? -1f : 1f;
            var colors = new Color[Flow.Length];
            for (int i = 0; i < Flow.Length; i++)
            {
                colors[i] = new Color(
                    Flow[i].x * signX * EncodeScale + EncodeBias,
                    Flow[i].y * signY * EncodeScale + EncodeBias,
                    GetExtraChannel(settings.blueChannel, i),
                    GetExtraChannel(settings.alphaChannel, i));
            }

            return colors;
        }

        /// <summary>
        /// Creates a linear, readable texture with the encoded result. The caller owns it and must destroy it.
        /// </summary>
        public Texture2D CreateTexture(FlowMapBakeSettings settings, TextureFormat format)
        {
            var texture = new Texture2D(Width, Height, format, true, true)
            {
                name = "FlowMap (Baked)",
                wrapMode = settings.tileable ? TextureWrapMode.Repeat : TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            texture.SetPixels(Encode(settings));
            texture.Apply(true);
            return texture;
        }

        private float GetExtraChannel(FlowMapExtraChannel channel, int index)
        {
            switch (channel)
            {
                case FlowMapExtraChannel.One: return 1f;
                case FlowMapExtraChannel.Speed: return Speed[index];
                case FlowMapExtraChannel.Coverage: return Coverage[index];
                default: return 0f;
            }
        }
    }
}
