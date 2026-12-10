using System.Collections.Generic;
using UnityEngine;

namespace VFX.Tools
{
    /// <summary>Reports bake progress (0..1). Return false to cancel the bake.</summary>
    public delegate bool FlowMapProgressCallback(float progress, string info);

    /// <summary>
    /// Steps particle systems with <see cref="ParticleSystem.Simulate(float, bool, bool, bool)"/> and
    /// splats every live particle's planar velocity into a <see cref="FlowMapField"/>.
    /// Works in Edit Mode and Play Mode; the systems are stopped and cleared afterwards.
    /// </summary>
    public static class FlowMapSimulator
    {
        // Simulation share of the total progress bar; processing takes the rest.
        public const float SimulationProgressShare = 0.9f;
        private const int ProgressInterval = 5;
        // Spreads per-system seeds apart so systems with the same setup do not move identically.
        private const uint SeedStride = 7919;
        private const float ColorByteToUnit = 1f / 255f;

        private struct SeedState
        {
            public ParticleSystem System;
            public bool UseAutoRandomSeed;
            public uint RandomSeed;
        }

        /// <summary>
        /// Runs the simulation and fills the field. Returns false if the bake was cancelled.
        /// </summary>
        /// <param name="sources">Particle systems to capture.</param>
        /// <param name="worldToArea">Transforms world space into area space (area plane is local XZ, centered at 0).</param>
        public static bool Run(IReadOnlyList<ParticleSystem> sources, Matrix4x4 worldToArea, FlowMapBakeSettings settings,
            FlowMapField field, FlowMapProgressCallback progress, ref FlowMapBakeStats stats)
        {
            List<ParticleSystem> captured = CollectSystems(sources, settings.includeChildSystems);
            stats.SystemCount = captured.Count;
            if (captured.Count == 0)
                return true;

            // Particle collisions query the physics scene; in Edit Mode moved colliders are not synced automatically.
            Physics.SyncTransforms();

            List<ParticleSystem> roots = FindRoots(captured);
            List<SeedState> seeds = settings.deterministic ? ApplySeeds(roots, settings.randomSeed) : null;

            try
            {
                float deltaTime = 1f / settings.sampleRate;
                int warmupSteps = Mathf.CeilToInt(settings.warmupTime / deltaTime);
                int captureSteps = Mathf.Max(1, Mathf.CeilToInt(settings.captureTime / deltaTime));
                int totalSteps = warmupSteps + captureSteps;
                var buffers = new Dictionary<ParticleSystem, ParticleSystem.Particle[]>();

                for (int step = 0; step < totalSteps; step++)
                {
                    bool restart = step == 0;
                    foreach (ParticleSystem root in roots)
                        root.Simulate(deltaTime, true, restart, false);

                    if (step >= warmupSteps)
                    {
                        foreach (ParticleSystem system in captured)
                            stats.ParticleSamples += Capture(system, GetBuffer(buffers, system), worldToArea, settings, field, deltaTime);
                    }

                    if (progress != null && step % ProgressInterval == 0)
                    {
                        string phase = step < warmupSteps ? "Warming up" : "Capturing";
                        float t = step / (float)totalSteps * SimulationProgressShare;
                        if (!progress(t, $"{phase}: step {step + 1} / {totalSteps}"))
                            return false;
                    }
                }

                stats.CaptureSteps = captureSteps;
                return true;
            }
            finally
            {
                foreach (ParticleSystem root in roots)
                {
                    if (root != null)
                        root.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                }

                RestoreSeeds(seeds);
            }
        }

        /// <summary>Sources plus (optionally) their children, without duplicates or disabled systems.</summary>
        public static List<ParticleSystem> CollectSystems(IReadOnlyList<ParticleSystem> sources, bool includeChildren)
        {
            var result = new List<ParticleSystem>();
            var seen = new HashSet<ParticleSystem>();
            foreach (ParticleSystem source in sources)
            {
                if (source == null)
                    continue;

                ParticleSystem[] systems = includeChildren
                    ? source.GetComponentsInChildren<ParticleSystem>()
                    : new[] { source };

                foreach (ParticleSystem system in systems)
                {
                    if (system.gameObject.activeInHierarchy && seen.Add(system))
                        result.Add(system);
                }
            }

            return result;
        }

        /// <summary>Systems that have no captured ancestor; simulating them with children covers the rest.</summary>
        private static List<ParticleSystem> FindRoots(List<ParticleSystem> systems)
        {
            var set = new HashSet<ParticleSystem>(systems);
            var roots = new List<ParticleSystem>();
            foreach (ParticleSystem system in systems)
            {
                bool hasCapturedAncestor = false;
                for (Transform parent = system.transform.parent; parent != null; parent = parent.parent)
                {
                    if (parent.TryGetComponent(out ParticleSystem parentSystem) && set.Contains(parentSystem))
                    {
                        hasCapturedAncestor = true;
                        break;
                    }
                }

                if (!hasCapturedAncestor)
                    roots.Add(system);
            }

            return roots;
        }

        private static ParticleSystem.Particle[] GetBuffer(Dictionary<ParticleSystem, ParticleSystem.Particle[]> buffers, ParticleSystem system)
        {
            int required = Mathf.Max(system.main.maxParticles, system.particleCount);
            if (!buffers.TryGetValue(system, out ParticleSystem.Particle[] buffer) || buffer.Length < required)
            {
                buffer = new ParticleSystem.Particle[required];
                buffers[system] = buffer;
            }

            return buffer;
        }

        private static int Capture(ParticleSystem system, ParticleSystem.Particle[] buffer, Matrix4x4 worldToArea,
            FlowMapBakeSettings settings, FlowMapField field, float deltaTime)
        {
            int count = system.GetParticles(buffer);
            Matrix4x4 simulationToArea = worldToArea * GetSimulationToWorld(system);
            Vector2 areaSize = settings.areaSize;
            float captureHeight = settings.captureHeight;
            int splatted = 0;

            for (int i = 0; i < count; i++)
            {
                ParticleSystem.Particle particle = buffer[i];
                Vector3 position = simulationToArea.MultiplyPoint3x4(particle.position);

                float heightWeight = 1f;
                if (captureHeight > 0f)
                {
                    float height = Mathf.Abs(position.y);
                    if (height >= captureHeight)
                        continue;
                    heightWeight = 1f - height / captureHeight;
                }

                float u = position.x / areaSize.x + 0.5f;
                float v = position.z / areaSize.y + 0.5f;
                if (!field.Contains(u, v))
                    continue;

                // Weight by time step, so the result does not depend on the sample rate.
                float weight = deltaTime * heightWeight;
                if (settings.weightByAlpha)
                    weight *= particle.GetCurrentColor(system).a * ColorByteToUnit;
                if (settings.weightBySize)
                    weight *= particle.GetCurrentSize(system);
                if (weight <= 0f)
                    continue;

                Vector3 velocity = simulationToArea.MultiplyVector(particle.totalVelocity);
                float speed = Mathf.Sqrt(velocity.x * velocity.x + velocity.z * velocity.z);
                field.Splat(u, v, velocity.x, velocity.z, speed, weight);
                splatted++;
            }

            return splatted;
        }

        private static Matrix4x4 GetSimulationToWorld(ParticleSystem system)
        {
            ParticleSystem.MainModule main = system.main;
            switch (main.simulationSpace)
            {
                case ParticleSystemSimulationSpace.Local:
                    return system.transform.localToWorldMatrix;
                case ParticleSystemSimulationSpace.Custom:
                    return main.customSimulationSpace != null
                        ? main.customSimulationSpace.localToWorldMatrix
                        : Matrix4x4.identity;
                default:
                    return Matrix4x4.identity;
            }
        }

        private static List<SeedState> ApplySeeds(List<ParticleSystem> roots, uint seed)
        {
            var states = new List<SeedState>();
            uint index = 0;
            foreach (ParticleSystem root in roots)
            {
                // The seed can only change while a system is stopped.
                root.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                foreach (ParticleSystem system in root.GetComponentsInChildren<ParticleSystem>(true))
                {
                    states.Add(new SeedState
                    {
                        System = system,
                        UseAutoRandomSeed = system.useAutoRandomSeed,
                        RandomSeed = system.randomSeed
                    });
                    system.useAutoRandomSeed = false;
                    system.randomSeed = seed + index * SeedStride;
                    index++;
                }
            }

            return states;
        }

        private static void RestoreSeeds(List<SeedState> states)
        {
            if (states == null)
                return;

            foreach (SeedState state in states)
            {
                if (state.System == null)
                    continue;
                state.System.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                state.System.randomSeed = state.RandomSeed;
                state.System.useAutoRandomSeed = state.UseAutoRandomSeed;
            }
        }
    }
}
