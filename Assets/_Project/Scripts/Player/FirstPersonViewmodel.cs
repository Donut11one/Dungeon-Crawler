using Unity.Netcode;
using UnityEngine;

/// <summary>
/// First-person viewmodel controller.
/// Renders stylized 3D weapon models in the player's camera view when items are equipped.
/// Features smooth movement bobbing, instant weapon recoil kick, muzzle flashes, and reload animations.
/// </summary>
[DefaultExecutionOrder(-5)]
public class FirstPersonViewmodel : NetworkBehaviour
{
    [Header("Viewmodel Positioning")]
    [SerializeField] private Vector3 defaultOffset = new Vector3(0.28f, -0.24f, 0.48f);
    [SerializeField] private Vector3 leftDefaultOffset = new Vector3(-0.28f, -0.25f, 0.46f);
    [SerializeField] private float bobFrequency = 10.5f;
    [SerializeField] private float bobHorizontalAmplitude = 0.014f;
    [SerializeField] private float bobVerticalAmplitude = 0.011f;

    private Transform viewmodelRoot;
    private Transform leftViewmodelRoot;
    private GameObject currentModel;
    private GameObject leftCurrentModel;
    private string currentItemId = string.Empty;
    private string leftCurrentItemId = string.Empty;
    private PlayerInventory inventory;
    private Camera playerCam;
    private Rigidbody rb;

    private Vector3 recoilPosOffset;
    private Quaternion recoilRotOffset = Quaternion.identity;
    private Light muzzleFlashLight;
    private float muzzleFlashTimer;
    private float reloadTimer;
    private float reloadDuration;
    private float bobTimer;

    private Transform flashlightTip;
    private Material flashlightLensMat;
    private bool lastFlashlightGlowState;

    private void Awake()
    {
        inventory = GetComponent<PlayerInventory>();
        rb = GetComponent<Rigidbody>();
    }

    public override void OnNetworkSpawn()
    {
        if (!IsOwner)
        {
            enabled = false;
            return;
        }

        SetupViewmodelRoot();
    }

    private void SetupViewmodelRoot()
    {
        playerCam = GetComponentInChildren<Camera>();
        if (playerCam == null)
        {
            return;
        }

        viewmodelRoot = EnsureHandRoot("ViewmodelRoot", defaultOffset);
        leftViewmodelRoot = EnsureHandRoot("LeftViewmodelRoot", leftDefaultOffset);

        // Setup muzzle flash light on the Right Hand root only
        Transform existingFlash = viewmodelRoot.Find("MuzzleFlashLight");
        if (existingFlash != null)
        {
            muzzleFlashLight = existingFlash.GetComponent<Light>();
        }
        else
        {
            GameObject flashGo = new GameObject("MuzzleFlashLight");
            flashGo.transform.parent = viewmodelRoot;
            flashGo.transform.localPosition = new Vector3(0f, 0.05f, 0.5f);
            muzzleFlashLight = flashGo.AddComponent<Light>();
            muzzleFlashLight.type = LightType.Point;
            muzzleFlashLight.range = 8.5f;
            muzzleFlashLight.intensity = 3.2f;
            muzzleFlashLight.color = new Color(1f, 0.85f, 0.4f);
            muzzleFlashLight.enabled = false;
        }
    }

    private Transform EnsureHandRoot(string rootName, Vector3 offset)
    {
        Transform existing = playerCam.transform.Find(rootName);
        if (existing != null)
        {
            return existing;
        }

        GameObject rootGo = new GameObject(rootName);
        rootGo.transform.parent = playerCam.transform;
        rootGo.transform.localPosition = offset;
        rootGo.transform.localRotation = Quaternion.identity;
        return rootGo.transform;
    }

    private void Update()
    {
        if (!IsOwner)
        {
            return;
        }

        if (viewmodelRoot == null || leftViewmodelRoot == null)
        {
            SetupViewmodelRoot();
            if (viewmodelRoot == null)
            {
                return;
            }
        }

        CheckEquippedItemChange();
        UpdateMuzzleFlash();
        UpdateFlashlightLensGlow();
    }

    private void LateUpdate()
    {
        if (!IsOwner || viewmodelRoot == null)
        {
            return;
        }

        // 1. Calculate walk bobbing
        Vector3 targetBob = Vector3.zero;
        float speed = 0f;
        if (rb != null)
        {
            Vector3 horizVel = rb.linearVelocity;
            horizVel.y = 0f;
            speed = horizVel.magnitude;
        }

        if (speed > 0.5f)
        {
            bobTimer += Time.deltaTime * bobFrequency * Mathf.Clamp(speed / 4.5f, 0.5f, 1.6f);
            float bobX = Mathf.Cos(bobTimer * 0.5f) * bobHorizontalAmplitude;
            float bobY = Mathf.Sin(bobTimer) * bobVerticalAmplitude;
            targetBob = new Vector3(bobX, bobY, 0f);
        }
        else
        {
            bobTimer = 0f;
        }

        // 2. Interpolate recoil spring recovery
        recoilPosOffset = Vector3.Lerp(recoilPosOffset, Vector3.zero, Time.deltaTime * 16f);
        recoilRotOffset = Quaternion.Slerp(recoilRotOffset, Quaternion.identity, Time.deltaTime * 14f);

        // 3. Reload tilt interpolation
        Quaternion reloadRot = Quaternion.identity;
        Vector3 reloadPos = Vector3.zero;
        if (reloadTimer > 0f && reloadDuration > 0f)
        {
            reloadTimer -= Time.deltaTime;
            float reloadPct = 1f - Mathf.Clamp01(reloadTimer / reloadDuration);
            float dip = Mathf.Sin(reloadPct * Mathf.PI);
            reloadRot = Quaternion.Euler(dip * 28f, dip * 15f, dip * -12f);
            reloadPos = new Vector3(0f, -dip * 0.14f, -dip * 0.08f);
        }

        // 4. Apply combined transform to Right Hand (active) & Left Hand (hold only)
        viewmodelRoot.localPosition = defaultOffset + targetBob + recoilPosOffset + reloadPos;
        viewmodelRoot.localRotation = recoilRotOffset * reloadRot;

        if (leftViewmodelRoot != null)
        {
            Vector3 leftBob = new Vector3(-targetBob.x * 0.85f, targetBob.y * 0.85f, 0f);
            leftViewmodelRoot.localPosition = leftDefaultOffset + leftBob;
            leftViewmodelRoot.localRotation = Quaternion.Euler(0f, 3f, 0f);
        }
    }

    private void CheckEquippedItemChange()
    {
        if (inventory == null)
        {
            return;
        }

        RefreshHandViewModel(viewmodelRoot, inventory.GetRightHandItem(), true, ref currentModel, ref currentItemId);
        RefreshHandViewModel(leftViewmodelRoot, inventory.GetLeftHandItem(), false, ref leftCurrentModel, ref leftCurrentItemId);
    }

    private void RefreshHandViewModel(Transform root, ItemData item, bool isRightHand, ref GameObject modelObj, ref string cachedItemId)
    {
        if (root == null)
        {
            return;
        }

        string activeId = item != null ? item.ItemId : string.Empty;
        if (activeId == cachedItemId)
        {
            return;
        }

        cachedItemId = activeId;
        if (modelObj != null)
        {
            Destroy(modelObj);
            modelObj = null;
        }

        if (isRightHand)
        {
            flashlightTip = null;
            flashlightLensMat = null;
            lastFlashlightGlowState = false;
        }

        if (item == null)
        {
            return;
        }

        string handPrefix = isRightHand ? "Right" : "Left";
        modelObj = new GameObject($"Viewmodel_{handPrefix}_{item.ItemId}");
        modelObj.transform.parent = root;
        modelObj.transform.localPosition = Vector3.zero;
        modelObj.transform.localRotation = Quaternion.identity;

        switch (item.ItemId)
        {
            case "nailgun":
                BuildNailgunModel(modelObj.transform);
                break;
            case "shotgun":
                BuildShotgunModel(modelObj.transform);
                break;
            case "medkit":
                BuildMedkitModel(modelObj.transform, isRightHand);
                break;
            case "flashlight":
                BuildFlashlightModel(modelObj.transform, isRightHand);
                break;
            default:
                if (item.Type == ItemType.Scrap)
                {
                    BuildScrapModel(modelObj.transform, item);
                }
                else
                {
                    BuildGenericToolModel(modelObj.transform, item.SlotColor);
                }
                break;
        }
    }

    // ── Procedural Weapon 3D Viewmodels ─────────────────────────────────────────

    private void BuildNailgunModel(Transform parent)
    {
        Color chassisOrange = new Color(0.95f, 0.48f, 0.12f); // Industrial tool safety orange
        Color gunmetal = new Color(0.18f, 0.20f, 0.24f);
        Color steel = new Color(0.75f, 0.78f, 0.82f);

        // Main tool body / housing
        CreatePart(parent, "Body", new Vector3(0f, 0f, 0.05f), new Vector3(0.09f, 0.12f, 0.24f), chassisOrange);

        // Forward nose / nail guide nozzle
        CreatePart(parent, "Nose", new Vector3(0f, -0.015f, 0.21f), new Vector3(0.045f, 0.045f, 0.12f), steel);

        // Handle / trigger grip
        CreatePart(parent, "Grip", new Vector3(0f, -0.11f, -0.04f), new Vector3(0.042f, 0.14f, 0.055f), gunmetal, Quaternion.Euler(18f, 0f, 0f));

        // Compressed air canister / bottom tank
        CreatePart(parent, "AirTank", new Vector3(0f, -0.17f, -0.02f), new Vector3(0.065f, 0.10f, 0.065f), steel);

        // Top angled nail magazine
        CreatePart(parent, "Magazine", new Vector3(0f, 0.075f, 0.08f), new Vector3(0.035f, 0.065f, 0.20f), gunmetal, Quaternion.Euler(-15f, 0f, 0f));
    }

    private void BuildShotgunModel(Transform parent)
    {
        Color darkReceiver = new Color(0.12f, 0.13f, 0.15f);
        Color steelBarrel = new Color(0.28f, 0.30f, 0.34f);
        Color woodGrip = new Color(0.42f, 0.24f, 0.14f); // Weathered wooden stock

        // Receiver box
        CreatePart(parent, "Receiver", new Vector3(0f, 0f, 0.04f), new Vector3(0.075f, 0.095f, 0.24f), darkReceiver);

        // Heavy steel barrel
        CreatePart(parent, "Barrel", new Vector3(0f, 0.02f, 0.34f), new Vector3(0.048f, 0.048f, 0.42f), steelBarrel);

        // Under-barrel tubular magazine
        CreatePart(parent, "MagTube", new Vector3(0f, -0.025f, 0.30f), new Vector3(0.038f, 0.038f, 0.36f), darkReceiver);

        // Ribbed pump slide grip
        CreatePart(parent, "PumpGrip", new Vector3(0f, -0.025f, 0.24f), new Vector3(0.058f, 0.058f, 0.14f), woodGrip);

        // Rear stock / pistol grip
        CreatePart(parent, "Stock", new Vector3(0f, -0.07f, -0.12f), new Vector3(0.052f, 0.13f, 0.16f), woodGrip, Quaternion.Euler(22f, 0f, 0f));
    }

    private void BuildMedkitModel(Transform parent, bool isRightHand)
    {
        Color caseWhite = new Color(0.92f, 0.94f, 0.96f);
        Color crossGreen = new Color(0.20f, 0.85f, 0.35f);
        Quaternion caseRot = Quaternion.Euler(15f, isRightHand ? -10f : 10f, 0f);

        // Case box
        CreatePart(parent, "Case", new Vector3(0f, -0.04f, 0.18f), new Vector3(0.22f, 0.15f, 0.10f), caseWhite, caseRot);

        // Green cross symbol
        CreatePart(parent, "CrossH", new Vector3(0f, -0.04f, 0.232f), new Vector3(0.09f, 0.025f, 0.01f), crossGreen, caseRot);
        CreatePart(parent, "CrossV", new Vector3(0f, -0.04f, 0.232f), new Vector3(0.025f, 0.09f, 0.01f), crossGreen, caseRot);
    }

    private void BuildFlashlightModel(Transform parent, bool isRightHand)
    {
        Color torchBlack = new Color(0.20f, 0.22f, 0.25f);
        Color bezelYellow = new Color(0.95f, 0.85f, 0.20f);
        Color lensIdle = new Color(0.35f, 0.35f, 0.32f);

        // Handle body
        CreatePart(parent, "Handle", new Vector3(0f, -0.03f, 0.12f), new Vector3(0.042f, 0.042f, 0.22f), torchBlack);

        // Wide reflector head
        CreatePart(parent, "Bezel", new Vector3(0f, -0.025f, 0.24f), new Vector3(0.075f, 0.075f, 0.07f), bezelYellow);

        // Front glowing lens face (only Right Hand flashlight emits beam/glow)
        GameObject lens = CreatePart(parent, "Lens", new Vector3(0f, -0.025f, 0.277f), new Vector3(0.056f, 0.056f, 0.008f), lensIdle);
        if (isRightHand)
        {
            Renderer lensRend = lens.GetComponent<Renderer>();
            if (lensRend != null)
            {
                flashlightLensMat = lensRend.material;
                ApplyLensEmission(inventory != null && inventory.IsFlashlightShining);
            }

            // Exact front tip marker so the spotlight beam originates directly from the bezel lens
            GameObject tipGo = new GameObject("FlashlightTip");
            tipGo.transform.SetParent(parent, false);
            tipGo.transform.localPosition = new Vector3(0f, -0.025f, 0.295f);
            tipGo.transform.localRotation = Quaternion.identity;
            flashlightTip = tipGo.transform;
        }
    }

    private void UpdateFlashlightLensGlow()
    {
        if (flashlightLensMat == null || inventory == null)
        {
            return;
        }

        bool shining = inventory.IsFlashlightShining;
        if (shining != lastFlashlightGlowState)
        {
            ApplyLensEmission(shining);
        }
    }

    private void ApplyLensEmission(bool shining)
    {
        lastFlashlightGlowState = shining;
        if (flashlightLensMat == null)
        {
            return;
        }

        if (shining)
        {
            Color litCol = new Color(1f, 0.96f, 0.85f);
            flashlightLensMat.color = litCol;
            flashlightLensMat.EnableKeyword("_EMISSION");
            flashlightLensMat.SetColor("_EmissionColor", litCol * 3.0f);
        }
        else
        {
            flashlightLensMat.color = new Color(0.32f, 0.34f, 0.36f);
            flashlightLensMat.DisableKeyword("_EMISSION");
            flashlightLensMat.SetColor("_EmissionColor", Color.black);
        }
    }

    /// <summary>
    /// Returns the world position and rotation of the front lens tip when holding the flashlight.
    /// </summary>
    public bool TryGetFlashlightTipWorldPose(out Vector3 worldPos, out Quaternion worldRot)
    {
        if (flashlightTip != null && currentItemId == "flashlight")
        {
            worldPos = flashlightTip.position;
            worldRot = flashlightTip.rotation;
            return true;
        }

        worldPos = Vector3.zero;
        worldRot = Quaternion.identity;
        return false;
    }

    private void BuildScrapModel(Transform parent, ItemData item)
    {
        Color casingDark = new Color(0.22f, 0.24f, 0.27f);
        Quaternion tilt = Quaternion.Euler(12f, -15f, 8f);

        CreatePart(parent, "ScrapBase", new Vector3(0f, -0.04f, 0.16f), new Vector3(0.14f, 0.08f, 0.14f), casingDark, tilt);
        CreatePart(parent, "ScrapCore", new Vector3(0f, -0.01f, 0.17f), new Vector3(0.09f, 0.09f, 0.09f), item.SlotColor, tilt);
        CreatePart(parent, "ScrapFin", new Vector3(0.05f, 0.02f, 0.14f), new Vector3(0.025f, 0.06f, 0.12f), new Color(0.55f, 0.58f, 0.62f), tilt);
    }

    private void BuildGenericToolModel(Transform parent, Color accent)
    {
        CreatePart(parent, "GenericBody", new Vector3(0f, 0f, 0.15f), new Vector3(0.08f, 0.08f, 0.28f), accent);
    }

    private GameObject CreatePart(Transform parent, string partName, Vector3 pos, Vector3 scale, Color color, Quaternion? rot = null)
    {
        GameObject part = GameObject.CreatePrimitive(PrimitiveType.Cube);
        part.name = partName;
        part.transform.parent = parent;
        part.transform.localPosition = pos;
        part.transform.localScale = scale;
        part.transform.localRotation = rot ?? Quaternion.identity;

        Collider c = part.GetComponent<Collider>();
        if (c != null)
        {
            Destroy(c);
        }

        Renderer r = part.GetComponent<Renderer>();
        if (r != null)
        {
            r.material = MaterialHelper.CreateLitMaterial(r, color);
            // Viewmodels float in camera space and must never cast giant shadows on the flashlight beam
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        return part;
    }

    // ── Public Animation & Feedback Hooks ──────────────────────────────────────

    public void TriggerRecoil(float kickDistance, float kickAngle)
    {
        recoilPosOffset = new Vector3(0f, kickDistance * 0.4f, -kickDistance);
        recoilRotOffset = Quaternion.Euler(-kickAngle, 0f, 0f);
    }

    public void TriggerMuzzleFlash(Color flashColor)
    {
        if (muzzleFlashLight != null)
        {
            muzzleFlashLight.color = flashColor;
            muzzleFlashLight.enabled = true;
            muzzleFlashTimer = 0.045f;
        }
    }

    private void UpdateMuzzleFlash()
    {
        if (muzzleFlashTimer > 0f)
        {
            muzzleFlashTimer -= Time.deltaTime;
            if (muzzleFlashTimer <= 0f && muzzleFlashLight != null)
            {
                muzzleFlashLight.enabled = false;
            }
        }
    }

    public void TriggerReloadAnimation(float duration)
    {
        reloadDuration = duration;
        reloadTimer = duration;
    }

    public void CancelReloadAnimation()
    {
        reloadTimer = 0f;
    }
}
