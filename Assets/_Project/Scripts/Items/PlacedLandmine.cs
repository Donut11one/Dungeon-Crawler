using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

/// <summary>
/// Networked placeable proximity land mine.
/// Arms shortly after placement with a warning beep/blink, then detonates when any living
/// player or monster steps near it (or when hit by another explosion in a chain reaction).
/// </summary>
[RequireComponent(typeof(NetworkObject))]
[RequireComponent(typeof(BoxCollider))]
public class PlacedLandmine : NetworkBehaviour
{
    public const string LandmineItemId = "landmine";

    [Header("Trigger & Arming")]
    [SerializeField] private float armDelay = 1.15f;
    [SerializeField] private float triggerDelay = 0.12f;
    [SerializeField] private float triggerRadius = 0.82f;
    [SerializeField] private float triggerHeightTolerance = 1.25f;

    [Header("Blast Defaults (overridden by Items.json if present)")]
    [SerializeField] private int blastDamage = 120;
    [SerializeField] private float blastRadius = 5.8f;
    [SerializeField] private float blastKnockbackSpeed = 22f;
    [SerializeField] private float blastUpwardLift = 10.5f;
    [SerializeField] private float blastRagdollDuration = 3.2f;
    [SerializeField, Range(0.1f, 1.0f)] private float blastMinDamageRatio = 0.30f;
    [SerializeField] private float propExplosionForce = 680f;

    public NetworkVariable<bool> IsArmed = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    public NetworkVariable<bool> IsTriggered = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private static readonly List<PlacedLandmine> ActiveMines = new List<PlacedLandmine>();
    private static GameObject landminePrefabCache;

    private float armTimer;
    private float triggerTimer;
    private bool hasExploded;
    private bool chainTriggered;

    private GameObject visualRoot;
    private Renderer ledRenderer;
    private Light ledLight;
    private float blinkTimer;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        ActiveMines.Clear();
        landminePrefabCache = null;
    }

    private void Awake()
    {
        BoxCollider col = GetComponent<BoxCollider>();
        if (col == null)
        {
            col = gameObject.AddComponent<BoxCollider>();
        }
        col.isTrigger = false;
        col.center = new Vector3(0f, 0.03f, 0f);
        col.size = new Vector3(0.40f, 0.06f, 0.40f);
    }

    public override void OnNetworkSpawn()
    {
        if (!ActiveMines.Contains(this))
        {
            ActiveMines.Add(this);
        }

        ItemRegistry.Initialize();
        LoadStatsFromRegistry();
        RebuildVisuals();

        IsArmed.OnValueChanged += OnArmedChanged;
        IsTriggered.OnValueChanged += OnTriggeredChanged;

        if (IsServer)
        {
            armTimer = armDelay;
            triggerTimer = triggerDelay;
            hasExploded = false;
            chainTriggered = false;
            IsArmed.Value = false;
            IsTriggered.Value = false;
        }

        if (IsClient)
        {
            PlayClipAtMine(ProceduralWeaponAudio.GetLandmineArmBeepClip(), 0.72f, 0.96f);
        }

        UpdateIndicatorVisuals();
    }

    public override void OnNetworkDespawn()
    {
        IsArmed.OnValueChanged -= OnArmedChanged;
        IsTriggered.OnValueChanged -= OnTriggeredChanged;
        ActiveMines.Remove(this);
    }

    public override void OnDestroy()
    {
        ActiveMines.Remove(this);
        DestroyOwnedMaterials(visualRoot);
        base.OnDestroy();
    }

    private void LoadStatsFromRegistry()
    {
        ItemData data = ItemRegistry.GetItem(LandmineItemId);
        if (data == null)
        {
            return;
        }

        if (data.Damage > 0)
        {
            blastDamage = data.Damage;
        }
        if (data.IsExplosive)
        {
            if (data.ExplosionRadius > 0f)
            {
                blastRadius = data.ExplosionRadius;
            }
            if (data.ExplosionRagdollForce > 0f)
            {
                blastKnockbackSpeed = data.ExplosionRagdollForce;
            }
            if (data.ExplosionUpwardLift > 0f)
            {
                blastUpwardLift = data.ExplosionUpwardLift;
            }
            if (data.ExplosionRagdollDuration > 0f)
            {
                blastRagdollDuration = data.ExplosionRagdollDuration;
            }
        }
    }

    private void RebuildVisuals()
    {
        if (visualRoot != null)
        {
            DestroyOwnedMaterials(visualRoot);
            Destroy(visualRoot);
        }

        visualRoot = new GameObject("LandmineVisual");
        visualRoot.transform.SetParent(transform, false);
        visualRoot.transform.localPosition = Vector3.zero;
        visualRoot.transform.localRotation = Quaternion.identity;

        BuildLandmineVisual(visualRoot.transform, IsArmed.Value, includeBeaconLight: true, out ledRenderer, out ledLight);
    }

    private void OnArmedChanged(bool previous, bool current)
    {
        if (current && IsClient)
        {
            PlayClipAtMine(ProceduralWeaponAudio.GetLandmineArmBeepClip(), 0.78f, 1.18f);
        }

        UpdateIndicatorVisuals();
    }

    private void OnTriggeredChanged(bool previous, bool current)
    {
        if (current && IsClient)
        {
            PlayClipAtMine(ProceduralWeaponAudio.GetLandmineTriggerClickClip(), 0.95f, 1.0f);
        }

        UpdateIndicatorVisuals();
    }

    private void Update()
    {
        if (!IsClient || hasExploded)
        {
            return;
        }

        blinkTimer += Time.deltaTime;
        UpdateIndicatorVisuals();
    }

    private void FixedUpdate()
    {
        if (!IsServer || hasExploded)
        {
            return;
        }

        if (!IsArmed.Value)
        {
            armTimer -= Time.fixedDeltaTime;
            if (armTimer <= 0f)
            {
                IsArmed.Value = true;
            }
            return;
        }

        if (IsTriggered.Value)
        {
            triggerTimer -= Time.fixedDeltaTime;
            if (triggerTimer <= 0f)
            {
                DetonateServer();
            }
            return;
        }

        if (HasLivingEntityInStepZone())
        {
            IsTriggered.Value = true;
            triggerTimer = triggerDelay;
        }
    }

    private bool HasLivingEntityInStepZone()
    {
        Vector3 up = transform.up;
        Vector3 minePos = transform.position;
        Vector3 checkCenter = minePos + up * (triggerHeightTolerance * 0.45f);
        float overlapRadius = Mathf.Max(triggerRadius + 0.25f, triggerHeightTolerance * 0.75f);

        Collider[] cols = Physics.OverlapSphere(checkCenter, overlapRadius, ~0, QueryTriggerInteraction.Collide);
        for (int i = 0; i < cols.Length; i++)
        {
            Collider col = cols[i];
            if (col == null || col.transform.IsChildOf(transform))
            {
                continue;
            }

            PlayerHealth playerHealth = col.GetComponentInParent<PlayerHealth>();
            EnemyHealth enemyHealth = col.GetComponentInParent<EnemyHealth>();

            if (playerHealth == null && enemyHealth == null)
            {
                continue;
            }

            if (playerHealth != null)
            {
                if (playerHealth.IsDead.Value)
                {
                    continue;
                }

                if (GameManager.Instance != null && GameManager.Instance.IsPlayerExtracted(playerHealth.OwnerClientId))
                {
                    continue;
                }
            }

            if (enemyHealth != null && enemyHealth.IsDead.Value)
            {
                continue;
            }

            Vector3 closestPt = col.ClosestPoint(minePos + up * 0.12f);
            Vector3 offset = closestPt - minePos;
            float verticalDist = Mathf.Abs(Vector3.Dot(offset, up));
            Vector3 planarOffset = offset - up * Vector3.Dot(offset, up);

            if (verticalDist > triggerHeightTolerance || planarOffset.sqrMagnitude > triggerRadius * triggerRadius)
            {
                continue;
            }

            Transform entityRoot = playerHealth != null ? playerHealth.transform : enemyHealth.transform;
            Vector3 losStart = minePos + up * 0.16f;
            Vector3 losEnd = closestPt + up * 0.15f;
            if (Physics.Linecast(losStart, losEnd, out RaycastHit wallHit, ~0, QueryTriggerInteraction.Ignore))
            {
                if (wallHit.collider != null
                    && !wallHit.collider.transform.IsChildOf(transform)
                    && !wallHit.collider.transform.IsChildOf(entityRoot))
                {
                    continue;
                }
            }

            return true;
        }

        return false;
    }

    public void TriggerChainDetonationServer()
    {
        if (!IsServer || hasExploded || chainTriggered)
        {
            return;
        }

        chainTriggered = true;
        IsArmed.Value = true;
        IsTriggered.Value = true;
        triggerTimer = Mathf.Min(triggerTimer, 0.06f);
    }

    private void DetonateServer()
    {
        if (!IsServer || hasExploded)
        {
            return;
        }

        hasExploded = true;
        Vector3 detonateCenter = transform.position + transform.up * 0.16f;

        ExplodeClientRpc(detonateCenter, blastRadius);

        ExplosionUtility.ApplyServerExplosion(
            detonateCenter,
            transform.up,
            blastDamage,
            blastMinDamageRatio,
            blastRadius,
            blastKnockbackSpeed,
            blastUpwardLift,
            blastRagdollDuration,
            propExplosionForce,
            attackerRoot: null,
            attackerNetObj: null,
            selfDamageMultiplier: 1f,
            selfKnockbackMultiplier: 1f,
            ignoredSourceMine: this
        );

        NetworkObject netObj = NetworkObject != null ? NetworkObject : GetComponent<NetworkObject>();
        if (netObj != null && netObj.IsSpawned)
        {
            netObj.Despawn(true);
        }
        else
        {
            Destroy(gameObject);
        }
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ExplodeClientRpc(Vector3 center, float radius)
    {
        ExplosionUtility.SpawnExplosionVisuals(center, radius);
    }

    private void UpdateIndicatorVisuals()
    {
        if (ledRenderer == null && ledLight == null)
        {
            return;
        }

        Color activeColor;
        bool lit;
        float emissionIntensity;
        float lightIntensity;

        if (IsTriggered.Value)
        {
            activeColor = new Color(1.0f, 0.15f, 0.08f);
            lit = true;
            emissionIntensity = 4.5f;
            lightIntensity = 4.0f;
        }
        else if (!IsArmed.Value)
        {
            // Fast amber blink while arming so the placer knows to step clear
            activeColor = new Color(1.0f, 0.65f, 0.10f);
            lit = Mathf.Sin(blinkTimer * 18f) > 0f;
            emissionIntensity = lit ? 2.8f : 0.25f;
            lightIntensity = lit ? 2.0f : 0.15f;
        }
        else
        {
            // Crisp slow red hazard pulse once live
            activeColor = new Color(1.0f, 0.12f, 0.08f);
            float pulse = Mathf.Repeat(blinkTimer, 1.0f);
            lit = pulse < 0.22f;
            emissionIntensity = lit ? 3.2f : 0.35f;
            lightIntensity = lit ? 2.2f : 0.25f;
        }

        if (ledRenderer != null && ledRenderer.material != null)
        {
            Material mat = ledRenderer.material;
            Color darkDim = activeColor * 0.28f;
            mat.color = lit ? activeColor : darkDim;
            if (mat.HasProperty("_BaseColor"))
            {
                mat.SetColor("_BaseColor", lit ? activeColor : darkDim);
            }
            mat.EnableKeyword("_EMISSION");
            mat.SetColor("_EmissionColor", activeColor * emissionIntensity);
        }

        if (ledLight != null)
        {
            ledLight.color = activeColor;
            ledLight.intensity = lightIntensity;
        }
    }

    private void PlayClipAtMine(AudioClip clip, float volume, float pitch)
    {
        if (clip == null)
        {
            return;
        }

        GameObject audioObj = new GameObject("LandmineCueAudio");
        audioObj.transform.position = transform.position + transform.up * 0.1f;

        AudioSource src = audioObj.AddComponent<AudioSource>();
        src.clip = clip;
        src.spatialBlend = 0.88f;
        src.minDistance = 2.5f;
        src.maxDistance = 22f;
        src.rolloffMode = AudioRolloffMode.Linear;
        src.volume = volume;
        src.pitch = pitch;
        src.Play();

        Destroy(audioObj, clip.length / Mathf.Max(0.25f, pitch) + 0.1f);
    }

    /// <summary>
    /// Shared 3D procedural land mine mesh builder used by placed mines, world pickups,
    /// first-person viewmodels, and third-person held visuals.
    /// </summary>
    public static GameObject BuildLandmineVisual(
        Transform parent,
        bool isArmedPreview,
        bool includeBeaconLight,
        out Renderer indicatorRenderer,
        out Light indicatorLight,
        float scale = 1f)
    {
        indicatorRenderer = null;
        indicatorLight = null;

        GameObject root = new GameObject("LandmineMesh");
        root.transform.SetParent(parent, false);
        root.transform.localPosition = Vector3.zero;
        root.transform.localRotation = Quaternion.identity;
        root.transform.localScale = Vector3.one * scale;

        Color oliveSteel = new Color(0.24f, 0.29f, 0.21f);
        Color darkSteel = new Color(0.14f, 0.16f, 0.18f);
        Color hazardYellow = new Color(0.88f, 0.64f, 0.12f);
        Color ledColor = isArmedPreview ? new Color(1.0f, 0.16f, 0.10f) : new Color(0.95f, 0.35f, 0.15f);

        // Main heavy flat disc body
        CreateMeshPart(root.transform, PrimitiveType.Cylinder, "BodyDisc", new Vector3(0f, 0.025f, 0f), new Vector3(0.42f, 0.025f, 0.42f), oliveSteel, disableShadows: !includeBeaconLight);

        // Stepped inner armored bezel
        CreateMeshPart(root.transform, PrimitiveType.Cylinder, "InnerBezel", new Vector3(0f, 0.048f, 0f), new Vector3(0.29f, 0.012f, 0.29f), darkSteel, disableShadows: !includeBeaconLight);

        // Top pressure plate
        CreateMeshPart(root.transform, PrimitiveType.Cylinder, "PressurePlate", new Vector3(0f, 0.062f, 0f), new Vector3(0.21f, 0.009f, 0.21f), new Color(0.30f, 0.32f, 0.34f), disableShadows: !includeBeaconLight);

        // 4 Radial hazard clamp ribs for clear top/side silhouette
        for (int i = 0; i < 4; i++)
        {
            float angle = i * 90f + 45f;
            Quaternion rot = Quaternion.Euler(0f, angle, 0f);
            Vector3 offset = rot * new Vector3(0f, 0.052f, 0.15f);
            GameObject rib = CreateMeshPart(root.transform, PrimitiveType.Cube, $"ClampRib_{i}", offset, new Vector3(0.036f, 0.024f, 0.075f), hazardYellow, disableShadows: !includeBeaconLight);
            rib.transform.localRotation = rot;
        }

        // Center blinking/glowing indicator LED dome
        GameObject led = CreateMeshPart(root.transform, PrimitiveType.Sphere, "BeaconLED", new Vector3(0f, 0.074f, 0f), new Vector3(0.068f, 0.038f, 0.068f), ledColor, emissive: true, disableShadows: true);
        indicatorRenderer = led.GetComponent<Renderer>();

        if (includeBeaconLight)
        {
            GameObject lightObj = new GameObject("MineBeaconLight");
            lightObj.transform.SetParent(root.transform, false);
            lightObj.transform.localPosition = new Vector3(0f, 0.14f, 0f);
            indicatorLight = lightObj.AddComponent<Light>();
            indicatorLight.type = LightType.Point;
            indicatorLight.color = ledColor;
            indicatorLight.range = 2.6f;
            indicatorLight.intensity = 1.8f;
        }

        return root;
    }

    private static GameObject CreateMeshPart(
        Transform parent,
        PrimitiveType primitiveType,
        string partName,
        Vector3 localPos,
        Vector3 localScale,
        Color color,
        bool emissive = false,
        bool disableShadows = false)
    {
        GameObject part = GameObject.CreatePrimitive(primitiveType);
        part.name = partName;
        part.transform.SetParent(parent, false);
        part.transform.localPosition = localPos;
        part.transform.localScale = localScale;
        part.transform.localRotation = Quaternion.identity;

        Collider col = part.GetComponent<Collider>();
        if (col != null)
        {
            Object.Destroy(col);
        }

        Renderer rend = part.GetComponent<Renderer>();
        if (rend != null)
        {
            Material mat = MaterialHelper.CreateLitMaterial(rend, color);
            if (emissive && mat != null)
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", color * 1.6f);
            }
            rend.material = mat;
            if (disableShadows)
            {
                rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }

        return part;
    }

    private static void DestroyOwnedMaterials(GameObject root)
    {
        if (root == null)
        {
            return;
        }

        Renderer[] rends = root.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < rends.Length; i++)
        {
            if (rends[i] != null && rends[i].material != null)
            {
                Object.Destroy(rends[i].material);
            }
        }
    }

    /// <summary>
    /// Server-authoritative: Resolves a floor/surface spot in front of the player and plants a live land mine.
    /// Returns true if planted, false if no valid floor surface is within reach.
    /// </summary>
    public static bool TryPlaceFromPlayer(PlayerInventory player, Vector3 aimOrigin, Vector3 aimDirection)
    {
        if (player == null || !player.IsServer)
        {
            return false;
        }

        Transform playerRoot = player.transform;
        Vector3 expectedHead = playerRoot.position + Vector3.up * 1.2f;
        if (Vector3.Distance(aimOrigin, expectedHead) > 2.6f)
        {
            aimOrigin = expectedHead;
        }

        Vector3 safeDir = aimDirection.sqrMagnitude > 0.0001f ? aimDirection.normalized : playerRoot.forward;

        if (!TryFindPlacementSurface(playerRoot, aimOrigin, safeDir, out Vector3 hitPoint, out Vector3 hitNormal))
        {
            return false;
        }

        GameObject prefab = GetLandminePrefab();
        if (prefab == null)
        {
            Debug.LogError("[PlacedLandmine] LandminePrefab is missing or not registered in DefaultNetworkPrefabs!");
            return false;
        }

        Vector3 forwardProj = Vector3.ProjectOnPlane(safeDir, hitNormal);
        if (forwardProj.sqrMagnitude < 0.001f)
        {
            forwardProj = Vector3.ProjectOnPlane(playerRoot.forward, hitNormal);
        }
        if (forwardProj.sqrMagnitude < 0.001f)
        {
            forwardProj = Vector3.forward;
        }

        Quaternion rot = Quaternion.LookRotation(forwardProj.normalized, hitNormal);
        Vector3 spawnPos = hitPoint + hitNormal * 0.008f;

        GameObject instance = Object.Instantiate(prefab, spawnPos, rot);
        NetworkObject netObj = instance.GetComponent<NetworkObject>();
        if (netObj == null)
        {
            netObj = instance.AddComponent<NetworkObject>();
        }

        netObj.Spawn();
        return true;
    }

    private static bool TryFindPlacementSurface(
        Transform playerRoot,
        Vector3 aimOrigin,
        Vector3 aimDir,
        out Vector3 placePoint,
        out Vector3 placeNormal)
    {
        // 1. Direct aimed surface check within 3.6m (floors, platforms, stairs, crates)
        if (RaycastIgnoringPlayer(aimOrigin, aimDir, 3.6f, playerRoot, out RaycastHit directHit))
        {
            if (directHit.normal.y >= 0.45f)
            {
                placePoint = directHit.point;
                placeNormal = directHit.normal;
                return true;
            }

            // Aimed at a wall cleanly? Drop straight down onto the floor just in front of that wall
            Vector3 inFrontOfWall = directHit.point + directHit.normal * 0.35f + Vector3.up * 0.4f;
            if (RaycastIgnoringPlayer(inFrontOfWall, Vector3.down, 3.0f, playerRoot, out RaycastHit wallFloorHit) && wallFloorHit.normal.y >= 0.45f)
            {
                placePoint = wallFloorHit.point;
                placeNormal = wallFloorHit.normal;
                return true;
            }
        }

        // 2. Looking level/high in an open corridor? Plant on the floor 1.35m in front of the player
        Vector3 flatForward = new Vector3(aimDir.x, 0f, aimDir.z);
        if (flatForward.sqrMagnitude < 0.001f)
        {
            flatForward = playerRoot.forward;
            flatForward.y = 0f;
        }
        flatForward.Normalize();

        Vector3 stepProbe = playerRoot.position + flatForward * 1.35f + Vector3.up * 1.15f;
        if (RaycastIgnoringPlayer(stepProbe, Vector3.down, 3.2f, playerRoot, out RaycastHit stepHit) && stepHit.normal.y >= 0.45f)
        {
            placePoint = stepHit.point;
            placeNormal = stepHit.normal;
            return true;
        }

        placePoint = default;
        placeNormal = Vector3.up;
        return false;
    }

    private static bool RaycastIgnoringPlayer(
        Vector3 origin,
        Vector3 direction,
        float maxDistance,
        Transform playerRoot,
        out RaycastHit bestHit)
    {
        RaycastHit[] hits = Physics.RaycastAll(origin, direction, maxDistance, ~0, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

        for (int i = 0; i < hits.Length; i++)
        {
            Collider col = hits[i].collider;
            if (col == null)
            {
                continue;
            }

            if (playerRoot != null && col.transform.IsChildOf(playerRoot))
            {
                continue;
            }

            // Don't plant on living enemies or players directly
            if (col.GetComponentInParent<PlayerHealth>() != null || col.GetComponentInParent<EnemyHealth>() != null)
            {
                continue;
            }

            bestHit = hits[i];
            return true;
        }

        bestHit = default;
        return false;
    }

    public static GameObject GetLandminePrefab()
    {
        if (landminePrefabCache != null)
        {
            return landminePrefabCache;
        }

#if UNITY_EDITOR
        landminePrefabCache = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Prefabs/Items/LandminePrefab.prefab");
#endif

        if (landminePrefabCache == null && NetworkManager.Singleton != null && NetworkManager.Singleton.NetworkConfig != null)
        {
            foreach (NetworkPrefab netPrefab in NetworkManager.Singleton.NetworkConfig.Prefabs.Prefabs)
            {
                if (netPrefab != null && netPrefab.Prefab != null && netPrefab.Prefab.GetComponent<PlacedLandmine>() != null)
                {
                    landminePrefabCache = netPrefab.Prefab;
                    break;
                }
            }
        }

        return landminePrefabCache;
    }

    /// <summary>
    /// Server: Despawns all placed land mines inside the dungeon while keeping any mines in the staging LobbyArea.
    /// Called during dungeon cleanup on extraction or round reset.
    /// </summary>
    public static void DespawnDungeonMines()
    {
        PlacedLandmine[] allMines = FindObjectsByType<PlacedLandmine>(FindObjectsInactive.Include);
        for (int i = 0; i < allMines.Length; i++)
        {
            PlacedLandmine mine = allMines[i];
            if (mine == null)
            {
                continue;
            }

            if (LobbyArea.Instance != null && LobbyArea.Instance.IsPointInsideLobby(mine.transform.position))
            {
                continue;
            }

            NetworkObject netObj = mine.NetworkObject != null ? mine.NetworkObject : mine.GetComponent<NetworkObject>();
            if (netObj != null && netObj.IsSpawned)
            {
                netObj.Despawn(true);
            }
            else
            {
                Destroy(mine.gameObject);
            }
        }
    }
}
