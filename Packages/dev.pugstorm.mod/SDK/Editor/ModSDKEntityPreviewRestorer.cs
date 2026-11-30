#if PUG_MOD_SDK && USE_PUG_OTHER
using System;
using System.Collections.Generic;
using System.Reflection;
using Pug.Sprite;
using Unity.NetCode;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace PugMod
{
	[InitializeOnLoad]
	public static class ModSDKEntityPreviewRestorer
	{
		private const string PREVIEW_NAME = "EntityPreviewInScene";
		private const string SPRITE_OBJECT_MATERIAL_DIRECTORY = "Packages/dev.pugstorm.mod/Assets/Materials/SpriteObject/";
		private const string GAME_SHADER_DIRECTORY = "Packages/dev.pugstorm.corekeeper.assets/Shader/";
		private const string MESH_PREVIEW_SHADER = "Hidden/ModSDK/EntityPreviewMesh";
		private const string SPRITE_PREVIEW_SHADER = "Hidden/ModSDK/EntityPreviewSprite";
		private const HideFlags PREVIEW_HIDE_FLAGS = HideFlags.HideAndDontSave | HideFlags.NotEditable;

		private const double UPDATE_INTERVAL = 0.2;
		private const double CREATION_TIME_BUDGET = 0.04;

		// Directions are stored as 0 = up, 1 = right, 2 = down, 3 = left, the same order the game uses
		private const int DIRECTION_UP = 0;
		private const int DIRECTION_RIGHT = 1;
		private const int DIRECTION_DOWN = 2;
		private const int DIRECTION_LEFT = 3;

		private static readonly string[] DIRECTION_ANIMATION_NAMES = { "up", "right", "down", "left" };
		private static readonly string[] ROBOT_ARM_IDLE_ANIMATION_NAMES = { "idleUp", "idleRight", "idleDown", "idleLeft" };

		// Everything that affects how a preview looks. The preview gets rebuilt whenever one of these changes.
		private struct PreviewInputs : IEquatable<PreviewInputs>
		{
			public GameObject prefab;
			public Sprite icon;
			public int variation;
			public ObjectID objectID;
			public string objectName;
			public int direction;
			public int tileset;
			public PugTilemap.TileType tileType;

			public bool Equals(PreviewInputs other)
			{
				return prefab == other.prefab
					&& icon == other.icon
					&& variation == other.variation
					&& objectID == other.objectID
					&& objectName == other.objectName
					&& direction == other.direction
					&& tileset == other.tileset
					&& tileType == other.tileType;
			}
		}

		private class Preview
		{
			public Component authoring;
			public GameObject root;
			public PreviewInputs inputs;
			public bool hasBeenBuilt;
			public bool wasCreated;
			public readonly List<Object> ownedAssets = new();
		}

		private static readonly Dictionary<int, Preview> _previews = new();
		private static readonly List<int> _removedPreviewIds = new();
		private static readonly Dictionary<string, Material> _spriteObjectMaterials = new();
		private static readonly Dictionary<Material, Material> _rendererMaterials = new();

		private static readonly MethodInfo _upgradeGradientMapRefsMethod =
			typeof(SpriteObject).GetMethod("UpgradeGradientMapRefs", BindingFlags.Instance | BindingFlags.NonPublic);

		private static GUIStyle _labelStyle;
		private static double _nextUpdateTime;

		static ModSDKEntityPreviewRestorer()
		{
			EditorApplication.update += UpdatePreviews;
			AssemblyReloadEvents.beforeAssemblyReload += ClearPreviews;
			EditorApplication.quitting += ClearPreviews;
			EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
			EditorApplication.projectChanged += RefreshPreviews;
			Undo.undoRedoPerformed += RefreshPreviews;
			SceneVisibilityManager.visibilityChanged += OnVisibilityChanged;
			EditorSceneManager.sceneSaving += OnSceneSaving;
			EditorSceneManager.sceneClosing += OnSceneClosing;
			PrefabStage.prefabStageClosing += OnPrefabStageClosing;

			// The NetCode ghost icon is drawn on top of every entity and hides the previews
			EditorApplication.delayCall += () => GizmoUtility.SetIconEnabled(typeof(GhostAuthoringComponent), false);
		}

		[MenuItem("PugMod/Refresh Scene Entity Previews")]
		private static void RefreshPreviews()
		{
			ClearPreviews();
			_spriteObjectMaterials.Clear();
			_nextUpdateTime = 0;
			SceneView.RepaintAll();
		}

		private static void OnVisibilityChanged()
		{
			_nextUpdateTime = 0;
			SceneView.RepaintAll();
		}

		[DrawGizmo(GizmoType.InSelectionHierarchy | GizmoType.NotInSelectionHierarchy)]
		private static void DrawEntityMonoBehaviourDataGizmo(EntityMonoBehaviourData authoring, GizmoType gizmoType)
		{
			if (!CanPreview(authoring) || authoring.objectInfo == null)
			{
				return;
			}

			DrawPreviewGizmo(authoring, authoring.objectInfo.prefabTileSize, authoring.objectInfo.prefabCornerOffset, gizmoType);
		}

		[DrawGizmo(GizmoType.InSelectionHierarchy | GizmoType.NotInSelectionHierarchy)]
		private static void DrawObjectAuthoringGizmo(ObjectAuthoring authoring, GizmoType gizmoType)
		{
			if (!CanPreview(authoring))
			{
				return;
			}

			// Some imported prefabs have both authoring types, only preview them once
			if (authoring.TryGetComponent<EntityMonoBehaviourData>(out var entityMonoBehaviourData) && entityMonoBehaviourData.objectInfo != null)
			{
				return;
			}

			var placeable = authoring.GetComponent<PlaceableObjectAuthoring>();
			var tileSize = placeable != null ? placeable.prefabTileSize : Vector2.one;
			var cornerOffset = placeable != null ? placeable.prefabCornerOffset : Vector2.zero;

			DrawPreviewGizmo(authoring, tileSize, cornerOffset, gizmoType);
		}

		private static void DrawPreviewGizmo(Component authoring, Vector2 tileSize, Vector2 cornerOffset, GizmoType gizmoType)
		{
			int authoringId = authoring.GetInstanceID();

			if (!_previews.TryGetValue(authoringId, out var preview))
			{
				preview = new Preview { authoring = authoring };
				_previews.Add(authoringId, preview);
			}

			bool isSelected = (gizmoType & (GizmoType.Selected | GizmoType.InSelectionHierarchy)) != 0;
			var oldMatrix = Gizmos.matrix;
			var oldColor = Gizmos.color;

			try
			{
				if (isSelected || PrefabStageUtility.GetCurrentPrefabStage() != null)
				{
					DrawTileBounds(authoring.transform, tileSize, cornerOffset);
				}

				// Objects without any visuals get a yellow sphere so they can still be found in the scene
				if (preview.hasBeenBuilt && preview.root == null)
				{
					Gizmos.matrix = Matrix4x4.identity;
					Gizmos.color = Color.yellow;
					Gizmos.DrawSphere(authoring.transform.position + Vector3.up * 0.5f, 0.2f);

					if (isSelected)
					{
						DrawNameLabel(authoring);
					}
				}
			}
			finally
			{
				Gizmos.matrix = oldMatrix;
				Gizmos.color = oldColor;
			}
		}

		private static void DrawTileBounds(Transform authoringTransform, Vector2 tileSize, Vector2 cornerOffset)
		{
			Gizmos.matrix = Matrix4x4.TRS(authoringTransform.position, authoringTransform.rotation, Vector3.one);

			var size = new Vector3(tileSize.x, 0.01f, tileSize.y);
			var offset = new Vector3(cornerOffset.x, 0.05f, cornerOffset.y);

			Gizmos.color = Color.green;
			Gizmos.DrawWireCube(offset + (size - new Vector3(1, 0, 1)) / 2f, size);

			Gizmos.color = Color.red;
			Gizmos.DrawWireCube(offset + Vector3.up * 0.05f, new Vector3(1, 0.01f, 1));
		}

		private static void DrawNameLabel(Component authoring)
		{
			_labelStyle ??= new GUIStyle
			{
				alignment = TextAnchor.MiddleCenter,
				fontStyle = FontStyle.Bold,
				fontSize = 14,
				normal = { textColor = Color.white }
			};

			Handles.Label(authoring.transform.position + Vector3.up, authoring.name, _labelStyle);
		}

		private static bool CanPreview(Component authoring)
		{
			if (authoring == null || EditorApplication.isPlayingOrWillChangePlaymode || EditorUtility.IsPersistent(authoring))
			{
				return false;
			}

			var scene = authoring.gameObject.scene;

			if (!scene.IsValid() || !scene.isLoaded || !authoring.gameObject.activeInHierarchy)
			{
				return false;
			}

			if (SceneVisibilityManager.instance.IsHidden(authoring.gameObject))
			{
				return false;
			}

			// Never preview objects that are themselves part of another preview
			for (var current = authoring.transform; current != null; current = current.parent)
			{
				if (IsPreviewObject(current))
				{
					return false;
				}
			}

			return true;
		}

		private static bool IsPreviewObject(Transform transform)
		{
			return transform.name == PREVIEW_NAME && (transform.gameObject.hideFlags & HideFlags.DontSaveInEditor) != 0;
		}

		private static void UpdatePreviews()
		{
			if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
			{
				return;
			}

			if (EditorApplication.timeSinceStartup < _nextUpdateTime)
			{
				return;
			}

			_nextUpdateTime = EditorApplication.timeSinceStartup + UPDATE_INTERVAL;
			_removedPreviewIds.Clear();

			bool anyPreviewChanged = false;
			double creationDeadline = EditorApplication.timeSinceStartup + CREATION_TIME_BUDGET;

			foreach (var (authoringId, preview) in _previews)
			{
				if (!CanPreview(preview.authoring))
				{
					DestroyPreviewAfterUpdate(preview);
					_removedPreviewIds.Add(authoringId);
					anyPreviewChanged = true;
					continue;
				}

				var inputs = GetPreviewInputs(preview.authoring);
				bool isUpToDate = preview.inputs.Equals(inputs) && (preview.root != null || !preview.wasCreated);

				if (preview.hasBeenBuilt && isUpToDate)
				{
					continue;
				}

				// Spread the work over several updates so big scenes don't freeze the editor while loading
				if (EditorApplication.timeSinceStartup > creationDeadline)
				{
					continue;
				}

				DestroyPreviewAfterUpdate(preview);
				RemoveLeftoverPreviews(preview.authoring.transform);

				preview.inputs = inputs;
				preview.hasBeenBuilt = true;
				preview.wasCreated = false;

				try
				{
					CreatePreview(preview);
				}
				catch (Exception exception)
				{
					// One broken prefab shouldn't stop the rest of the scene from being previewed.
					// It will only be retried once its inputs change or the previews are refreshed.
					Debug.LogException(exception, preview.authoring);
				}

				preview.wasCreated = preview.root != null;
				anyPreviewChanged = true;
			}

			foreach (int authoringId in _removedPreviewIds)
			{
				_previews.Remove(authoringId);
			}

			if (anyPreviewChanged)
			{
				SceneView.RepaintAll();
			}
		}

		private static ObjectInfo GetObjectInfo(Component authoring)
		{
			if (authoring is EntityMonoBehaviourData entityMonoBehaviourData)
			{
				return entityMonoBehaviourData.objectInfo;
			}

			return ((ObjectAuthoring)authoring).ObjectInfo;
		}

		private static int GetPreviewDirection(Component authoring)
		{
			// Direction is not the same as variation, beds for example always use variation 0
			var rotationAuthoring = authoring.GetComponent<RotationAuthoring>();

			if (rotationAuthoring == null)
			{
				return DIRECTION_DOWN;
			}

			var initialDirection = rotationAuthoring.initialDirection;

			if (Mathf.Abs(initialDirection.x) > Mathf.Abs(initialDirection.z))
			{
				return initialDirection.x > 0 ? DIRECTION_RIGHT : DIRECTION_LEFT;
			}

			return initialDirection.z > 0 ? DIRECTION_UP : DIRECTION_DOWN;
		}

		// This runs for every preview on every update, so only read the cheap authoring fields here.
		// ObjectAuthoring.ObjectInfo builds a whole object description, so that is only done in CreatePreview.
		private static PreviewInputs GetPreviewInputs(Component authoring)
		{
			var inputs = new PreviewInputs
			{
				direction = GetPreviewDirection(authoring)
			};

			if (authoring is EntityMonoBehaviourData entityMonoBehaviourData)
			{
				var objectInfo = entityMonoBehaviourData.objectInfo;

				if (objectInfo == null)
				{
					return inputs;
				}

				inputs.prefab = entityMonoBehaviourData.optionalPreviewPrefab;

				if (inputs.prefab == null && objectInfo.prefabInfo != null)
				{
					var graphicalPrefab = objectInfo.prefabInfo.GetGraphical();

					if (graphicalPrefab != null)
					{
						inputs.prefab = graphicalPrefab;
					}
				}

				inputs.icon = objectInfo.icon;
				inputs.variation = objectInfo.variation;
				inputs.objectID = objectInfo.objectID;
				inputs.tileset = objectInfo.tileset;
				inputs.tileType = objectInfo.tileType;
			}
			else if (authoring is ObjectAuthoring objectAuthoring)
			{
				inputs.prefab = objectAuthoring.graphicalRef.TryGet(out var graphical) ? graphical.prefab : objectAuthoring.graphicalPrefab;
				inputs.variation = objectAuthoring.variation;
				inputs.objectName = objectAuthoring.objectName;

				var inventoryItem = objectAuthoring.GetComponent<InventoryItemAuthoring>();

				if (inventoryItem != null)
				{
					inputs.icon = inventoryItem.icon;
				}

				var tileAuthoring = objectAuthoring.GetComponent<TileAuthoring>();

				if (tileAuthoring != null)
				{
					inputs.tileset = (int)tileAuthoring.tileset;
					inputs.tileType = tileAuthoring.tileType;
				}
			}

			return inputs;
		}

		private static void CreatePreview(Preview preview)
		{
			var objectInfo = GetObjectInfo(preview.authoring);
			var inputs = preview.inputs;
			bool isTile = objectInfo.tileType != PugTilemap.TileType.none;

			if (inputs.prefab == null && inputs.icon == null && !isTile)
			{
				return;
			}

			var root = new GameObject(PREVIEW_NAME) { hideFlags = PREVIEW_HIDE_FLAGS };
			root.SetActive(false);
			SceneManager.MoveGameObjectToScene(root, preview.authoring.gameObject.scene);
			preview.root = root;

			bool completed = false;
			var oldRandomState = UnityEngine.Random.state;

			try
			{
				// Some preview callbacks (Tree for example) randomize sprite offsets.
				// Seed it so the preview looks the same every time, then restore the editor's random state.
				UnityEngine.Random.InitState(unchecked((int)objectInfo.objectID * 397 ^ objectInfo.variation * 31 ^ inputs.direction));

				bool hasVisuals = false;

				if (inputs.prefab != null)
				{
					hasVisuals = CreateGraphicsPreview(preview, objectInfo);
				}

				// Some walls have a graphical prefab, but their actual art is a tile
				if (!hasVisuals && isTile)
				{
					hasVisuals = ModSDKTilePreviewBuilder.Build(root, objectInfo, preview.ownedAssets);
				}

				if (!hasVisuals && inputs.icon != null)
				{
					CreateIconPreview(root, inputs.icon);
					hasVisuals = true;
				}

				if (hasVisuals)
				{
					SetPreviewHideFlags(root.transform);
					root.transform.SetParent(preview.authoring.transform, false);
					root.SetActive(true);
				}
				else
				{
					DestroyPreview(preview);
				}

				completed = true;
			}
			finally
			{
				UnityEngine.Random.state = oldRandomState;

				if (!completed)
				{
					DestroyPreview(preview);
				}
			}
		}

		private static bool CreateGraphicsPreview(Preview preview, ObjectInfo objectInfo)
		{
			var authoring = preview.authoring;
			int direction = preview.inputs.direction;

			var graphics = Object.Instantiate(preview.inputs.prefab, preview.root.transform, false);
			graphics.SetActive(true);

			PrepareGraphics(graphics);
			preview.root.transform.SetParent(authoring.transform, false);

			bool isMount = authoring.GetComponent("MountAuthoring") != null;

			SampleInitialPose(graphics, objectInfo, direction);
			UpdateGraphics(graphics, objectInfo, direction, isMount, authoring);

			// Prepare again, since the preview callbacks above can enable new renderers
			PrepareGraphics(graphics);
			BakeSkinnedMeshes(graphics, preview.ownedAssets);

			if (HasVisibleRenderer(graphics.transform, true))
			{
				return true;
			}

			Object.DestroyImmediate(graphics);
			return false;
		}

		private static void CreateIconPreview(GameObject root, Sprite icon)
		{
			var iconObject = new GameObject("Icon");
			iconObject.transform.SetParent(root.transform, false);
			iconObject.transform.localPosition = new Vector3(0, 0.05f, 0);
			iconObject.transform.localRotation = Quaternion.Euler(90, 0, 0);

			var iconRenderer = iconObject.AddComponent<SpriteRenderer>();
			iconRenderer.sprite = icon;
			iconRenderer.sortingOrder = 5;
		}

		private static void SetPreviewHideFlags(Transform transform)
		{
			transform.gameObject.hideFlags = PREVIEW_HIDE_FLAGS;

			foreach (Transform child in transform)
			{
				SetPreviewHideFlags(child);
			}
		}

		private static void RemoveLeftoverPreviews(Transform authoringTransform)
		{
			// Only removes temporary previews left behind by duplicating an object or by an older script.
			// Never open or save the prefab asset just to get rid of a preview.
			for (int i = authoringTransform.childCount - 1; i >= 0; i--)
			{
				var child = authoringTransform.GetChild(i);

				if (IsPreviewObject(child))
				{
					DestroyAfterUpdate(child.gameObject);
				}
			}
		}

		private static void DestroyPreviewAfterUpdate(Preview preview)
		{
			if (preview.root != null)
			{
				DestroyAfterUpdate(preview.root);
				preview.root = null;
			}

			DestroyPreview(preview);
		}

		private static void DestroyAfterUpdate(GameObject gameObject)
		{
			gameObject.SetActive(false);

			EditorApplication.delayCall += () =>
			{
				if (gameObject != null)
				{
					Object.DestroyImmediate(gameObject);
				}
			};
		}

		private static void DestroyPreview(Preview preview)
		{
			if (preview.root != null)
			{
				Object.DestroyImmediate(preview.root);
			}

			preview.root = null;

			foreach (var asset in preview.ownedAssets)
			{
				Object.DestroyImmediate(asset);
			}

			preview.ownedAssets.Clear();
		}

		private static void ClearPreviews()
		{
			foreach (var preview in _previews.Values)
			{
				DestroyPreview(preview);
			}

			_previews.Clear();

			foreach (var material in _rendererMaterials.Values)
			{
				Object.DestroyImmediate(material);
			}

			_rendererMaterials.Clear();
		}

		private static void OnPlayModeStateChanged(PlayModeStateChange state)
		{
			ClearPreviews();

			if (state == PlayModeStateChange.EnteredEditMode)
			{
				SceneView.RepaintAll();
			}
		}

		private static void OnSceneSaving(Scene scene, string path) => ClearPreviews();

		private static void OnSceneClosing(Scene scene, bool removingScene) => ClearPreviews();

		private static void OnPrefabStageClosing(PrefabStage stage) => ClearPreviews();

		private static void PrepareGraphics(GameObject graphics)
		{
			HideRuntimeOnlyEffects(graphics);

			foreach (var component in graphics.GetComponentsInChildren<Component>(true))
			{
				if (component == null)
				{
					continue;
				}

				if (component is SpriteObject spriteObject)
				{
					PrepareSpriteObject(spriteObject);
				}
				else if (component is Behaviour behaviour)
				{
					behaviour.enabled = false;
				}
				else if (component is Collider collider)
				{
					collider.enabled = false;
				}
				else if (component is Collider2D collider2D)
				{
					collider2D.enabled = false;
				}
				else if (component is Rigidbody body)
				{
					body.detectCollisions = false;
					body.isKinematic = true;
				}
				else if (component is Rigidbody2D body2D)
				{
					body2D.simulated = false;
				}
				else if (component is ParticleSystem particles)
				{
					var main = particles.main;
					main.playOnAwake = false;
					particles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
				}
				else if (component is Renderer renderer)
				{
					PrepareRenderer(renderer);
				}
			}

			foreach (var spriteSheetSkin in graphics.GetComponentsInChildren<SpriteSheetSkin>(true))
			{
				if (spriteSheetSkin.sr == null)
				{
					continue;
				}

				// Graphics are prepared twice, don't overwrite a reskin that UpdateGraphics has already picked
				var properties = new MaterialPropertyBlock();
				spriteSheetSkin.sr.GetPropertyBlock(properties);

				if (properties.GetFloat("_UseReplacementTex") == 0)
				{
					ApplySpriteSheetSkin(spriteSheetSkin, spriteSheetSkin.skin, null);
				}
			}
		}

		private static void HideRuntimeOnlyEffects(GameObject graphics)
		{
			// Pooled status and attack effects are normally hidden when the game spawns the object.
			// If they stay visible, some creatures get covered by huge shockwave quads.
			foreach (var behaviour in graphics.GetComponentsInChildren<MonoBehaviour>(true))
			{
				if (behaviour is ConditionsEffectsHandler || behaviour is NukeAttackFX || behaviour is AttackFX)
				{
					behaviour.gameObject.SetActive(false);
				}

				if (behaviour is EnergyShield energyShield && energyShield.renderer != null)
				{
					energyShield.renderer.enabled = false;
				}
			}
		}

		private static void PrepareSpriteObject(SpriteObject spriteObject)
		{
			if (IsLightingOnlyLayer(spriteObject.gameObject))
			{
				spriteObject.enabled = false;
			}

			spriteObject.material = GetSpriteObjectPreviewMaterial(spriteObject.material);

			// The SpriteObject draws the sprite itself, so a SpriteRenderer on the same object would draw it twice
			if (spriteObject.enabled && spriteObject.asset != null && spriteObject.TryGetComponent<SpriteRenderer>(out var duplicateRenderer))
			{
				duplicateRenderer.enabled = false;
			}
		}

		private static void PrepareRenderer(Renderer renderer)
		{
			if (ShouldHideRenderer(renderer))
			{
				renderer.enabled = false;
				return;
			}

			if (!renderer.TryGetComponent<SpriteObject>(out _))
			{
				renderer.sharedMaterial = GetRendererPreviewMaterial(renderer.sharedMaterial);
			}
		}

		private static bool ShouldHideRenderer(Renderer renderer)
		{
			if (IsLightingOnlyLayer(renderer.gameObject))
			{
				return true;
			}

			if (renderer is ParticleSystemRenderer || renderer is TrailRenderer || renderer is LineRenderer)
			{
				return true;
			}

			var material = renderer.sharedMaterial;

			if (material == null)
			{
				return false;
			}

			if (ContainsIgnoreCase(material.name, "ElectricityOnlyEmissive"))
			{
				return true;
			}

			return material.shader != null && (ContainsIgnoreCase(material.shader.name, "Sheen") || ContainsIgnoreCase(material.shader.name, "Reflection"));
		}

		private static bool IsLightingOnlyLayer(GameObject gameObject)
		{
			// These layers are only used by the game's lighting passes and are never drawn by the game camera.
			// In the scene view their proxy meshes would otherwise show up as solid shapes.
			string layerName = LayerMask.LayerToName(gameObject.layer);

			return layerName == "Light"
				|| layerName == "IndirectOnly"
				|| layerName == "TransparentFXIndirect"
				|| layerName == "ShadowsOnly"
				|| layerName == "ColorShadow"
				|| layerName == "NoCollisionNoRender";
		}

		private static void BakeSkinnedMeshes(GameObject graphics, List<Object> ownedAssets)
		{
			foreach (var skinnedRenderer in graphics.GetComponentsInChildren<SkinnedMeshRenderer>(true))
			{
				if (!skinnedRenderer.enabled || skinnedRenderer.sharedMesh == null || IsLightingOnlyLayer(skinnedRenderer.gameObject))
				{
					continue;
				}

				var bakedMesh = new Mesh
				{
					name = skinnedRenderer.sharedMesh.name + " (Preview pose)",
					hideFlags = HideFlags.HideAndDontSave
				};

				skinnedRenderer.BakeMesh(bakedMesh);
				bakedMesh.RecalculateBounds();
				ownedAssets.Add(bakedMesh);

				var bakedObject = new GameObject("Frozen mesh pose");
				bakedObject.transform.SetParent(skinnedRenderer.transform, false);
				bakedObject.AddComponent<MeshFilter>().sharedMesh = bakedMesh;

				var bakedRenderer = bakedObject.AddComponent<MeshRenderer>();
				bakedRenderer.sharedMaterials = skinnedRenderer.sharedMaterials;

				var properties = new MaterialPropertyBlock();
				skinnedRenderer.GetPropertyBlock(properties);
				bakedRenderer.SetPropertyBlock(properties);

				skinnedRenderer.enabled = false;
			}
		}

		private static bool HasVisibleRenderer(Transform transform, bool isParentActive)
		{
			bool isActive = isParentActive && transform.gameObject.activeSelf;

			if (!isActive)
			{
				return false;
			}

			if (transform.TryGetComponent<SpriteObject>(out var spriteObject) && spriteObject.enabled && spriteObject.asset != null && spriteObject.material != null)
			{
				return true;
			}

			if (transform.TryGetComponent<SpriteRenderer>(out var spriteRenderer) && spriteRenderer.enabled && spriteRenderer.sprite != null)
			{
				return true;
			}

			if (transform.TryGetComponent<MeshRenderer>(out var meshRenderer) && meshRenderer.enabled
				&& transform.TryGetComponent<MeshFilter>(out var meshFilter) && meshFilter.sharedMesh != null)
			{
				return true;
			}

			if (transform.TryGetComponent<SkinnedMeshRenderer>(out var skinnedRenderer) && skinnedRenderer.enabled && skinnedRenderer.sharedMesh != null)
			{
				return true;
			}

			foreach (Transform child in transform)
			{
				if (HasVisibleRenderer(child, isActive))
				{
					return true;
				}
			}

			return false;
		}

		private static Material GetSpriteObjectPreviewMaterial(Material originalMaterial)
		{
			if (originalMaterial != null && AssetDatabase.GetAssetPath(originalMaterial).StartsWith(SPRITE_OBJECT_MATERIAL_DIRECTORY, StringComparison.Ordinal))
			{
				return originalMaterial;
			}

			string materialKind = "Lit";

			if (originalMaterial != null)
			{
				if (ContainsIgnoreCase(originalMaterial.name, "Shadow"))
				{
					materialKind = "Shadow";
				}
				else if (ContainsIgnoreCase(originalMaterial.name, "Indirect"))
				{
					materialKind = "IndirectLight";
				}
				else if (ContainsIgnoreCase(originalMaterial.name, "Unlit"))
				{
					materialKind = "Unlit";
				}
			}

			if (_spriteObjectMaterials.TryGetValue(materialKind, out var material))
			{
				return material;
			}

			string materialPath = SPRITE_OBJECT_MATERIAL_DIRECTORY + "UGC SpriteObject " + materialKind + ".mat";
			material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);

			if (material == null)
			{
				throw new InvalidOperationException($"Missing entity preview material: {materialPath}");
			}

			_spriteObjectMaterials.Add(materialKind, material);
			return material;
		}

		// The exported game shaders are empty placeholders, so swap them for the SDK's own preview shaders
		private static Material GetRendererPreviewMaterial(Material originalMaterial)
		{
			if (originalMaterial == null || originalMaterial.shader == null)
			{
				return originalMaterial;
			}

			if (!AssetDatabase.GetAssetPath(originalMaterial.shader).StartsWith(GAME_SHADER_DIRECTORY, StringComparison.Ordinal))
			{
				return originalMaterial;
			}

			if (_rendererMaterials.TryGetValue(originalMaterial, out var previewMaterial))
			{
				return previewMaterial;
			}

			string originalShaderName = originalMaterial.shader.name;
			bool isPixelArtMesh = ContainsIgnoreCase(originalShaderName, "PixelArtShading");
			var previewShader = Shader.Find(isPixelArtMesh ? MESH_PREVIEW_SHADER : SPRITE_PREVIEW_SHADER);

			if (previewShader == null)
			{
				throw new InvalidOperationException("Missing entity preview shader.");
			}

			previewMaterial = new Material(previewShader)
			{
				name = originalMaterial.name + " (Scene Preview)",
				hideFlags = HideFlags.HideAndDontSave
			};

			previewMaterial.CopyPropertiesFromMaterial(originalMaterial);

			if (isPixelArtMesh)
			{
				if (previewMaterial.mainTexture == null)
				{
					previewMaterial.mainTexture = Texture2D.whiteTexture;
				}
			}
			else
			{
				bool isAdditive = ContainsIgnoreCase(originalShaderName, "Additive") || ContainsIgnoreCase(originalShaderName, "Glow");
				previewMaterial.SetFloat("_DstBlend", isAdditive ? (float)UnityEngine.Rendering.BlendMode.One : (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
				previewMaterial.SetColor("_Color", GetTintColor(originalMaterial, isAdditive));
			}

			_rendererMaterials.Add(originalMaterial, previewMaterial);
			return previewMaterial;
		}

		private static Color GetTintColor(Material material, bool isAdditive)
		{
			if (isAdditive && material.HasProperty("_TintColor"))
			{
				return material.GetColor("_TintColor");
			}

			if (material.HasProperty("_Color"))
			{
				return material.GetColor("_Color");
			}

			return Color.white;
		}

		private static bool ContainsIgnoreCase(string text, string value)
		{
			return text.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
		}

		private static void SampleInitialPose(GameObject graphics, ObjectInfo objectInfo, int direction)
		{
			// Sample the authored pose directly instead of calling Animator.Update. Animator.Update would run
			// state machine callbacks and animation events, which often touch ECS, audio or effect pools.
			foreach (var animator in graphics.GetComponentsInChildren<Animator>(true))
			{
				var runtimeController = animator.runtimeAnimatorController;
				var overrideController = runtimeController as AnimatorOverrideController;
				var controller = (overrideController != null ? overrideController.runtimeAnimatorController : runtimeController) as AnimatorController;

				if (controller == null)
				{
					continue;
				}

				var entity = animator.GetComponentInParent<EntityMonoBehaviour>();
				bool isTurret = entity is Turret;

				// Turrets store their facing in the variation instead of the rotation
				int facing = isTurret ? Mathf.Clamp(objectInfo.variation, DIRECTION_UP, DIRECTION_LEFT) : direction;
				float orientationY = facing == DIRECTION_UP ? 1f : facing == DIRECTION_DOWN ? -1f : 0f;

				foreach (var layer in controller.layers)
				{
					var defaultState = layer.stateMachine.defaultState;

					if (defaultState == null)
					{
						continue;
					}

					var clip = FindDefaultClip(defaultState.motion, controller, orientationY);

					if (clip == null)
					{
						continue;
					}

					if (overrideController != null && overrideController[clip] != null)
					{
						clip = overrideController[clip];
					}

					clip.SampleAnimation(animator.gameObject, 0);
				}

				if (isTurret && entity.XScaler != null)
				{
					entity.XScaler.localScale = new Vector3(facing == DIRECTION_LEFT ? -1 : 1, 1, 1);
				}
			}
		}

		private static AnimationClip FindDefaultClip(Motion motion, AnimatorController controller, float orientationY)
		{
			// Walk down the blend trees, picking the child closest to the default parameter values
			for (int depth = 0; depth < 16 && motion is BlendTree blendTree; depth++)
			{
				float parameterX = GetDefaultParameterValue(controller, blendTree.blendParameter, orientationY);
				float parameterY = GetDefaultParameterValue(controller, blendTree.blendParameterY, orientationY);

				Motion closestMotion = null;
				float closestDistance = float.PositiveInfinity;

				foreach (var child in blendTree.children)
				{
					float distance;

					if (blendTree.blendType == BlendTreeType.Simple1D)
					{
						distance = Mathf.Abs(child.threshold - parameterX);
					}
					else
					{
						distance = (child.position - new Vector2(parameterX, parameterY)).sqrMagnitude;
					}

					if (distance < closestDistance)
					{
						closestDistance = distance;
						closestMotion = child.motion;
					}
				}

				motion = closestMotion;
			}

			return motion as AnimationClip;
		}

		private static float GetDefaultParameterValue(AnimatorController controller, string parameterName, float orientationY)
		{
			if (parameterName == "orientationY")
			{
				return orientationY;
			}

			foreach (var parameter in controller.parameters)
			{
				if (parameter.name == parameterName)
				{
					return parameter.defaultFloat;
				}
			}

			return 0;
		}

		private static void UpdateGraphics(GameObject graphics, ObjectInfo objectInfo, int direction, bool isMount, Object logContext)
		{
			var behaviours = graphics.GetComponentsInChildren<MonoBehaviour>(true);
			var spriteObjects = graphics.GetComponentsInChildren<SpriteObject>(true);

			// OnEnable normally migrates the old palette fields. Do it before picking skins,
			// otherwise it would overwrite the palette we pick below.
			foreach (var spriteObject in spriteObjects)
			{
				TryApplyVisuals(spriteObject, logContext, () => _upgradeGradientMapRefsMethod?.Invoke(spriteObject, null));
			}

			var randomDownVariantHelpers = DisableRandomDownVariants(graphics, objectInfo);

			// The runtime DLLs don't include their UNITY_EDITOR setup code, and the inactive clone never gets Awake.
			// Only initialize the visual helpers, gameplay Awake/Spawn methods would need a running world.
			foreach (var behaviour in behaviours)
			{
				if (behaviour is SpriteMaterialFromEntity spriteMaterialFromEntity)
				{
					spriteMaterialFromEntity.Awake();
				}
				else if (behaviour is SpriteSkinFromEntityAndSeason spriteSkinFromEntityAndSeason)
				{
					spriteSkinFromEntityAndSeason.Awake();
					spriteSkinFromEntityAndSeason.UpdateGraphicsFromObjectInfo(objectInfo);
				}
			}

			// SetVariant reads the atlas data even in edit mode, so set it up before any callback changes a variant
			foreach (var spriteObject in spriteObjects)
			{
				if (spriteObject.asset != null)
				{
					spriteObject.asset.CreateRuntimeData();
				}

				if (spriteObject.currentSkin != null)
				{
					spriteObject.currentSkin.CreateRuntimeData();
				}
			}

			foreach (var behaviour in behaviours)
			{
				if (behaviour is IEntityMonoBehaviourDataPreview previewCallback && !(behaviour is SpriteSkinFromEntityAndSeason))
				{
					RunPreviewCallback(behaviour, previewCallback, objectInfo);
				}

				if (behaviour == null)
				{
					continue;
				}

				TryApplyVisuals(behaviour, logContext, () =>
				{
					ApplyTypeSpecificVisuals(behaviour, objectInfo, direction, isMount);

					if (behaviour is EntityMonoBehaviour entity)
					{
						ApplyDirectionalObjectVariants(entity, objectInfo, direction);
					}
				});
			}

			ApplyDirectionalOffsets(graphics, objectInfo, direction);
			ApplyDirectionalSpriteVariants(graphics, direction);
			RestoreRandomDownVariants(randomDownVariantHelpers);
		}

		private static void RunPreviewCallback(MonoBehaviour behaviour, IEntityMonoBehaviourDataPreview previewCallback, ObjectInfo objectInfo)
		{
			if (!(behaviour is EntityMonoBehaviour entity))
			{
				previewCallback.UpdateGraphicsFromObjectInfo(objectInfo);
				return;
			}

			// The runtime SpriteSheetSkin uses Renderer.material, which leaks materials in edit mode.
			// Let the callback run without reskins, then apply the matching reskins with a property block instead.
			var reskinOptions = entity.reskinOptions;
			entity.reskinOptions = new List<EntityMonoBehaviour.ReskinOptions>();

			try
			{
				previewCallback.UpdateGraphicsFromObjectInfo(objectInfo);
			}
			finally
			{
				entity.reskinOptions = reskinOptions;
			}

			if (reskinOptions == null)
			{
				return;
			}

			foreach (var reskinOption in reskinOptions)
			{
				if (reskinOption.sourceSpriteSheetSkin == null)
				{
					continue;
				}

				EntityMonoBehaviour.GetSpriteDataForMatchingReskinOption(entity.transform.position, reskinOption, objectInfo, objectInfo.variation, out var skinTexture, out var emissiveTexture);
				ApplySpriteSheetSkin(reskinOption.sourceSpriteSheetSkin, skinTexture, emissiveTexture);
			}
		}

		private static List<SpriteVariationFromEntityVariation> DisableRandomDownVariants(GameObject graphics, ObjectInfo objectInfo)
		{
			// The runtime helper asks Manager.camera for the floating origin, and there is no game camera in edit mode.
			// Turn it off for now and use the first down facing style instead (see RestoreRandomDownVariants).
			var disabledHelpers = new List<SpriteVariationFromEntityVariation>();

			if (objectInfo.variation != DIRECTION_DOWN)
			{
				return disabledHelpers;
			}

			foreach (var helper in graphics.GetComponentsInChildren<SpriteVariationFromEntityVariation>(true))
			{
				if (helper.hasMultipleDownVariants)
				{
					helper.hasMultipleDownVariants = false;
					disabledHelpers.Add(helper);
				}
			}

			return disabledHelpers;
		}

		private static void RestoreRandomDownVariants(List<SpriteVariationFromEntityVariation> disabledHelpers)
		{
			int firstDownVariant = SpriteAsset.StringToHash("state0");

			foreach (var helper in disabledHelpers)
			{
				helper.hasMultipleDownVariants = true;

				foreach (var spriteObject in helper.spriteObjects)
				{
					if (spriteObject != null)
					{
						spriteObject.SetVariant(firstDownVariant);
					}
				}
			}
		}

		private static void ApplyDirectionalOffsets(GameObject graphics, ObjectInfo objectInfo, int direction)
		{
			// EntityMonoBehaviour's own preview passes the variation as the direction, so use the real direction here.
			// Resetting prevValueToEdit makes sure the offset is applied, even if the prefab was saved with that value.
			foreach (var offset in graphics.GetComponentsInChildren<OffsetFromEntityDirectionOrVariation>(true))
			{
				offset.prevValueToEdit = -1;

				if (offset.offsetType == OffsetFromEntityDirectionOrVariation.OffsetType.Direction)
				{
					offset.SetPreview(direction + 1);
				}
				else
				{
					offset.SetPreview(objectInfo.variation);
				}
			}
		}

		private static void ApplyDirectionalSpriteVariants(GameObject graphics, int direction)
		{
			foreach (var directionalSprites in graphics.GetComponentsInChildren<SpriteVariationFromEntityDirection>(true))
			{
				bool isMirrored = direction == DIRECTION_LEFT && directionalSprites.reflectSides;
				int variant = 0;

				if (direction == DIRECTION_UP)
				{
					variant = SpriteAsset.StringToHash("up");
				}
				else if (direction == DIRECTION_RIGHT || isMirrored)
				{
					variant = SpriteAsset.StringToHash("side");
				}
				else if (direction == DIRECTION_LEFT)
				{
					variant = SpriteAsset.StringToHash("side2");
				}

				foreach (var spriteObject in directionalSprites.spritesToRotate)
				{
					if (spriteObject == null)
					{
						continue;
					}

					spriteObject.transform.localScale = isMirrored ? new Vector3(-1, 1, 1) : Vector3.one;
					spriteObject.SetVariant(variant);
				}
			}
		}

		private static void ApplyDirectionalObjectVariants(EntityMonoBehaviour entity, ObjectInfo objectInfo, int direction)
		{
			// In edit mode the DLL's direction always returns down, so pick the direction dependent variants ourselves
			if (!entity.objectVariants.Exists(objectVariant => objectVariant.dependsOnDirection))
			{
				return;
			}

			int selectedIndex = -1;

			for (int i = 0; i < entity.objectVariants.Count; i++)
			{
				var objectVariant = entity.objectVariants[i];

				bool objectIDMatches = objectVariant.worksForAnyObjectID || objectVariant.objectID == ObjectID.None || objectVariant.objectID == objectInfo.objectID;
				bool variationMatches = !objectVariant.dependsOnVariation || objectVariant.variation == objectInfo.variation;
				bool directionMatches = !objectVariant.dependsOnDirection || (int)objectVariant.direction == direction;

				if (objectIDMatches && variationMatches && directionMatches)
				{
					selectedIndex = i;
					continue;
				}

				SetActive(objectVariant.objectsToEnable, false);
			}

			if (selectedIndex >= 0)
			{
				SetActive(entity.objectVariants[selectedIndex].objectsToEnable, true);
			}
		}

		private static void TryApplyVisuals(Component component, Object logContext, Action applyVisuals)
		{
			try
			{
				applyVisuals();
			}
			catch (Exception exception)
			{
				// Keep the rest of the preview if one of the type specific visuals fails
				var cause = exception is TargetInvocationException invocationException ? invocationException.InnerException : exception;
				Debug.LogWarning($"[ModSDK Preview] {component.GetType().Name}: {cause?.Message}", logContext);
			}
		}

		// The game's own preview callbacks for these types only work in play mode, need an ECS entity,
		// or don't know which direction the object was placed in. This only copies how they pick their visuals.
		private static void ApplyTypeSpecificVisuals(MonoBehaviour behaviour, ObjectInfo objectInfo, int direction, bool isMount)
		{
			int variation = objectInfo.variation;

			switch (behaviour)
			{
				case Gate gate:
					ApplyGateVisuals(gate, objectInfo);
					break;
				case NonPaintableLockDoor lockDoor:
					ApplyLockDoorVisuals(lockDoor, variation);
					break;
				case ElectricalDropGate dropGate:
					SetActive(dropGate.horizontalGrouping, direction == DIRECTION_UP || direction == DIRECTION_DOWN);
					SetActive(dropGate.verticalGrouping, direction == DIRECTION_RIGHT || direction == DIRECTION_LEFT);
					break;
				case ElectricalDoor electricalDoor:
					SetActive(electricalDoor.horizontalRenderer, variation == 0);
					SetActive(electricalDoor.verticalRenderer, variation == 1);
					break;
				case SignText signText:
					// The text belongs to the world entity, so a newly placed sign is always empty
					SetActive(signText.signWritten, false);
					SetActive(signText.signUnWritten, true);
					break;
				case TableItem tableItem:
					ApplyTableItemVisuals(tableItem);
					break;
				case Pedestal pedestal:
					ApplyPedestalVisuals(pedestal, objectInfo);
					break;
				case RandomObjectEnabler randomObjectEnabler:
					ApplyRandomObjectEnablerVisuals(randomObjectEnabler);
					break;
				case Cattle cattle:
					ApplyCattleVisuals(cattle, direction, isMount);
					break;
				case GoKart goKart:
					ApplyGoKartVisuals(goKart, objectInfo);
					break;
				case Boat boat:
					ApplyBoatVisuals(boat, objectInfo);
					break;
				case ItemCollector itemCollector:
					ApplyItemCollectorVisuals(itemCollector);
					break;
				case ConveyorBelt conveyorBelt:
					ApplyConveyorBeltVisuals(conveyorBelt, variation);
					break;
				case ConveyorBeltSplitter conveyorBeltSplitter:
					ApplyFacingVariant(conveyorBeltSplitter, variation, false);
					break;
				case Drill drill:
					ApplyFacingVariant(drill, variation, true);
					break;
				case RobotArm robotArm:
					ApplyRobotArmVisuals(robotArm, variation);
					break;
				case DirectionalCircuit directionalCircuit:
					ApplyDirectionalCircuitVisuals(directionalCircuit, variation);
					break;
				case CrossCircuit crossCircuit:
					ApplyCrossCircuitVisuals(crossCircuit, variation);
					break;
			}
		}

		private static void ApplyGateVisuals(Gate gate, ObjectInfo objectInfo)
		{
			// Variations: 0 = closed, 1 = open, 2 = vertical, 3 = vertical open, 4 and 5 = locked
			int variation = objectInfo.variation;

			SetActive(gate.horizontalRenderer, variation == 0 || variation == 1 || variation == 4 || variation == 5);
			SetActive(gate.verticalRenderer, variation == 2);
			SetActive(gate.verticalRendererOpen, variation == 3);
			SetActive(gate.shadowCaster, variation == 0 || variation == 4);
			SetSpriteVariant(gate.shadowRenderer, variation);

			if (variation == 0 || variation == 1)
			{
				SetSpriteVariant(gate.horizontalRenderer, variation + 1);
			}
			else if (variation == 4)
			{
				SetSpriteVariant(gate.horizontalRenderer, 7);
			}

			var gateMaterial = gate.defaultMaterial;

			foreach (var materialOverride in gate.materialOverrides)
			{
				if (materialOverride.objectID != objectInfo.objectID)
				{
					continue;
				}

				if (materialOverride.material != null)
				{
					gateMaterial = materialOverride.material;
				}

				break;
			}

			foreach (var spriteObject in gate.renderersAffectedByMaterialChange)
			{
				if (spriteObject != null)
				{
					spriteObject.material = GetSpriteObjectPreviewMaterial(gateMaterial);
				}
			}
		}

		private static void ApplyLockDoorVisuals(NonPaintableLockDoor lockDoor, int variation)
		{
			// Locked puzzle doors pick their orientation in OnSpawn instead of in a preview callback
			bool isHorizontal = variation == 0;
			bool isVertical = variation == 2;

			SetActive(lockDoor.doorHor, isHorizontal);
			SetActive(lockDoor.doorVerTop, isVertical);
			SetActive(lockDoor.doorVerSide, isVertical);
			SetActive(lockDoor.shadowHor, isHorizontal);
			SetActive(lockDoor.shadowVer, isVertical);

			SetSpriteVariant(lockDoor.doorHor, 1);
			SetSpriteVariant(lockDoor.doorVerTop, 2);
			SetSpriteVariant(lockDoor.doorVerSide, 3);
		}

		private static void ApplyTableItemVisuals(TableItem tableItem)
		{
			if (tableItem.dontChangeSprite)
			{
				return;
			}

			// A newly placed table is empty
			ClearSprite(tableItem.itemSR);
			ClearSprite(tableItem.itemOverlaySR);
			ClearSprite(tableItem.itemUnderlaySR);
			SetActive(tableItem.legendaryBeam, false);
		}

		private static void ApplyPedestalVisuals(Pedestal pedestal, ObjectInfo objectInfo)
		{
			if (pedestal.spriteObjectPedestal == null)
			{
				return;
			}

			foreach (var pedestalVariation in pedestal.variations)
			{
				if (pedestalVariation.objectID == objectInfo.objectID)
				{
					pedestal.spriteObjectPedestal.SetVariant(SpriteAsset.StringToHash(pedestalVariation.versionHash));
				}
			}
		}

		private static void ApplyRandomObjectEnablerVisuals(RandomObjectEnabler randomObjectEnabler)
		{
			// Always show the first option, a random one would flicker and could overlap with the others
			for (int i = 0; i < randomObjectEnabler.variations.Count; i++)
			{
				var variationObject = randomObjectEnabler.variations[i];

				if (variationObject != null && variationObject != randomObjectEnabler.gameObject)
				{
					variationObject.SetActive(i == 0);
				}
			}
		}

		private static void ApplyCattleVisuals(Cattle cattle, int direction, bool isMount)
		{
			var body = cattle.bodySpriteObject;
			var head = cattle.headSpriteObject;
			var saddle = cattle.saddleSpriteObject;
			var tail = cattle.optionalTailDetailSpriteObject;
			var behindHead = cattle.optionalBehindHeadDetailSpriteObject;

			SetActive(saddle, isMount);

			if (body == null || head == null || saddle == null)
			{
				return;
			}

			// Same depth layering as Cattle.UpdateSpriteObjectsOrientation, 0.01 units apart.
			// Without it the body, head and saddle sprites are on the same plane and swap order after a reload.
			SpriteObject[] backToFront;

			if (direction == DIRECTION_DOWN)
			{
				backToFront = new[] { tail, body, saddle, behindHead, head };
			}
			else if (direction == DIRECTION_UP)
			{
				backToFront = new[] { body, behindHead, head, saddle, tail };
			}
			else
			{
				backToFront = new[] { body, tail, behindHead, saddle, head };
			}

			for (int i = 0; i < backToFront.Length; i++)
			{
				if (backToFront[i] == null)
				{
					continue;
				}

				var spriteTransform = backToFront[i].transform;
				var position = spriteTransform.localPosition;
				position.z = (backToFront.Length - 1 - i) * 0.01f;
				spriteTransform.localPosition = position;
			}
		}

		private static void ApplyGoKartVisuals(GoKart goKart, ObjectInfo objectInfo)
		{
			foreach (var vehicleSkin in goKart.vehicleSkins)
			{
				if (vehicleSkin.vehicleID != objectInfo.objectID)
				{
					continue;
				}

				ApplySpriteSheetSkin(goKart.spriteSheetSkinFront1, vehicleSkin.textureFront, null);
				ApplySpriteSheetSkin(goKart.spriteSheetSkinFront2, vehicleSkin.textureFront, null);
				ApplySpriteSheetSkin(goKart.spriteSheetSkinBack1, vehicleSkin.textureBack, null);
				ApplySpriteSheetSkin(goKart.spriteSheetSkinBack2, vehicleSkin.textureBack, null);
				return;
			}
		}

		private static void ApplyBoatVisuals(Boat boat, ObjectInfo objectInfo)
		{
			foreach (var boatSkin in boat.boatSkins)
			{
				if (boatSkin.boatID != objectInfo.objectID)
				{
					continue;
				}

				ApplySpriteSheetSkin(boat.spriteSheetSkinFront, boatSkin.textureFront, null);
				ApplySpriteSheetSkin(boat.spriteSheetSkinBack, boatSkin.textureBack, null);
				return;
			}
		}

		private static void ApplyItemCollectorVisuals(ItemCollector itemCollector)
		{
			SetActive(itemCollector.scanEffectCenter, false);

			if (itemCollector.electricitySprite != null)
			{
				itemCollector.electricitySprite.PlayAnimation(SpriteAsset.StringToHash("inactive"), 0);
			}
		}

		private static void ApplyConveyorBeltVisuals(ConveyorBelt conveyorBelt, int variation)
		{
			if (variation < 0 || variation >= DIRECTION_ANIMATION_NAMES.Length || conveyorBelt.spriteObjects.Count == 0)
			{
				return;
			}

			conveyorBelt.spriteObjects[0].PlayAnimation(SpriteAsset.StringToHash(DIRECTION_ANIMATION_NAMES[variation]), 0);
		}

		private static void ApplyFacingVariant(EntityMonoBehaviour entity, int variation, bool useInactiveAnimation)
		{
			int facing = Mathf.Clamp(variation, DIRECTION_UP, DIRECTION_LEFT);
			int variant = 0;

			if (facing == DIRECTION_UP)
			{
				variant = SpriteAsset.StringToHash("up");
			}
			else if (facing == DIRECTION_RIGHT || facing == DIRECTION_LEFT)
			{
				variant = SpriteAsset.StringToHash("side");
			}

			if (entity.XScaler != null)
			{
				entity.XScaler.localScale = new Vector3(facing == DIRECTION_LEFT ? -1 : 1, 1, 1);
			}

			int inactiveAnimation = SpriteAsset.StringToHash("inactive");

			foreach (var spriteObject in entity.spriteObjects)
			{
				if (spriteObject == null)
				{
					continue;
				}

				if (useInactiveAnimation && spriteObject.asset.HasAnimation(inactiveAnimation))
				{
					spriteObject.PlayAnimation(inactiveAnimation, variant);
				}
				else
				{
					spriteObject.SetVariant(variant);
				}
			}
		}

		private static void ApplyRobotArmVisuals(RobotArm robotArm, int variation)
		{
			var armSprite = robotArm.armSprite;

			if (armSprite != null && variation >= 0 && variation < ROBOT_ARM_IDLE_ANIMATION_NAMES.Length)
			{
				int idleAnimation = SpriteAsset.StringToHash(ROBOT_ARM_IDLE_ANIMATION_NAMES[variation]);
				armSprite.PlayAnimation(idleAnimation, 0);
				PlaceRobotArmClaw(robotArm, idleAnimation);
			}

			if (robotArm.clawSprite != null)
			{
				robotArm.clawSprite.PlayAnimation(SpriteAsset.StringToHash("down"), 0);
			}

			SetActive(robotArm.itemSR, false);
		}

		private static void PlaceRobotArmClaw(RobotArm robotArm, int idleAnimation)
		{
			// Move the claw using the position events on the animation's first frame.
			// Don't call the actual event handlers, those can spawn effects or access the inventory.
			var armSprite = robotArm.armSprite;
			var animation = armSprite.asset.GetAnimation(idleAnimation);

			if (animation == null || robotArm.clawTransform == null)
			{
				return;
			}

			int eventMask = animation.GetEventMask(0);

			for (int eventBit = 0; eventBit < 32; eventBit++)
			{
				if ((eventMask & (1 << eventBit)) == 0)
				{
					continue;
				}

				int eventHash = armSprite.asset.GetEventHash(eventBit);

				for (int i = 0; i < robotArm.clawPos.Count; i++)
				{
					if (eventHash == SpriteAsset.StringToHash("clawPos" + i))
					{
						robotArm.clawTransform.localPosition = robotArm.clawPos[i];
					}
				}
			}
		}

		private static void ApplyDirectionalCircuitVisuals(DirectionalCircuit directionalCircuit, int variation)
		{
			if (variation < 0 || variation >= directionalCircuit.directionSprites.Count)
			{
				return;
			}

			var sprites = directionalCircuit.directionSprites[variation];

			SetSprite(directionalCircuit.sr, sprites.sprite);
			SetSprite(directionalCircuit.emissiveSR, sprites.emissiveSprite);
		}

		private static void ApplyCrossCircuitVisuals(CrossCircuit crossCircuit, int variation)
		{
			if (variation < 0 || variation >= crossCircuit.spriteVariants.Count)
			{
				return;
			}

			var sprites = crossCircuit.spriteVariants[variation];

			SetSprite(crossCircuit.sr, sprites.sprite);
			SetSprite(crossCircuit.emissiveSR1, sprites.emissiveSprite1);
			SetSprite(crossCircuit.emissiveSR2, sprites.emissiveSprite2);
		}

		private static void ApplySpriteSheetSkin(SpriteSheetSkin spriteSheetSkin, Texture2D skinTexture, Texture2D emissiveTexture)
		{
			if (spriteSheetSkin == null || spriteSheetSkin.sr == null)
			{
				return;
			}

			if (skinTexture == null)
			{
				skinTexture = spriteSheetSkin.skin;
			}

			var properties = new MaterialPropertyBlock();
			spriteSheetSkin.sr.GetPropertyBlock(properties);
			properties.SetFloat("_UseReplacementTex", skinTexture != null ? 1 : 0);

			if (skinTexture != null)
			{
				properties.SetTexture("_ReplacementTex", skinTexture);
			}

			if (emissiveTexture != null)
			{
				properties.SetTexture("_EmissiveTex", emissiveTexture);
			}

			spriteSheetSkin.sr.SetPropertyBlock(properties);
		}

		// Unassigned references are "fake null" objects in the editor, so check for null explicitly instead of using ?.
		private static void SetActive(GameObject gameObject, bool active)
		{
			if (gameObject != null)
			{
				gameObject.SetActive(active);
			}
		}

		private static void SetActive(Component component, bool active)
		{
			if (component != null)
			{
				component.gameObject.SetActive(active);
			}
		}

		private static void SetActive(List<GameObject> gameObjects, bool active)
		{
			foreach (var gameObject in gameObjects)
			{
				SetActive(gameObject, active);
			}
		}

		private static void SetSprite(SpriteRenderer spriteRenderer, Sprite sprite)
		{
			if (spriteRenderer != null)
			{
				spriteRenderer.sprite = sprite;
			}
		}

		private static void ClearSprite(SpriteRenderer spriteRenderer)
		{
			SetSprite(spriteRenderer, null);
		}

		private static void SetSpriteVariant(SpriteObject spriteObject, int variantIndex)
		{
			// Index 0 is the default, the SpriteAsset's own variant list starts at index 1
			if (spriteObject != null && spriteObject.asset != null)
			{
				spriteObject.SetVariantByIndex(variantIndex);
			}
		}
	}
}
#endif
