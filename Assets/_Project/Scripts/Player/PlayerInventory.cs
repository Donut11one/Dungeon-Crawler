using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Dual-hand player inventory system (Left Hand = hold only, Right Hand = hold & use).
/// Server-authoritative 2-slot storage using NGO NetworkList.
/// Owner-authoritative drop-target selection for dropping either hand cleanly.
/// </summary>
public class PlayerInventory : NetworkBehaviour
{
    public const int LeftHandSlotIndex = 0;
    public const int RightHandSlotIndex = 1;
    public const int HotbarSlotCount = 2;

    public NetworkList<InventorySlot> Slots;

    // Tracks which hand is highlighted as the [Q] Drop target (Left=0, Right=1).
    // Gameplay item usage (fire/reload/heal/flashlight) ALWAYS uses RightHandSlotIndex.
    public NetworkVariable<int> SelectedSlotIndex = new NetworkVariable<int>(
        RightHandSlotIndex,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Owner
    );

    public NetworkVariable<bool> FlashlightActive = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private PlayerAttack playerAttack;
    private PlayerRangedCombat playerRangedCombat;
    private PlayerController playerController;
    private FirstPersonViewmodel viewmodel;
    private Camera ownerCamera;
    private Light flashlightLight;
    private Light flashlightSoftFill;
    private GameObject thirdPersonFlashlight;
    private Light thirdPersonFlashlightSpot;
    private Light thirdPersonFlashlightGlow;
    private Material thirdPersonFlashlightLensMat;
    private readonly RaycastHit[] flashlightWallHits = new RaycastHit[8];
    private string lastObservedRightHandItemId = string.Empty;

    private void Awake()
    {
        playerAttack = GetComponent<PlayerAttack>();
        playerRangedCombat = GetComponent<PlayerRangedCombat>();
        playerController = GetComponent<PlayerController>();
        viewmodel = GetComponent<FirstPersonViewmodel>();
        ownerCamera = GetComponentInChildren<Camera>(true);

        Slots = new NetworkList<InventorySlot>(
            null,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server
        );
    }

    private Transform thirdPersonRightHolder;
    private Transform thirdPersonLeftHolder;
    private GameObject currentThirdPersonRightVisual;
    private GameObject currentThirdPersonLeftVisual;

    public override void OnNetworkSpawn()
    {
        ItemRegistry.Initialize();

        SelectedSlotIndex.OnValueChanged += OnSelectedSlotChanged;
        FlashlightActive.OnValueChanged += OnFlashlightActiveChanged;
        Slots.OnListChanged += OnSlotsListChanged;

        if (IsServer)
        {
            // Initialize 2 empty hand slots (0 = Left Hand, 1 = Right Hand)
            if (Slots.Count == 0)
            {
                for (int i = 0; i < HotbarSlotCount; i++)
                {
                    Slots.Add(new InventorySlot());
                }
            }

            // Contractor starter gear: single-shot RPG Launcher in Right Hand and Tactical Flashlight in Left Hand
            EnsureStarterGear();
        }

        if (IsOwner)
        {
            // Override any stale serialized prefab default so drop-target starts on Right Hand
            SelectedSlotIndex.Value = RightHandSlotIndex;
            ItemData initialRight = GetRightHandItem();
            lastObservedRightHandItemId = initialRight != null ? initialRight.ItemId : string.Empty;
        }

        UpdateThirdPersonHandVisuals();
        RefreshFlashlightState();
    }

    public override void OnNetworkDespawn()
    {
        SelectedSlotIndex.OnValueChanged -= OnSelectedSlotChanged;
        FlashlightActive.OnValueChanged -= OnFlashlightActiveChanged;
        Slots.OnListChanged -= OnSlotsListChanged;
    }

    private void OnSlotsListChanged(NetworkListEvent<InventorySlot> changeEvent)
    {
        UpdateThirdPersonHandVisuals();

        if (IsServer && !IsHoldingFlashlight() && FlashlightActive.Value)
        {
            FlashlightActive.Value = false;
        }

        if (IsOwner)
        {
            if (playerRangedCombat == null)
            {
                playerRangedCombat = GetComponent<PlayerRangedCombat>();
            }
            if (playerRangedCombat != null)
            {
                playerRangedCombat.OnRightHandSlotSynced();
            }

            ItemData currentRight = GetRightHandItem();
            string currentRightId = currentRight != null ? currentRight.ItemId : string.Empty;
            if (currentRightId != lastObservedRightHandItemId)
            {
                lastObservedRightHandItemId = currentRightId;

                if (playerAttack == null)
                {
                    playerAttack = GetComponent<PlayerAttack>();
                }
                if (playerAttack != null)
                {
                    playerAttack.OnItemSwapped();
                }

                if (playerRangedCombat != null)
                {
                    playerRangedCombat.OnRightHandItemChanged();
                }
            }
        }

        RefreshFlashlightState();
    }

    private void OnSelectedSlotChanged(int previous, int current)
    {
        // SelectedSlotIndex only selects which hand [Q] drops; usable Right Hand remains unchanged.
    }

    private void UpdateThirdPersonHandVisuals()
    {
        // Local owner uses FirstPersonViewmodel; never attach blocking third-person cubes into owner's body/camera
        if (IsOwner)
        {
            DestroyVisual(ref currentThirdPersonRightVisual);
            DestroyVisual(ref currentThirdPersonLeftVisual);
            thirdPersonFlashlightLensMat = null;
            return;
        }

        UpdateSingleThirdPersonHand(true, GetRightHandItem(), GetRightHandSlot().ammo, ref thirdPersonRightHolder, ref currentThirdPersonRightVisual);
        UpdateSingleThirdPersonHand(false, GetLeftHandItem(), GetLeftHandSlot().ammo, ref thirdPersonLeftHolder, ref currentThirdPersonLeftVisual);
    }

    private void DestroyVisual(ref GameObject visual)
    {
        if (visual != null)
        {
            Destroy(visual);
            visual = null;
        }
    }

    private void UpdateSingleThirdPersonHand(bool isRightHand, ItemData item, int slotAmmo, ref Transform holderRef, ref GameObject visualRef)
    {
        if (holderRef == null)
        {
            holderRef = EnsureThirdPersonHandHolder(isRightHand);
        }

        if (holderRef == null)
        {
            return;
        }

        DestroyVisual(ref visualRef);
        if (isRightHand)
        {
            thirdPersonFlashlightLensMat = null;
        }

        if (item == null)
        {
            return;
        }

        string sidePrefix = isRightHand ? "TP_R" : "TP_L";
        visualRef = new GameObject($"{sidePrefix}_{item.ItemId}");
        visualRef.transform.parent = holderRef;
        visualRef.transform.localPosition = Vector3.zero;
        visualRef.transform.localRotation = Quaternion.identity;

        if (item.ItemId == "flashlight")
        {
            BuildThirdPersonFlashlightVisual(visualRef.transform, isRightHand);
            return;
        }

        if (item.ItemId == "rpg")
        {
            BuildThirdPersonRpgVisual(visualRef.transform, item, slotAmmo);
            return;
        }

        if (item.ItemId == "rpg_rocket")
        {
            BuildThirdPersonRpgRocketVisual(visualRef.transform, item);
            return;
        }

        if (item.ItemId == PlacedLandmine.LandmineItemId)
        {
            BuildThirdPersonLandmineVisual(visualRef.transform);
            return;
        }

        // Create compact third-person item mesh with shape matched to item type
        GameObject prop = GameObject.CreatePrimitive(PrimitiveType.Cube);
        prop.transform.parent = visualRef.transform;
        prop.transform.localPosition = new Vector3(0f, 0f, 0.12f);
        if (item.Type == ItemType.RangedWeapon)
        {
            prop.transform.localScale = new Vector3(0.06f, 0.10f, 0.32f);
        }
        else if (item.Type == ItemType.Consumable)
        {
            prop.transform.localScale = new Vector3(0.11f, 0.08f, 0.14f);
        }
        else if (item.Type == ItemType.Scrap)
        {
            prop.transform.localScale = new Vector3(0.09f, 0.09f, 0.15f);
        }
        else
        {
            prop.transform.localScale = new Vector3(0.04f, 0.04f, 0.38f);
        }
        prop.transform.localRotation = Quaternion.identity;

        Collider col = prop.GetComponent<Collider>();
        if (col != null)
        {
            Destroy(col);
        }

        Renderer rend = prop.GetComponent<Renderer>();
        if (rend != null)
        {
            rend.material = MaterialHelper.CreateLitMaterial(rend, item.SlotColor);
            rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }
    }

    private void BuildThirdPersonRpgVisual(Transform parent, ItemData item, int slotAmmo)
    {
        GameObject visualPrefab = item != null && item.EquippedPrefab != null
            ? item.EquippedPrefab
            : Resources.Load<GameObject>("Items/RPGVisual");

        GameObject visual = null;
        if (visualPrefab != null)
        {
            visual = Instantiate(visualPrefab, parent);
            visual.transform.localScale = Vector3.one * 0.82f;
        }
#if UNITY_EDITOR
        else
        {
            GameObject fbx = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Art/Models/Items/RPG.fbx");
            if (fbx != null)
            {
                visual = Instantiate(fbx, parent);
                visual.transform.localScale = Vector3.one * 0.38f;
                Material mat = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>("Assets/_Project/Art/Materials/RPGLauncherMaterial.mat");
                if (mat != null)
                {
                    Renderer[] rends = visual.GetComponentsInChildren<Renderer>(true);
                    for (int i = 0; i < rends.Length; i++)
                    {
                        rends[i].sharedMaterial = mat;
                    }
                }
            }
        }
#endif

        if (visual != null)
        {
            visual.name = "ThirdPersonRPG";
            visual.transform.localPosition = new Vector3(0f, 0.03f, 0.16f);
            visual.transform.localRotation = Quaternion.identity;

            Collider[] cols = visual.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
            {
                Destroy(cols[i]);
            }

            bool inLobby = GameManager.Instance == null || GameManager.Instance.CurrentState.Value == GameManager.GameState.Lobby;
            bool showWarhead = inLobby || slotAmmo > 0;

            Transform[] children = visual.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < children.Length; i++)
            {
                if (children[i].name.IndexOf("empty", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Destroy(children[i].gameObject);
                    continue;
                }

                if (children[i].name.IndexOf("rocket", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    children[i].gameObject.SetActive(showWarhead);
                }
            }

            Renderer[] renderers = visual.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                renderers[i].shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
            return;
        }

        GameObject tube = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        tube.transform.SetParent(parent, false);
        tube.transform.localPosition = new Vector3(0f, 0.02f, 0.16f);
        tube.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        tube.transform.localScale = new Vector3(0.08f, 0.34f, 0.08f);
        Destroy(tube.GetComponent<Collider>());

        Renderer fallbackRend = tube.GetComponent<Renderer>();
        if (fallbackRend != null)
        {
            fallbackRend.material = MaterialHelper.CreateLitMaterial(fallbackRend, item != null ? item.SlotColor : new Color(0.32f, 0.36f, 0.24f));
            fallbackRend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }
    }

    private void BuildThirdPersonRpgRocketVisual(Transform parent, ItemData item)
    {
        GameObject visualPrefab = item != null && item.EquippedPrefab != null
            ? item.EquippedPrefab
            : Resources.Load<GameObject>("Items/RpgRocketVisual");

        GameObject visual = null;
        if (visualPrefab != null)
        {
            visual = Instantiate(visualPrefab, parent);
        }
#if UNITY_EDITOR
        else
        {
            GameObject rocketPrefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Resources/Items/RpgRocketVisual.prefab");
            if (rocketPrefab != null)
            {
                visual = Instantiate(rocketPrefab, parent);
            }
        }
#endif

        if (visual != null)
        {
            visual.name = "ThirdPersonRPGRocket";
            visual.transform.localPosition = new Vector3(0f, 0.02f, 0.14f);
            visual.transform.localRotation = Quaternion.identity;
            visual.transform.localScale = Vector3.one * 0.72f;

            Collider[] cols = visual.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
            {
                Destroy(cols[i]);
            }

            Renderer[] renderers = visual.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                renderers[i].shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
            return;
        }

        GameObject warhead = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        warhead.transform.SetParent(parent, false);
        warhead.transform.localPosition = new Vector3(0f, 0.02f, 0.14f);
        warhead.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        warhead.transform.localScale = new Vector3(0.055f, 0.16f, 0.055f);
        Destroy(warhead.GetComponent<Collider>());

        Renderer fallbackRend = warhead.GetComponent<Renderer>();
        if (fallbackRend != null)
        {
            fallbackRend.material = MaterialHelper.CreateLitMaterial(fallbackRend, item != null ? item.SlotColor : new Color(1.00f, 0.60f, 0.20f));
            fallbackRend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }
    }

    private Transform EnsureThirdPersonHandHolder(bool isRightHand)
    {
        string holderName = isRightHand ? "ThirdPersonRightHandHolder" : "ThirdPersonLeftHandHolder";
        float sideSign = isRightHand ? 1f : -1f;

        Transform handBone = FindHandBone(transform, isRightHand);
        if (handBone != null)
        {
            GameObject holder = new GameObject(holderName);
            holder.transform.parent = handBone;
            holder.transform.localPosition = new Vector3(0.04f * sideSign, 0.08f, 0.05f);
            holder.transform.localRotation = Quaternion.Euler(70f, 0f, 0f);
            return holder.transform;
        }

        Transform camHolder = transform.Find("CameraHolder") ?? transform;
        GameObject fallbackHolder = new GameObject(holderName);
        fallbackHolder.transform.SetParent(camHolder, false);
        fallbackHolder.transform.localPosition = camHolder == transform
            ? new Vector3(0.28f * sideSign, 1.05f, 0.34f)
            : new Vector3(0.28f * sideSign, -0.15f, 0.34f);
        fallbackHolder.transform.localRotation = Quaternion.identity;
        return fallbackHolder.transform;
    }

    private void BuildThirdPersonFlashlightVisual(Transform parent, bool isRightHand)
    {
        CreateThirdPersonPart(parent, "TP_Handle", new Vector3(0f, 0f, 0.08f), new Vector3(0.05f, 0.05f, 0.22f), new Color(0.18f, 0.20f, 0.22f));
        CreateThirdPersonPart(parent, "TP_Bezel", new Vector3(0f, 0f, 0.20f), new Vector3(0.085f, 0.085f, 0.07f), new Color(0.95f, 0.85f, 0.20f));

        GameObject lens = CreateThirdPersonPart(parent, "TP_Lens", new Vector3(0f, 0f, 0.238f), new Vector3(0.068f, 0.068f, 0.01f), new Color(0.35f, 0.35f, 0.32f));
        Renderer lensRend = lens.GetComponent<Renderer>();
        if (lensRend != null && isRightHand)
        {
            thirdPersonFlashlightLensMat = lensRend.material;
            UpdateThirdPersonLensEmission(IsFlashlightShining);
        }
    }

    private void BuildThirdPersonLandmineVisual(Transform parent)
    {
        GameObject pivot = new GameObject("ThirdPersonLandmine");
        pivot.transform.SetParent(parent, false);
        pivot.transform.localPosition = new Vector3(0f, 0.02f, 0.12f);
        pivot.transform.localRotation = Quaternion.Euler(65f, 0f, 0f);
        PlacedLandmine.BuildLandmineVisual(pivot.transform, isArmedPreview: false, includeBeaconLight: false, out _, out _, scale: 0.55f);
    }

    private GameObject CreateThirdPersonPart(Transform parent, string partName, Vector3 localPos, Vector3 localScale, Color color)
    {
        GameObject part = GameObject.CreatePrimitive(PrimitiveType.Cube);
        part.name = partName;
        part.transform.SetParent(parent, false);
        part.transform.localPosition = localPos;
        part.transform.localScale = localScale;
        part.transform.localRotation = Quaternion.identity;

        Collider col = part.GetComponent<Collider>();
        if (col != null)
        {
            Destroy(col);
        }

        Renderer rend = part.GetComponent<Renderer>();
        if (rend != null)
        {
            rend.material = MaterialHelper.CreateLitMaterial(rend, color);
            // Held third-person meshes must never cast shadows into the remote flashlight spotlight
            rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        return part;
    }

    private void UpdateThirdPersonLensEmission(bool shining)
    {
        if (thirdPersonFlashlightLensMat == null)
        {
            return;
        }

        if (shining)
        {
            Color bright = new Color(1f, 0.96f, 0.85f);
            thirdPersonFlashlightLensMat.color = bright;
            thirdPersonFlashlightLensMat.EnableKeyword("_EMISSION");
            thirdPersonFlashlightLensMat.SetColor("_EmissionColor", bright * 4.0f);
        }
        else
        {
            thirdPersonFlashlightLensMat.color = new Color(0.35f, 0.35f, 0.32f);
            thirdPersonFlashlightLensMat.DisableKeyword("_EMISSION");
            thirdPersonFlashlightLensMat.SetColor("_EmissionColor", Color.black);
        }
    }

    private Transform FindHandBone(Transform current, bool isRightHand)
    {
        string lower = current.name.ToLowerInvariant();
        if (isRightHand)
        {
            if (lower == "hand.r" || lower == "wrist.r" || lower == "righthand" ||
                lower == "hand_r" || lower == "r_hand" || lower.EndsWith(":righthand") || lower.EndsWith("_righthand"))
            {
                return current;
            }
        }
        else
        {
            if (lower == "hand.l" || lower == "wrist.l" || lower == "lefthand" ||
                lower == "hand_l" || lower == "l_hand" || lower.EndsWith(":lefthand") || lower.EndsWith("_lefthand"))
            {
                return current;
            }
        }

        for (int i = 0; i < current.childCount; i++)
        {
            Transform found = FindHandBone(current.GetChild(i), isRightHand);
            if (found != null)
            {
                return found;
            }
        }

        return null;
    }

    private void Update()
    {
        if (!IsOwner)
        {
            return;
        }

        HandleHotbarSelectionInput();
    }

    private void LateUpdate()
    {
        if (IsOwner)
        {
            if (flashlightLight != null && flashlightLight.enabled)
            {
                UpdateLocalFlashlightPose();
            }
        }
        else
        {
            if (thirdPersonFlashlight != null && thirdPersonFlashlight.activeSelf)
            {
                UpdateRemoteFlashlightPose();
            }
        }
    }

    private void HandleHotbarSelectionInput()
    {
        if (Keyboard.current == null)
        {
            return;
        }

        if (playerController != null && !playerController.CanControl)
        {
            return;
        }

        // [1] targets Left Hand for [Q] Drop, [2] targets Right Hand for [Q] Drop.
        // Right Hand ALWAYS remains the active usable hand.
        if (Keyboard.current.digit1Key.wasPressedThisFrame)
        {
            SelectSlot(LeftHandSlotIndex);
        }
        else if (Keyboard.current.digit2Key.wasPressedThisFrame)
        {
            SelectSlot(RightHandSlotIndex);
        }

        // [Tab] swaps items between Left Hand and Right Hand
        if (Keyboard.current.tabKey.wasPressedThisFrame)
        {
            SwapHands();
        }

        // Drop targeted hand item key [Q]
        if (Keyboard.current.qKey.wasPressedThisFrame)
        {
            Camera cam = ResolveOwnerCamera();
            if (cam != null)
            {
                DropSlotWithAimServerRpc(SelectedSlotIndex.Value, cam.transform.position, cam.transform.forward);
            }
            else
            {
                DropSlotServerRpc(SelectedSlotIndex.Value);
            }
        }
    }

    private Camera ResolveOwnerCamera()
    {
        if (ownerCamera != null && ownerCamera.isActiveAndEnabled)
        {
            return ownerCamera;
        }

        ownerCamera = GetComponentInChildren<Camera>(true);
        return ownerCamera;
    }

    public void SelectSlot(int index)
    {
        if (index >= 0 && index < HotbarSlotCount)
        {
            if (index == SelectedSlotIndex.Value)
            {
                return;
            }

            SelectedSlotIndex.Value = index;
        }
    }

    /// <summary>
    /// Swaps the items held in Left Hand and Right Hand.
    /// Automatically turns off the Right Hand flashlight and cancels active reloads.
    /// </summary>
    public void SwapHands()
    {
        if (!IsOwner)
        {
            return;
        }

        if (playerController != null && !playerController.CanControl)
        {
            return;
        }

        if (playerAttack == null)
        {
            playerAttack = GetComponent<PlayerAttack>();
        }
        if (playerAttack != null && !playerAttack.CanSwapItem())
        {
            return;
        }

        if (playerRangedCombat == null)
        {
            playerRangedCombat = GetComponent<PlayerRangedCombat>();
        }
        if (playerRangedCombat != null)
        {
            playerRangedCombat.OnRightHandItemChanged();
        }

        ApplyFlashlightVisuals(false);
        SwapHandsServerRpc();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void SwapHandsServerRpc()
    {
        if (!IsServer || Slots == null || Slots.Count < HotbarSlotCount)
        {
            return;
        }

        InventorySlot left = Slots[LeftHandSlotIndex];
        InventorySlot right = Slots[RightHandSlotIndex];
        Slots[LeftHandSlotIndex] = right;
        Slots[RightHandSlotIndex] = left;

        if (FlashlightActive.Value)
        {
            FlashlightActive.Value = false;
        }
    }

    /// <summary>
    /// Gets the ItemData stored at a specific hand slot index, or null if empty.
    /// </summary>
    public ItemData GetSlotItem(int index)
    {
        if (Slots != null && index >= 0 && index < Slots.Count)
        {
            InventorySlot slot = Slots[index];
            if (!slot.IsEmpty)
            {
                return ItemRegistry.GetItem(slot.itemId.ToString());
            }
        }
        return null;
    }

    /// <summary>
    /// Gets the ItemData held in the usable Right Hand, or null if empty.
    /// </summary>
    public ItemData GetRightHandItem()
    {
        return GetSlotItem(RightHandSlotIndex);
    }

    /// <summary>
    /// Gets the ItemData held in the offhand Left Hand (hold only), or null if empty.
    /// </summary>
    public ItemData GetLeftHandItem()
    {
        return GetSlotItem(LeftHandSlotIndex);
    }

    /// <summary>
    /// Gets the active usable item (Right Hand only).
    /// Left Hand items can only be held until swapped into the Right Hand.
    /// </summary>
    public ItemData GetSelectedItem()
    {
        return GetRightHandItem();
    }

    /// <summary>
    /// Gets the slot data at the given index.
    /// </summary>
    public InventorySlot GetSlot(int index)
    {
        if (Slots != null && index >= 0 && index < Slots.Count)
        {
            return Slots[index];
        }
        return default;
    }

    /// <summary>
    /// Gets the slot data held in the Right Hand.
    /// </summary>
    public InventorySlot GetRightHandSlot()
    {
        return GetSlot(RightHandSlotIndex);
    }

    /// <summary>
    /// Gets the slot data held in the Left Hand.
    /// </summary>
    public InventorySlot GetLeftHandSlot()
    {
        return GetSlot(LeftHandSlotIndex);
    }

    /// <summary>
    /// Server-authoritative: Clears all inventory slots (used on death or timeout in dungeon).
    /// </summary>
    public void ClearInventory()
    {
        if (!IsServer || Slots == null)
        {
            return;
        }

        for (int i = 0; i < Slots.Count; i++)
        {
            Slots[i] = default;
        }

        if (FlashlightActive.Value)
        {
            FlashlightActive.Value = false;
        }

        Debug.Log($"[PlayerInventory] Cleared inventory for client {OwnerClientId}");
    }

    /// <summary>
    /// Server-authoritative: Grants default starter loadout if both hands are currently empty.
    /// </summary>
    public void EnsureStarterGear()
    {
        if (!IsServer)
        {
            return;
        }

        if (IsEmpty())
        {
            AddItem("rpg", 1);
            AddItem("flashlight", 1);
        }
    }

    /// <summary>
    /// Server-authoritative: Drops all carried items in the hotbar onto the ground around origin.
    /// Called when the player dies (whether from mobs, friendly fire, or hazards).
    /// </summary>
    public void DropAllItems(Vector3 origin)
    {
        if (!IsServer || Slots == null)
        {
            return;
        }

        for (int i = 0; i < Slots.Count; i++)
        {
            InventorySlot slot = Slots[i];
            if (slot.IsEmpty)
            {
                continue;
            }

            Vector3 scatterDir = Random.insideUnitSphere;
            scatterDir.y = Mathf.Abs(scatterDir.y) * 0.5f + 0.5f;
            Vector3 dropPos = origin + new Vector3(Random.Range(-0.35f, 0.35f), 0.2f, Random.Range(-0.35f, 0.35f));
            Vector3 dropVel = scatterDir.normalized * Random.Range(2.0f, 4.0f) + Vector3.up * 2.0f;

            WorldItemPickup.SpawnPickup(slot.itemId.ToString(), slot.count, dropPos, dropVel, slot.ammo);
            Slots[i] = default;
        }

        if (FlashlightActive.Value)
        {
            FlashlightActive.Value = false;
        }

        Debug.Log($"[PlayerInventory] Player {OwnerClientId} dropped all carried items on death.");
    }

    /// <summary>
    /// Checks if there is at least one empty hotbar slot.
    /// </summary>
    public bool HasFreeSlot()
    {
        if (Slots == null)
        {
            return false;
        }

        for (int i = 0; i < Slots.Count; i++)
        {
            if (Slots[i].IsEmpty)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Checks whether the inventory has enough free hands for the specified non-stacking item count.
    /// Can be queried client-side or server-side.
    /// </summary>
    public bool CanAddItem(string itemId, int count = 1)
    {
        if (string.IsNullOrEmpty(itemId) || count <= 0 || Slots == null)
        {
            return false;
        }

        int freeHands = 0;
        for (int i = 0; i < Slots.Count; i++)
        {
            if (Slots[i].IsEmpty)
            {
                freeHands++;
                if (freeHands >= count)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Server-authoritative: Adds non-stacking items into empty hands (Right Hand preferred first, else Left Hand).
    /// Returns true if all requested items fit, false otherwise.
    /// </summary>
    public bool AddItem(string itemId, int count = 1)
    {
        return AddItem(itemId, count, -1);
    }

    public bool AddItem(string itemId, int count, int ammoOverride)
    {
        if (!IsServer || string.IsNullOrEmpty(itemId) || count <= 0 || !CanAddItem(itemId, count))
        {
            return false;
        }

        int slotAmmo = ammoOverride >= 0 ? ammoOverride : ItemRegistry.GetDefaultWeaponAmmo(itemId);
        int[] slotOrder = { RightHandSlotIndex, LeftHandSlotIndex };

        for (int orderIdx = 0; orderIdx < slotOrder.Length; orderIdx++)
        {
            int i = slotOrder[orderIdx];
            if (i >= Slots.Count)
            {
                continue;
            }

            if (Slots[i].IsEmpty)
            {
                Slots[i] = new InventorySlot(itemId, 1, slotAmmo);
                count--;

                if (count <= 0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void SetRightHandAmmoServerRpc(int newAmmo, string expectedItemId)
    {
        if (!IsServer || Slots == null || RightHandSlotIndex >= Slots.Count || string.IsNullOrEmpty(expectedItemId))
        {
            return;
        }

        InventorySlot slot = Slots[RightHandSlotIndex];
        if (slot.IsEmpty || slot.itemId.ToString() != expectedItemId)
        {
            return;
        }

        int maxAmmo = ItemRegistry.GetDefaultWeaponAmmo(expectedItemId);
        int clamped = maxAmmo > 0 ? Mathf.Clamp(newAmmo, 0, maxAmmo) : Mathf.Max(0, newAmmo);
        if (slot.ammo != clamped)
        {
            slot.ammo = clamped;
            Slots[RightHandSlotIndex] = slot;
        }
    }

    /// <summary>
    /// Server-authoritative: Resets every carried RPG Launcher slot back to 1 shot when entering/restarting dungeon or returning to lobby.
    /// </summary>
    public void RefillAllRpgAmmoServer()
    {
        if (!IsServer || Slots == null)
        {
            return;
        }

        int rpgFull = ItemRegistry.GetDefaultWeaponAmmo("rpg");
        for (int i = 0; i < Slots.Count; i++)
        {
            InventorySlot slot = Slots[i];
            if (!slot.IsEmpty && slot.itemId.ToString() == "rpg" && slot.ammo != rpgFull)
            {
                slot.ammo = rpgFull;
                Slots[i] = slot;
            }
        }
    }

    /// <summary>
    /// Returns true if and only if the player holds an expended RPG Launcher in one hand
    /// and an RPG Rocket warhead in the other hand.
    /// </summary>
    public bool TryGetRpgReloadSlots(out int launcherSlotIndex, out int rocketSlotIndex)
    {
        launcherSlotIndex = -1;
        rocketSlotIndex = -1;

        if (Slots == null || Slots.Count < HotbarSlotCount)
        {
            return false;
        }

        InventorySlot left = Slots[LeftHandSlotIndex];
        InventorySlot right = Slots[RightHandSlotIndex];
        if (left.IsEmpty || right.IsEmpty)
        {
            return false;
        }

        string leftId = left.itemId.ToString();
        string rightId = right.itemId.ToString();

        if (rightId == "rpg" && leftId == "rpg_rocket" && right.ammo <= 0 && left.count >= 1)
        {
            launcherSlotIndex = RightHandSlotIndex;
            rocketSlotIndex = LeftHandSlotIndex;
            return true;
        }

        if (leftId == "rpg" && rightId == "rpg_rocket" && left.ammo <= 0 && right.count >= 1)
        {
            launcherSlotIndex = LeftHandSlotIndex;
            rocketSlotIndex = RightHandSlotIndex;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Server-authoritative: Consumes the held RPG Rocket in one hand to reload the expended RPG Launcher in the other.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void ReloadRpgWithRocketServerRpc()
    {
        if (!IsServer || Slots == null)
        {
            return;
        }

        PlayerHealth health = GetComponent<PlayerHealth>();
        if (health != null && health.IsDead.Value)
        {
            return;
        }

        RagdollController ragdoll = GetComponent<RagdollController>();
        if (ragdoll != null && ragdoll.IsRagdolled.Value)
        {
            return;
        }

        if (!TryGetRpgReloadSlots(out int launcherIdx, out int rocketIdx))
        {
            return;
        }

        InventorySlot rocketSlot = Slots[rocketIdx];
        rocketSlot.count--;
        Slots[rocketIdx] = rocketSlot.count > 0 ? rocketSlot : default;

        InventorySlot launcherSlot = Slots[launcherIdx];
        launcherSlot.ammo = 1;
        Slots[launcherIdx] = launcherSlot;

        OnRpgReloadedClientRpc(launcherIdx);
    }

    [Rpc(SendTo.Owner)]
    private void OnRpgReloadedClientRpc(int launcherSlotIndex)
    {
        if (playerRangedCombat == null)
        {
            playerRangedCombat = GetComponent<PlayerRangedCombat>();
        }

        if (playerRangedCombat != null)
        {
            playerRangedCombat.OnRightHandSlotSynced();
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void AddItemServerRpc(string itemId, int count)
    {
        AddItem(itemId, count);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void DropSelectedItemServerRpc()
    {
        DropSlotInternal(SelectedSlotIndex.Value);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void DropSlotServerRpc(int slotIndex)
    {
        DropSlotInternal(slotIndex);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void DropSlotWithAimServerRpc(int slotIndex, Vector3 aimOrigin, Vector3 aimDirection)
    {
        DropSlotInternal(slotIndex, aimOrigin, aimDirection);
    }

    private void DropSlotInternal(int index, Vector3? clientAimOrigin = null, Vector3? clientAimDirection = null)
    {
        if (!IsServer || Slots == null || index < 0 || index >= Slots.Count)
        {
            return;
        }

        InventorySlot slot = Slots[index];
        if (slot.IsEmpty)
        {
            return;
        }

        Vector3 defaultEyeOrigin = transform.position + Vector3.up * 1.2f;
        float pitch = playerController != null ? playerController.CameraPitch.Value : 0f;
        Vector3 serverLookDir = (transform.rotation * Quaternion.Euler(pitch, 0f, 0f) * Vector3.forward).normalized;

        Vector3 eyeOrigin = defaultEyeOrigin;
        if (clientAimOrigin.HasValue && Vector3.Distance(clientAimOrigin.Value, defaultEyeOrigin) <= 2.2f)
        {
            eyeOrigin = clientAimOrigin.Value;
        }

        Vector3 aimDir = serverLookDir;
        if (clientAimDirection.HasValue && clientAimDirection.Value.sqrMagnitude > 0.001f)
        {
            aimDir = clientAimDirection.Value.normalized;
        }

        // Prevent spawning inside a wall, floor, or enclosure panel if player stands close
        const float maxSpawnOffset = 0.72f;
        float spawnDist = maxSpawnOffset;
        RaycastHit[] obstacleHits = Physics.SphereCastAll(eyeOrigin, 0.18f, aimDir, maxSpawnOffset + 0.15f, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < obstacleHits.Length; i++)
        {
            RaycastHit hit = obstacleHits[i];
            if (hit.collider == null || hit.transform.IsChildOf(transform))
            {
                continue;
            }

            float safeDist = Mathf.Max(0.18f, hit.distance - 0.24f);
            if (safeDist < spawnDist)
            {
                spawnDist = safeDist;
            }
        }

        Vector3 spawnPos = eyeOrigin + aimDir * spawnDist;

        // Throw crisply in the player's look direction; gentle arc lift diminishes when aiming downward
        const float dropThrowSpeed = 5.4f;
        float upwardArcFactor = Mathf.Clamp01(1f + aimDir.y);
        Vector3 throwVelocity = aimDir * dropThrowSpeed + Vector3.up * (0.65f * upwardArcFactor);

        GameObject spawnedObj = WorldItemPickup.SpawnPickup(
            slot.itemId.ToString(),
            slot.count,
            spawnPos,
            throwVelocity,
            slot.ammo
        );

        if (spawnedObj != null)
        {
            WorldItemPickup spawnedPickup = spawnedObj.GetComponent<WorldItemPickup>();
            if (spawnedPickup != null)
            {
                spawnedPickup.IgnorePlayerTemporarily(gameObject, 0.25f);
            }
        }

        Slots[index] = default;

        if (!IsHoldingFlashlight() && FlashlightActive.Value)
        {
            FlashlightActive.Value = false;
        }
    }

    /// <summary>
    /// Returns true if the usable Right Hand holds the flashlight.
    /// </summary>
    public bool IsHoldingFlashlight()
    {
        ItemData rightHand = GetRightHandItem();
        return rightHand != null && rightHand.ItemId == "flashlight";
    }

    /// <summary>
    /// True only when the flashlight is toggled on AND actively held in the selected slot.
    /// </summary>
    public bool IsFlashlightShining
    {
        get
        {
            if (!IsHoldingFlashlight())
            {
                return false;
            }

            if (IsOwner && flashlightLight != null)
            {
                return flashlightLight.enabled;
            }

            return FlashlightActive.Value;
        }
    }

    /// <summary>
    /// Checks whether the inventory contains at least one item with the specified itemId.
    /// </summary>
    public bool HasItem(string itemId)
    {
        if (Slots == null)
        {
            return false;
        }

        for (int i = 0; i < Slots.Count; i++)
        {
            if (!Slots[i].IsEmpty && Slots[i].itemId.ToString() == itemId)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Checks whether all inventory slots are empty.
    /// </summary>
    public bool IsEmpty()
    {
        if (Slots == null)
        {
            return true;
        }

        for (int i = 0; i < Slots.Count; i++)
        {
            if (!Slots[i].IsEmpty)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Toggles the tactical flashlight beam mounted to the player's camera (Right Hand only).
    /// Synchronized across all clients via NetworkVariable.
    /// </summary>
    public void ToggleFlashlight()
    {
        if (!IsOwner || !IsHoldingFlashlight())
        {
            return;
        }

        bool currentlyLit = flashlightLight != null ? flashlightLight.enabled : FlashlightActive.Value;
        bool nextState = !currentlyLit;
        ApplyFlashlightVisuals(nextState);
        SetFlashlightActiveServerRpc(nextState, RightHandSlotIndex);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SetFlashlightActiveServerRpc(bool desiredState, int slotIndex)
    {
        if (!desiredState || Slots == null || slotIndex != RightHandSlotIndex || slotIndex >= Slots.Count)
        {
            FlashlightActive.Value = false;
            return;
        }

        InventorySlot slot = Slots[slotIndex];
        bool slotHasFlashlight = !slot.IsEmpty && slot.itemId.ToString() == "flashlight";
        FlashlightActive.Value = slotHasFlashlight;
    }

    private void OnFlashlightActiveChanged(bool previous, bool current)
    {
        ApplyFlashlightVisuals(current);
    }

    private void RefreshFlashlightState()
    {
        if (!IsHoldingFlashlight())
        {
            if (IsServer && FlashlightActive.Value)
            {
                FlashlightActive.Value = false;
            }
            ApplyFlashlightVisuals(false);
        }
        else
        {
            ApplyFlashlightVisuals(FlashlightActive.Value);
        }
    }

    private void ApplyFlashlightVisuals(bool active)
    {
        bool shouldShine = active && IsHoldingFlashlight();

        if (IsOwner)
        {
            if (shouldShine || flashlightLight != null)
            {
                EnsureLocalFlashlight();
            }

            if (flashlightLight != null)
            {
                flashlightLight.enabled = shouldShine;
            }
            if (flashlightSoftFill != null)
            {
                flashlightSoftFill.enabled = shouldShine;
            }
            if (shouldShine)
            {
                UpdateLocalFlashlightPose();
            }
        }
        else
        {
            if (shouldShine || thirdPersonFlashlight != null)
            {
                EnsureRemoteFlashlight();
            }

            if (thirdPersonFlashlight != null)
            {
                thirdPersonFlashlight.SetActive(shouldShine);
                if (thirdPersonFlashlightSpot != null)
                {
                    thirdPersonFlashlightSpot.enabled = shouldShine;
                }
                if (thirdPersonFlashlightGlow != null)
                {
                    thirdPersonFlashlightGlow.enabled = shouldShine;
                }
                if (shouldShine)
                {
                    UpdateRemoteFlashlightPose();
                }
            }

            UpdateThirdPersonLensEmission(shouldShine);
        }
    }

    private void EnsureLocalFlashlight()
    {
        if (flashlightLight == null)
        {
            if (ownerCamera == null)
            {
                ownerCamera = GetComponentInChildren<Camera>(true);
            }

            if (ownerCamera != null)
            {
                Transform existing = ownerCamera.transform.Find("FlashlightBeam");
                if (existing != null)
                {
                    flashlightLight = existing.GetComponent<Light>();
                    Transform fill = existing.Find("FlashlightFill");
                    if (fill != null)
                    {
                        flashlightSoftFill = fill.GetComponent<Light>();
                    }
                }
                else
                {
                    GameObject lightGo = new GameObject("FlashlightBeam");
                    lightGo.transform.SetParent(ownerCamera.transform, false);
                    lightGo.transform.localPosition = new Vector3(0.28f, -0.265f, 0.775f);
                    lightGo.transform.localRotation = Quaternion.identity;

                    flashlightLight = lightGo.AddComponent<Light>();
                    flashlightLight.type = LightType.Spot;
                    flashlightLight.range = 34f;
                    flashlightLight.spotAngle = 56f;
                    flashlightLight.innerSpotAngle = 22f;
                    flashlightLight.intensity = 14f;
                    flashlightLight.color = new Color(1f, 0.96f, 0.88f);
                    flashlightLight.shadows = LightShadows.Hard;

                    GameObject fillGo = new GameObject("FlashlightFill");
                    fillGo.transform.SetParent(lightGo.transform, false);
                    fillGo.transform.localPosition = Vector3.zero;
                    flashlightSoftFill = fillGo.AddComponent<Light>();
                    flashlightSoftFill.type = LightType.Point;
                    flashlightSoftFill.range = 4.0f;
                    flashlightSoftFill.intensity = 0.8f;
                    flashlightSoftFill.color = new Color(1f, 0.95f, 0.85f);
                    flashlightSoftFill.shadows = LightShadows.None;
                }
            }
        }
    }

    private void EnsureRemoteFlashlight()
    {
        if (thirdPersonFlashlight == null)
        {
            Transform holder = transform.Find("CameraHolder");
            bool hasCameraHolder = holder != null;
            if (!hasCameraHolder)
            {
                holder = transform;
            }

            Transform existing = holder.Find("RemoteFlashlightBeam");
            if (existing != null)
            {
                thirdPersonFlashlight = existing.gameObject;
                thirdPersonFlashlightSpot = existing.GetComponent<Light>();
                Transform glow = existing.Find("RemoteFlashlightGlow");
                if (glow != null)
                {
                    thirdPersonFlashlightGlow = glow.GetComponent<Light>();
                }
            }
            else
            {
                thirdPersonFlashlight = new GameObject("RemoteFlashlightBeam");
                thirdPersonFlashlight.transform.SetParent(holder, false);
                thirdPersonFlashlight.transform.localPosition = hasCameraHolder
                    ? new Vector3(0.28f, -0.10f, 0.58f)
                    : new Vector3(0.28f, 1.10f, 0.58f);
                thirdPersonFlashlight.transform.localRotation = Quaternion.identity;

                thirdPersonFlashlightSpot = thirdPersonFlashlight.AddComponent<Light>();
                thirdPersonFlashlightSpot.type = LightType.Spot;
                thirdPersonFlashlightSpot.range = 34f;
                thirdPersonFlashlightSpot.spotAngle = 56f;
                thirdPersonFlashlightSpot.innerSpotAngle = 22f;
                thirdPersonFlashlightSpot.intensity = 14f;
                thirdPersonFlashlightSpot.color = new Color(1f, 0.96f, 0.88f);
                thirdPersonFlashlightSpot.shadows = LightShadows.Hard;

                // Subtle local glow so teammates visibly radiate light around their flashlight head
                GameObject glowGo = new GameObject("RemoteFlashlightGlow");
                glowGo.transform.SetParent(thirdPersonFlashlight.transform, false);
                glowGo.transform.localPosition = new Vector3(0f, 0f, -0.08f);
                thirdPersonFlashlightGlow = glowGo.AddComponent<Light>();
                thirdPersonFlashlightGlow.type = LightType.Point;
                thirdPersonFlashlightGlow.range = 5.0f;
                thirdPersonFlashlightGlow.intensity = 1.6f;
                thirdPersonFlashlightGlow.color = new Color(1f, 0.96f, 0.88f);
                thirdPersonFlashlightGlow.shadows = LightShadows.None;
            }
        }
    }

    private void UpdateLocalFlashlightPose()
    {
        if (flashlightLight == null)
        {
            return;
        }

        if (ownerCamera == null)
        {
            ownerCamera = GetComponentInChildren<Camera>(true);
            if (ownerCamera == null)
            {
                return;
            }
        }

        Vector3 origin = ownerCamera.transform.position;
        Vector3 desiredTip;
        if (viewmodel != null && viewmodel.TryGetFlashlightTipWorldPose(out Vector3 vmTip, out _))
        {
            desiredTip = vmTip;
        }
        else
        {
            desiredTip = ownerCamera.transform.TransformPoint(new Vector3(0.28f, -0.265f, 0.775f));
        }

        Vector3 clampedPos = ClampPositionBeforeWalls(origin, desiredTip);
        Vector3 aimTarget = origin + ownerCamera.transform.forward * 16f;
        Vector3 aimDir = aimTarget - clampedPos;
        if (aimDir.sqrMagnitude < 0.01f)
        {
            aimDir = ownerCamera.transform.forward;
        }

        flashlightLight.transform.position = clampedPos;
        flashlightLight.transform.rotation = Quaternion.LookRotation(aimDir.normalized, ownerCamera.transform.up);
    }

    private void UpdateRemoteFlashlightPose()
    {
        if (thirdPersonFlashlight == null)
        {
            return;
        }

        Transform holder = thirdPersonFlashlight.transform.parent;
        if (holder == null)
        {
            return;
        }

        bool isCamHolder = holder != transform;
        Vector3 localDefault = isCamHolder
            ? new Vector3(0.28f, -0.10f, 0.58f)
            : new Vector3(0.28f, 1.10f, 0.58f);

        Vector3 origin = holder.position;
        Vector3 desiredTip = holder.TransformPoint(localDefault);
        thirdPersonFlashlight.transform.position = ClampPositionBeforeWalls(origin, desiredTip);
        thirdPersonFlashlight.transform.rotation = holder.rotation;
    }

    private Vector3 ClampPositionBeforeWalls(Vector3 origin, Vector3 desiredPos)
    {
        Vector3 delta = desiredPos - origin;
        float dist = delta.magnitude;
        if (dist < 0.001f)
        {
            return desiredPos;
        }

        Vector3 dir = delta / dist;
        int hitCount = Physics.SphereCastNonAlloc(origin, 0.06f, dir, flashlightWallHits, dist, ~0, QueryTriggerInteraction.Ignore);
        float closestDist = dist;

        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = flashlightWallHits[i];
            if (hit.collider == null || hit.collider.transform.IsChildOf(transform))
            {
                continue;
            }

            if (hit.distance < closestDist)
            {
                closestDist = hit.distance;
            }
        }

        if (closestDist < dist)
        {
            return origin + dir * Mathf.Max(0.12f, closestDist - 0.05f);
        }

        return desiredPos;
    }

    /// <summary>
    /// Uses the currently equipped item in the Right Hand (e.g. consuming a medkit or toggling a flashlight).
    /// Returns true if an action was executed.
    /// </summary>
    public bool UseSelectedItem()
    {
        ItemData item = GetRightHandItem();
        if (item == null)
        {
            return false;
        }

        if (item.ItemId == "medkit")
        {
            PlayerHealth health = GetComponent<PlayerHealth>();
            if (health != null && health.CurrentHealth.Value >= health.MaxHealth)
            {
                return false;
            }

            UseConsumableServerRpc(RightHandSlotIndex);
            return true;
        }
        else if (item.ItemId == "flashlight")
        {
            ToggleFlashlight();
            return true;
        }
        else if (item.ItemId == PlacedLandmine.LandmineItemId)
        {
            Camera cam = ResolveOwnerCamera();
            Vector3 origin = cam != null ? cam.transform.position : transform.position + Vector3.up * 1.2f;
            Vector3 dir = cam != null ? cam.transform.forward : transform.forward;
            PlaceLandmineServerRpc(RightHandSlotIndex, origin, dir);
            return true;
        }

        return false;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void UseConsumableServerRpc(int slotIndex)
    {
        if (!IsServer || Slots == null || slotIndex != RightHandSlotIndex || slotIndex >= Slots.Count)
        {
            return;
        }

        InventorySlot slot = Slots[slotIndex];
        if (slot.IsEmpty)
        {
            return;
        }

        string id = slot.itemId.ToString();
        if (id == "medkit")
        {
            PlayerHealth health = GetComponent<PlayerHealth>();
            if (health != null && health.Heal(50))
            {
                slot.count--;
                if (slot.count <= 0)
                {
                    Slots[slotIndex] = default;
                }
                else
                {
                    Slots[slotIndex] = slot;
                }
                ItemUseFeedbackClientRpc("Applied First Aid Kit! (+50 HP)", true);
            }
            else
            {
                ItemUseFeedbackClientRpc("Health is already full!", false);
            }
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void PlaceLandmineServerRpc(int slotIndex, Vector3 aimOrigin, Vector3 aimDirection)
    {
        if (!IsServer || Slots == null || slotIndex != RightHandSlotIndex || slotIndex >= Slots.Count)
        {
            return;
        }

        InventorySlot slot = Slots[slotIndex];
        if (slot.IsEmpty || slot.itemId.ToString() != PlacedLandmine.LandmineItemId)
        {
            return;
        }

        PlayerHealth health = GetComponent<PlayerHealth>();
        if (health != null && health.IsDead.Value)
        {
            return;
        }

        RagdollController ragdoll = GetComponent<RagdollController>();
        if (ragdoll != null && ragdoll.IsRagdolled.Value)
        {
            return;
        }

        if (!PlacedLandmine.TryPlaceFromPlayer(this, aimOrigin, aimDirection))
        {
            ItemUseFeedbackClientRpc("Aim at a nearby floor or surface to plant Land Mine!", false);
            return;
        }

        slot.count--;
        if (slot.count <= 0)
        {
            Slots[slotIndex] = default;
        }
        else
        {
            Slots[slotIndex] = slot;
        }

        ItemUseFeedbackClientRpc("Land Mine armed and planted!", true);
    }

    [Rpc(SendTo.Owner)]
    private void ItemUseFeedbackClientRpc(string message, bool success)
    {
        Debug.Log($"[PlayerInventory] {message}");
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void BuyItemServerRpc(string itemId)
    {
        if (!IsServer || string.IsNullOrEmpty(itemId))
        {
            return;
        }

        ItemData item = ItemRegistry.GetItem(itemId);
        if (item == null)
        {
            return;
        }

        PlayerWallet wallet = GetComponent<PlayerWallet>();
        if (wallet == null)
        {
            return;
        }

        if (!HasFreeSlot())
        {
            BuyFeedbackClientRpc("Both hands full! Drop an item [Q] first.", false);
            return;
        }

        if (!wallet.TrySpendBankedMoney(item.BuyPrice))
        {
            BuyFeedbackClientRpc($"Not enough crew funds! Need ${item.BuyPrice} in company bank.", false);
            return;
        }

        AddItem(itemId, 1);
        int remainingFunds = GameManager.Instance != null ? GameManager.Instance.GroupCredits.Value : wallet.BankedMoney.Value;
        BuyFeedbackClientRpc($"Purchased {item.DisplayName} for ${item.BuyPrice}! Remaining Crew Funds: ${remainingFunds}", true);
    }

    [Rpc(SendTo.Owner)]
    private void BuyFeedbackClientRpc(string message, bool success)
    {
        ArmoryShopUI.ShowFeedback(message, success);
        if (success)
        {
            AudioClip clink = ProceduralWeaponAudio.GetCoinClinkClip();
            if (clink != null)
            {
                AudioSource.PlayClipAtPoint(clink, transform.position, 0.9f);
            }
        }
    }

    /// <summary>
    /// Counts total non-empty inventory hand slots currently held by this player.
    /// </summary>
    public int GetCarriedItemCount()
    {
        if (Slots == null)
        {
            return 0;
        }

        int count = 0;
        for (int i = 0; i < Slots.Count; i++)
        {
            if (!Slots[i].IsEmpty)
            {
                count += Mathf.Max(1, Slots[i].count);
            }
        }

        return count;
    }

    /// <summary>
    /// Calculates total dollar value of all monster scrap carried across hotbar slots.
    /// </summary>
    public int GetCarriedScrapValue()
    {
        if (Slots == null)
        {
            return 0;
        }

        int total = 0;
        for (int i = 0; i < Slots.Count; i++)
        {
            if (Slots[i].IsEmpty)
            {
                continue;
            }

            ItemData item = ItemRegistry.GetItem(Slots[i].itemId.ToString());
            if (item != null && item.Type == ItemType.Scrap)
            {
                total += item.BuyPrice * Slots[i].count;
            }
        }

        return total;
    }

    /// <summary>
    /// Calculates total number of scrap items carried across hotbar slots.
    /// </summary>
    public int GetCarriedScrapCount()
    {
        if (Slots == null)
        {
            return 0;
        }

        int count = 0;
        for (int i = 0; i < Slots.Count; i++)
        {
            if (Slots[i].IsEmpty)
            {
                continue;
            }

            ItemData item = ItemRegistry.GetItem(Slots[i].itemId.ToString());
            if (item != null && item.Type == ItemType.Scrap)
            {
                count += Slots[i].count;
            }
        }

        return count;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void SellItemServerRpc(int slotIndex)
    {
        if (!IsServer || Slots == null || slotIndex < 0 || slotIndex >= Slots.Count)
        {
            return;
        }

        InventorySlot slot = Slots[slotIndex];
        if (slot.IsEmpty)
        {
            return;
        }

        ItemData item = ItemRegistry.GetItem(slot.itemId.ToString());
        if (item == null)
        {
            return;
        }

        PlayerWallet wallet = GetComponent<PlayerWallet>();
        if (wallet == null)
        {
            return;
        }

        int payout = 0;
        if (item.Type == ItemType.Scrap)
        {
            payout = item.BuyPrice * slot.count;
        }
        else
        {
            // 50% salvage resale value for weapons, tools, and consumables
            payout = Mathf.Max(5, Mathf.RoundToInt(item.BuyPrice * 0.5f * slot.count));
        }

        Slots[slotIndex] = default;
        if (!IsHoldingFlashlight() && FlashlightActive.Value)
        {
            FlashlightActive.Value = false;
        }
        if (GameManager.Instance != null && GameManager.Instance.IsSpawned)
        {
            GameManager.Instance.AddCrewCredits(payout, countsTowardsQuota: true);
        }
        else
        {
            wallet.BankedMoney.Value += payout;
            wallet.AddQuotaContribution(payout);
        }

        int totalBank = (GameManager.Instance != null && GameManager.Instance.IsSpawned) ? GameManager.Instance.GroupCredits.Value : wallet.BankedMoney.Value;
        Debug.Log($"[PlayerInventory] Player {OwnerClientId} sold {slot.count}x {item.DisplayName} for +${payout}. Total Crew Bank: ${totalBank}");
        SellFeedbackClientRpc($"Salvaged {slot.count}x {item.DisplayName} for +${payout}! Added to Crew Funds.", true);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void SellAllScrapServerRpc()
    {
        if (!IsServer || Slots == null)
        {
            return;
        }

        PlayerWallet wallet = GetComponent<PlayerWallet>();
        if (wallet == null)
        {
            return;
        }

        int totalPayout = 0;
        int totalCount = 0;

        for (int i = 0; i < Slots.Count; i++)
        {
            if (Slots[i].IsEmpty)
            {
                continue;
            }

            ItemData item = ItemRegistry.GetItem(Slots[i].itemId.ToString());
            if (item != null && item.Type == ItemType.Scrap)
            {
                totalPayout += item.BuyPrice * Slots[i].count;
                totalCount += Slots[i].count;
                Slots[i] = default;
            }
        }

        if (totalPayout > 0)
        {
            if (GameManager.Instance != null && GameManager.Instance.IsSpawned)
            {
                GameManager.Instance.AddCrewCredits(totalPayout, countsTowardsQuota: true);
            }
            else
            {
                wallet.BankedMoney.Value += totalPayout;
                wallet.AddQuotaContribution(totalPayout);
            }

            int totalBank = (GameManager.Instance != null && GameManager.Instance.IsSpawned) ? GameManager.Instance.GroupCredits.Value : wallet.BankedMoney.Value;
            Debug.Log($"[PlayerInventory] Player {OwnerClientId} sold ALL scrap ({totalCount} items) for +${totalPayout}. Total Crew Bank: ${totalBank}");
            SellFeedbackClientRpc($"Salvaged {totalCount} monster scraps for +${totalPayout}! Added to Crew Funds.", true);
        }
        else
        {
            SellFeedbackClientRpc("No monster scrap in inventory to salvage!", false);
        }
    }

    [Rpc(SendTo.Owner)]
    private void SellFeedbackClientRpc(string message, bool success)
    {
        ArmoryShopUI.ShowFeedback(message, success);
        if (success)
        {
            AudioClip clink = ProceduralWeaponAudio.GetCoinClinkClip();
            if (clink != null)
            {
                AudioSource.PlayClipAtPoint(clink, transform.position, 0.95f);
            }
        }
    }
}
