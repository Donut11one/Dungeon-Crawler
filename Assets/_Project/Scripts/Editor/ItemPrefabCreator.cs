using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

#if UNITY_EDITOR
using UnityEditor;

/// <summary>
/// Editor utility: ensures ItemPickupPrefab exists and is registered in DefaultNetworkPrefabs.
/// Runs automatically on editor load or via Tools > Dungeon Crawler > Create Item Pickup Prefab.
/// </summary>
public static class ItemPrefabCreator
{
    public const string ItemPickupPrefabPath = "Assets/_Project/Prefabs/Items/ItemPickupPrefab.prefab";
    public const string LandminePrefabPath = "Assets/_Project/Prefabs/Items/LandminePrefab.prefab";
    public const string RpgModelPath = "Assets/_Project/Art/Models/Items/RPG.fbx";
    public const string RpgTexturePath = "Assets/_Project/Art/Models/Items/launcher.001.png";
    public const string RpgMaterialPath = "Assets/_Project/Art/Materials/RPGLauncherMaterial.mat";
    public const string RpgVisualPrefabPath = "Assets/_Project/Resources/Items/RPGVisual.prefab";
    public const string RpgRocketVisualPrefabPath = "Assets/_Project/Resources/Items/RpgRocketVisual.prefab";
    public const string RpgItemAssetPath = "Assets/_Project/Resources/Items/Item_RPG.asset";

    private const string DefaultNetworkPrefabsPath = "Assets/_Project/Resources/DefaultNetworkPrefabs.asset";
    private const string LegacyNetworkPrefabsPath = "Assets/DefaultNetworkPrefabs.asset";

    [InitializeOnLoadMethod]
    private static void AutoEnsureSetup()
    {
        EditorApplication.delayCall += () =>
        {
            EnsureItemPickupPrefab();
            EnsureLandminePrefab();
            RegisterInNetworkPrefabsList();
            EnsureRpgAssets(false);
        };
    }

    [MenuItem("Tools/Dungeon Crawler/Create Item Pickup Prefab")]
    public static void CreateItemPickupPrefab()
    {
        EnsureItemPickupPrefab(true);
        RegisterInNetworkPrefabsList();
    }

    [MenuItem("Tools/Dungeon Crawler/Create Landmine Prefab")]
    public static void CreateLandminePrefab()
    {
        EnsureLandminePrefab(true);
        RegisterInNetworkPrefabsList();
    }

    [MenuItem("Tools/Dungeon Crawler/Rebuild RPG Item Assets")]
    public static void RebuildRpgItemAssets()
    {
        EnsureRpgAssets(true);
    }

    public static void EnsureItemPickupPrefab(bool forceRecreate = false)
    {
        GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(ItemPickupPrefabPath);
        if (!forceRecreate && existing != null)
        {
            bool hasRig = existing.GetComponent<Rigidbody>() != null;
            bool hasNetTransform = existing.GetComponent<NetworkTransform>() != null;
            bool hasSolidCol = existing.GetComponents<SphereCollider>().Length >= 2;
            if (hasRig && hasNetTransform && hasSolidCol)
            {
                return;
            }
        }

        string dir = "Assets/_Project/Prefabs/Items";
        if (!AssetDatabase.IsValidFolder("Assets/_Project/Prefabs"))
        {
            AssetDatabase.CreateFolder("Assets/_Project", "Prefabs");
        }
        if (!AssetDatabase.IsValidFolder(dir))
        {
            AssetDatabase.CreateFolder("Assets/_Project/Prefabs", "Items");
        }

        GameObject itemObj = existing != null
            ? PrefabUtility.LoadPrefabContents(ItemPickupPrefabPath)
            : new GameObject("ItemPickupPrefab");

        ConfigureItemPickupComponents(itemObj);

        bool saved;
        PrefabUtility.SaveAsPrefabAsset(itemObj, ItemPickupPrefabPath, out saved);
        if (existing != null)
        {
            PrefabUtility.UnloadPrefabContents(itemObj);
        }
        else
        {
            Object.DestroyImmediate(itemObj);
        }

        if (saved)
        {
            Debug.Log($"[ItemPrefabCreator] Configured synced physics on ItemPickupPrefab at {ItemPickupPrefabPath}");
            AssetDatabase.Refresh();
        }
    }

    private static void ConfigureItemPickupComponents(GameObject itemObj)
    {
        SphereCollider[] cols = itemObj.GetComponents<SphereCollider>();
        SphereCollider solidCol = cols.Length > 0 ? cols[0] : itemObj.AddComponent<SphereCollider>();
        solidCol.isTrigger = false;
        solidCol.radius = 0.22f;

        SphereCollider triggerCol = cols.Length > 1 ? cols[1] : itemObj.AddComponent<SphereCollider>();
        triggerCol.isTrigger = true;
        triggerCol.radius = 0.85f;

        Rigidbody rb = itemObj.GetComponent<Rigidbody>();
        if (rb == null)
        {
            rb = itemObj.AddComponent<Rigidbody>();
        }
        rb.mass = 1.2f;
        rb.linearDamping = 0.8f;
        rb.angularDamping = 1.2f;
        rb.useGravity = true;
        rb.isKinematic = false;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode = CollisionDetectionMode.Continuous;

        if (itemObj.GetComponent<NetworkObject>() == null)
        {
            itemObj.AddComponent<NetworkObject>();
        }

        NetworkTransform netTransform = itemObj.GetComponent<NetworkTransform>();
        if (netTransform == null)
        {
            netTransform = itemObj.AddComponent<NetworkTransform>();
        }
        netTransform.SyncPositionX = true;
        netTransform.SyncPositionY = true;
        netTransform.SyncPositionZ = true;
        netTransform.SyncRotAngleX = true;
        netTransform.SyncRotAngleY = true;
        netTransform.SyncRotAngleZ = true;
        netTransform.Interpolate = true;

        if (itemObj.GetComponent<WorldItemPickup>() == null)
        {
            itemObj.AddComponent<WorldItemPickup>();
        }
    }

    public static void EnsureLandminePrefab(bool forceRecreate = false)
    {
        GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(LandminePrefabPath);
        if (!forceRecreate && existing != null)
        {
            bool hasMine = existing.GetComponent<PlacedLandmine>() != null;
            bool hasNetObj = existing.GetComponent<NetworkObject>() != null;
            bool hasNetTransform = existing.GetComponent<NetworkTransform>() != null;
            bool hasBoxCol = existing.GetComponent<BoxCollider>() != null;
            if (hasMine && hasNetObj && hasNetTransform && hasBoxCol)
            {
                return;
            }
        }

        EnsureFolderExists("Assets/_Project/Prefabs/Items");

        GameObject mineObj = existing != null
            ? PrefabUtility.LoadPrefabContents(LandminePrefabPath)
            : new GameObject("LandminePrefab");

        BoxCollider boxCol = mineObj.GetComponent<BoxCollider>();
        if (boxCol == null)
        {
            boxCol = mineObj.AddComponent<BoxCollider>();
        }
        boxCol.isTrigger = false;
        boxCol.center = new Vector3(0f, 0.03f, 0f);
        boxCol.size = new Vector3(0.40f, 0.06f, 0.40f);

        if (mineObj.GetComponent<NetworkObject>() == null)
        {
            mineObj.AddComponent<NetworkObject>();
        }

        NetworkTransform netTransform = mineObj.GetComponent<NetworkTransform>();
        if (netTransform == null)
        {
            netTransform = mineObj.AddComponent<NetworkTransform>();
        }
        netTransform.SyncPositionX = true;
        netTransform.SyncPositionY = true;
        netTransform.SyncPositionZ = true;
        netTransform.SyncRotAngleX = true;
        netTransform.SyncRotAngleY = true;
        netTransform.SyncRotAngleZ = true;
        netTransform.Interpolate = true;

        if (mineObj.GetComponent<PlacedLandmine>() == null)
        {
            mineObj.AddComponent<PlacedLandmine>();
        }

        bool saved;
        PrefabUtility.SaveAsPrefabAsset(mineObj, LandminePrefabPath, out saved);
        if (existing != null)
        {
            PrefabUtility.UnloadPrefabContents(mineObj);
        }
        else
        {
            Object.DestroyImmediate(mineObj);
        }

        if (saved)
        {
            Debug.Log($"[ItemPrefabCreator] Configured networked LandminePrefab at {LandminePrefabPath}");
            AssetDatabase.Refresh();
        }
    }

    public static void RegisterInNetworkPrefabsList()
    {
        NetworkPrefabsList list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(DefaultNetworkPrefabsPath);
        if (list == null)
        {
            list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(LegacyNetworkPrefabsPath);
        }
        if (list == null)
        {
            return;
        }

        string[] prefabPaths = { ItemPickupPrefabPath, LandminePrefabPath };
        bool dirty = false;

        for (int i = 0; i < prefabPaths.Length; i++)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPaths[i]);
            if (prefab != null && !list.Contains(prefab))
            {
                list.Add(new NetworkPrefab { Prefab = prefab });
                dirty = true;
                Debug.Log($"[ItemPrefabCreator] Registered {prefab.name} in {DefaultNetworkPrefabsPath}");
            }
        }

        if (dirty)
        {
            EditorUtility.SetDirty(list);
            AssetDatabase.SaveAssets();
        }
    }

    public static void EnsureRpgAssets(bool forceRebuildVisuals)
    {
        GameObject fbxAsset = AssetDatabase.LoadAssetAtPath<GameObject>(RpgModelPath);
        if (fbxAsset == null)
        {
            return;
        }

        Material rpgMaterial = EnsureRpgMaterial(forceRebuildVisuals);
        GameObject rpgVisual = EnsureRpgVisualPrefab(fbxAsset, rpgMaterial, forceRebuildVisuals);
        EnsureRpgRocketVisualPrefab(fbxAsset, rpgMaterial, forceRebuildVisuals);
        EnsureRpgItemDataAsset(rpgVisual);
    }

    private static Material EnsureRpgMaterial(bool forceRebuild)
    {
        EnsureFolderExists("Assets/_Project/Art/Materials");

        Material mat = AssetDatabase.LoadAssetAtPath<Material>(RpgMaterialPath);
        Texture2D tex = AssetDatabase.LoadAssetAtPath<Texture2D>(RpgTexturePath);

        if (mat == null)
        {
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit")
                         ?? Shader.Find("Universal Render Pipeline/Simple Lit")
                         ?? Shader.Find("Standard");

            mat = new Material(urpLit);
            mat.name = "RPGLauncherMaterial";
            ConfigureRpgMaterialProperties(mat, tex);
            AssetDatabase.CreateAsset(mat, RpgMaterialPath);
            AssetDatabase.SaveAssets();
            return mat;
        }

        if (forceRebuild || (tex != null && mat.GetTexture("_BaseMap") != tex))
        {
            ConfigureRpgMaterialProperties(mat, tex);
            EditorUtility.SetDirty(mat);
            AssetDatabase.SaveAssets();
        }

        return mat;
    }

    private static void ConfigureRpgMaterialProperties(Material mat, Texture2D tex)
    {
        if (mat == null)
        {
            return;
        }

        if (mat.HasProperty("_BaseColor"))
        {
            mat.SetColor("_BaseColor", Color.white);
        }
        if (mat.HasProperty("_Color"))
        {
            mat.SetColor("_Color", Color.white);
        }
        if (mat.HasProperty("_Metallic"))
        {
            mat.SetFloat("_Metallic", 0.2f);
        }
        if (mat.HasProperty("_Smoothness"))
        {
            mat.SetFloat("_Smoothness", 0.42f);
        }
        if (mat.HasProperty("_Cull"))
        {
            mat.SetFloat("_Cull", 0f);
        }

        if (tex != null)
        {
            if (mat.HasProperty("_BaseMap"))
            {
                mat.SetTexture("_BaseMap", tex);
            }
            if (mat.HasProperty("_MainTex"))
            {
                mat.SetTexture("_MainTex", tex);
            }
        }
    }

    private static GameObject EnsureRpgVisualPrefab(GameObject fbxAsset, Material rpgMaterial, bool forceRebuild)
    {
        EnsureFolderExists("Assets/_Project/Resources/Items");

        GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(RpgVisualPrefabPath);
        if (!forceRebuild && existing != null)
        {
            return existing;
        }

        GameObject root = new GameObject("RPGVisual");
        GameObject modelInstance = Object.Instantiate(fbxAsset);
        modelInstance.name = "Model";
        modelInstance.transform.SetParent(root.transform, false);

        StripNonVisualObjects(modelInstance.transform, keepRocket: true);
        ApplyMaterialToAllRenderers(modelInstance.transform, rpgMaterial);
        NormalizeTransformToLength(modelInstance.transform, targetLength: 0.92f, centerZ: false);

        bool saved;
        GameObject savedPrefab = PrefabUtility.SaveAsPrefabAsset(root, RpgVisualPrefabPath, out saved);
        Object.DestroyImmediate(root);

        if (saved)
        {
            AssetDatabase.SaveAssets();
            Debug.Log($"[ItemPrefabCreator] Saved RPG visual prefab at {RpgVisualPrefabPath}");
        }

        return savedPrefab;
    }

    private static void EnsureRpgRocketVisualPrefab(GameObject fbxAsset, Material rpgMaterial, bool forceRebuild)
    {
        EnsureFolderExists("Assets/_Project/Resources/Items");

        if (!forceRebuild && AssetDatabase.LoadAssetAtPath<GameObject>(RpgRocketVisualPrefabPath) != null)
        {
            return;
        }

        GameObject root = new GameObject("RpgRocketVisual");
        GameObject modelInstance = Object.Instantiate(fbxAsset);
        modelInstance.name = "Model";
        modelInstance.transform.SetParent(root.transform, false);

        KeepOnlyRocketBranch(modelInstance.transform);
        ApplyMaterialToAllRenderers(modelInstance.transform, rpgMaterial);

        Renderer[] renderers = modelInstance.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            renderers[i].shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        NormalizeTransformToLength(modelInstance.transform, targetLength: 0.52f, centerZ: true);

        bool saved;
        PrefabUtility.SaveAsPrefabAsset(root, RpgRocketVisualPrefabPath, out saved);
        Object.DestroyImmediate(root);

        if (saved)
        {
            AssetDatabase.SaveAssets();
            Debug.Log($"[ItemPrefabCreator] Saved RPG rocket visual prefab at {RpgRocketVisualPrefabPath}");
        }
    }

    private static void KeepOnlyRocketBranch(Transform root)
    {
        Collider[] colliders = root.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
        {
            Object.DestroyImmediate(colliders[i]);
        }

        Transform rocket = FindChildByKeyword(root, "rocket");
        Transform[] children = root.GetComponentsInChildren<Transform>(true);
        for (int i = children.Length - 1; i >= 0; i--)
        {
            Transform t = children[i];
            if (t == null || t == root)
            {
                continue;
            }

            bool isPartOfRocket = rocket != null && (t == rocket || rocket.IsChildOf(t) || t.IsChildOf(rocket));
            if (!isPartOfRocket)
            {
                Object.DestroyImmediate(t.gameObject);
            }
        }
    }

    private static void EnsureRpgItemDataAsset(GameObject rpgVisual)
    {
        EnsureFolderExists("Assets/_Project/Resources/Items");

        ItemData asset = AssetDatabase.LoadAssetAtPath<ItemData>(RpgItemAssetPath);
        if (asset == null)
        {
            asset = ScriptableObject.CreateInstance<ItemData>();
            AssetDatabase.CreateAsset(asset, RpgItemAssetPath);

            SerializedObject so = new SerializedObject(asset);
            so.FindProperty("itemId").stringValue = "rpg";
            so.FindProperty("displayName").stringValue = "RPG Launcher";
            so.FindProperty("description").stringValue = "Heavy single-shot shoulder-fired rocket launcher (1 rocket, no reload). Blasts nearby enemies and players into chaotic ragdolls.";
            so.FindProperty("itemType").enumValueIndex = (int)ItemType.RangedWeapon;
            so.FindProperty("maxStack").intValue = 1;
            so.FindProperty("slotColor").colorValue = new Color(1.00f, 0.33f, 0.10f, 1.0f);
            so.FindProperty("damage").intValue = 115;
            so.FindProperty("attackCooldown").floatValue = 2.20f;
            so.FindProperty("attackWindup").floatValue = 0.08f;
            so.FindProperty("attackRecovery").floatValue = 0.85f;
            so.FindProperty("attackRange").floatValue = 45.0f;
            so.FindProperty("knockbackForce").floatValue = 24.0f;
            so.FindProperty("isExplosive").boolValue = true;
            so.FindProperty("explosionRadius").floatValue = 6.5f;
            so.FindProperty("explosionRagdollForce").floatValue = 24.0f;
            so.FindProperty("explosionUpwardLift").floatValue = 11.0f;
            so.FindProperty("explosionRagdollDuration").floatValue = 3.2f;
            so.FindProperty("buyPrice").intValue = 180;
            so.FindProperty("worldPrefab").objectReferenceValue = rpgVisual;
            so.FindProperty("equippedPrefab").objectReferenceValue = rpgVisual;
            so.ApplyModifiedPropertiesWithoutUndo();

            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            Debug.Log($"[ItemPrefabCreator] Created tweakable ItemData asset at {RpgItemAssetPath}");
        }
        else if (rpgVisual != null && (asset.WorldPrefab == null || asset.EquippedPrefab == null))
        {
            SerializedObject so = new SerializedObject(asset);
            if (asset.WorldPrefab == null)
            {
                so.FindProperty("worldPrefab").objectReferenceValue = rpgVisual;
            }
            if (asset.EquippedPrefab == null)
            {
                so.FindProperty("equippedPrefab").objectReferenceValue = rpgVisual;
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
        }
    }

    private static void StripNonVisualObjects(Transform root, bool keepRocket)
    {
        Collider[] colliders = root.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
        {
            Object.DestroyImmediate(colliders[i]);
        }

        // RPG.fbx includes an offset "Empty" node ~7m away that would skew bounds and hand alignment.
        Transform[] children = root.GetComponentsInChildren<Transform>(true);
        for (int i = children.Length - 1; i >= 0; i--)
        {
            Transform t = children[i];
            if (t == null || t == root)
            {
                continue;
            }

            bool isEmptyHelper = t.name.IndexOf("empty", System.StringComparison.OrdinalIgnoreCase) >= 0;
            bool isHiddenRocket = !keepRocket && t.name.IndexOf("rocket", System.StringComparison.OrdinalIgnoreCase) >= 0;
            if (isEmptyHelper || isHiddenRocket)
            {
                Object.DestroyImmediate(t.gameObject);
            }
        }
    }

    private static void ApplyMaterialToAllRenderers(Transform root, Material mat)
    {
        if (mat == null)
        {
            return;
        }

        Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            renderers[i].sharedMaterial = mat;
        }
    }

    private static void NormalizeTransformToLength(Transform target, float targetLength, bool centerZ)
    {
        MeshFilter[] filters = target.GetComponentsInChildren<MeshFilter>(true);
        Bounds localBounds = new Bounds();
        bool hasBounds = false;

        Matrix4x4 targetInverse = target.parent != null ? target.parent.worldToLocalMatrix : Matrix4x4.identity;
        for (int i = 0; i < filters.Length; i++)
        {
            MeshFilter mf = filters[i];
            if (mf.sharedMesh == null)
            {
                continue;
            }

            Bounds meshBounds = mf.sharedMesh.bounds;
            Matrix4x4 toParent = targetInverse * mf.transform.localToWorldMatrix;
            Vector3 c = meshBounds.center;
            Vector3 e = meshBounds.extents;

            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sy = -1; sy <= 1; sy += 2)
                {
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 corner = toParent.MultiplyPoint3x4(c + Vector3.Scale(e, new Vector3(sx, sy, sz)));
                        if (!hasBounds)
                        {
                            localBounds = new Bounds(corner, Vector3.zero);
                            hasBounds = true;
                        }
                        else
                        {
                            localBounds.Encapsulate(corner);
                        }
                    }
                }
            }
        }

        if (!hasBounds)
        {
            return;
        }

        float maxAxis = Mathf.Max(localBounds.size.x, localBounds.size.y, localBounds.size.z);
        if (maxAxis <= 0.0001f)
        {
            return;
        }

        float scaleFactor = targetLength / maxAxis;
        target.localScale *= scaleFactor;

        Vector3 scaledCenter = localBounds.center * scaleFactor;
        Vector3 offset = new Vector3(-scaledCenter.x, -scaledCenter.y, centerZ ? -scaledCenter.z : 0f);
        target.localPosition += offset;
    }

    private static Transform FindChildByKeyword(Transform root, string keyword)
    {
        Transform[] all = root.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i].name.IndexOf(keyword, System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return all[i];
            }
        }

        return null;
    }

    private static void EnsureFolderExists(string folderPath)
    {
        if (AssetDatabase.IsValidFolder(folderPath))
        {
            return;
        }

        string[] parts = folderPath.Split('/');
        string current = parts[0];
        for (int i = 1; i < parts.Length; i++)
        {
            string next = current + "/" + parts[i];
            if (!AssetDatabase.IsValidFolder(next))
            {
                AssetDatabase.CreateFolder(current, parts[i]);
            }
            current = next;
        }
    }
}
#endif
