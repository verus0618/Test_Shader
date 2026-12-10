using UnityEngine;

namespace VFX.Tools
{
    /// <summary>
    /// Accumulation grid for particle samples. Each texel stores weighted sums
    /// (velocity * weight, speed * weight, weight), so averages and blurs stay exact.
    /// Non-tileable grids carry a border of padding texels, so particles just outside
    /// the area still contribute to the edge after blurring.
    /// </summary>
    public sealed class FlowMapField
    {
        /// <summary>Texture width without padding.</summary>
        public int Width { get; }

        /// <summary>Texture height without padding.</summary>
        public int Height { get; }

        /// <summary>Extra texels on every side of the grid (0 when tileable).</summary>
        public int Padding { get; }

        /// <summary>Grid width including padding.</summary>
        public int FullWidth { get; }

        /// <summary>Grid height including padding.</summary>
        public int FullHeight { get; }

        /// <summary>True when the grid wraps around its edges.</summary>
        public bool Wrap { get; }

        public float[] SumX { get; }
        public float[] SumY { get; }
        public float[] SumSpeed { get; }
        public float[] SumWeight { get; }

        private readonly float _minU;
        private readonly float _maxU;
        private readonly float _minV;
        private readonly float _maxV;

        public FlowMapField(int width, int height, int padding, bool wrap)
        {
            Width = width;
            Height = height;
            Wrap = wrap;
            Padding = wrap ? 0 : Mathf.Max(0, padding);
            FullWidth = Width + Padding * 2;
            FullHeight = Height + Padding * 2;

            int count = FullWidth * FullHeight;
            SumX = new float[count];
            SumY = new float[count];
            SumSpeed = new float[count];
            SumWeight = new float[count];

            _minU = -Padding / (float)Width;
            _maxU = 1f + Padding / (float)Width;
            _minV = -Padding / (float)Height;
            _maxV = 1f + Padding / (float)Height;
        }

        /// <summary>True when a sample at this area UV lands in the grid (always true when tileable).</summary>
        public bool Contains(float u, float v)
        {
            return Wrap || (u >= _minU && u <= _maxU && v >= _minV && v <= _maxV);
        }

        /// <summary>Adds one weighted sample, spread bilinearly over the 4 nearest texels.</summary>
        public void Splat(float u, float v, float velocityX, float velocityY, float speed, float weight)
        {
            // Texel centers sit at half-texel offsets.
            float fx = u * Width - 0.5f + Padding;
            float fy = v * Height - 0.5f + Padding;
            int x0 = Mathf.FloorToInt(fx);
            int y0 = Mathf.FloorToInt(fy);
            float tx = fx - x0;
            float ty = fy - y0;

            float wx = velocityX * weight;
            float wy = velocityY * weight;
            float ws = speed * weight;

            Add(x0, y0, (1f - tx) * (1f - ty), wx, wy, ws, weight);
            Add(x0 + 1, y0, tx * (1f - ty), wx, wy, ws, weight);
            Add(x0, y0 + 1, (1f - tx) * ty, wx, wy, ws, weight);
            Add(x0 + 1, y0 + 1, tx * ty, wx, wy, ws, weight);
        }

        private void Add(int x, int y, float k, float wx, float wy, float ws, float weight)
        {
            if (k <= 0f)
                return;

            if (Wrap)
            {
                x = Repeat(x, FullWidth);
                y = Repeat(y, FullHeight);
            }
            else if (x < 0 || y < 0 || x >= FullWidth || y >= FullHeight)
            {
                return;
            }

            int index = y * FullWidth + x;
            SumX[index] += wx * k;
            SumY[index] += wy * k;
            SumSpeed[index] += ws * k;
            SumWeight[index] += weight * k;
        }

        private static int Repeat(int value, int length)
        {
            int result = value % length;
            return result < 0 ? result + length : result;
        }
    }
}
