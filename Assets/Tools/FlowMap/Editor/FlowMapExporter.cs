using System.IO;
using UnityEditor;
using UnityEngine;

namespace VFX.Tools.Editor
{
    /// <summary>Writes baked flow maps to PNG / EXR assets with linear import settings.</summary>
    public static class FlowMapExporter
    {
        private const string AssetsFolder = "Assets";
        private const int MinMaxTextureSize = 32;
        private const int MaxMaxTextureSize = 16384;

        /// <summary>
        /// Saves the result to <paramref name="path"/> (or the settings' output path), assigns it to the baker
        /// and returns the imported texture. Returns null on failure.
        /// </summary>
        public static Texture2D Save(FlowMapBaker baker, FlowMapResult result, string path = null)
        {
            if (baker == null || result == null)
            {
                Debug.LogWarning("Flow Map Baker: nothing to save, bake first.");
                return null;
            }

            FlowMapBakeSettings settings = baker.Settings;
            string assetPath = NormalizePath(string.IsNullOrEmpty(path) ? settings.outputPath : path, settings.FileExtension);
            if (assetPath == null)
            {
                Debug.LogError($"Flow Map Baker: output path must be inside the Assets folder: '{path ?? settings.outputPath}'.", baker);
                return null;
            }

            bool isNewAsset = !File.Exists(assetPath);
            string directory = Path.GetDirectoryName(assetPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            File.WriteAllBytes(assetPath, Encode(result, settings));
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            ConfigureImporter(assetPath, settings, result, isNewAsset);

            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
            Undo.RecordObject(baker, "Save Flow Map");
            settings.outputPath = assetPath;
            baker.OutputTexture = texture;
            baker.ReleaseBakedTexture();
            EditorUtility.SetDirty(baker);
            EditorGUIUtility.PingObject(texture);
            Debug.Log($"Flow Map Baker: saved {result.Width}x{result.Height} flow map to {assetPath}.", texture);
            return texture;
        }

        /// <summary>Asks for a file name, then saves.</summary>
        public static Texture2D SaveAs(FlowMapBaker baker, FlowMapResult result)
        {
            FlowMapBakeSettings settings = baker.Settings;
            string extension = settings.FileExtension.TrimStart('.');
            string currentDirectory = Path.GetDirectoryName(settings.outputPath);
            string currentName = Path.GetFileNameWithoutExtension(settings.outputPath);
            string path = EditorUtility.SaveFilePanelInProject("Save Flow Map", currentName, extension,
                "Choose where to save the flow map.", string.IsNullOrEmpty(currentDirectory) ? AssetsFolder : currentDirectory);
            return string.IsNullOrEmpty(path) ? null : Save(baker, result, path);
        }

        private static byte[] Encode(FlowMapResult result, FlowMapBakeSettings settings)
        {
            bool isExr = settings.fileFormat == FlowMapFileFormat.Exr16Bit;
            Texture2D texture = result.CreateTexture(settings, isExr ? TextureFormat.RGBAHalf : TextureFormat.RGBA32);
            try
            {
                return isExr ? texture.EncodeToEXR(Texture2D.EXRFlags.CompressZIP) : texture.EncodeToPNG();
            }
            finally
            {
                Object.DestroyImmediate(texture);
            }
        }

        /// <summary>Flow maps hold vectors, not colors: they must be imported linear and unscaled.</summary>
        private static void ConfigureImporter(string assetPath, FlowMapBakeSettings settings, FlowMapResult result, bool isNewAsset)
        {
            if (!(AssetImporter.GetAtPath(assetPath) is TextureImporter importer))
                return;

            importer.sRGBTexture = false;
            importer.alphaIsTransparency = false;
            importer.alphaSource = TextureImporterAlphaSource.FromInput;
            importer.npotScale = TextureImporterNPOTScale.None;

            int requiredSize = Mathf.Clamp(Mathf.NextPowerOfTwo(Mathf.Max(result.Width, result.Height)), MinMaxTextureSize, MaxMaxTextureSize);
            importer.maxTextureSize = Mathf.Max(importer.maxTextureSize, requiredSize);

            if (isNewAsset)
            {
                // Only on first import: later the artist may tune compression and filtering by hand.
                importer.textureType = TextureImporterType.Default;
                importer.mipmapEnabled = true;
                importer.wrapMode = settings.tileable ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
                importer.filterMode = FilterMode.Bilinear;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
            }

            importer.SaveAndReimport();
        }

        /// <summary>Returns a project-relative path with the right extension, or null if it is outside Assets.</summary>
        private static string NormalizePath(string path, string extension)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            path = path.Trim().Replace('\\', '/');
            string projectRoot = Path.GetDirectoryName(Application.dataPath)?.Replace('\\', '/');
            if (projectRoot != null && path.StartsWith(projectRoot + "/"))
                path = path.Substring(projectRoot.Length + 1);

            if (path != AssetsFolder && !path.StartsWith(AssetsFolder + "/"))
                return null;

            return Path.ChangeExtension(path, extension).Replace('\\', '/');
        }
    }
}
