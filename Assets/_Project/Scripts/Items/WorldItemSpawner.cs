using UnityEngine;

/// <summary>
/// Scene / layout marker representing a placed found-item pickup location (e.g. "rpg_rocket").
/// In Edit Mode, displays a non-colliding preview mesh so designers can place, move, rotate,
/// or erase it with the Map Builder tool. At runtime, DungeonBuilder spawns a networked
/// WorldItemPickup at this transform on every expedition start and reset.
/// </summary>
public class WorldItemSpawner : MonoBehaviour
{
    [Header("Found Item Settings")]
    [SerializeField] private string itemId = "rpg_rocket";
    [SerializeField] private int count = 1;

    public string ItemId
    {
        get
        {
            return itemId;
        }
    }

    public int Count
    {
        get
        {
            return Mathf.Max(1, count);
        }
    }

    public void Configure(string targetItemId, int targetCount = 1)
    {
        itemId = string.IsNullOrEmpty(targetItemId) ? "rpg_rocket" : targetItemId;
        count = Mathf.Max(1, targetCount);
        RefreshEditorPreview();
    }

    private void Awake()
    {
        if (Application.isPlaying)
        {
            ClearPreviewVisuals();
            Collider[] cols = GetComponents<Collider>();
            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] != null)
                {
                    cols[i].enabled = false;
                }
            }
        }
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        if (!Application.isPlaying)
        {
            UnityEditor.EditorApplication.delayCall += () =>
            {
                if (this != null && !Application.isPlaying)
                {
                    RefreshEditorPreview();
                }
            };
        }
    }
#endif

    public void RefreshEditorPreview()
    {
        if (Application.isPlaying)
        {
            return;
        }

        ClearPreviewVisuals();

        // Trigger sphere collider allows Erase tool / scene click picking without blocking players
        SphereCollider pickCol = GetComponent<SphereCollider>();
        if (pickCol == null)
        {
            pickCol = gameObject.AddComponent<SphereCollider>();
        }
        pickCol.isTrigger = true;
        pickCol.radius = 0.45f;

        GameObject previewRoot = new GameObject("EditorPreviewVisual");
        previewRoot.transform.SetParent(transform, false);
        previewRoot.transform.localPosition = Vector3.zero;
        previewRoot.transform.localRotation = Quaternion.identity;

        ItemRegistry.Initialize();
        ItemData data = ItemRegistry.GetItem(itemId);
        Color accent = data != null ? data.SlotColor : new Color(1.00f, 0.60f, 0.20f);

        GameObject prefabVisual = null;
        if (data != null && data.WorldPrefab != null)
        {
            prefabVisual = data.WorldPrefab;
        }
        else if (itemId == "rpg_rocket")
        {
            prefabVisual = Resources.Load<GameObject>("Items/RpgRocketVisual");
        }
        else if (itemId == "rpg")
        {
            prefabVisual = Resources.Load<GameObject>("Items/RPGVisual");
        }

        if (prefabVisual != null)
        {
            GameObject inst = Instantiate(prefabVisual, previewRoot.transform);
            inst.transform.localPosition = Vector3.zero;
            inst.transform.localRotation = Quaternion.identity;
            StripChildCollidersImmediate(inst);
            return;
        }

        GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cube.transform.SetParent(previewRoot.transform, false);
        cube.transform.localScale = itemId == "rpg_rocket"
            ? new Vector3(0.14f, 0.14f, 0.48f)
            : new Vector3(0.28f, 0.28f, 0.28f);
        StripChildCollidersImmediate(cube);

        Renderer rend = cube.GetComponent<Renderer>();
        if (rend != null)
        {
            MaterialHelper.ApplyMaterial(rend, accent);
        }
    }

    private void ClearPreviewVisuals()
    {
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            Transform child = transform.GetChild(i);
            if (child != null && child.name == "EditorPreviewVisual")
            {
                if (Application.isPlaying)
                {
                    child.gameObject.SetActive(false);
                    Destroy(child.gameObject);
                }
                else
                {
                    DestroyImmediate(child.gameObject);
                }
            }
        }
    }

    private static void StripChildCollidersImmediate(GameObject go)
    {
        Collider[] cols = go.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < cols.Length; i++)
        {
            if (cols[i] != null)
            {
                if (Application.isPlaying)
                {
                    Destroy(cols[i]);
                }
                else
                {
                    DestroyImmediate(cols[i]);
                }
            }
        }
    }
}
