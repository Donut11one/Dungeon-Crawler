using Unity.Collections;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

/// <summary>
/// Modular networked world item pickup for weapons, tools, consumables, and scrap.
/// Inherits from WorldPickup: players aim directly at the item and press [E] to collect it.
/// Adds the item into the player's inventory hotbar and despawns.
/// </summary>
[RequireComponent(typeof(NetworkObject))]
[RequireComponent(typeof(SphereCollider))]
public class WorldItemPickup : WorldPickup
{
    public NetworkVariable<FixedString32Bytes> ItemId = new NetworkVariable<FixedString32Bytes>(
        default,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    public NetworkVariable<int> Count = new NetworkVariable<int>(
        1,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    public NetworkVariable<int> Ammo = new NetworkVariable<int>(
        -1,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    [Header("Drop Physics")]
    [SerializeField] private float gravityMultiplier = 2.6f;
    [SerializeField] private float airLinearDamping = 0.35f;
    [SerializeField] private float airAngularDamping = 2.5f;
    [SerializeField] private float groundedLinearDamping = 7.5f;
    [SerializeField] private float groundedAngularDamping = 14.0f;
    [SerializeField] private float groundedLateralBrake = 9.0f;

    private SphereCollider triggerCol;
    private SphereCollider solidCol;
    private Rigidbody rb;
    private GameObject visualMesh;
    private float spinPhase;
    private float spawnPhysicsTime;
    private bool isGrounded;
    private static PhysicsMaterial cachedDropPhysicsMaterial;

    private static PhysicsMaterial GetDropPhysicsMaterial()
    {
        if (cachedDropPhysicsMaterial == null)
        {
            cachedDropPhysicsMaterial = new PhysicsMaterial("PickupHighFriction")
            {
                dynamicFriction = 1f,
                staticFriction = 1f,
                frictionCombine = PhysicsMaterialCombine.Maximum,
                bounciness = 0f,
                bounceCombine = PhysicsMaterialCombine.Minimum
            };
        }

        return cachedDropPhysicsMaterial;
    }

    private void Awake()
    {
        SphereCollider[] cols = GetComponents<SphereCollider>();
        if (cols.Length > 0)
        {
            solidCol = cols[0];
            solidCol.isTrigger = false;
            solidCol.radius = 0.22f;
        }
        else
        {
            solidCol = gameObject.AddComponent<SphereCollider>();
            solidCol.isTrigger = false;
            solidCol.radius = 0.22f;
        }
        solidCol.sharedMaterial = GetDropPhysicsMaterial();

        if (cols.Length > 1)
        {
            triggerCol = cols[1];
        }
        else
        {
            triggerCol = gameObject.AddComponent<SphereCollider>();
        }
        triggerCol.isTrigger = true;
        triggerCol.radius = 0.85f;

        rb = GetComponent<Rigidbody>();
        if (rb == null)
        {
            rb = gameObject.AddComponent<Rigidbody>();
        }
        rb.mass = 1.6f;
        rb.linearDamping = airLinearDamping;
        rb.angularDamping = airAngularDamping;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode = CollisionDetectionMode.Continuous;

        spinPhase = Random.Range(0f, Mathf.PI * 2f);
        spawnPhysicsTime = Time.time;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        ItemRegistry.Initialize();
        ItemId.OnValueChanged += OnItemIdChanged;
        Ammo.OnValueChanged += OnAmmoChanged;

        // Server simulates drop gravity, tumbling, and blast physics; clients replicate smoothly via NetworkTransform.
        if (rb != null)
        {
            rb.isKinematic = !IsServer;
            rb.useGravity = IsServer;
        }

        SetupVisuals();
    }

    public override void OnNetworkDespawn()
    {
        base.OnNetworkDespawn();
        ItemId.OnValueChanged -= OnItemIdChanged;
        Ammo.OnValueChanged -= OnAmmoChanged;
    }

    private void OnItemIdChanged(FixedString32Bytes previous, FixedString32Bytes current)
    {
        SetupVisuals();
    }

    private void OnAmmoChanged(int previous, int current)
    {
        UpdateRpgWarheadVisual();
    }

    private void SetupVisuals()
    {
        if (visualMesh != null)
        {
            Destroy(visualMesh);
        }

        string idStr = ItemId.Value.ToString();
        ItemData data = ItemRegistry.GetItem(idStr);
        Color displayColor = data != null ? data.SlotColor : new Color(0.3f, 0.8f, 1f);

        // Check if item has a custom world prefab, else construct a crisp visual marker
        if (data != null && data.WorldPrefab != null)
        {
            visualMesh = Instantiate(data.WorldPrefab, transform);
            visualMesh.transform.localPosition = Vector3.zero;
            visualMesh.transform.localRotation = Quaternion.identity;
            StripColliders(visualMesh);
            if (idStr == "rpg_rocket")
            {
                AddLight(visualMesh, displayColor, 1.8f, 0.85f);
            }
            UpdateRpgWarheadVisual();
            return;
        }

        visualMesh = new GameObject("PickupVisual");
        visualMesh.transform.parent = transform;
        visualMesh.transform.localPosition = Vector3.zero;
        visualMesh.transform.localRotation = Quaternion.identity;

        ConstructProceduralVisual(visualMesh, idStr, displayColor);
        UpdateRpgWarheadVisual();
    }

    private void UpdateRpgWarheadVisual()
    {
        if (visualMesh == null || ItemId.Value.ToString() != "rpg")
        {
            return;
        }

        bool hasWarhead = Ammo.Value != 0;
        Transform[] children = visualMesh.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < children.Length; i++)
        {
            if (children[i] != null && children[i].name.IndexOf("rocket", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                children[i].gameObject.SetActive(hasWarhead);
            }
        }
    }

    private void ConstructProceduralVisual(GameObject parent, string id, Color color)
    {
        switch (id)
        {
            case "abnormality_core":
                // Glowing bio-organic core sphere + orbital nodes + point light
                GameObject core = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                core.transform.parent = parent.transform;
                core.transform.localPosition = Vector3.zero;
                core.transform.localScale = new Vector3(0.32f, 0.32f, 0.32f);
                StripColliders(core);
                ApplyMaterial(core, color, true);

                for (int i = 0; i < 3; i++)
                {
                    float angle = i * (Mathf.PI * 2f / 3f);
                    GameObject node = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    node.transform.parent = parent.transform;
                    node.transform.localPosition = new Vector3(Mathf.Cos(angle) * 0.24f, Mathf.Sin(angle) * 0.12f, Mathf.Sin(angle) * 0.24f);
                    node.transform.localScale = new Vector3(0.08f, 0.08f, 0.08f);
                    StripColliders(node);
                    ApplyMaterial(node, new Color(1f, 0.3f, 0.8f), true);
                }

                AddLight(parent, color, 2.5f, 1.4f);
                break;

            case "gold_scrap":
                // Golden circuitry board with microchips
                GameObject board = GameObject.CreatePrimitive(PrimitiveType.Cube);
                board.transform.parent = parent.transform;
                board.transform.localPosition = Vector3.zero;
                board.transform.localScale = new Vector3(0.36f, 0.06f, 0.26f);
                StripColliders(board);
                ApplyMaterial(board, new Color(0.95f, 0.78f, 0.15f), true);

                GameObject chip1 = GameObject.CreatePrimitive(PrimitiveType.Cube);
                chip1.transform.parent = parent.transform;
                chip1.transform.localPosition = new Vector3(0.08f, 0.04f, 0.04f);
                chip1.transform.localScale = new Vector3(0.12f, 0.04f, 0.10f);
                StripColliders(chip1);
                ApplyMaterial(chip1, new Color(0.12f, 0.12f, 0.12f));

                GameObject chip2 = GameObject.CreatePrimitive(PrimitiveType.Cube);
                chip2.transform.parent = parent.transform;
                chip2.transform.localPosition = new Vector3(-0.08f, 0.04f, -0.04f);
                chip2.transform.localScale = new Vector3(0.09f, 0.04f, 0.09f);
                chip2.transform.localScale = new Vector3(0.09f, 0.04f, 0.09f);
                StripColliders(chip2);
                ApplyMaterial(chip2, new Color(0.2f, 0.8f, 0.4f), true);

                AddLight(parent, new Color(1f, 0.85f, 0.2f), 2.2f, 1.2f);
                break;

            case "salvaged_sensor":
                // Optic scanner cylinder with glowing lens
                GameObject body = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                body.transform.parent = parent.transform;
                body.transform.localPosition = Vector3.zero;
                body.transform.localScale = new Vector3(0.18f, 0.12f, 0.18f);
                StripColliders(body);
                ApplyMaterial(body, new Color(0.2f, 0.22f, 0.26f));

                GameObject lens = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                lens.transform.parent = parent.transform;
                lens.transform.localPosition = new Vector3(0f, 0.11f, 0f);
                lens.transform.localScale = new Vector3(0.14f, 0.06f, 0.14f);
                StripColliders(lens);
                ApplyMaterial(lens, new Color(0.2f, 1f, 0.5f), true);

                AddLight(parent, new Color(0.2f, 1f, 0.5f), 2.0f, 1.2f);
                break;

            case "scrap_metal":
                // Heavy metallic hull plate
                GameObject plate = GameObject.CreatePrimitive(PrimitiveType.Cube);
                plate.transform.parent = parent.transform;
                plate.transform.localPosition = Vector3.zero;
                plate.transform.localScale = new Vector3(0.38f, 0.05f, 0.28f);
                plate.transform.localRotation = Quaternion.Euler(12f, 25f, 8f);
                StripColliders(plate);
                ApplyMaterial(plate, new Color(0.55f, 0.60f, 0.68f));
                break;

            case "medkit":
                // White emergency case with red cross
                GameObject medBox = GameObject.CreatePrimitive(PrimitiveType.Cube);
                medBox.transform.parent = parent.transform;
                medBox.transform.localPosition = Vector3.zero;
                medBox.transform.localScale = new Vector3(0.32f, 0.22f, 0.18f);
                StripColliders(medBox);
                ApplyMaterial(medBox, new Color(0.92f, 0.92f, 0.92f));

                GameObject crossV = GameObject.CreatePrimitive(PrimitiveType.Cube);
                crossV.transform.parent = parent.transform;
                crossV.transform.localPosition = new Vector3(0f, 0f, 0.095f);
                crossV.transform.localScale = new Vector3(0.04f, 0.12f, 0.02f);
                StripColliders(crossV);
                ApplyMaterial(crossV, new Color(0.95f, 0.15f, 0.15f), true);

                GameObject crossH = GameObject.CreatePrimitive(PrimitiveType.Cube);
                crossH.transform.parent = parent.transform;
                crossH.transform.localPosition = new Vector3(0f, 0f, 0.095f);
                crossH.transform.localScale = new Vector3(0.12f, 0.04f, 0.02f);
                StripColliders(crossH);
                ApplyMaterial(crossH, new Color(0.95f, 0.15f, 0.15f), true);
                break;

            case "flashlight":
                // Torch cylinder with glowing reflector
                GameObject torch = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                torch.transform.parent = parent.transform;
                torch.transform.localPosition = Vector3.zero;
                torch.transform.localScale = new Vector3(0.08f, 0.20f, 0.08f);
                torch.transform.localRotation = Quaternion.Euler(75f, 0f, 0f);
                StripColliders(torch);
                ApplyMaterial(torch, new Color(0.85f, 0.70f, 0.15f));
                break;

            case PlacedLandmine.LandmineItemId:
                PlacedLandmine.BuildLandmineVisual(parent.transform, isArmedPreview: false, includeBeaconLight: false, out _, out _, scale: 0.85f);
                break;

            case "rpg":
                GameObject rpgVisual = Resources.Load<GameObject>("Items/RPGVisual");
                GameObject spawnedRpg = null;
                if (rpgVisual != null)
                {
                    spawnedRpg = Instantiate(rpgVisual, parent.transform);
                    spawnedRpg.transform.localScale = Vector3.one;
                }
#if UNITY_EDITOR
                else
                {
                    GameObject fbx = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Art/Models/Items/RPG.fbx");
                    if (fbx != null)
                    {
                        spawnedRpg = Instantiate(fbx, parent.transform);
                        spawnedRpg.transform.localScale = Vector3.one * 0.47f;
                        Material mat = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>("Assets/_Project/Art/Materials/RPGLauncherMaterial.mat");
                        if (mat != null)
                        {
                            Renderer[] rends = spawnedRpg.GetComponentsInChildren<Renderer>(true);
                            for (int i = 0; i < rends.Length; i++)
                            {
                                rends[i].sharedMaterial = mat;
                            }
                        }
                    }
                }
#endif

                if (spawnedRpg != null)
                {
                    spawnedRpg.transform.localPosition = Vector3.zero;
                    spawnedRpg.transform.localRotation = Quaternion.identity;
                    StripColliders(spawnedRpg);
                    Transform[] rpgChildren = spawnedRpg.GetComponentsInChildren<Transform>(true);
                    for (int i = 0; i < rpgChildren.Length; i++)
                    {
                        if (rpgChildren[i].name.IndexOf("empty", System.StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            Destroy(rpgChildren[i].gameObject);
                        }
                    }
                }
                else
                {
                    GameObject tube = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                    tube.transform.parent = parent.transform;
                    tube.transform.localPosition = Vector3.zero;
                    tube.transform.localScale = new Vector3(0.11f, 0.36f, 0.11f);
                    tube.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                    StripColliders(tube);
                    ApplyMaterial(tube, new Color(0.28f, 0.34f, 0.24f));
                }
                break;

            case "rpg_rocket":
                GameObject rocketVisualPrefab = Resources.Load<GameObject>("Items/RpgRocketVisual");
                if (rocketVisualPrefab != null)
                {
                    GameObject spawnedRocket = Instantiate(rocketVisualPrefab, parent.transform);
                    spawnedRocket.transform.localPosition = Vector3.zero;
                    spawnedRocket.transform.localRotation = Quaternion.identity;
                    StripColliders(spawnedRocket);
                }
                else
                {
                    GameObject rocketShaft = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                    rocketShaft.transform.parent = parent.transform;
                    rocketShaft.transform.localPosition = Vector3.zero;
                    rocketShaft.transform.localScale = new Vector3(0.08f, 0.22f, 0.08f);
                    rocketShaft.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                    StripColliders(rocketShaft);
                    ApplyMaterial(rocketShaft, new Color(0.26f, 0.34f, 0.20f));

                    GameObject noseCone = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    noseCone.transform.parent = parent.transform;
                    noseCone.transform.localPosition = new Vector3(0f, 0f, 0.20f);
                    noseCone.transform.localScale = new Vector3(0.11f, 0.11f, 0.16f);
                    StripColliders(noseCone);
                    ApplyMaterial(noseCone, color, true);
                }

                AddLight(parent, color, 1.8f, 0.85f);
                break;

            default:
                // Default stylized pickup cube
                GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.transform.parent = parent.transform;
                cube.transform.localPosition = Vector3.zero;
                cube.transform.localScale = new Vector3(0.32f, 0.32f, 0.32f);
                StripColliders(cube);
                ApplyMaterial(cube, color);
                break;
        }
    }

    private void StripColliders(GameObject go)
    {
        Collider[] childCols = go.GetComponentsInChildren<Collider>();
        for (int i = 0; i < childCols.Length; i++)
        {
            Destroy(childCols[i]);
        }
    }

    private void ApplyMaterial(GameObject go, Color color, bool emissive = false)
    {
        Renderer rend = go.GetComponent<Renderer>();
        if (rend != null)
        {
            Material mat = MaterialHelper.CreateLitMaterial(rend, color);
            if (emissive && mat != null)
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", color * 0.7f);
            }
            rend.material = mat;
        }
    }

    private void AddLight(GameObject parent, Color color, float range, float intensity)
    {
        GameObject lightObj = new GameObject("PickupGlow");
        lightObj.transform.parent = parent.transform;
        lightObj.transform.localPosition = Vector3.zero;
        Light pLight = lightObj.AddComponent<Light>();
        pLight.type = LightType.Point;
        pLight.color = color;
        pLight.range = range;
        pLight.intensity = intensity;
    }

    protected override void Update()
    {
        base.Update();

        if (IsCollected.Value)
        {
            return;
        }

        // Gentle bob and spin animation for the visual mesh
        if (visualMesh != null)
        {
            float bob = Mathf.Sin(Time.time * 2.5f + spinPhase) * 0.03f;
            visualMesh.transform.localPosition = new Vector3(0f, 0.04f + bob, 0f);
            visualMesh.transform.Rotate(Vector3.up * (65f * Time.deltaTime));
        }
    }

    private void FixedUpdate()
    {
        if (!IsServer || IsCollected.Value || rb == null || rb.isKinematic)
        {
            return;
        }

        // Apply crisp extra gravity so dropped items fall with weight rather than floating
        if (gravityMultiplier > 1f)
        {
            rb.AddForce(Physics.gravity * (gravityMultiplier - 1f), ForceMode.Acceleration);
        }

        bool groundedNow = isGrounded || CheckGroundRay();
        if (rb.linearVelocity.y > 0.75f)
        {
            groundedNow = false;
        }
        isGrounded = false;

        if (groundedNow && Time.time - spawnPhysicsTime > 0.06f)
        {
            rb.linearDamping = groundedLinearDamping;
            rb.angularDamping = groundedAngularDamping;

            Vector3 vel = rb.linearVelocity;
            Vector3 horiz = new Vector3(vel.x, 0f, vel.z);
            float dampFactor = Mathf.Clamp01(groundedLateralBrake * Time.fixedDeltaTime);
            horiz = Vector3.Lerp(horiz, Vector3.zero, dampFactor);

            if (horiz.sqrMagnitude < 0.02f && Mathf.Abs(vel.y) < 0.15f)
            {
                horiz = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            else
            {
                rb.angularVelocity = Vector3.Lerp(rb.angularVelocity, Vector3.zero, dampFactor * 1.4f);
            }

            rb.linearVelocity = new Vector3(horiz.x, vel.y, horiz.z);
        }
        else
        {
            rb.linearDamping = airLinearDamping;
            rb.angularDamping = airAngularDamping;
        }
    }

    private void OnCollisionEnter(Collision collision)
    {
        EvaluateFloorContact(collision);
    }

    private void OnCollisionStay(Collision collision)
    {
        EvaluateFloorContact(collision);
    }

    private void EvaluateFloorContact(Collision collision)
    {
        if (!IsServer || collision == null)
        {
            return;
        }

        for (int i = 0; i < collision.contactCount; i++)
        {
            if (collision.GetContact(i).normal.y >= 0.55f)
            {
                isGrounded = true;
                return;
            }
        }
    }

    private bool CheckGroundRay()
    {
        float probeDist = solidCol != null ? solidCol.radius + 0.08f : 0.30f;
        if (Physics.Raycast(transform.position, Vector3.down, out RaycastHit hit, probeDist, ~0, QueryTriggerInteraction.Ignore))
        {
            return hit.collider != null && !hit.transform.IsChildOf(transform) && hit.normal.y >= 0.55f;
        }

        return false;
    }

    /// <summary>
    /// Temporarily disables physical collisions between this newly dropped pickup and the dropping player
    /// so thrown items never snag or deflect off the player's own colliders.
    /// </summary>
    public void IgnorePlayerTemporarily(GameObject playerObj, float duration = 0.25f)
    {
        if (playerObj == null || solidCol == null)
        {
            return;
        }

        Collider[] playerCols = playerObj.GetComponentsInChildren<Collider>(true);
        if (playerCols == null || playerCols.Length == 0)
        {
            return;
        }

        for (int i = 0; i < playerCols.Length; i++)
        {
            Collider pc = playerCols[i];
            if (pc != null && !pc.isTrigger && pc != solidCol)
            {
                Physics.IgnoreCollision(solidCol, pc, true);
            }
        }

        StartCoroutine(ReEnablePlayerCollisionRoutine(playerCols, duration));
    }

    private System.Collections.IEnumerator ReEnablePlayerCollisionRoutine(Collider[] playerCols, float delay)
    {
        yield return new WaitForSeconds(delay);

        if (solidCol == null || playerCols == null)
        {
            yield break;
        }

        for (int i = 0; i < playerCols.Length; i++)
        {
            if (playerCols[i] != null && !playerCols[i].isTrigger)
            {
                Physics.IgnoreCollision(solidCol, playerCols[i], false);
            }
        }
    }

    public override string GetPromptText(GameObject localPlayer)
    {
        string idStr = ItemId.Value.ToString();
        ItemData data = ItemRegistry.GetItem(idStr);
        string itemName = data != null ? data.DisplayName.ToUpper() : idStr.ToUpper();

        if (!CanPickup(localPlayer))
        {
            return $"[INVENTORY FULL] - {itemName}";
        }

        int count = Count.Value;
        if (data != null && data.Type == ItemType.Scrap)
        {
            int totalVal = data.BuyPrice * count;
            return count > 1
                ? $"[E] SALVAGE {itemName} x{count}  (+${totalVal})"
                : $"[E] SALVAGE {itemName}  (+${totalVal})";
        }

        if (idStr == "rpg")
        {
            string rpgState = Ammo.Value == 0 ? " (EXPENDED)" : " (1/1)";
            return $"[E] PICK UP {itemName}{rpgState}";
        }

        return count > 1 ? $"[E] PICK UP {itemName} (x{count})" : $"[E] PICK UP {itemName}";
    }

    public override string GetFloatingTagText()
    {
        string idStr = ItemId.Value.ToString();
        ItemData data = ItemRegistry.GetItem(idStr);
        string itemName = data != null ? data.DisplayName : idStr;
        int count = Count.Value;

        if (data != null && data.Type == ItemType.Scrap)
        {
            int totalVal = data.BuyPrice * count;
            return count > 1 ? $"{itemName} x{count} [${totalVal}]" : $"{itemName} [${totalVal}]";
        }

        if (idStr == "rpg")
        {
            return Ammo.Value == 0 ? $"{itemName} [EXPENDED]" : $"{itemName} [1/1]";
        }

        return count > 1 ? $"{itemName} x{count}" : itemName;
    }

    public override Color GetAccentColor()
    {
        string idStr = ItemId.Value.ToString();
        ItemData data = ItemRegistry.GetItem(idStr);
        return data != null ? data.SlotColor : new Color(0.2f, 0.85f, 1f);
    }

    /// <summary>
    /// Returns the total sell value if this pickup is monster salvage scrap, or 0 for equipment/gear.
    /// </summary>
    public int GetStackScrapValue()
    {
        string idStr = ItemId.Value.ToString();
        ItemData data = ItemRegistry.GetItem(idStr);
        if (data == null || data.Type != ItemType.Scrap)
        {
            return 0;
        }

        return data.BuyPrice * Mathf.Max(1, Count.Value);
    }

    /// <summary>
    /// Server-authoritative: Relocates this world pickup cleanly back to the Staging Bunker floor
    /// with zeroed velocity and synchronized NetworkTransform so it can be picked up and sold.
    /// </summary>
    public void TeleportToBunkerServer(Vector3 targetPos)
    {
        if (!IsServer || IsCollected.Value)
        {
            return;
        }

        if (rb != null)
        {
            rb.isKinematic = true;
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }

        transform.SetPositionAndRotation(targetPos, Quaternion.identity);

        NetworkTransform netTransform = GetComponent<NetworkTransform>();
        if (netTransform != null && NetworkObject != null && NetworkObject.IsSpawned)
        {
            netTransform.Teleport(targetPos, Quaternion.identity, transform.localScale);
        }

        if (rb != null)
        {
            rb.position = targetPos;
            rb.rotation = Quaternion.identity;
            rb.isKinematic = false;
            rb.useGravity = true;
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }

        Physics.SyncTransforms();
    }

    public override bool CanPickup(GameObject localPlayer)
    {
        if (localPlayer == null)
        {
            return false;
        }

        PlayerInventory inventory = localPlayer.GetComponent<PlayerInventory>();
        if (inventory == null)
        {
            return false;
        }

        return inventory.CanAddItem(ItemId.Value.ToString(), Count.Value);
    }

    protected override void OnPickupServer(ulong collectorClientId, GameObject playerObject)
    {
        PlayerInventory inventory = playerObject.GetComponent<PlayerInventory>();
        if (inventory == null)
        {
            return;
        }

        bool added = inventory.AddItem(ItemId.Value.ToString(), Count.Value, Ammo.Value);
        if (added)
        {
            CompletePickup();
        }
    }

    private static GameObject itemPickupPrefabCache;

    public static GameObject GetItemPickupPrefab()
    {
        if (itemPickupPrefabCache != null)
        {
            return itemPickupPrefabCache;
        }

#if UNITY_EDITOR
        itemPickupPrefabCache = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Prefabs/Items/ItemPickupPrefab.prefab");
#endif

        if (itemPickupPrefabCache == null && NetworkManager.Singleton != null && NetworkManager.Singleton.NetworkConfig != null)
        {
            foreach (var netPrefab in NetworkManager.Singleton.NetworkConfig.Prefabs.Prefabs)
            {
                if (netPrefab.Prefab != null && netPrefab.Prefab.GetComponent<WorldItemPickup>() != null)
                {
                    itemPickupPrefabCache = netPrefab.Prefab;
                    break;
                }
            }
        }

        return itemPickupPrefabCache;
    }

    /// <summary>
    /// Spawns a networked pickup item into the world with physics launch velocity.
    /// Used when dropping items, breaking crates, or monster loot drops.
    /// </summary>
    public static GameObject SpawnPickup(string itemId, int count, Vector3 position, Vector3 velocity, int ammo = -1, bool restInPlace = false)
    {
        GameObject prefab = GetItemPickupPrefab();
        GameObject obj = prefab != null
            ? Object.Instantiate(prefab, position, Quaternion.identity)
            : new GameObject($"Pickup_{itemId}");

        if (prefab == null)
        {
            obj.transform.position = position;
        }

        NetworkObject netObj = obj.GetComponent<NetworkObject>();
        if (netObj == null)
        {
            netObj = obj.AddComponent<NetworkObject>();
        }

        if (obj.GetComponent<NetworkTransform>() == null)
        {
            NetworkTransform netTransform = obj.AddComponent<NetworkTransform>();
            netTransform.Interpolate = true;
        }

        Rigidbody rb = obj.GetComponent<Rigidbody>();
        if (rb == null)
        {
            rb = obj.AddComponent<Rigidbody>();
        }
        rb.mass = 1.6f;
        rb.linearDamping = 0.35f;
        rb.angularDamping = 2.5f;
        rb.useGravity = true;
        rb.isKinematic = false;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode = CollisionDetectionMode.Continuous;

        SphereCollider[] cols = obj.GetComponents<SphereCollider>();
        SphereCollider solidCol = null;
        SphereCollider triggerCol = null;

        if (cols.Length > 0)
        {
            solidCol = cols[0];
            solidCol.isTrigger = false;
            solidCol.radius = 0.22f;
        }
        else
        {
            solidCol = obj.AddComponent<SphereCollider>();
            solidCol.isTrigger = false;
            solidCol.radius = 0.22f;
        }
        solidCol.sharedMaterial = GetDropPhysicsMaterial();

        if (cols.Length > 1)
        {
            triggerCol = cols[1];
        }
        else
        {
            triggerCol = obj.AddComponent<SphereCollider>();
        }
        triggerCol.isTrigger = true;
        triggerCol.radius = 0.85f;

        WorldItemPickup pickup = obj.GetComponent<WorldItemPickup>();
        if (pickup == null)
        {
            pickup = obj.AddComponent<WorldItemPickup>();
        }

        pickup.spawnPhysicsTime = Time.time;
        rb.linearDamping = pickup.airLinearDamping;
        rb.angularDamping = pickup.airAngularDamping;

        netObj.Spawn();

        pickup.ItemId.Value = new FixedString32Bytes(itemId);
        pickup.Count.Value = count;
        pickup.Ammo.Value = ammo >= 0 ? ammo : ItemRegistry.GetDefaultWeaponAmmo(itemId);

        rb.isKinematic = false;
        rb.useGravity = true;
        if (velocity.sqrMagnitude > 0.01f)
        {
            rb.linearVelocity = velocity;
            rb.angularVelocity = new Vector3(Random.Range(-1.8f, 1.8f), Random.Range(-1.8f, 1.8f), Random.Range(-1.8f, 1.8f));
        }
        else if (restInPlace)
        {
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }
        else
        {
            rb.linearVelocity = new Vector3(Random.Range(-0.6f, 0.6f), 1.4f, Random.Range(-0.6f, 0.6f));
            rb.angularVelocity = new Vector3(Random.Range(-1.8f, 1.8f), Random.Range(-1.8f, 1.8f), Random.Range(-1.8f, 1.8f));
        }

        return obj;
    }
}
