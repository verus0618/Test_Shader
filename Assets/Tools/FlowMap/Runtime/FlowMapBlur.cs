using UnityEngine;

namespace VFX.Tools
{
    /// <summary>
    /// Fast Gaussian blur made of three box blurs (running sums), so the cost
    /// does not grow with the blur radius.
    /// </summary>
    public static class FlowMapBlur
    {
        private const int BoxPassCount = 3;
        private const float MinSigma = 0.5f;

        /// <summary>Blurs a 2D float grid in place. Sigma is in texels, per axis.</summary>
        public static void Gaussian(float[] data, int width, int height, float sigmaX, float sigmaY, bool wrap)
        {
            if (sigmaX >= MinSigma)
            {
                var line = new float[width];
                foreach (int radius in GetBoxRadii(sigmaX))
                {
                    for (int y = 0; y < height; y++)
                    {
                        int start = y * width;
                        System.Array.Copy(data, start, line, 0, width);
                        BoxLine(line, width, radius, wrap, data, start, 1);
                    }
                }
            }

            if (sigmaY >= MinSigma)
            {
                var line = new float[height];
                foreach (int radius in GetBoxRadii(sigmaY))
                {
                    for (int x = 0; x < width; x++)
                    {
                        for (int y = 0; y < height; y++)
                            line[y] = data[y * width + x];
                        BoxLine(line, height, radius, wrap, data, x, width);
                    }
                }
            }
        }

        /// <summary>How many texels the blur reaches from its center, for padding.</summary>
        public static int GetExtent(float sigma)
        {
            if (sigma < MinSigma)
                return 0;

            int extent = 0;
            foreach (int radius in GetBoxRadii(sigma))
                extent += radius;
            return extent;
        }

        /// <summary>
        /// Box radii whose repeated application approximates a Gaussian with the given sigma
        /// (W. Jarosz, "Fast Image Convolutions").
        /// </summary>
        private static int[] GetBoxRadii(float sigma)
        {
            float variance12 = 12f * sigma * sigma;
            int lowerWidth = Mathf.FloorToInt(Mathf.Sqrt(variance12 / BoxPassCount + 1f));
            if (lowerWidth % 2 == 0)
                lowerWidth--;
            int upperWidth = lowerWidth + 2;

            float idealLowerCount = (variance12 - BoxPassCount * lowerWidth * lowerWidth
                                     - 4f * BoxPassCount * lowerWidth - 3f * BoxPassCount)
                                    / (-4f * lowerWidth - 4f);
            int lowerCount = Mathf.RoundToInt(idealLowerCount);

            var radii = new int[BoxPassCount];
            for (int i = 0; i < BoxPassCount; i++)
                radii[i] = ((i < lowerCount ? lowerWidth : upperWidth) - 1) / 2;
            return radii;
        }

        private static void BoxLine(float[] line, int length, int radius, bool wrap, float[] target, int start, int stride)
        {
            if (radius <= 0)
                return;

            float inverseWidth = 1f / (radius * 2 + 1);
            float sum = 0f;
            for (int k = -radius; k <= radius; k++)
                sum += line[Index(k, length, wrap)];

            for (int i = 0; i < length; i++)
            {
                target[start + i * stride] = sum * inverseWidth;
                sum += line[Index(i + radius + 1, length, wrap)] - line[Index(i - radius, length, wrap)];
            }
        }

        private static int Index(int i, int length, bool wrap)
        {
            if (wrap)
            {
                int result = i % length;
                return result < 0 ? result + length : result;
            }

            return i < 0 ? 0 : (i >= length ? length - 1 : i);
        }
    }
}
