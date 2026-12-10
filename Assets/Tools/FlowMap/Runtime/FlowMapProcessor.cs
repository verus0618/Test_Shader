using System.Collections.Generic;
using UnityEngine;

namespace VFX.Tools
{
    /// <summary>
    /// Turns the raw particle accumulation into a clean flow field:
    /// brush blur, averaging, empty-area fill, smoothing and magnitude normalization.
    /// </summary>
    public static class FlowMapProcessor
    {
        // Automatic reference speed ignores the fastest 2% of texels, so a few outliers do not flatten the map.
        private const float AutoSpeedPercentile = 0.98f;
        // Texels at least this covered count as "covered" for statistics and reference speed.
        private const float CoveredAlpha = 0.5f;
        private const int MaxPercentileSamples = 65536;
        private const float MinWeightRatio = 1e-6f;
        private const float MinVectorLength = 1e-6f;
        private const int FlowChannelX = 0;
        private const int FlowChannelY = 1;
        private const int SpeedChannel = 2;

        /// <summary>
        /// Processes an accumulated field. Sigmas are in texels per axis. The field's sums are modified in place.
        /// </summary>
        public static FlowMapResult Process(FlowMapField field, FlowMapBakeSettings settings,
            Vector2 brushSigma, Vector2 smoothingSigma, FlowMapBakeStats stats)
        {
            BlurAccumulation(field, brushSigma);

            int width = field.Width;
            int height = field.Height;
            int count = width * height;
            float[] sumX = Crop(field, field.SumX);
            float[] sumY = Crop(field, field.SumY);
            float[] sumSpeed = Crop(field, field.SumSpeed);
            float[] sumWeight = Crop(field, field.SumWeight);

            var result = new FlowMapResult(width, height);
            float referenceWeight = GetReferenceWeight(sumWeight, settings.coverageThreshold, out float minWeight);
            if (referenceWeight <= 0f)
            {
                result.Stats = stats;
                return result;
            }

            // Premultiplied by coverage, so partly covered texels blend naturally with filled ones.
            var alpha = new float[count];
            var channels = new[] { new float[count], new float[count], new float[count] };
            for (int i = 0; i < count; i++)
            {
                float weight = sumWeight[i];
                if (weight <= minWeight)
                    continue;

                float a = Mathf.Clamp01(weight / referenceWeight);
                float inverseWeight = a / weight;
                alpha[i] = a;
                channels[FlowChannelX][i] = sumX[i] * inverseWeight;
                channels[FlowChannelY][i] = sumY[i] * inverseWeight;
                channels[SpeedChannel][i] = sumSpeed[i] * inverseWeight;
            }

            if (settings.emptyAreas == FlowMapEmptyAreas.FillFromNeighbours)
                FillPushPull(channels, alpha, width, height, field.Wrap);

            if (smoothingSigma.x > 0f || smoothingSigma.y > 0f)
            {
                foreach (float[] channel in channels)
                    FlowMapBlur.Gaussian(channel, width, height, smoothingSigma.x, smoothingSigma.y, field.Wrap);
            }

            float flowReference = settings.maxSpeed > 0f
                ? settings.maxSpeed
                : GetAutoReference(alpha, i => Mathf.Sqrt(Sq(channels[FlowChannelX][i]) + Sq(channels[FlowChannelY][i])));
            float speedReference = settings.maxSpeed > 0f
                ? settings.maxSpeed
                : GetAutoReference(alpha, i => channels[SpeedChannel][i]);

            WriteResult(result, settings, channels, alpha, flowReference, speedReference);

            stats.ReferenceSpeed = flowReference;
            stats.CoveredFraction = GetCoveredFraction(alpha);
            result.Stats = stats;
            return result;
        }

        private static void BlurAccumulation(FlowMapField field, Vector2 sigma)
        {
            if (sigma.x <= 0f && sigma.y <= 0f)
                return;

            FlowMapBlur.Gaussian(field.SumX, field.FullWidth, field.FullHeight, sigma.x, sigma.y, field.Wrap);
            FlowMapBlur.Gaussian(field.SumY, field.FullWidth, field.FullHeight, sigma.x, sigma.y, field.Wrap);
            FlowMapBlur.Gaussian(field.SumSpeed, field.FullWidth, field.FullHeight, sigma.x, sigma.y, field.Wrap);
            FlowMapBlur.Gaussian(field.SumWeight, field.FullWidth, field.FullHeight, sigma.x, sigma.y, field.Wrap);
        }

        private static float[] Crop(FlowMapField field, float[] source)
        {
            var cropped = new float[field.Width * field.Height];
            for (int y = 0; y < field.Height; y++)
            {
                int sourceStart = (y + field.Padding) * field.FullWidth + field.Padding;
                System.Array.Copy(source, sourceStart, cropped, y * field.Width, field.Width);
            }

            return cropped;
        }

        /// <summary>Weight that counts as fully covered: a fraction of the average weight of the touched texels.</summary>
        private static float GetReferenceWeight(float[] weights, float threshold, out float minWeight)
        {
            float max = 0f;
            foreach (float weight in weights)
                max = Mathf.Max(max, weight);

            minWeight = max * MinWeightRatio;
            double sum = 0d;
            int touched = 0;
            foreach (float weight in weights)
            {
                if (weight <= minWeight)
                    continue;
                sum += weight;
                touched++;
            }

            return touched == 0 ? 0f : (float)(sum / touched) * threshold;
        }

        private static float GetAutoReference(float[] alpha, System.Func<int, float> valueAt)
        {
            int stride = Mathf.Max(1, alpha.Length / MaxPercentileSamples);
            var samples = new List<float>();
            float max = 0f;
            for (int i = 0; i < alpha.Length; i += stride)
            {
                float value = valueAt(i);
                max = Mathf.Max(max, value);
                if (alpha[i] >= CoveredAlpha)
                    samples.Add(value);
            }

            if (samples.Count == 0)
                return max > MinVectorLength ? max : 1f;

            samples.Sort();
            float reference = samples[Mathf.Clamp(Mathf.FloorToInt(samples.Count * AutoSpeedPercentile), 0, samples.Count - 1)];
            return reference > MinVectorLength ? reference : 1f;
        }

        private static void WriteResult(FlowMapResult result, FlowMapBakeSettings settings, float[][] channels,
            float[] alpha, float flowReference, float speedReference)
        {
            bool fadeToZero = settings.emptyAreas == FlowMapEmptyAreas.Zero;
            for (int i = 0; i < result.Flow.Length; i++)
            {
                var flow = new Vector2(channels[FlowChannelX][i], channels[FlowChannelY][i]);
                float length = flow.magnitude;

                if (settings.magnitude == FlowMapMagnitude.Direction)
                {
                    // Zero mode keeps the coverage fade, so edges blend out instead of ending in a hard step.
                    flow = length > MinVectorLength ? flow / length : Vector2.zero;
                    if (fadeToZero)
                        flow *= alpha[i];
                }
                else
                {
                    flow /= flowReference;
                }

                result.Flow[i] = Vector2.ClampMagnitude(flow * settings.strength, 1f);
                result.Speed[i] = Mathf.Clamp01(channels[SpeedChannel][i] / speedReference);
                result.Coverage[i] = alpha[i];
            }
        }

        private static float GetCoveredFraction(float[] alpha)
        {
            int covered = 0;
            foreach (float a in alpha)
            {
                if (a >= CoveredAlpha)
                    covered++;
            }

            return alpha.Length == 0 ? 0f : covered / (float)alpha.Length;
        }

        /// <summary>
        /// Push-pull fill: builds a coverage-weighted pyramid, then fills every partly empty texel
        /// from the coarser level. Input channels are premultiplied by alpha; output is not.
        /// </summary>
        private static void FillPushPull(float[][] channels, float[] alpha, int width, int height, bool wrap)
        {
            int channelCount = channels.Length;
            var levelValues = new List<float[][]> { channels };
            var levelAlpha = new List<float[]> { alpha };
            var levelSize = new List<Vector2Int> { new Vector2Int(width, height) };
            var sums = new float[channelCount];

            // Pull: average 2x2 blocks down to a single texel.
            int w = width;
            int h = height;
            while (w > 1 || h > 1)
            {
                int coarseWidth = Mathf.Max(1, (w + 1) / 2);
                int coarseHeight = Mathf.Max(1, (h + 1) / 2);
                float[][] fineValues = levelValues[levelValues.Count - 1];
                float[] fineAlpha = levelAlpha[levelAlpha.Count - 1];
                var coarseValues = new float[channelCount][];
                for (int c = 0; c < channelCount; c++)
                    coarseValues[c] = new float[coarseWidth * coarseHeight];
                var coarseAlpha = new float[coarseWidth * coarseHeight];

                for (int cy = 0; cy < coarseHeight; cy++)
                {
                    for (int cx = 0; cx < coarseWidth; cx++)
                    {
                        System.Array.Clear(sums, 0, channelCount);
                        float alphaSum = 0f;
                        int samples = 0;
                        for (int dy = 0; dy < 2; dy++)
                        {
                            int fy = cy * 2 + dy;
                            if (fy >= h)
                                continue;
                            for (int dx = 0; dx < 2; dx++)
                            {
                                int fx = cx * 2 + dx;
                                if (fx >= w)
                                    continue;
                                int fineIndex = fy * w + fx;
                                alphaSum += fineAlpha[fineIndex];
                                for (int c = 0; c < channelCount; c++)
                                    sums[c] += fineValues[c][fineIndex];
                                samples++;
                            }
                        }

                        int coarseIndex = cy * coarseWidth + cx;
                        float inverseSamples = 1f / samples;
                        coarseAlpha[coarseIndex] = alphaSum * inverseSamples;
                        for (int c = 0; c < channelCount; c++)
                            coarseValues[c][coarseIndex] = sums[c] * inverseSamples;
                    }
                }

                levelValues.Add(coarseValues);
                levelAlpha.Add(coarseAlpha);
                levelSize.Add(new Vector2Int(coarseWidth, coarseHeight));
                w = coarseWidth;
                h = coarseHeight;
            }

            // Push: start from the un-premultiplied coarsest level and fill each finer level from it.
            int last = levelValues.Count - 1;
            float[][] filled = Unpremultiply(levelValues[last], levelAlpha[last]);
            for (int level = last - 1; level >= 0; level--)
            {
                Vector2Int fineSize = levelSize[level];
                Vector2Int coarseSize = levelSize[level + 1];
                float[][] fineValues = levelValues[level];
                float[] fineAlpha = levelAlpha[level];
                // Level 0 is written in place: each texel only reads its own value before writing it.
                float[][] output = level == 0 ? channels : AllocateChannels(channelCount, fineSize.x * fineSize.y);
                float scaleX = coarseSize.x / (float)fineSize.x;
                float scaleY = coarseSize.y / (float)fineSize.y;

                for (int y = 0; y < fineSize.y; y++)
                {
                    float coarseY = (y + 0.5f) * scaleY - 0.5f;
                    for (int x = 0; x < fineSize.x; x++)
                    {
                        float coarseX = (x + 0.5f) * scaleX - 0.5f;
                        int index = y * fineSize.x + x;
                        float missing = 1f - fineAlpha[index];
                        for (int c = 0; c < channelCount; c++)
                        {
                            float coarse = SampleBilinear(filled[c], coarseSize.x, coarseSize.y, coarseX, coarseY, wrap);
                            output[c][index] = fineValues[c][index] + missing * coarse;
                        }
                    }
                }

                filled = output;
            }
        }

        private static float[][] Unpremultiply(float[][] values, float[] alpha)
        {
            float[][] result = AllocateChannels(values.Length, alpha.Length);
            for (int i = 0; i < alpha.Length; i++)
            {
                if (alpha[i] <= 0f)
                    continue;
                float inverseAlpha = 1f / alpha[i];
                for (int c = 0; c < values.Length; c++)
                    result[c][i] = values[c][i] * inverseAlpha;
            }

            return result;
        }

        private static float[][] AllocateChannels(int channelCount, int length)
        {
            var channels = new float[channelCount][];
            for (int c = 0; c < channelCount; c++)
                channels[c] = new float[length];
            return channels;
        }

        private static float SampleBilinear(float[] data, int width, int height, float x, float y, bool wrap)
        {
            int x0 = Mathf.FloorToInt(x);
            int y0 = Mathf.FloorToInt(y);
            float tx = x - x0;
            float ty = y - y0;
            int xa = Address(x0, width, wrap);
            int xb = Address(x0 + 1, width, wrap);
            int ya = Address(y0, height, wrap);
            int yb = Address(y0 + 1, height, wrap);

            float bottom = Mathf.Lerp(data[ya * width + xa], data[ya * width + xb], tx);
            float top = Mathf.Lerp(data[yb * width + xa], data[yb * width + xb], tx);
            return Mathf.Lerp(bottom, top, ty);
        }

        private static int Address(int i, int length, bool wrap)
        {
            if (wrap)
            {
                int result = i % length;
                return result < 0 ? result + length : result;
            }

            return Mathf.Clamp(i, 0, length - 1);
        }

        private static float Sq(float value) => value * value;
    }
}
