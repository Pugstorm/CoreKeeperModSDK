using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace PugMod
{
    public partial class ModSDKWindow
    {
        public class UpdateAssets
        {
            public const string PENDING_PACKAGING_FLAG = "PugMod.PendingPackaging";
            public const string TEMP_IMPORT_PATH = "Assets/ImportedGameAssets_Temp";

            private readonly List<string> _sdkAssemblyMetaFilesToCopy = new List<string>
            {
                "PugSprite.dll.meta",
                "ScriptableData.dll.meta",
            };

            private static bool _isUpdatingAssets;
            private Button _updateAssetsButton;

            private static readonly Regex GUIDRegex = new(@"guid:\s*([a-f0-9]{32})", RegexOptions.Compiled);
            private static readonly Regex TextureCompressionRegex = new(@"(?m)^([ \t]+textureCompression:\s*)[1-9]", RegexOptions.Compiled);
            private static readonly Regex FontGlyphRectRegex = new(@"(?m)^([ \t]+)m_(XMin|YMin|Width|Height):", RegexOptions.Compiled);

            public void OnEnable(VisualElement root)
            {
                _updateAssetsButton = root.Q<Button>("UpdateAssetsUpdateButton");
                _updateAssetsButton.clicked += ExportAndUpdateAssets;
            }

            private async void ExportAndUpdateAssets()
            {
                if (_isUpdatingAssets)
                {
                    return;
                }

                _isUpdatingAssets = true;
                _updateAssetsButton.SetEnabled(false);
                bool importStarted = false;

                try
                {
                    var gamePath = EditorPrefs.GetString(GAME_INSTALL_PATH_KEY, "");
                    var exportPath = await AssetRipperRunner.ExportAssetsAsync(
                        gamePath, ImporterSettings.Instance);

                    if (exportPath != null)
                    {
                        UpdateAssetsFromAssetRipper(exportPath);
                        importStarted = true;
                    }
                }
                catch (Exception ex)
                {
                    ShowError(ex.Message);
                }
                finally
                {
                    if (!importStarted)
                    {
                        _isUpdatingAssets = false;
                        _updateAssetsButton.SetEnabled(true);
                    }
                }
            }

            private void UpdateAssetsFromAssetRipper(string assetRipperPath)
            {
                _updateAssetsButton.SetEnabled(false);

                // Need to remove old package first to avoid any GUID collisions
                AssetPackager.RemoveExistingPackage((success, removedPackage) =>
                {
                    if (!success)
                    {
                        _isUpdatingAssets = false;
                        _updateAssetsButton.SetEnabled(true);
                        ShowError("Error during package removal");
                        return;
                    }

                    // A first import has no old registry to wait for.
                    if (!removedPackage)
                    {
                        ImportAfterReload();
                        return;
                    }

                    ScriptableDataEditorLoader.onDataBlocksLoaded += OnDataBlocksLoaded;
                    ScriptableDataEditorUtility.InvalidateDataBlockCache();
                });

                void OnDataBlocksLoaded()
                {
                    ScriptableDataEditorLoader.onDataBlocksLoaded -= OnDataBlocksLoaded;
                    EditorApplication.delayCall += ImportAfterReload;
                }

                void ImportAfterReload()
                {
                    try
                    {
                        ImportAssets(assetRipperPath);
                    }
                    finally
                    {
                        _isUpdatingAssets = false;
                        _updateAssetsButton.SetEnabled(true);
                    }
                }
            }

            private void ImportAssets(string assetRipperPath)
            {
                Debug.Log("Start AssetRipper import");

                try
                {
                    CopyAssemblyMetaFiles(assetRipperPath);

                    if (Directory.Exists(Path.GetFullPath(TEMP_IMPORT_PATH)))
                    {
                        FileUtil.DeleteFileOrDirectory(TEMP_IMPORT_PATH);
                    }

                    Directory.CreateDirectory(Path.GetFullPath(TEMP_IMPORT_PATH));
                    CopyAssetFolders(assetRipperPath, TEMP_IMPORT_PATH);
                    CopyFonts(assetRipperPath, TEMP_IMPORT_PATH);
                    CopyLocalization(assetRipperPath, TEMP_IMPORT_PATH);
                    DisableTextureCompression(TEMP_IMPORT_PATH);

                    AssetDatabase.Refresh();

                    ScriptableDataEditorUtility.AddContext(Path.Combine(TEMP_IMPORT_PATH, "Data"), "Core Keeper Assets");
                }
                catch (Exception ex)
                {
                    SessionState.EraseBool(PENDING_PACKAGING_FLAG);
                    ShowError($"An error occurred during asset import: {ex.Message}");
                    return;
                }

                AssetDatabase.StartAssetEditing();
                try
                {
                    var foldersToFixGUIDFor = new List<string>
                    {
                        Path.Combine(TEMP_IMPORT_PATH, "Data"),
                        Path.Combine(TEMP_IMPORT_PATH, "Art"),
                        Path.Combine(TEMP_IMPORT_PATH, "Prefabs"),
                        Path.Combine(TEMP_IMPORT_PATH, "Shader"),
                        Path.Combine(TEMP_IMPORT_PATH, "Material"),
                        Path.Combine(TEMP_IMPORT_PATH, "AnimationClip"),
                        Path.Combine(TEMP_IMPORT_PATH, "AnimatorController"),
                    };

                    // Extracts/parses the Addressables catalog once per folder.
                    foreach (var folder in foldersToFixGUIDFor)
                    {
                        AddressablesGUIDRestorer.RestoreGUIDsFromAddressablesCatalog(
                        Path.Combine(assetRipperPath, ImporterSettings.Instance.assetRipperAddressablesCatalogPath), folder);
                    }

                    var scriptRemaps = RemapScripts();

                    string[] prefabsToRemap = Directory.GetFiles(TEMP_IMPORT_PATH, "*.*", SearchOption.AllDirectories).Where(prefab => prefab.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)).ToArray();

                    foreach (string prefab in prefabsToRemap)
                    {
                        string prefabYAML = File.ReadAllText(prefab);
                        bool modifiedPrefab = false;

                        foreach (var remap in scriptRemaps)
                        {
                            if (prefabYAML.Contains(remap.Key))
                            {
                                prefabYAML = prefabYAML.Replace(remap.Key, remap.Value);
                                modifiedPrefab = true;
                            }
                        }

                        if (modifiedPrefab)
                        {
                            File.WriteAllText(prefab, prefabYAML);
                        }
                    }
                    SessionState.SetBool(PENDING_PACKAGING_FLAG, true);
                }
                catch (Exception ex)
                {
                    SessionState.EraseBool(PENDING_PACKAGING_FLAG);
                    ShowError($"An error occurred during asset processing: {ex.Message}");
                }
                finally
                {
                    AssetDatabase.StopAssetEditing();
                    AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);
                    AssetPackager.QueuePendingPackaging();
                }
            }

            private const string PUG_FONT_SCRIPT = "m_Script: {fileID: 1057401628, guid: 548e3dd2d27c1e2d0bdf82f0889cb8a7, type: 3}";

            private Dictionary<string, string> RemapScripts() // For non-compiled assemblies we can't import their .dll.meta files to fix references, so we do this instead.
            {
                return new Dictionary<string, string>()
                {
                    // GhostAuthoringComponent
                    { "fileID: 1928767635, guid: ec628a550dac988fecc0ebcb3605f68c", "fileID: 11500000, guid: 7c79d771cedb4794bf100ce60df5f764" },
                    
                    // PhysicsShapeAuthoring
                    { "fileID: -2046304025, guid: e9c46758b721c46dac5f2259b9351b17", "fileID: 11500000, guid: b275e5f92732148048d7b77e264ac30e" },
                    
                    // LinkedEntityGroupAuthoring
                    { "fileID: 1626740080, guid: fbbadae9385c14e32dcf65cf1eba05dd", "fileID: 11500000, guid: c16549610bfe4458aa9389201d072bb6" },

                    // Physics Body
                    { "fileID: -327389624, guid: e9c46758b721c46dac5f2259b9351b17", "fileID: 11500000, guid: ccea9ea98e38942e0b0938c27ed1903e" },

                    // Ghost Authoring Inspection Component
                    { "fileID: 2065810304, guid: ec628a550dac988fecc0ebcb3605f68c", "fileID: 11500000, guid: bfdaa6c06fe64fbda2b16e07a4ee0b25" },
                };
            }

            private void CopyAssetFolders(string assetRipperPath, string destinationRootRelative)
            {
                var settings = ImporterSettings.Instance;
                if (settings == null)
                {
                    return;
                }

                var foldersToCopy = new Dictionary<string, string>
                {
                    { settings.assetRipperDataPath, "Data" },
                    { settings.assetRipperArtPath, "Art" },
                    { settings.assetRipperSpritePath, "Sprite" },
                    { settings.assetRipperTexture2DPath, "Texture2D" },
                    { settings.assetRipperPrefabsPath, "Prefabs" },
                    { settings.assetRipperShadersPath, "Shader" },
                    { settings.assetRipperMaterialsPath, "Material" },
                    { settings.assetRipperAnimationClipPath, "AnimationClip" },
                    { settings.assetRipperAnimatorControllerPath, "AnimatorController" },
                };

                foreach (var folderPair in foldersToCopy)
                {
                    var sourcePath = Path.Combine(assetRipperPath, folderPair.Key).Replace('\\', '/');
                    var destPath = Path.GetFullPath(Path.Combine(destinationRootRelative, folderPair.Value)).Replace('\\', '/'); //we do this because Unity is sensitive to forward/backward slashes

                    if (Directory.Exists(sourcePath))
                    {
                        if (folderPair.Value == "Material")
                        {
                            CopyMaterials(sourcePath, destPath);
                        }
                        else
                        {
                            FileUtil.CopyFileOrDirectory(sourcePath, destPath);
                        }

                        if (folderPair.Value == "Shader")
                        {
                            // The SDK supplies these shaders. Remove exported copies before importing.
                            foreach (var shaderPath in Directory.GetFiles(destPath, "UGC_Dummy_*.shader", SearchOption.AllDirectories))
                            {
                                FileUtil.DeleteFileOrDirectory(shaderPath);
                                FileUtil.DeleteFileOrDirectory(shaderPath + ".meta");
                            }
                        }

                        if (folderPair.Value == "Data")
                        {
                            var foldersToRemove = new List<string>
                            {
                                "ChangelogCategoryDataBlock",
                                "ChangelogCollection",
                                "ChangelogEntryDataBlock",
                                "ChangelogTargetPlatformDataBlock",
                                "ContentBundleDataBlock",
                            };

                            foreach (var folder in foldersToRemove)
                            {
                                var folderPath = Path.Combine(destPath, folder);

                                if (Directory.Exists(folderPath))
                                {
                                    Directory.Delete(folderPath, true);
                                }

                                var metaPath = folderPath + ".meta";

                                if (File.Exists(metaPath))
                                {
                                    File.Delete(metaPath);
                                }
                            }
                        }
                    }

                    else
                    {
                        Debug.Log($"Directory not found skipping {sourcePath}");
                    }
                }
            }

            // Compressing thousands of textures on import is slow, and the game ships most of them uncompressed anyway.
            private static void DisableTextureCompression(string rootPath)
            {
                foreach (var metaPath in Directory.GetFiles(Path.GetFullPath(rootPath), "*.meta", SearchOption.AllDirectories))
                {
                    var metaYAML = File.ReadAllText(metaPath);

                    if (!metaYAML.Contains("TextureImporter:"))
                    {
                        continue;
                    }

                    var uncompressedMetaYAML = TextureCompressionRegex.Replace(metaYAML, "${1}0");

                    if (uncompressedMetaYAML != metaYAML)
                    {
                        File.WriteAllText(metaPath, uncompressedMetaYAML);
                    }
                }
            }

            private static void CopyMaterials(string sourcePath, string destinationPath)
            {
                var packagedMaterialNames = new HashSet<string>(AssetDatabase
                    .FindAssets("t:Material", new[] { "Packages/dev.pugstorm.mod" })
                    .Select(AssetDatabase.GUIDToAssetPath)
                    .Select(Path.GetFileName)
                    .Where(name => name.StartsWith("UGC ", StringComparison.OrdinalIgnoreCase)),
                    StringComparer.OrdinalIgnoreCase);

                Directory.CreateDirectory(destinationPath);
                foreach (var directory in Directory.GetDirectories(sourcePath, "*", SearchOption.AllDirectories))
                {
                    Directory.CreateDirectory(Path.Combine(destinationPath, Path.GetRelativePath(sourcePath, directory)));
                }

                foreach (var materialPath in Directory.GetFiles(sourcePath, "*", SearchOption.AllDirectories))
                {
                    var materialName = Path.GetFileName(materialPath);
                    if (materialName.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
                    {
                        materialName = Path.GetFileNameWithoutExtension(materialName);
                    }

                    if (packagedMaterialNames.Contains(materialName))
                    {
                        continue;
                    }

                    var destinationFile = Path.Combine(destinationPath, Path.GetRelativePath(sourcePath, materialPath));
                    File.Copy(materialPath, destinationFile, true);
                }
            }

            private void CopyLocalization(string assetRipperPath, string destinationRootRelative)
            {
                var sourcePath = Path.Combine(assetRipperPath, ImporterSettings.Instance.assetRipperResourcesPath,
                    "I2Languages.asset");
                if (!File.Exists(sourcePath) || !File.Exists(sourcePath + ".meta"))
                {
                    throw new FileNotFoundException("I2Languages.asset or its metadata is missing from the AssetRipper export.", sourcePath);
                }

                // I2 discovers this by Resources name, including inside the installed package.
                var destPath = Path.Combine(destinationRootRelative, "Resources");
                Directory.CreateDirectory(destPath);
                File.Copy(sourcePath, Path.Combine(destPath, "I2Languages.asset"), true);
                File.Copy(sourcePath + ".meta", Path.Combine(destPath, "I2Languages.asset.meta"), true);
            }

            private void CopyFonts(string assetRipperPath, string destinationRootRelative)
            {
                // Texture2D is copied by CopyAssetFolders. Preserve the exported GUIDs so
                // these font assets resolve those textures after both folders are packaged.
                var sourcePath = Path.Combine(assetRipperPath, ImporterSettings.Instance.assetRipperMonoBehaviourPath);
                var destPath = Path.Combine(destinationRootRelative, "Fonts");

                Directory.CreateDirectory(destPath);
                foreach (var path in Directory.GetFiles(sourcePath, "*.asset", SearchOption.AllDirectories))
                {
                    var yaml = File.ReadAllText(path);
                    if (!yaml.Contains(PUG_FONT_SCRIPT))
                    {
                        continue;
                    }

                    var destFilePath = Path.Combine(destPath, Path.GetRelativePath(sourcePath, path));
                    Directory.CreateDirectory(Path.GetDirectoryName(destFilePath));
                    File.WriteAllText(destFilePath, NormalizeFontGlyphRects(yaml));
                    File.Copy(path + ".meta", destFilePath + ".meta", true);
                }
            }

            private static string NormalizeFontGlyphRects(string yaml)
            {
                // Convert AssetRipper's glyph rectangle field names to Unity's RectInt names.
                return FontGlyphRectRegex.Replace(yaml, match =>
                {
                    var fieldName = match.Groups[2].Value switch
                    {
                        "XMin" => "x",
                        "YMin" => "y",
                        "Width" => "width",
                        "Height" => "height",
                        _ => match.Groups[2].Value
                    };

                    return match.Groups[1].Value + fieldName + ":";
                });
            }

            private void CopyAssemblyMetaFiles(string assetRipperPath)
            {
                var settings = ImporterSettings.Instance;
                if (settings == null) return;

                var auxiliaryFilesPath = Path.Combine(assetRipperPath, settings.assetRipperAssembliesPath);
                if (!Directory.Exists(auxiliaryFilesPath)) return;

                var guidRemap = new Dictionary<string, string>();
                var sdkDestinationPath = settings.sdkAssemblyPath;
                foreach (var metaFileName in _sdkAssemblyMetaFilesToCopy)
                {
                    var sourcePath = Path.Combine(auxiliaryFilesPath, metaFileName);
                    var destPath = Path.Combine(sdkDestinationPath, metaFileName);
                    if (File.Exists(sourcePath))
                    {
                        var oldGUID = GetGUIDFromMetaFile(destPath);
                        File.Copy(sourcePath, destPath, true);
                        var newGUID = GetGUIDFromMetaFile(destPath);

                        if (!string.IsNullOrEmpty(oldGUID) && !string.IsNullOrEmpty(newGUID) && oldGUID != newGUID)
                        {
                            guidRemap[oldGUID] = newGUID;
                        }
                    }
                }

                var gameDestinationPath = settings.gameAssemblyPath;
                if (Directory.Exists(gameDestinationPath))
                {
                    string[] gameDlls = Directory.GetFiles(gameDestinationPath, "*.dll");

                    foreach (string dllPath in gameDlls)
                    {
                        string metaFileName = Path.GetFileName(dllPath) + ".meta";
                        var sourcePath = Path.Combine(auxiliaryFilesPath, metaFileName);
                        var destPath = Path.Combine(gameDestinationPath, metaFileName);

                        if (File.Exists(sourcePath))
                        {
                            var oldGuid = GetGUIDFromMetaFile(destPath);
                            File.Copy(sourcePath, destPath, true);
                            var newGuid = GetGUIDFromMetaFile(destPath);

                            if (!string.IsNullOrEmpty(oldGuid) && !string.IsNullOrEmpty(newGuid) && oldGuid != newGuid)
                                guidRemap[oldGuid] = newGuid;
                        }
                    }
                }

                if (guidRemap.Count > 0)
                {
                    RemapGUIDs("Assets", guidRemap);
                }
            }

            public static string GetGUIDFromMetaFile(string metaFilePath)
            {
                if (!File.Exists(metaFilePath))
                {
                    return null;
                }

                foreach (var line in File.ReadLines(metaFilePath))
                {
                    var match = GUIDRegex.Match(line);

                    if (match.Success)
                    {
                        return match.Groups[1].Value;
                    }
                }
                return null;
            }

            public static void RemapGUIDs(string rootFolder, Dictionary<string, string> guidRemap)
            {
                if (guidRemap == null || guidRemap.Count == 0)
                {
                    return;
                }

                var importedAssets = Directory.GetFiles(rootFolder, "*.*", SearchOption.AllDirectories);
                int guidsSwapped = 0;

                foreach (var asset in importedAssets)
                {
                    if (!asset.EndsWith(".prefab", System.StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var yaml = File.ReadAllText(asset);
                    bool swappedGUID = false;

                    foreach (var guid in guidRemap)
                    {
                        var newYaml = yaml.Replace($"guid: {guid.Key}", $"guid: {guid.Value}");
                        if (newYaml != yaml)
                        {
                            yaml = newYaml;
                            swappedGUID = true;
                        }
                    }

                    if (swappedGUID)
                    {
                        File.WriteAllText(asset, yaml);
                        guidsSwapped++;
                    }
                }

                if (guidsSwapped > 0)
                {
                    AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);
                }
            }

            private void ShowError(string message)
            {
                EditorUtility.DisplayDialog("Asset Update Error", message, "OK");
            }
        }
    }
}
