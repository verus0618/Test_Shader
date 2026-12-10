using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace VFX.Tools.Editor
{
    /// <summary>Menu items and helpers that create a flow map baker, its sources and a demo scene.</summary>
    public static class FlowMapFactory
    {
        private const string MenuRoot = "Tools/VFX/Flow Map/";
        private const string PreviewShaderName = "VFX/FlowMap Preview";
        private const string PreviewMaterialName = "MT_FlowMapPreview.mat";
        private const string ParticleMaterialName = "MT_FlowMapParticles.mat";
        private const string MaterialsFolderName = "Materials";
        private const string TexturesFolderName = "Textures";
        private const string DemoFolderName = "Demo";
        private const string DefaultTextureName = "FlowMap.png";
        private const string FallbackToolFolder = "Assets/Tools/FlowMap";
        private const string ParticleMaterialPath = "Packages/com.unity.render-pipelines.universal/Runtime/Materials/ParticlesUnlit.mat";
        private const string ParticleShaderName = "Universal Render Pipeline/Particles/Unlit";
        private const string DemoSceneName = "FlowMapDemo.unity";
        private const string DemoTextureName = "FlowMap_Demo.png";

        // Default particle source: a wide, thin box that emits along its local +Z.
        private const float SourceWidth = 4f;
        private const float SourceThickness = 0.05f;
        private const float SourceSpeed = 2f;
        private const float SourceLifetime = 6f;
        private const float SourceRate = 250f;
        private const float SourceParticleSize = 0.2f;
        private const int SourceMaxParticles = 10000;
        private const float SourceNoiseStrength = 0.3f;
        private const float SourceNoiseFrequency = 0.3f;
        private const float FadeInTime = 0.1f;

        private const float VortexRadius = 2.5f;
        private const float VortexRotationSpeed = 2f;
        private const float VortexAttraction = 0.3f;
        private const float ObstacleDiameter = 2f;
        private const float ObstacleHeight = 1f;

        [MenuItem("GameObject/Effects/Flow Map Baker", false, 10)]
        private static void CreateBakerFromHierarchy(MenuCommand command)
        {
            FlowMapBaker baker = CreateBaker(command.context as GameObject);
            Selection.activeGameObject = baker.gameObject;
        }

        [MenuItem(MenuRoot + "Create Flow Map Baker", false, 0)]
        private static void CreateBakerFromTools()
        {
            FlowMapBaker baker = CreateBaker(null);
            Selection.activeGameObject = baker.gameObject;
        }

        [MenuItem(MenuRoot + "Create Demo Scene", false, 20)]
        private static void CreateDemoSceneMenu()
        {
            CreateDemoScene();
        }

        /// <summary>Creates a baker with a preview quad, optionally under a parent.</summary>
        public static FlowMapBaker CreateBaker(GameObject parent)
        {
            var root = new GameObject("Flow Map Baker");
            GameObjectUtility.SetParentAndAlign(root, parent);
            Undo.RegisterCreatedObjectUndo(root, "Create Flow Map Baker");

            var baker = root.AddComponent<FlowMapBaker>();
            baker.Settings.outputPath = GetDefaultOutputPath();
            CreatePreviewQuad(baker);
            return baker;
        }

        /// <summary>Adds a quad that shows the flow map and stays fitted to the bake area.</summary>
        public static Renderer CreatePreviewQuad(FlowMapBaker baker)
        {
            GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = "Flow Map Preview";
            // The preview must not block particle collisions.
            Object.DestroyImmediate(quad.GetComponent<Collider>());
            Undo.RegisterCreatedObjectUndo(quad, "Create Flow Map Preview");
            Undo.SetTransformParent(quad.transform, baker.transform, "Create Flow Map Preview");

            var renderer = quad.GetComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            Material material = GetOrCreatePreviewMaterial();
            if (material != null)
                renderer.sharedMaterial = material;

            Undo.RecordObject(baker, "Create Flow Map Preview");
            baker.FitPreviewToArea = true;
            baker.PreviewRenderer = renderer;
            baker.ApplyPreviewFit();
            return renderer;
        }

        /// <summary>Adds a particle emitter under the baker, set up to drive the flow.</summary>
        public static ParticleSystem CreateSource(FlowMapBaker baker, Vector3 localPosition, float yaw)
        {
            var go = new GameObject("Flow Source");
            Undo.RegisterCreatedObjectUndo(go, "Add Flow Source");
            Undo.SetTransformParent(go.transform, baker.transform, "Add Flow Source");
            go.transform.localPosition = localPosition;
            go.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);

            var system = go.AddComponent<ParticleSystem>();
            ConfigureSource(system);
            return system;
        }

        /// <summary>Adds a particle force field that swirls particles around its Y axis.</summary>
        public static ParticleSystemForceField CreateVortex(FlowMapBaker baker, Vector3 localPosition)
        {
            var go = new GameObject("Flow Vortex");
            Undo.RegisterCreatedObjectUndo(go, "Add Flow Vortex");
            Undo.SetTransformParent(go.transform, baker.transform, "Add Flow Vortex");
            go.transform.localPosition = localPosition;
            go.transform.localRotation = Quaternion.identity;

            var field = go.AddComponent<ParticleSystemForceField>();
            field.shape = ParticleSystemForceFieldShape.Sphere;
            field.endRange = VortexRadius;
            field.rotationSpeed = VortexRotationSpeed;
            field.rotationAttraction = VortexAttraction;
            return field;
        }

        /// <summary>Adds a cylinder with a collider; particles flow around it.</summary>
        public static GameObject CreateObstacle(FlowMapBaker baker, Vector3 localPosition, float diameter)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = "Flow Obstacle";
            Undo.RegisterCreatedObjectUndo(go, "Add Flow Obstacle");
            Undo.SetTransformParent(go.transform, baker.transform, "Add Flow Obstacle");
            go.transform.localPosition = localPosition;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = new Vector3(diameter, ObstacleHeight, diameter);
            return go;
        }

        /// <summary>Builds and saves a demo scene: stream, side inflow, obstacles and a vortex, then bakes it.</summary>
        public static void CreateDemoScene()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;

            string folder = GetToolFolder() + "/" + DemoFolderName;
            Directory.CreateDirectory(folder);
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

            FlowMapBaker baker = CreateBaker(null);
            FlowMapBakeSettings settings = baker.Settings;
            settings.areaSize = new Vector2(20f, 20f);
            settings.resolution = 512;
            settings.captureHeight = 1f;
            settings.warmupTime = 6f;
            settings.captureTime = 10f;
            settings.brushRadius = 0.6f;
            settings.outputPath = folder + "/" + DemoTextureName;
            baker.ApplyPreviewFit();

            ParticleSystem stream = CreateSource(baker, new Vector3(0f, 0f, -9.5f), 0f);
            stream.name = "Main Stream";
            var streamShape = stream.shape;
            streamShape.scale = new Vector3(16f, SourceThickness, SourceThickness);
            var streamMain = stream.main;
            streamMain.startSpeed = 3f;
            streamMain.startLifetime = 8f;
            var streamEmission = stream.emission;
            streamEmission.rateOverTime = 600f;

            ParticleSystem inflow = CreateSource(baker, new Vector3(-9.5f, 0f, 4f), 90f);
            inflow.name = "Side Inflow";
            var inflowMain = inflow.main;
            inflowMain.startSpeed = 2f;

            CreateObstacle(baker, new Vector3(0f, 0f, -3f), 3f);
            CreateObstacle(baker, new Vector3(5f, 0f, 3f), ObstacleDiameter);
            CreateObstacle(baker, new Vector3(-3.5f, 0f, 6f), 2.5f);
            CreateVortex(baker, new Vector3(5f, 0f, -4f));

            Camera camera = Camera.main;
            if (camera != null)
            {
                camera.transform.SetPositionAndRotation(new Vector3(0f, 22f, -12f), Quaternion.Euler(60f, 0f, 0f));
            }

            string scenePath = folder + "/" + DemoSceneName;
            EditorSceneManager.SaveScene(scene, scenePath);
            Selection.activeGameObject = baker.gameObject;

            FlowMapBakerEditor.BakeWithProgress(baker, true);
            EditorSceneManager.SaveScene(scene, scenePath);
        }

        private static void ConfigureSource(ParticleSystem system)
        {
            // Changing duration and other main settings requires a stopped system.
            system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = system.main;
            main.duration = 5f;
            main.loop = true;
            main.startLifetime = SourceLifetime;
            main.startSpeed = SourceSpeed;
            main.startSize = SourceParticleSize;
            main.startColor = new Color(0.3f, 0.8f, 1f, 1f);
            main.gravityModifier = 0f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = SourceMaxParticles;

            var emission = system.emission;
            emission.enabled = true;
            emission.rateOverTime = SourceRate;

            var shape = system.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(SourceWidth, SourceThickness, SourceThickness);
            shape.randomDirectionAmount = 0f;

            // Planar turbulence: no vertical noise, so particles stay on the bake plane.
            var noise = system.noise;
            noise.enabled = true;
            noise.separateAxes = true;
            noise.strengthX = SourceNoiseStrength;
            noise.strengthY = 0f;
            noise.strengthZ = SourceNoiseStrength;
            noise.frequency = SourceNoiseFrequency;
            noise.quality = ParticleSystemNoiseQuality.Medium;

            // Fade in and out: with "Weight By Alpha" the birth and death zones blend softly.
            var colorOverLifetime = system.colorOverLifetime;
            colorOverLifetime.enabled = true;
            var gradient = new Gradient();
            gradient.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[]
                {
                    new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, FadeInTime),
                    new GradientAlphaKey(1f, 1f - FadeInTime), new GradientAlphaKey(0f, 1f)
                });
            colorOverLifetime.color = new ParticleSystem.MinMaxGradient(gradient);

            var externalForces = system.externalForces;
            externalForces.enabled = true;

            // Zero bounce makes particles slide around obstacles instead of bouncing back.
            var collision = system.collision;
            collision.enabled = true;
            collision.type = ParticleSystemCollisionType.World;
            collision.mode = ParticleSystemCollisionMode.Collision3D;
            collision.quality = ParticleSystemCollisionQuality.High;
            collision.bounce = 0f;
            collision.dampen = 0f;
            collision.lifetimeLoss = 0f;
            collision.enableDynamicColliders = true;

            var renderer = system.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = GetOrCreateParticleMaterial();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        /// <summary>Particle material for the sources, kept in the tool's Materials folder.</summary>
        private static Material GetOrCreateParticleMaterial()
        {
            string path = GetMaterialsFolder() + "/" + ParticleMaterialName;
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material != null)
                return material;

            // Copy URP's default particle material, so the sources look like regular particles.
            var template = AssetDatabase.LoadAssetAtPath<Material>(ParticleMaterialPath);
            if (template != null)
                return CreateMaterialAsset(new Material(template), path);

            Shader shader = Shader.Find(ParticleShaderName);
            if (shader == null)
            {
                Debug.LogWarning($"Flow Map Baker: shader '{ParticleShaderName}' not found, sources have no material.");
                return null;
            }

            return CreateMaterialAsset(new Material(shader), path);
        }

        /// <summary>Shared preview material asset, created in the tool's Materials folder on first use.</summary>
        private static Material GetOrCreatePreviewMaterial()
        {
            string path = GetMaterialsFolder() + "/" + PreviewMaterialName;
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material != null)
                return material;

            Shader shader = Shader.Find(PreviewShaderName);
            if (shader == null)
            {
                Debug.LogWarning($"Flow Map Baker: shader '{PreviewShaderName}' not found, preview quad has no material.");
                return null;
            }

            return CreateMaterialAsset(new Material(shader), path);
        }

        private static Material CreateMaterialAsset(Material material, string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            material.name = Path.GetFileNameWithoutExtension(path);
            AssetDatabase.CreateAsset(material, path);
            AssetDatabase.SaveAssets();
            return material;
        }

        private static string GetMaterialsFolder() => GetToolFolder() + "/" + MaterialsFolderName;

        /// <summary>Default output path for new bakers: the tool's Textures folder.</summary>
        private static string GetDefaultOutputPath() => GetToolFolder() + "/" + TexturesFolderName + "/" + DefaultTextureName;

        /// <summary>Folder that holds the tool (found from the preview shader, so the tool can be moved).</summary>
        private static string GetToolFolder()
        {
            Shader shader = Shader.Find(PreviewShaderName);
            string shaderPath = shader != null ? AssetDatabase.GetAssetPath(shader) : null;
            if (string.IsNullOrEmpty(shaderPath))
                return FallbackToolFolder;

            // The shader lives in <tool>/Shaders/.
            string shaderFolder = Path.GetDirectoryName(shaderPath);
            string toolFolder = Path.GetDirectoryName(shaderFolder);
            return string.IsNullOrEmpty(toolFolder) ? FallbackToolFolder : toolFolder.Replace('\\', '/');
        }
    }
}
