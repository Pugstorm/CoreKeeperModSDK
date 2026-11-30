#if PUG_MOD_SDK && USE_PUG_OTHER
using System.Collections.Generic;
using UnityEditor;
using PugMod;
using System;
using UnityEngine;
using System.Linq;

public class ModBuilderCustomScenesProcessor : IPugModBuilderProcessor
{
    public void Execute(ModBuilderSettings settings, string installDirectory, List<string> assetPaths)
    {
        var sceneDataBlocks = new List<CustomSceneDataBlock>();

        foreach (var guid in AssetDatabase.FindAssets($"t:{nameof(CustomSceneDataBlock)}", new[] { settings.modPath }))
        {
            var sceneDataBlock = AssetDatabase.LoadAssetAtPath<CustomSceneDataBlock>(AssetDatabase.GUIDToAssetPath(guid));

            if (sceneDataBlock == null)
            {
                continue;
            }

            if (!sceneDataBlock.sceneReference.IsAssigned())
            {
                Debug.LogWarning($"Custom scene data block {sceneDataBlock.name} in the mod {settings.name} has no scene assigned and will not be processed.", sceneDataBlock);
                continue;
            }

            sceneDataBlocks.Add(sceneDataBlock);
        }

        if (sceneDataBlocks.Count > 0)
        {
            ModBuilder.SaveOpenScenesWithPath();

            bool[] scenesToInclude = new bool[sceneDataBlocks.Count];
            Array.Fill(scenesToInclude, true);
            var sceneNames = string.Join(", ", sceneDataBlocks.Select(s => s.sceneReference.AssetName()));

            bool userWantToProcessScene = EditorUtility.DisplayDialog("Custom Scene Processing", $"Would you like to process the scene {sceneNames} belonging to the mod: {settings.name}? " +
                $"Skipping will not process the scene, but will proceed with the rest of the mod building.", "Process", "Skip");

            if (!userWantToProcessScene)
            {
                assetPaths.RemoveAll(path => path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase));
                return;
            }

            CustomSceneProcessorUtility.ProcessScenes(sceneDataBlocks, scenesToInclude, true);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            var currentGuids = AssetDatabase.FindAssets("t:Object", new[] { settings.modPath });
            var currentPaths = currentGuids
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => !string.IsNullOrEmpty(path)
                    && !AssetDatabase.IsValidFolder(path)
                    && !path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)
                    && AssetDatabase.GetMainAssetTypeAtPath(path) != typeof(ModBuilderSettings)
                    && AssetDatabase.GetMainAssetTypeAtPath(path) != typeof(PugMod.ModIO.ModSettings)
                    && AssetDatabase.GetMainAssetTypeAtPath(path) != typeof(SteamWorkshopModSettings))
                .ToList();

            assetPaths.Clear();
            assetPaths.AddRange(currentPaths);
        }
    }
}
#endif
