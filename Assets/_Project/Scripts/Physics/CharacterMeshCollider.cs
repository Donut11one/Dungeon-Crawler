using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Generates tightly fitted multi-part convex MeshColliders clustered around a character's
/// skeleton bones (or static sub-mesh parts), accurately matching each character's 3D silhouette
/// at exact 1:1 world scale without generic CapsuleColliders.
/// Supports both pre-baked collider parts stored in prefabs and dynamic runtime baking.
/// </summary>
[ExecuteAlways]
[DisallowMultipleComponent]
public class CharacterMeshCollider : MonoBehaviour
{
    public const string ContainerName = "CharacterColliderParts";
    private const int MaxColliderParts = 24;
    private const int MaxTrianglesPerHull = 320;

    [SerializeField] private bool useFrictionlessMaterial = true;
    [SerializeField] private bool excludeUpperLimbColliders = false;
    [Tooltip("When enabled, manual collider edits/deletions or custom Capsule/Box colliders are preserved and never auto-rebuilt or overwritten.")]
    [SerializeField] private bool lockManualColliders = false;

    private readonly List<Collider> partColliders = new List<Collider>();
    private readonly List<Mesh> runtimeGeneratedMeshes = new List<Mesh>();
    private GameObject partsContainer;
    private PhysicsMaterial runtimeMaterial;
    private bool bakedRuntimeIdlePose;

    private static readonly string[] IgnoredChildKeywords =
    {
        "viewmodel",
        "thirdperson",
        "flashlight",
        "weapon",
        "pickup",
        "bulb",
        "lightsource",
        "cameraholder",
        "holdpoint",
        "charactercolliderparts"
    };

    private struct MeshSourceData
    {
        public string Label;
        public Vector3[] WorldVerts;
        public int[] Triangles;
        public Bounds RefWorldBounds;
    }

    private static readonly string[] UpperLimbSubstrings =
    {
        "shoulder",
        "clavicle",
        "collarbone",
        "forearm",
        "upperarm",
        "lowerarm",
        "elbow",
        "wrist",
        "hand",
        "finger",
        "thumb",
        "pinky",
        "palm",
        "knuckle",
        "bicep",
        "tricep",
        "deltoid",
        "leftarm",
        "rightarm"
    };

    private static readonly char[] PartNameSeparators = { '_', '.', '-', ' ', ':', '/' };

    private class BoneCluster
    {
        public string Label;
        public bool IsUpperLimb;
        public Vector3 CenterWorld;
        public int WeightCount;
        public readonly List<Vector3> VerticesWorld = new List<Vector3>();
        public readonly List<int> Triangles = new List<int>();
    }

    public class GeneratedPartData
    {
        public string PartName;
        public Mesh Mesh;
    }

    private void Awake()
    {
        if (!Application.isPlaying)
        {
            TryAdoptSerializedParts();
            return;
        }

        RemoveStrayCapsuleAndRootMeshColliders();
        EnsureColliderReady(evaluateIdleAnimator: false);
    }

    private void OnEnable()
    {
        if (!Application.isPlaying)
        {
            // Never destroy user edits or create DontSaveInEditor colliders while editing scenes or prefabs.
            TryAdoptSerializedParts();
        }
    }

    private void Start()
    {
        if (Application.isPlaying && !bakedRuntimeIdlePose)
        {
            bakedRuntimeIdlePose = true;
            if (!TryAdoptSerializedParts() && !lockManualColliders && !HasManualRootOrBodyColliders())
            {
                RebuildCollider(evaluateIdleAnimator: true);
            }
        }
    }

    private void OnDestroy()
    {
        ReleaseRuntimeGeneratedResources();
    }

    public void EnsureColliderReady(bool evaluateIdleAnimator)
    {
        if (TryAdoptSerializedParts())
        {
            return;
        }

        if (!Application.isPlaying)
        {
            return;
        }

        if (lockManualColliders || HasManualRootOrBodyColliders())
        {
            return;
        }

        if (evaluateIdleAnimator && Application.isPlaying && !bakedRuntimeIdlePose)
        {
            bakedRuntimeIdlePose = true;
            RebuildCollider(evaluateIdleAnimator: true);
            return;
        }

        if (partsContainer == null || partColliders.Count == 0)
        {
            RebuildCollider(evaluateIdleAnimator);
        }
    }

    public Collider[] GetPartColliders()
    {
        partColliders.RemoveAll(c => c == null);
        if (partColliders.Count == 0)
        {
            TryAdoptSerializedParts();
        }
        return partColliders.ToArray();
    }

    public bool TryGetCombinedWorldBounds(out Bounds combinedBounds)
    {
        if (partColliders.Count == 0)
        {
            TryAdoptSerializedParts();
        }

        combinedBounds = default;
        bool hasAny = false;

        for (int i = 0; i < partColliders.Count; i++)
        {
            Collider mc = partColliders[i];
            if (mc == null || !mc.enabled)
            {
                continue;
            }

            if (!hasAny)
            {
                combinedBounds = mc.bounds;
                hasAny = true;
            }
            else
            {
                combinedBounds.Encapsulate(mc.bounds);
            }
        }

        return hasAny;
    }

    public bool LockManualColliders
    {
        get
        {
            return lockManualColliders;
        }
    }

    public void SetLockManualColliders(bool locked)
    {
        lockManualColliders = locked;
    }

    public bool HasManualRootOrBodyColliders()
    {
        if (GetComponent<CapsuleCollider>() != null || GetComponent<BoxCollider>() != null || GetComponent<SphereCollider>() != null)
        {
            return true;
        }

        Transform body = transform.Find("Body");
        if (body != null)
        {
            Collider[] bodyCols = body.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < bodyCols.Length; i++)
            {
                Collider col = bodyCols[i];
                if (col != null && !col.isTrigger && !IsIgnoredHierarchy(col.transform, body, transform))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public bool ShouldExcludeUpperLimbParts()
    {
        return excludeUpperLimbColliders || GetComponent<PlayerController>() != null;
    }

    public void SetExcludeUpperLimbColliders(bool exclude)
    {
        excludeUpperLimbColliders = exclude;
    }

    /// <summary>
    /// Returns true if a bone or collider part name belongs to a hand, wrist, arm, or shoulder.
    /// Avoids false positives on words like "Armature" or "Armor".
    /// </summary>
    public static bool IsUpperLimbPartName(string partName)
    {
        if (string.IsNullOrEmpty(partName))
        {
            return false;
        }

        string lower = partName.ToLowerInvariant();
        for (int i = 0; i < UpperLimbSubstrings.Length; i++)
        {
            if (lower.Contains(UpperLimbSubstrings[i]))
            {
                return true;
            }
        }

        string[] tokens = lower.Split(PartNameSeparators, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length; i++)
        {
            string tok = tokens[i];
            if (tok == "arm" || tok == "larm" || tok == "rarm" ||
                (tok.StartsWith("arm", StringComparison.Ordinal) &&
                 !tok.StartsWith("armat", StringComparison.Ordinal) &&
                 !tok.StartsWith("armor", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Adopts existing persisted CharacterColliderParts (e.g. baked directly into the prefab asset).
    /// Returns true if valid serialized MeshColliders already exist.
    /// </summary>
    public bool TryAdoptSerializedParts()
    {
        Transform existing = transform.Find(ContainerName);
        if (existing != null)
        {
            Collider[] existingCols = existing.GetComponentsInChildren<Collider>(true);
            if (existingCols != null && existingCols.Length > 0)
            {
                bool excludeUpper = ShouldExcludeUpperLimbParts() && !lockManualColliders;
                EnsurePhysicsMaterial();
                partsContainer = existing.gameObject;
                partColliders.Clear();

                for (int i = 0; i < existingCols.Length; i++)
                {
                    Collider col = existingCols[i];
                    if (col == null)
                    {
                        continue;
                    }

                    MeshCollider mc = col as MeshCollider;
                    if (mc != null && mc.sharedMesh == null)
                    {
                        continue;
                    }

                    if (excludeUpper && IsUpperLimbPartName(col.gameObject.name))
                    {
                        col.enabled = false;
                        if (Application.isPlaying)
                        {
                            Destroy(col.gameObject);
                        }
                        continue;
                    }

                    if (mc != null)
                    {
                        mc.convex = true;
                    }

                    if (runtimeMaterial != null && col.sharedMaterial == null)
                    {
                        col.sharedMaterial = runtimeMaterial;
                    }
                    partColliders.Add(col);
                }

                if (partColliders.Count > 0)
                {
                    return true;
                }
            }
        }

        if (lockManualColliders || HasManualRootOrBodyColliders())
        {
            partColliders.Clear();
            Collider[] rootCols = GetComponents<Collider>();
            for (int i = 0; i < rootCols.Length; i++)
            {
                if (rootCols[i] != null && !rootCols[i].isTrigger)
                {
                    partColliders.Add(rootCols[i]);
                }
            }

            Transform body = transform.Find("Body");
            if (body != null)
            {
                Collider[] bodyCols = body.GetComponentsInChildren<Collider>(true);
                for (int i = 0; i < bodyCols.Length; i++)
                {
                    Collider col = bodyCols[i];
                    if (col != null && !col.isTrigger && !IsIgnoredHierarchy(col.transform, body, transform) && !partColliders.Contains(col))
                    {
                        partColliders.Add(col);
                    }
                }
            }

            return partColliders.Count > 0 || lockManualColliders;
        }

        return false;
    }

    /// <summary>
    /// Dynamically generates runtime (DontSave) multi-part convex MeshColliders around the character.
    /// Does nothing if Body has no visual Renderers (e.g. base EnemyPrefab with no model).
    /// </summary>
    [ContextMenu("Rebuild Character Collider")]
    public void RebuildCollider(bool evaluateIdleAnimator = false)
    {
        RemoveStrayCapsuleAndRootMeshColliders();
        ReleaseRuntimeGeneratedResources();
        EnsurePhysicsMaterial();

        Transform bodyRoot = transform.Find("Body") ?? transform;

        if (!HasAnyBodyRenderer(bodyRoot))
        {
            // Model-less base prefabs (like EnemyPrefab) must remain empty with no dummy collider cube
            return;
        }

        if (evaluateIdleAnimator && Application.isPlaying)
        {
            TrySampleRuntimeIdleAnimator(bodyRoot);
        }

        List<GeneratedPartData> parts = GenerateFittedPartMeshes(
            transform,
            bodyRoot,
            HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild,
            ShouldExcludeUpperLimbParts()
        );
        if (parts.Count == 0)
        {
            return;
        }

        CreateRuntimePartsContainer();
        for (int i = 0; i < parts.Count; i++)
        {
            CreatePartColliderObject(partsContainer.transform, parts[i].PartName, parts[i].Mesh, HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild);
            runtimeGeneratedMeshes.Add(parts[i].Mesh);
        }
    }

    /// <summary>
    /// Generates local-space convex Mesh hulls from sampleRoot/bodyRoot aligned into targetRoot's space.
    /// Used both at runtime and by Editor tools to save persistent prefab collider meshes.
    /// </summary>
    public static List<GeneratedPartData> GenerateFittedPartMeshes(
        Transform targetRoot,
        Transform bodyRoot,
        HideFlags meshHideFlags,
        bool excludeUpperLimbs = false
    )
    {
        List<GeneratedPartData> results = new List<GeneratedPartData>();
        if (targetRoot == null || bodyRoot == null || !HasAnyBodyRenderer(bodyRoot))
        {
            return results;
        }

        List<MeshSourceData> sources = new List<MeshSourceData>();
        List<Transform> rawBones = new List<Transform>();
        Bounds overallWorldBounds = default;
        bool hasOverallBounds = false;

        CollectSkinnedSources(targetRoot, bodyRoot, sources, rawBones, ref overallWorldBounds, ref hasOverallBounds);
        CollectStaticSources(targetRoot, bodyRoot, sources, ref overallWorldBounds, ref hasOverallBounds);

        if (sources.Count == 0 || !hasOverallBounds)
        {
            Mesh fallbackMesh = BuildBoundsFallbackMesh(targetRoot, bodyRoot, meshHideFlags);
            if (fallbackMesh != null)
            {
                GeneratedPartData fbPart = new GeneratedPartData();
                fbPart.PartName = "Hull_Fallback";
                fbPart.Mesh = fallbackMesh;
                results.Add(fbPart);
            }
            return results;
        }

        float charHeight = Mathf.Max(0.4f, overallWorldBounds.size.y);

        if (rawBones.Count >= 2)
        {
            List<BoneCluster> clusters = BuildBoneClusters(rawBones, overallWorldBounds, charHeight, excludeUpperLimbs);
            if (clusters.Count >= 2)
            {
                AssignTrianglesToClusters(sources, clusters);
                BuildConvexPartMeshes(targetRoot, clusters, meshHideFlags, excludeUpperLimbs, results);
            }
        }

        if (results.Count == 0)
        {
            GenerateStaticMultiPartMeshes(targetRoot, sources, charHeight, meshHideFlags, excludeUpperLimbs, results);
        }

        if (results.Count == 0)
        {
            Mesh fallbackMesh = BuildBoundsFallbackMesh(targetRoot, bodyRoot, meshHideFlags);
            if (fallbackMesh != null)
            {
                GeneratedPartData fbPart = new GeneratedPartData();
                fbPart.PartName = "Hull_Fallback";
                fbPart.Mesh = fallbackMesh;
                results.Add(fbPart);
            }
        }

        return results;
    }

    public static bool HasAnyBodyRenderer(Transform bodyRoot)
    {
        if (bodyRoot == null)
        {
            return false;
        }

        Renderer[] rends = bodyRoot.GetComponentsInChildren<Renderer>(false);
        for (int i = 0; i < rends.Length; i++)
        {
            Renderer r = rends[i];
            if (r != null && r.enabled && (r is SkinnedMeshRenderer || r is MeshRenderer) && !IsIgnoredHierarchy(r.transform, bodyRoot, bodyRoot.parent ?? bodyRoot))
            {
                return true;
            }
        }

        return false;
    }

    private static void TrySampleRuntimeIdleAnimator(Transform bodyRoot)
    {
        Animator anim = bodyRoot.GetComponentInChildren<Animator>(true);
        if (anim == null || !anim.enabled || anim.runtimeAnimatorController == null)
        {
            return;
        }

        // Only evaluate animator if at least one clip binds to transforms actually present on this rig
        AnimationClip[] clips = anim.runtimeAnimatorController.animationClips;
        if (clips == null || clips.Length == 0)
        {
            return;
        }

        if (!anim.isInitialized)
        {
            anim.Rebind();
        }
        anim.Update(0.05f);
    }

    private static void CollectSkinnedSources(
        Transform rootBoundary,
        Transform bodyRoot,
        List<MeshSourceData> sources,
        List<Transform> rawBones,
        ref Bounds overallBounds,
        ref bool hasOverallBounds)
    {
        SkinnedMeshRenderer[] skinnedRenderers = bodyRoot.GetComponentsInChildren<SkinnedMeshRenderer>(false);
        for (int i = 0; i < skinnedRenderers.Length; i++)
        {
            SkinnedMeshRenderer smr = skinnedRenderers[i];
            if (smr == null || !smr.enabled || smr.sharedMesh == null || IsIgnoredHierarchy(smr.transform, bodyRoot, rootBoundary))
            {
                continue;
            }

            if (smr.bones != null)
            {
                for (int b = 0; b < smr.bones.Length; b++)
                {
                    Transform bone = smr.bones[b];
                    if (bone != null && !IsIgnoredHierarchy(bone, bodyRoot, rootBoundary) && !rawBones.Contains(bone))
                    {
                        rawBones.Add(bone);
                    }
                }
            }

            Mesh baked = new Mesh();
            smr.BakeMesh(baked, true);

            if (baked.vertexCount >= 3 && baked.triangles.Length >= 3)
            {
                Matrix4x4 noScaleToWorld = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
                Vector3[] worldVerts = TransformSkinnedVerticesVerified(baked.vertices, noScaleToWorld, smr.bounds, out Bounds exactBounds);
                int[] tris = baked.triangles;

                MeshSourceData data = new MeshSourceData();
                data.Label = SanitizeName(smr.gameObject.name);
                data.WorldVerts = worldVerts;
                data.Triangles = tris;
                data.RefWorldBounds = exactBounds;
                sources.Add(data);

                EncapsulateVerts(worldVerts, ref overallBounds, ref hasOverallBounds);
            }

            DestroyTempObject(baked);
        }
    }

    private static void CollectStaticSources(
        Transform rootBoundary,
        Transform bodyRoot,
        List<MeshSourceData> sources,
        ref Bounds overallBounds,
        ref bool hasOverallBounds)
    {
        MeshFilter[] meshFilters = bodyRoot.GetComponentsInChildren<MeshFilter>(false);
        for (int i = 0; i < meshFilters.Length; i++)
        {
            MeshFilter mf = meshFilters[i];
            if (mf == null || mf.sharedMesh == null || IsIgnoredHierarchy(mf.transform, bodyRoot, rootBoundary))
            {
                continue;
            }

            MeshRenderer mr = mf.GetComponent<MeshRenderer>();
            if (mr == null || !mr.enabled)
            {
                continue;
            }

            Mesh src = mf.sharedMesh;
            if (!src.isReadable || src.vertexCount < 3 || src.triangles.Length < 3)
            {
                continue;
            }

            // Static MeshFilter transforms Mesh.vertices directly into exact world coordinates via localToWorldMatrix.
            // Never stretch by MeshRenderer.bounds (whose axis-aligned extents can be far wider on rotated diagonal meshes).
            Vector3[] worldVerts = TransformVerticesDirect(src.vertices, mf.transform.localToWorldMatrix, out Bounds exactBounds);

            MeshSourceData data = new MeshSourceData();
            data.Label = SanitizeName(mf.gameObject.name);
            data.WorldVerts = worldVerts;
            data.Triangles = src.triangles;
            data.RefWorldBounds = exactBounds;
            sources.Add(data);

            EncapsulateVerts(worldVerts, ref overallBounds, ref hasOverallBounds);
        }
    }

    private static Vector3[] TransformVerticesDirect(Vector3[] localVerts, Matrix4x4 matrixToWorld, out Bounds outBounds)
    {
        Vector3[] worldVerts = new Vector3[localVerts.Length];
        outBounds = default;

        for (int i = 0; i < localVerts.Length; i++)
        {
            Vector3 w = matrixToWorld.MultiplyPoint3x4(localVerts[i]);
            worldVerts[i] = w;

            if (i == 0)
            {
                outBounds = new Bounds(w, Vector3.zero);
            }
            else
            {
                outBounds.Encapsulate(w);
            }
        }

        return worldVerts;
    }

    private static Vector3[] TransformSkinnedVerticesVerified(Vector3[] localVerts, Matrix4x4 matrixToWorld, Bounds rendererWorldBounds, out Bounds outBounds)
    {
        Vector3[] worldVerts = TransformVerticesDirect(localVerts, matrixToWorld, out outBounds);

        // Guard strictly against extreme uniform Blender FBX rig/unit mismatches (e.g. 100x or 0.01x).
        // Use uniform scaling so rotated thin limbs never get distorted along individual world axes.
        float rawMag = outBounds.size.magnitude;
        float refMag = rendererWorldBounds.size.magnitude;

        if (refMag > 0.01f && rawMag > 0.0001f && (rawMag > refMag * 2.5f || rawMag < refMag * 0.4f))
        {
            float uniformScale = refMag / rawMag;
            Bounds fixedBounds = default;

            for (int i = 0; i < worldVerts.Length; i++)
            {
                Vector3 offset = worldVerts[i] - outBounds.center;
                Vector3 v = rendererWorldBounds.center + offset * uniformScale;
                worldVerts[i] = v;

                if (i == 0)
                {
                    fixedBounds = new Bounds(v, Vector3.zero);
                }
                else
                {
                    fixedBounds.Encapsulate(v);
                }
            }

            outBounds = fixedBounds;
        }

        return worldVerts;
    }

    private static void EncapsulateVerts(Vector3[] verts, ref Bounds bounds, ref bool initialized)
    {
        for (int i = 0; i < verts.Length; i++)
        {
            if (!initialized)
            {
                bounds = new Bounds(verts[i], Vector3.zero);
                initialized = true;
            }
            else
            {
                bounds.Encapsulate(verts[i]);
            }
        }
    }

    private struct QuantizedVertexKey : IEquatable<QuantizedVertexKey>
    {
        public int X;
        public int Y;
        public int Z;

        public QuantizedVertexKey(Vector3 v)
        {
            X = Mathf.RoundToInt(v.x * 500f);
            Y = Mathf.RoundToInt(v.y * 500f);
            Z = Mathf.RoundToInt(v.z * 500f);
        }

        public bool Equals(QuantizedVertexKey other)
        {
            return X == other.X && Y == other.Y && Z == other.Z;
        }

        public override bool Equals(object obj)
        {
            if (obj is QuantizedVertexKey other)
            {
                return Equals(other);
            }
            return false;
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = X;
                hash = (hash * 397) ^ Y;
                hash = (hash * 397) ^ Z;
                return hash;
            }
        }
    }

    private class MeshIsland
    {
        public string Label;
        public Bounds BoundsWorld;
        public readonly List<Vector3> VerticesWorld = new List<Vector3>();
        public readonly List<int> Triangles = new List<int>();

        public void AddTriangle(Vector3 v0, Vector3 v1, Vector3 v2)
        {
            int idx = VerticesWorld.Count;
            VerticesWorld.Add(v0);
            VerticesWorld.Add(v1);
            VerticesWorld.Add(v2);
            Triangles.Add(idx);
            Triangles.Add(idx + 1);
            Triangles.Add(idx + 2);

            if (idx == 0)
            {
                BoundsWorld = new Bounds(v0, Vector3.zero);
            }
            else
            {
                BoundsWorld.Encapsulate(v0);
            }
            BoundsWorld.Encapsulate(v1);
            BoundsWorld.Encapsulate(v2);
        }

        public float MaxExtent()
        {
            Vector3 s = BoundsWorld.size;
            return Mathf.Max(s.x, Mathf.Max(s.y, s.z));
        }

        public int LongestAxis()
        {
            Vector3 s = BoundsWorld.size;
            if (s.x >= s.y && s.x >= s.z)
            {
                return 0;
            }
            if (s.y >= s.z)
            {
                return 1;
            }
            return 2;
        }
    }

    private static void GenerateStaticMultiPartMeshes(
        Transform targetRoot,
        List<MeshSourceData> sources,
        float charHeight,
        HideFlags meshHideFlags,
        bool excludeUpperLimbs,
        List<GeneratedPartData> results)
    {
        List<MeshIsland> islands = new List<MeshIsland>();
        for (int s = 0; s < sources.Count; s++)
        {
            ExtractSourceIslands(sources[s], islands);
        }

        if (islands.Count == 0)
        {
            return;
        }

        float maxSegmentExtent = Mathf.Clamp(charHeight * 0.22f, 0.40f, 0.62f);
        SubdivideElongatedIslands(islands, maxSegmentExtent, MaxColliderParts * 2);

        if (islands.Count > MaxColliderParts)
        {
            MergeExcessIslandsByMinVolume(islands, MaxColliderParts);
        }

        for (int i = 0; i < islands.Count; i++)
        {
            MeshIsland island = islands[i];
            if (excludeUpperLimbs && IsUpperLimbPartName(island.Label))
            {
                continue;
            }

            GeneratedPartData part = BuildMeshFromWorldTriangles(
                targetRoot,
                $"{targetRoot.name}_Hull_{results.Count}_{island.Label}",
                $"Hull_{results.Count}_{island.Label}",
                island.VerticesWorld,
                island.Triangles,
                meshHideFlags
            );

            if (part != null)
            {
                results.Add(part);
            }
        }
    }

    private static void ExtractSourceIslands(MeshSourceData src, List<MeshIsland> output)
    {
        int triCount = src.Triangles.Length / 3;
        if (triCount == 0)
        {
            return;
        }

        int[] parent = new int[triCount];
        for (int t = 0; t < triCount; t++)
        {
            parent[t] = t;
        }

        Dictionary<QuantizedVertexKey, int> firstTriAtPos = new Dictionary<QuantizedVertexKey, int>(triCount * 2);
        for (int t = 0; t < triCount; t++)
        {
            for (int k = 0; k < 3; k++)
            {
                Vector3 v = src.WorldVerts[src.Triangles[t * 3 + k]];
                QuantizedVertexKey key = new QuantizedVertexKey(v);
                if (firstTriAtPos.TryGetValue(key, out int existingTri))
                {
                    UnionIslands(parent, t, existingTri);
                }
                else
                {
                    firstTriAtPos[key] = t;
                }
            }
        }

        Dictionary<int, MeshIsland> byRoot = new Dictionary<int, MeshIsland>();
        for (int t = 0; t < triCount; t++)
        {
            int root = FindIslandRoot(parent, t);
            if (!byRoot.TryGetValue(root, out MeshIsland island))
            {
                island = new MeshIsland();
                island.Label = src.Label;
                byRoot[root] = island;
                output.Add(island);
            }

            Vector3 v0 = src.WorldVerts[src.Triangles[t * 3]];
            Vector3 v1 = src.WorldVerts[src.Triangles[t * 3 + 1]];
            Vector3 v2 = src.WorldVerts[src.Triangles[t * 3 + 2]];
            island.AddTriangle(v0, v1, v2);
        }
    }

    private static int FindIslandRoot(int[] parent, int x)
    {
        while (parent[x] != x)
        {
            parent[x] = parent[parent[x]];
            x = parent[x];
        }
        return x;
    }

    private static void UnionIslands(int[] parent, int a, int b)
    {
        int ra = FindIslandRoot(parent, a);
        int rb = FindIslandRoot(parent, b);
        if (ra != rb)
        {
            parent[rb] = ra;
        }
    }

    private static void SubdivideElongatedIslands(List<MeshIsland> islands, float maxExtent, int maxTotalTarget)
    {
        HashSet<MeshIsland> unsplitable = new HashSet<MeshIsland>();

        // Repeatedly split the largest elongated piece along its longest axis while keeping within budget.
        while (islands.Count < maxTotalTarget)
        {
            int bestIdx = -1;
            float bestExtent = maxExtent;

            for (int i = 0; i < islands.Count; i++)
            {
                MeshIsland isl = islands[i];
                if (unsplitable.Contains(isl) || isl.Triangles.Count / 3 < 6)
                {
                    continue;
                }

                float ext = isl.MaxExtent();
                if (ext > bestExtent)
                {
                    bestExtent = ext;
                    bestIdx = i;
                }
            }

            if (bestIdx < 0)
            {
                break;
            }

            MeshIsland target = islands[bestIdx];
            int axis = target.LongestAxis();
            if (!SplitIslandAlongAxis(target, axis, out MeshIsland lowHalf, out MeshIsland highHalf))
            {
                unsplitable.Add(target);
                continue;
            }

            islands[bestIdx] = lowHalf;
            islands.Add(highHalf);
        }
    }

    private static bool SplitIslandAlongAxis(MeshIsland island, int axis, out MeshIsland lowHalf, out MeshIsland highHalf)
    {
        lowHalf = new MeshIsland();
        lowHalf.Label = island.Label;
        highHalf = new MeshIsland();
        highHalf.Label = island.Label;

        int triCount = island.Triangles.Count / 3;
        if (triCount < 4)
        {
            return false;
        }

        float splitPos = island.BoundsWorld.center[axis];

        for (int t = 0; t < triCount; t++)
        {
            Vector3 v0 = island.VerticesWorld[island.Triangles[t * 3]];
            Vector3 v1 = island.VerticesWorld[island.Triangles[t * 3 + 1]];
            Vector3 v2 = island.VerticesWorld[island.Triangles[t * 3 + 2]];
            float centroidAxis = (v0[axis] + v1[axis] + v2[axis]) * (1f / 3f);

            if (centroidAxis <= splitPos)
            {
                lowHalf.AddTriangle(v0, v1, v2);
            }
            else
            {
                highHalf.AddTriangle(v0, v1, v2);
            }
        }

        // Fallback if bounds center put all triangles on one side (e.g. heavily skewed geometry)
        if (lowHalf.Triangles.Count / 3 < 2 || highHalf.Triangles.Count / 3 < 2)
        {
            List<int> order = new List<int>(triCount);
            float[] centroids = new float[triCount];
            for (int t = 0; t < triCount; t++)
            {
                Vector3 v0 = island.VerticesWorld[island.Triangles[t * 3]];
                Vector3 v1 = island.VerticesWorld[island.Triangles[t * 3 + 1]];
                Vector3 v2 = island.VerticesWorld[island.Triangles[t * 3 + 2]];
                centroids[t] = (v0[axis] + v1[axis] + v2[axis]) * (1f / 3f);
                order.Add(t);
            }
            order.Sort((a, b) => centroids[a].CompareTo(centroids[b]));

            lowHalf = new MeshIsland();
            lowHalf.Label = island.Label;
            highHalf = new MeshIsland();
            highHalf.Label = island.Label;

            int mid = triCount / 2;
            for (int i = 0; i < triCount; i++)
            {
                int t = order[i];
                Vector3 v0 = island.VerticesWorld[island.Triangles[t * 3]];
                Vector3 v1 = island.VerticesWorld[island.Triangles[t * 3 + 1]];
                Vector3 v2 = island.VerticesWorld[island.Triangles[t * 3 + 2]];
                if (i < mid)
                {
                    lowHalf.AddTriangle(v0, v1, v2);
                }
                else
                {
                    highHalf.AddTriangle(v0, v1, v2);
                }
            }
        }

        return lowHalf.Triangles.Count / 3 >= 2 && highHalf.Triangles.Count / 3 >= 2;
    }

    private static void MergeExcessIslandsByMinVolume(List<MeshIsland> islands, int maxParts)
    {
        while (islands.Count > maxParts)
        {
            int bestA = -1;
            int bestB = -1;
            float bestScore = float.MaxValue;

            for (int i = 0; i < islands.Count; i++)
            {
                Bounds ba = islands[i].BoundsWorld;
                float volA = ComputeBoundsVolume(ba);

                for (int j = i + 1; j < islands.Count; j++)
                {
                    Bounds bb = islands[j].BoundsWorld;
                    float volB = ComputeBoundsVolume(bb);

                    Bounds combined = ba;
                    combined.Encapsulate(bb);
                    float growth = Mathf.Max(0f, ComputeBoundsVolume(combined) - volA - volB);
                    float dist = Vector3.Distance(ba.center, bb.center);
                    float score = growth + dist * 0.05f;
                    if (islands[i].Label == islands[j].Label)
                    {
                        score *= 0.65f;
                    }

                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestA = i;
                        bestB = j;
                    }
                }
            }

            if (bestA < 0 || bestB < 0)
            {
                break;
            }

            MeshIsland target = islands[bestA];
            MeshIsland donor = islands[bestB];
            int donorTris = donor.Triangles.Count / 3;
            for (int t = 0; t < donorTris; t++)
            {
                target.AddTriangle(
                    donor.VerticesWorld[donor.Triangles[t * 3]],
                    donor.VerticesWorld[donor.Triangles[t * 3 + 1]],
                    donor.VerticesWorld[donor.Triangles[t * 3 + 2]]
                );
            }

            islands.RemoveAt(bestB);
        }
    }

    private static float ComputeBoundsVolume(Bounds b)
    {
        Vector3 s = b.size;
        return Mathf.Max(0.01f, s.x) * Mathf.Max(0.01f, s.y) * Mathf.Max(0.01f, s.z);
    }

    private static List<BoneCluster> BuildBoneClusters(List<Transform> rawBones, Bounds overallBounds, float charHeight, bool separateUpperLimbs)
    {
        List<BoneCluster> clusters = new List<BoneCluster>();
        float mergeRadius = Mathf.Clamp(charHeight * 0.12f, 0.12f, 0.28f);

        for (int i = 0; i < rawBones.Count; i++)
        {
            Transform bone = rawBones[i];
            Vector3 pos = bone.position;

            if (!overallBounds.Contains(pos) && Vector3.Distance(overallBounds.ClosestPoint(pos), pos) > charHeight * 0.5f)
            {
                continue;
            }

            bool isUpper = IsUpperLimbPartName(bone.name);

            BoneCluster nearest = null;
            float bestDist = mergeRadius;
            for (int c = 0; c < clusters.Count; c++)
            {
                if (separateUpperLimbs && clusters[c].IsUpperLimb != isUpper)
                {
                    continue;
                }

                float d = Vector3.Distance(clusters[c].CenterWorld, pos);
                if (d < bestDist)
                {
                    bestDist = d;
                    nearest = clusters[c];
                }
            }

            if (nearest != null)
            {
                int w = nearest.WeightCount;
                nearest.CenterWorld = (nearest.CenterWorld * w + pos) / (w + 1);
                nearest.WeightCount = w + 1;
            }
            else
            {
                BoneCluster bc = new BoneCluster();
                bc.Label = SanitizeName(bone.name);
                bc.IsUpperLimb = isUpper;
                bc.CenterWorld = pos;
                bc.WeightCount = 1;
                clusters.Add(bc);
            }
        }

        while (clusters.Count > MaxColliderParts)
        {
            int bestA = -1;
            int bestB = -1;
            float bestDistSq = float.MaxValue;

            for (int i = 0; i < clusters.Count; i++)
            {
                for (int j = i + 1; j < clusters.Count; j++)
                {
                    if (separateUpperLimbs && clusters[i].IsUpperLimb != clusters[j].IsUpperLimb)
                    {
                        continue;
                    }

                    float dSq = (clusters[i].CenterWorld - clusters[j].CenterWorld).sqrMagnitude;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestA = i;
                        bestB = j;
                    }
                }
            }

            if (bestA < 0 || bestB < 0)
            {
                // Fallback if every remaining pair crosses groups
                for (int i = 0; i < clusters.Count; i++)
                {
                    for (int j = i + 1; j < clusters.Count; j++)
                    {
                        float dSq = (clusters[i].CenterWorld - clusters[j].CenterWorld).sqrMagnitude;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            bestA = i;
                            bestB = j;
                        }
                    }
                }
            }

            if (bestA < 0 || bestB < 0)
            {
                break;
            }

            BoneCluster a = clusters[bestA];
            BoneCluster b = clusters[bestB];
            int totalW = a.WeightCount + b.WeightCount;
            a.CenterWorld = (a.CenterWorld * a.WeightCount + b.CenterWorld * b.WeightCount) / totalW;
            a.WeightCount = totalW;
            clusters.RemoveAt(bestB);
        }

        return clusters;
    }

    private static void AssignTrianglesToClusters(List<MeshSourceData> sources, List<BoneCluster> clusters)
    {
        for (int s = 0; s < sources.Count; s++)
        {
            MeshSourceData src = sources[s];
            int triCount = src.Triangles.Length / 3;
            int stride = triCount > MaxColliderParts * MaxTrianglesPerHull
                ? Mathf.Max(1, triCount / (MaxColliderParts * MaxTrianglesPerHull))
                : 1;

            for (int t = 0; t < triCount; t += stride)
            {
                int i0 = src.Triangles[t * 3];
                int i1 = src.Triangles[t * 3 + 1];
                int i2 = src.Triangles[t * 3 + 2];

                Vector3 v0 = src.WorldVerts[i0];
                Vector3 v1 = src.WorldVerts[i1];
                Vector3 v2 = src.WorldVerts[i2];
                Vector3 centroid = (v0 + v1 + v2) * (1f / 3f);

                int bestIdx = 0;
                float bestDistSq = float.MaxValue;
                for (int c = 0; c < clusters.Count; c++)
                {
                    float dSq = (clusters[c].CenterWorld - centroid).sqrMagnitude;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestIdx = c;
                    }
                }

                BoneCluster target = clusters[bestIdx];
                int baseV = target.VerticesWorld.Count;
                target.VerticesWorld.Add(v0);
                target.VerticesWorld.Add(v1);
                target.VerticesWorld.Add(v2);
                target.Triangles.Add(baseV);
                target.Triangles.Add(baseV + 1);
                target.Triangles.Add(baseV + 2);
            }
        }
    }

    private static void BuildConvexPartMeshes(Transform targetRoot, List<BoneCluster> clusters, HideFlags meshHideFlags, bool excludeUpperLimbs, List<GeneratedPartData> results)
    {
        for (int c = 0; c < clusters.Count; c++)
        {
            BoneCluster cluster = clusters[c];
            if (excludeUpperLimbs && (cluster.IsUpperLimb || IsUpperLimbPartName(cluster.Label)))
            {
                continue;
            }

            GeneratedPartData part = BuildMeshFromWorldTriangles(
                targetRoot,
                $"{targetRoot.name}_Hull_{c}_{cluster.Label}",
                $"Hull_{c}_{cluster.Label}",
                cluster.VerticesWorld,
                cluster.Triangles,
                meshHideFlags
            );

            if (part != null)
            {
                results.Add(part);
            }
        }
    }

    private static GeneratedPartData BuildMeshFromWorldTriangles(
        Transform targetRoot,
        string meshName,
        string partName,
        List<Vector3> worldVerts,
        List<int> triangles,
        HideFlags meshHideFlags)
    {
        int triCount = triangles.Count / 3;
        if (triCount < 2 || worldVerts.Count < 4)
        {
            return null;
        }

        List<Vector3> localVerts = new List<Vector3>(worldVerts.Count);
        List<int> partTris = new List<int>();

        int stride = triCount > MaxTrianglesPerHull ? Mathf.Max(1, triCount / MaxTrianglesPerHull) : 1;
        Bounds localBounds = default;

        for (int t = 0; t < triCount; t += stride)
        {
            int i0 = triangles[t * 3];
            int i1 = triangles[t * 3 + 1];
            int i2 = triangles[t * 3 + 2];

            Vector3 l0 = targetRoot.InverseTransformPoint(worldVerts[i0]);
            Vector3 l1 = targetRoot.InverseTransformPoint(worldVerts[i1]);
            Vector3 l2 = targetRoot.InverseTransformPoint(worldVerts[i2]);

            int idx = localVerts.Count;
            localVerts.Add(l0);
            localVerts.Add(l1);
            localVerts.Add(l2);
            partTris.Add(idx);
            partTris.Add(idx + 1);
            partTris.Add(idx + 2);

            if (idx == 0)
            {
                localBounds = new Bounds(l0, Vector3.zero);
            }
            else
            {
                localBounds.Encapsulate(l0);
            }
            localBounds.Encapsulate(l1);
            localBounds.Encapsulate(l2);
        }

        if (localVerts.Count < 4)
        {
            return null;
        }

        EnsureNonPlanarThickness(localVerts, localBounds, 0.04f);

        Mesh partMesh = new Mesh();
        partMesh.name = meshName;
        partMesh.hideFlags = meshHideFlags;
        partMesh.SetVertices(localVerts);
        partMesh.SetTriangles(partTris, 0);
        partMesh.RecalculateBounds();

        if (!IsValidConvexSource(partMesh))
        {
            DestroyTempObject(partMesh);
            return null;
        }

        GeneratedPartData result = new GeneratedPartData();
        result.PartName = partName;
        result.Mesh = partMesh;
        return result;
    }

    private void CreateRuntimePartsContainer()
    {
        Transform existing = transform.Find(ContainerName);
        if (existing != null)
        {
            DestroyTempObject(existing.gameObject);
        }

        partsContainer = new GameObject(ContainerName)
        {
            layer = gameObject.layer,
            hideFlags = HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild
        };
        partsContainer.transform.SetParent(transform, false);
        partsContainer.transform.localPosition = Vector3.zero;
        partsContainer.transform.localRotation = Quaternion.identity;
        partsContainer.transform.localScale = Vector3.one;
    }

    private void CreatePartColliderObject(Transform parent, string partName, Mesh partMesh, HideFlags objectHideFlags)
    {
        GameObject partGo = new GameObject(partName)
        {
            layer = gameObject.layer,
            hideFlags = objectHideFlags
        };
        partGo.transform.SetParent(parent, false);
        partGo.transform.localPosition = Vector3.zero;
        partGo.transform.localRotation = Quaternion.identity;
        partGo.transform.localScale = Vector3.one;

        MeshCollider mc = partGo.AddComponent<MeshCollider>();
        mc.convex = true;
        mc.cookingOptions =
            MeshColliderCookingOptions.EnableMeshCleaning |
            MeshColliderCookingOptions.WeldColocatedVertices |
            MeshColliderCookingOptions.UseFastMidphase;
        if (runtimeMaterial != null)
        {
            mc.sharedMaterial = runtimeMaterial;
        }
        mc.sharedMesh = partMesh;

        partColliders.Add(mc);
    }

    private static Mesh BuildBoundsFallbackMesh(Transform targetRoot, Transform bodyRoot, HideFlags meshHideFlags)
    {
        Bounds localBounds = new Bounds(new Vector3(0f, 0.9f, 0f), new Vector3(0.65f, 1.8f, 0.65f));
        Renderer[] renderers = bodyRoot.GetComponentsInChildren<Renderer>(false);
        bool hasBounds = false;

        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer r = renderers[i];
            if (r == null || !r.enabled || IsIgnoredHierarchy(r.transform, bodyRoot, targetRoot))
            {
                continue;
            }

            Bounds rb = r.bounds;
            if (rb.size.sqrMagnitude <= 0.0001f)
            {
                continue;
            }

            Vector3 min = targetRoot.InverseTransformPoint(rb.min);
            Vector3 max = targetRoot.InverseTransformPoint(rb.max);
            Bounds transformed = new Bounds((min + max) * 0.5f, new Vector3(
                Mathf.Max(0.25f, Mathf.Abs(max.x - min.x)),
                Mathf.Max(0.25f, Mathf.Abs(max.y - min.y)),
                Mathf.Max(0.25f, Mathf.Abs(max.z - min.z))
            ));

            if (!hasBounds)
            {
                localBounds = transformed;
                hasBounds = true;
            }
            else
            {
                localBounds.Encapsulate(transformed);
            }
        }

        if (!hasBounds)
        {
            return null;
        }

        GameObject tempCube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Mesh cubeMesh = tempCube.GetComponent<MeshFilter>().sharedMesh;
        DestroyTempObject(tempCube);

        if (cubeMesh == null)
        {
            return null;
        }

        Mesh partMesh = new Mesh
        {
            name = $"{targetRoot.name}_FallbackHull",
            hideFlags = meshHideFlags
        };
        CombineInstance[] cubeCombine =
        {
            new CombineInstance
            {
                mesh = cubeMesh,
                transform = Matrix4x4.TRS(localBounds.center, Quaternion.identity, localBounds.size)
            }
        };
        partMesh.CombineMeshes(cubeCombine, true, true);
        partMesh.RecalculateBounds();
        return partMesh;
    }

    private void EnsurePhysicsMaterial()
    {
        if (!useFrictionlessMaterial)
        {
            return;
        }

        if (runtimeMaterial == null)
        {
            runtimeMaterial = new PhysicsMaterial("CharacterFrictionless")
            {
                dynamicFriction = 0f,
                staticFriction = 0f,
                frictionCombine = PhysicsMaterialCombine.Minimum,
                bounciness = 0f,
                bounceCombine = PhysicsMaterialCombine.Minimum,
                hideFlags = HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild
            };
        }
    }

    private static void EnsureNonPlanarThickness(List<Vector3> verts, Bounds b, float minThickness)
    {
        Vector3 halfMin = new Vector3(
            b.size.x < minThickness ? minThickness * 0.5f : 0f,
            b.size.y < minThickness ? minThickness * 0.5f : 0f,
            b.size.z < minThickness ? minThickness * 0.5f : 0f
        );

        if (halfMin.sqrMagnitude <= 0f || verts.Count == 0)
        {
            return;
        }

        for (int i = 0; i < verts.Count; i++)
        {
            float sign = (i % 2 == 0) ? 1f : -1f;
            verts[i] += halfMin * sign;
        }
    }

    private static bool IsIgnoredHierarchy(Transform target, Transform stopAt, Transform rootBoundary)
    {
        Transform current = target;
        while (current != null && current != rootBoundary)
        {
            string lower = current.name.ToLowerInvariant();
            for (int i = 0; i < IgnoredChildKeywords.Length; i++)
            {
                if (lower.Contains(IgnoredChildKeywords[i]))
                {
                    return true;
                }
            }

            if (current == stopAt)
            {
                break;
            }

            current = current.parent;
        }

        return false;
    }

    private static bool IsValidConvexSource(Mesh mesh)
    {
        if (mesh == null || mesh.vertexCount < 4 || mesh.triangles.Length < 12)
        {
            return false;
        }

        Vector3 size = mesh.bounds.size;
        return size.x > 0.01f && size.y > 0.01f && size.z > 0.01f;
    }

    private static string SanitizeName(string raw)
    {
        return string.IsNullOrEmpty(raw) ? "Bone" : raw.Replace(":", "_").Replace(" ", "_");
    }

    private void RemoveStrayCapsuleAndRootMeshColliders()
    {
        if (!Application.isPlaying || lockManualColliders || HasManualRootOrBodyColliders())
        {
            return;
        }

        CapsuleCollider[] capsules = GetComponents<CapsuleCollider>();
        for (int i = 0; i < capsules.Length; i++)
        {
            if (capsules[i] != null)
            {
                DestroyTempObject(capsules[i]);
            }
        }

        MeshCollider rootMc = GetComponent<MeshCollider>();
        if (rootMc != null)
        {
            DestroyTempObject(rootMc);
        }
    }

    private void ReleaseRuntimeGeneratedResources()
    {
        for (int i = 0; i < runtimeGeneratedMeshes.Count; i++)
        {
            Mesh gen = runtimeGeneratedMeshes[i];
            if (gen == null)
            {
                continue;
            }

            for (int c = 0; c < partColliders.Count; c++)
            {
                MeshCollider mc = partColliders[c] as MeshCollider;
                if (mc != null && mc.sharedMesh == gen)
                {
                    mc.sharedMesh = null;
                }
            }

            DestroyTempObject(gen);
        }
        runtimeGeneratedMeshes.Clear();
        partColliders.Clear();

        if (partsContainer != null && (partsContainer.hideFlags & HideFlags.DontSaveInEditor) != 0)
        {
            DestroyTempObject(partsContainer);
            partsContainer = null;
        }

        if (runtimeMaterial != null)
        {
            DestroyTempObject(runtimeMaterial);
            runtimeMaterial = null;
        }
    }

    private static void DestroyTempObject(UnityEngine.Object obj)
    {
        if (obj == null)
        {
            return;
        }

        if (Application.isPlaying)
        {
            Destroy(obj);
        }
        else
        {
            DestroyImmediate(obj);
        }
    }
}
