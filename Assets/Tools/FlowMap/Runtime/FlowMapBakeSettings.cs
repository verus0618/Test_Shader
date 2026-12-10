using System;
using UnityEngine;

namespace VFX.Tools
{
    /// <summary>How the length of the baked flow vectors is chosen.</summary>
    public enum FlowMapMagnitude
    {
        /// <summary>Every vector is normalized: the map stores direction only.</summary>
        Direction,
        /// <summary>Vector length follows particle speed, divided by the reference speed.</summary>
        Velocity
    }

    /// <summary>What happens to texels that no particle reached.</summary>
    public enum FlowMapEmptyAreas
    {
        /// <summary>Empty texels inherit the flow of the nearest covered regions (push-pull fill).</summary>
        FillFromNeighbours,
        /// <summary>Empty texels get zero flow; coverage fades the flow out at the edges.</summary>
        Zero
    }

    /// <summary>Content written to the blue or alpha channel of the flow map.</summary>
    public enum FlowMapExtraChannel
    {
        Zero,
        One,
        Speed,
        Coverage
    }

    /// <summary>File format of the saved flow map.</summary>
    public enum FlowMapFileFormat
    {
        Png8Bit,
        Exr16Bit
    }

    /// <summary>
    /// All parameters of a flow map bake. Plain data, so it can be reused outside <see cref="FlowMapBaker"/>.
    /// </summary>
    [Serializable]
    public sealed class FlowMapBakeSettings
    {
        public const int MinResolution = 16;
        public const int MaxResolution = 4096;
        private const float MinAreaSize = 0.01f;
        private const float MinSampleRate = 1f;
        private const float MinCaptureTime = 0.1f;
        private const int CompressionBlockSize = 4;

        [Tooltip("Width (X) and length (Z) of the bake area in world units, centered on the baker.")]
        public Vector2 areaSize = new Vector2(10f, 10f);

        [Tooltip("Particles farther than this from the area plane are ignored. Influence fades linearly with height. 0 = no limit.")]
        [Min(0f)]
        public float captureHeight = 1f;

        [Tooltip("Texture size along the longer side of the area.")]
        public int resolution = 512;

        [Tooltip("On: texture proportions follow the area. Off: the texture is always square.")]
        public bool matchAreaAspect = true;

        [Tooltip("Treat the area as tiling: particles leaving one side continue on the opposite side, and blur wraps around.")]
        public bool tileable;

        [Tooltip("Seconds simulated before capture starts, so the flow can fill the area.")]
        [Min(0f)]
        public float warmupTime = 3f;

        [Tooltip("Seconds of simulation captured into the map. Longer = smoother, more complete map.")]
        [Min(MinCaptureTime)]
        public float captureTime = 10f;

        [Tooltip("Simulation steps per second during the bake. Higher = more samples and more precise collisions, slower bake.")]
        [Range(5f, 120f)]
        public float sampleRate = 30f;

        [Tooltip("Use a fixed random seed so every bake gives the same result.")]
        public bool deterministic = true;

        [Tooltip("Seed used when Deterministic is on.")]
        public uint randomSeed = 1;

        [Tooltip("Also capture child particle systems (sub-emitters and nested systems) of every source.")]
        public bool includeChildSystems = true;

        [Tooltip("Radius of influence of one particle, in world units. Larger = softer, more blended flow.")]
        [Min(0f)]
        public float brushRadius = 0.4f;

        [Tooltip("Particle alpha (Start Color, Color over Lifetime) scales its influence. Use it to fade sources in and out.")]
        public bool weightByAlpha = true;

        [Tooltip("Particle size scales its influence.")]
        public bool weightBySize;

        [Tooltip("What to write where no particle passed.")]
        public FlowMapEmptyAreas emptyAreas = FlowMapEmptyAreas.FillFromNeighbours;

        [Tooltip("Texels with less particle density than this fraction of the average density count as partly empty.")]
        [Range(0.01f, 1f)]
        public float coverageThreshold = 0.25f;

        [Tooltip("Extra blur of the final flow, in world units. 0 = off.")]
        [Min(0f)]
        public float smoothing;

        [Tooltip("Direction: unit vectors only. Velocity: vector length follows particle speed.")]
        public FlowMapMagnitude magnitude = FlowMapMagnitude.Velocity;

        [Tooltip("Speed (world units per second) that maps to full vector length. 0 = automatic (fast end of the baked speeds).")]
        [Min(0f)]
        public float maxSpeed;

        [Tooltip("Multiplier on the final vector length, clamped to 1.")]
        [Range(0f, 2f)]
        public float strength = 1f;

        [Tooltip("Content of the blue channel.")]
        public FlowMapExtraChannel blueChannel = FlowMapExtraChannel.Speed;

        [Tooltip("Content of the alpha channel.")]
        public FlowMapExtraChannel alphaChannel = FlowMapExtraChannel.Coverage;

        [Tooltip("Negate the red (X) channel. Use it when a shader expects the opposite convention.")]
        public bool invertX;

        [Tooltip("Negate the green (Y) channel. Some engines and tools (for example Houdini setups) expect green flipped.")]
        public bool invertY;

        [Tooltip("PNG 8-bit is enough for most flow maps. EXR 16-bit keeps full precision for slow, subtle flows.")]
        public FlowMapFileFormat fileFormat = FlowMapFileFormat.Png8Bit;

        [Tooltip("Project path of the saved texture.")]
        public string outputPath = "Assets/Tools/FlowMap/Textures/FlowMap.png";

        /// <summary>File extension (with dot) for <see cref="fileFormat"/>.</summary>
        public string FileExtension => fileFormat == FlowMapFileFormat.Exr16Bit ? ".exr" : ".png";

        /// <summary>Clamps every value to a usable range.</summary>
        public void Validate()
        {
            areaSize.x = Mathf.Max(MinAreaSize, areaSize.x);
            areaSize.y = Mathf.Max(MinAreaSize, areaSize.y);
            resolution = Mathf.Clamp(resolution, MinResolution, MaxResolution);
            sampleRate = Mathf.Max(MinSampleRate, sampleRate);
            captureTime = Mathf.Max(MinCaptureTime, captureTime);
            warmupTime = Mathf.Max(0f, warmupTime);
            captureHeight = Mathf.Max(0f, captureHeight);
            brushRadius = Mathf.Max(0f, brushRadius);
            smoothing = Mathf.Max(0f, smoothing);
            maxSpeed = Mathf.Max(0f, maxSpeed);
        }

        /// <summary>Texture size in texels, following <see cref="resolution"/> and <see cref="matchAreaAspect"/>.</summary>
        public Vector2Int GetTextureSize()
        {
            int longSide = Mathf.Clamp(resolution, MinResolution, MaxResolution);
            if (!matchAreaAspect)
                return new Vector2Int(longSide, longSide);

            float aspect = areaSize.x / Mathf.Max(MinAreaSize, areaSize.y);
            int shortSide = aspect >= 1f
                ? Mathf.RoundToInt(longSide / aspect)
                : Mathf.RoundToInt(longSide * aspect);

            // Block-compressed formats need sizes that are multiples of 4.
            shortSide = Mathf.Max(MinResolution, Mathf.RoundToInt(shortSide / (float)CompressionBlockSize) * CompressionBlockSize);
            return aspect >= 1f ? new Vector2Int(longSide, shortSide) : new Vector2Int(shortSide, longSide);
        }

        /// <summary>World size of one texel along X and Z.</summary>
        public Vector2 GetTexelSize()
        {
            Vector2Int size = GetTextureSize();
            return new Vector2(areaSize.x / size.x, areaSize.y / size.y);
        }
    }
}
