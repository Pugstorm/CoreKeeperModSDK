#if PUG_MOD_SDK && USE_PUG_OTHER
using System.Collections.Generic;
using PugTilemap;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PugMod
{
	// Builds a single tile using the game's own tilemap, then keeps a copy of the visible meshes for the preview
	internal static class ModSDKTilePreviewBuilder
	{
		private const string TILE_PREVIEW_SHADER = "Hidden/ModSDK/EntityPreviewSprite";

		internal static bool Build(GameObject root, ObjectInfo objectInfo, List<Object> ownedAssets)
		{
			var tileBuilder = new GameObject("Tile builder");
			tileBuilder.transform.SetParent(root.transform, false);

			var tilemap = tileBuilder.AddComponent<SinglePugMap>();
			tilemap.enabled = false;

			bool hasVisuals = false;

			try
			{
				tilemap.Reset();
				tilemap.SetTile(int2.zero, objectInfo.tileset, objectInfo.tileType);
				tilemap.Build();
				tilemap.LateBuild();

				var tileVisuals = new GameObject("Tile");
				tileVisuals.transform.SetParent(root.transform, false);

				foreach (var mapLayer in tileBuilder.GetComponentsInChildren<PugMapLayer2>(true))
				{
					if (CopyMapLayer(mapLayer, tileVisuals.transform, ownedAssets))
					{
						hasVisuals = true;
					}
				}

				if (!hasVisuals)
				{
					Object.DestroyImmediate(tileVisuals);
				}
			}
			finally
			{
				DestroyTileBuilder(tileBuilder, tilemap);
			}

			return hasVisuals;
		}

		private static bool CopyMapLayer(PugMapLayer2 mapLayer, Transform parent, List<Object> ownedAssets)
		{
			var meshFilter = mapLayer.GetComponent<MeshFilter>();

			if (meshFilter.sharedMesh == null || meshFilter.sharedMesh.vertexCount == 0)
			{
				return false;
			}

			if (IsLightingOnlyLayer(mapLayer.gameObject))
			{
				return false;
			}

			var meshCopy = Object.Instantiate(meshFilter.sharedMesh);
			meshCopy.hideFlags = HideFlags.HideAndDontSave;
			meshCopy.RecalculateBounds();

			var material = new Material(Shader.Find(TILE_PREVIEW_SHADER))
			{
				hideFlags = HideFlags.HideAndDontSave,
				mainTexture = mapLayer.texture
			};

			// Glass tiles share the same texture and get their paint color from the tileset's override material.
			// The editor copy made in MeshInit resets that color to white, so copy it over here.
			if (mapLayer.material != null && mapLayer.material.HasProperty("_Color"))
			{
				material.color = mapLayer.material.GetColor("_Color");
			}

			ownedAssets.Add(meshCopy);
			ownedAssets.Add(material);

			var layerCopy = new GameObject(mapLayer.name);
			layerCopy.transform.SetParent(parent, false);
			layerCopy.transform.localPosition = mapLayer.transform.localPosition;
			layerCopy.AddComponent<MeshFilter>().sharedMesh = meshCopy;
			layerCopy.AddComponent<MeshRenderer>().sharedMaterial = material;

			return true;
		}

		private static bool IsLightingOnlyLayer(GameObject gameObject)
		{
			// These layers are only used by the game's lighting passes and would show up as solid shapes in the scene view
			string layerName = LayerMask.LayerToName(gameObject.layer);

			return layerName == "ShadowsOnly"
				|| layerName == "IndirectOnly"
				|| layerName == "Light"
				|| layerName == "ColorShadow"
				|| layerName == "CeilingHole";
		}

		private static void DestroyTileBuilder(GameObject tileBuilder, SinglePugMap tilemap)
		{
			// Collect everything the tilemap generated, including half built meshes if the build failed partway
			var generatedAssets = new List<Object>();

			foreach (var meshFilter in tileBuilder.GetComponentsInChildren<MeshFilter>(true))
			{
				if (meshFilter.sharedMesh != null && !generatedAssets.Contains(meshFilter.sharedMesh))
				{
					generatedAssets.Add(meshFilter.sharedMesh);
				}
			}

			foreach (var meshRenderer in tileBuilder.GetComponentsInChildren<MeshRenderer>(true))
			{
				if (meshRenderer.sharedMaterial != null && !generatedAssets.Contains(meshRenderer.sharedMaterial))
				{
					generatedAssets.Add(meshRenderer.sharedMaterial);
				}
			}

			tilemap.Dispose();
			Object.DestroyImmediate(tileBuilder);

			foreach (var generatedAsset in generatedAssets)
			{
				if (!EditorUtility.IsPersistent(generatedAsset))
				{
					Object.DestroyImmediate(generatedAsset);
				}
			}
		}
	}
}
#endif
