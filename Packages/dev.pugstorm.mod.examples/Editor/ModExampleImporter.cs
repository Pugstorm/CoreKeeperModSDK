using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.PackageManager.UI;
using UnityEngine;

namespace PugMod
{
	// Unity always imports samples into Assets/Samples/<package>/<version>/<sample>, this moves them straight into Assets instead
	public class ModExampleImporter : AssetPostprocessor
	{
		private const string PACKAGE_NAME = "dev.pugstorm.mod.examples";
		private const string SAMPLES_FOLDER = "Assets/Samples";

		private static bool _isMoveScheduled;

		private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
		{
			if (_isMoveScheduled || !importedAssets.Any(path => path.StartsWith(SAMPLES_FOLDER)))
			{
				return;
			}

			_isMoveScheduled = true;
			EditorApplication.delayCall += MoveImportedExamples;
		}

		private static void MoveImportedExamples()
		{
			_isMoveScheduled = false;

			foreach (var sample in Sample.FindByPackage(PACKAGE_NAME, null))
			{
				var importPath = FileUtil.GetProjectRelativePath(sample.importPath.Replace('\\', '/'));

				if (!AssetDatabase.IsValidFolder(importPath))
				{
					continue;
				}

				var targetPath = "Assets/" + Path.GetFileName(sample.resolvedPath);

				if (AssetDatabase.IsValidFolder(targetPath))
				{
					Debug.LogWarning($"Could not move the {sample.displayName} example to {targetPath} since that folder already exists. Delete it first if you want to import the example again.");
					continue;
				}

				var error = AssetDatabase.MoveAsset(importPath, targetPath);

				if (!string.IsNullOrEmpty(error))
				{
					Debug.LogError($"Could not move the {sample.displayName} example to {targetPath}: {error}");
					continue;
				}

				UpdateModPaths(targetPath);
				DeleteEmptyFolders(Path.GetDirectoryName(importPath));
			}
		}

		private static void UpdateModPaths(string examplePath)
		{
			foreach (var guid in AssetDatabase.FindAssets("t:ModBuilderSettings", new[] { examplePath }))
			{
				var settingsPath = AssetDatabase.GUIDToAssetPath(guid);
				var settings = AssetDatabase.LoadMainAssetAtPath(settingsPath);
				var serializedSettings = new SerializedObject(settings);
				var modPath = serializedSettings.FindProperty("modPath");

				if (modPath == null)
				{
					continue;
				}

				modPath.stringValue = Path.GetDirectoryName(settingsPath).Replace('\\', '/');
				serializedSettings.ApplyModifiedPropertiesWithoutUndo();
				AssetDatabase.SaveAssetIfDirty(settings);
			}
		}

		private static void DeleteEmptyFolders(string folder)
		{
			folder = folder.Replace('\\', '/');

			while (folder.StartsWith(SAMPLES_FOLDER))
			{
				if (Directory.EnumerateFileSystemEntries(folder).Any())
				{
					return;
				}

				AssetDatabase.DeleteAsset(folder);
				folder = Path.GetDirectoryName(folder).Replace('\\', '/');
			}
		}
	}
}
