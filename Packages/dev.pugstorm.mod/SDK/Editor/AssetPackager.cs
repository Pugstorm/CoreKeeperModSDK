using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;

namespace PugMod
{
	[InitializeOnLoad]
	public static class AssetPackager
	{
		internal const string ASSET_PACKAGE_NAME = "dev.pugstorm.corekeeper.assets";
		private const string ASSET_PACKAGE_DISPLAY_NAME = "Core Keeper Assets";
		private const string ASSET_PACKAGE_VERSION = "1.3.0"; // TODO: Get from AssetRipper files using GameVersionReader (not tested)

		private static string PackageDestination =>
			Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Packages", ASSET_PACKAGE_NAME);

		static AssetPackager()
		{
			QueuePendingPackaging();
			ScriptableDataEditorUtility.onDataBlockCacheInvalidated += ClearDataBlockCaches;
		}

		internal static void QueuePendingPackaging()
		{
			EditorApplication.delayCall -= CheckForPendingPackaging;
			EditorApplication.delayCall += CheckForPendingPackaging;
		}

		private static void CheckForPendingPackaging()
		{
			if (SessionState.GetBool(ModSDKWindow.UpdateAssets.PENDING_PACKAGING_FLAG, false))
			{
				if (EditorApplication.isCompiling || EditorApplication.isUpdating)
				{
					QueuePendingPackaging();
					return;
				}
				SessionState.EraseBool(ModSDKWindow.UpdateAssets.PENDING_PACKAGING_FLAG);
				InstallEmbeddedPackage(Path.GetFullPath(ModSDKWindow.UpdateAssets.TEMP_IMPORT_PATH));
			}
		}

		private static void InstallEmbeddedPackage(string packageSourcePath)
		{
			if (!Directory.Exists(packageSourcePath))
			{
				return;
			}

			EditorUtility.DisplayProgressBar("Packaging Assets", "installing new package...", 0.75f);
#if PUG_MOD_SDK
			ImportedGameAssetsReadOnly.AllowInternalWrites = true;
#endif
			try
			{
				var jsonPath = Path.Combine(packageSourcePath, "package.json");
				var jsonContent = $@"{{
				""name"": ""{ASSET_PACKAGE_NAME}"", ""version"": ""{ASSET_PACKAGE_VERSION}"",
				""displayName"": ""{ASSET_PACKAGE_DISPLAY_NAME}"", ""description"": ""Core Keeper game assets."",
				""unity"": ""2021.3"", ""hideInEditor"": false
				}}";
				File.WriteAllText(jsonPath, jsonContent);

				AssetDatabase.ReleaseCachedFileHandles();

				var destination = PackageDestination;
				if (Directory.Exists(destination))
				{
					Directory.Delete(destination, true);
				}
				if (File.Exists(destination + ".meta"))
				{
					File.Delete(destination + ".meta");
				}

				Directory.Move(packageSourcePath, destination);
				if (File.Exists(packageSourcePath + ".meta"))
				{
					File.Delete(packageSourcePath + ".meta");
				}

				AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
				UnityEditor.PackageManager.Client.Resolve();

				// Hide these layers in the Scene view by default after importing game assets.
				foreach (var layerName in new[] { "ShadowsOnly", "TransparentFX", "CeilingHole", "IndirectOnly" })
				{
					var layer = LayerMask.NameToLayer(layerName);
					if (layer >= 0)
					{
						Tools.visibleLayers &= ~(1 << layer);
					}
				}
				SceneView.RepaintAll();

				EditorUtility.DisplayDialog("Success", "Core Keeper assets have been packaged and installed!", "Ok");
				EditorUtility.RequestScriptReload();
			}
			finally
			{
#if PUG_MOD_SDK
				ImportedGameAssetsReadOnly.AllowInternalWrites = false;
#endif
				EditorUtility.ClearProgressBar();
			}
		}

		private static ListRequest _listRequest;
		private static RemoveRequest _removeRequest;
		private static Action<bool, bool> _removePackageCallback;

		// TODO: Move this somewhere else (separate package utility?)
		public static void RemoveExistingPackage(Action<bool, bool> callback)
		{
			_removePackageCallback = callback;
			_listRequest = Client.List(true);
			EditorApplication.update += CheckExistingPackageProgress;
		}

		private static void CheckExistingPackageProgress()
		{
			EditorUtility.DisplayProgressBar("Packaging Assets", "Removing any existing package", 0f);

			if (_listRequest == null)
			{
				Debug.LogError("List request null unexpectedly");
				EditorApplication.update -= CheckExistingPackageProgress;
				EditorUtility.ClearProgressBar();
				return;
			}

			if (!_listRequest.IsCompleted)
			{
				return;
			}

			EditorApplication.update -= CheckExistingPackageProgress;
			EditorUtility.ClearProgressBar();

			if (_listRequest.Status != StatusCode.Success)
			{
				Debug.LogError($"Failed to get package list {_listRequest.Error.message}");
				_listRequest = null;
				_removePackageCallback(false, false);
				return;
			}

			var existingPackage = _listRequest.Result.FirstOrDefault(p => p.name == ASSET_PACKAGE_NAME);
			_listRequest = null;

			if (existingPackage == null)
			{
				Debug.Log("No existing package found");
				_removePackageCallback(true, false);
				return;
			}

			if (existingPackage.source == PackageSource.Embedded)
			{
				RemoveEmbeddedPackage();
				_removePackageCallback(true, true);
				return;
			}

			// Older SDK versions installed the assets as a tarball, which has to be removed through the package manager.
			_removeRequest = Client.Remove(ASSET_PACKAGE_NAME);
			EditorApplication.update += RemoveExistingPackageProgress;
		}

		private static void RemoveExistingPackageProgress()
		{
			EditorUtility.DisplayProgressBar("Packaging Assets", "Removing old package...", 0.75f);
			if (_removeRequest == null)
			{
				Debug.LogError("remove request null unexpectedly");
				EditorApplication.update -= RemoveExistingPackageProgress;
				EditorUtility.ClearProgressBar();
				return;
			}

			if (!_removeRequest.IsCompleted)
			{
				return;
			}

			EditorApplication.update -= RemoveExistingPackageProgress;
			EditorUtility.ClearProgressBar();

			if (_removeRequest.Status != StatusCode.Success)
			{
				Debug.LogError($"Failed to remove existing package: {_removeRequest.Error.message}");
				_removeRequest = null;
				_removePackageCallback(false, false);
				return;
			}

			Debug.Log($"Removed old package {_removeRequest.PackageIdOrName}");

			_removeRequest = null;
			AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

			EditorApplication.delayCall += () =>
			{
				_removePackageCallback(true, true);
			};
		}
		private static void RemoveEmbeddedPackage()
		{
#if PUG_MOD_SDK
			ImportedGameAssetsReadOnly.AllowInternalWrites = true;
#endif
			try
			{
				if (Directory.Exists(PackageDestination))
				{
					AssetDatabase.DeleteAsset("Packages/" + ASSET_PACKAGE_NAME);
					AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
					ScriptableDataEditorUtility.InvalidateDataBlockCache();
				}
			}
			finally
			{
#if PUG_MOD_SDK
				ImportedGameAssetsReadOnly.AllowInternalWrites = false;
#endif
			}
		}

		private static void ClearDataBlockCaches()
		{
			ScriptableDataEditorUtility.s_dataBlockCache.Clear();
			ScriptableDataEditorUtility.s_dataBlockCacheT.Clear();
		}

		private static void SetTexturesAsAddressable()
		{
			EditorApplication.update -= SetTexturesAsAddressable;

			var addressableSettings = UnityEditor.AddressableAssets.AddressableAssetSettingsDefaultObject.Settings;
			var guids = AssetDatabase.FindAssets("t:Texture2D", new[] { $"Packages/{ASSET_PACKAGE_NAME}/Art" });

			foreach (var guid in guids)
			{
				var path = AssetDatabase.GUIDToAssetPath(guid);
				addressableSettings.CreateOrMoveEntry(guid, addressableSettings.DefaultGroup).address = Path.GetFileName(path);
			}

			AssetDatabase.SaveAssets();


			EditorUtility.DisplayDialog("Success", "Core Keeper assets have been packaged and installed!", "Ok");
		}
	}
}
