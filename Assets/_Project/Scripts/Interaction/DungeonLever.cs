using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;

/// <summary>
/// Networked interactive lever / switch.
/// Mounted on walls or consoles in the dungeon.
/// Players aim at the lever and press [E] to pull or toggle it.
/// Supports toggle mode, timed auto-reset (for 2-player co-op puzzles),
/// and fires events when state changes to open doors or trigger mechanisms.
/// </summary>
public class DungeonLever : NetworkBehaviour
{
    [Header("Lever Settings")]
    [SerializeField] private string leverName = "Security Lever";
    [Tooltip("Channel(s) controlled by this lever. Share one channel across multiple doors, or separate multiple channels with commas (e.g. GateA, GateB).")]
    [SerializeField] private string mechanismChannel = "";
    [SerializeField] private bool toggleable = true;
    [SerializeField] private float resetDelay = 0f; // 0 = permanent until toggled; > 0 = timed auto-reset
    [SerializeField] private float interactionDistance = 3.2f;

    [Header("Visual Parts")]
    [SerializeField] private Transform handlePivot;
    [SerializeField] private Renderer statusLightRenderer;
    [SerializeField] private Color activeColor = new Color(0.2f, 1f, 0.2f); // Green
    [SerializeField] private Color inactiveColor = new Color(1f, 0.2f, 0.2f); // Red

    [Header("Events")]
    public UnityEvent<bool> OnLeverToggled;
    public static event System.Action<string, bool> OnMechanismToggled;

    private static readonly char[] ChannelSeparators = new char[] { ',', ';', '|' };

    public string LeverName
    {
        get
        {
            return leverName;
        }
    }

    public string MechanismChannel
    {
        get
        {
            return mechanismChannel;
        }
    }

    public float ResetDelay
    {
        get
        {
            return resetDelay;
        }
    }

    public bool Toggleable
    {
        get
        {
            return toggleable;
        }
    }

    public void SetMechanismChannel(string channel)
    {
        mechanismChannel = channel;
        if (IsServer && IsSpawned)
        {
            netMechanismChannel.Value = mechanismChannel ?? "";
            if (!string.IsNullOrEmpty(mechanismChannel))
            {
                DungeonDoor.EvaluateDoorsForChannel(mechanismChannel);
            }
        }
    }

    public void SetResetDelay(float delay)
    {
        resetDelay = Mathf.Max(0f, delay);
    }

    public void SetToggleable(bool canToggle)
    {
        toggleable = canToggle;
    }

    public void Configure(string name, string channel, float delay = 0f, bool canToggle = true)
    {
        leverName = string.IsNullOrEmpty(name) ? "Security Lever" : name;
        mechanismChannel = channel ?? "";
        resetDelay = Mathf.Max(0f, delay);
        toggleable = canToggle;

        if (IsServer && IsSpawned)
        {
            netLeverName.Value = leverName;
            netMechanismChannel.Value = mechanismChannel;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        activeLevers.Clear();
        FocusedLever = null;
        OnMechanismToggled = null;
        promptTexture = null;
    }

    /// <summary>
    /// Splits a channel specification string (single channel or comma/semicolon/pipe-separated list)
    /// into normalized, non-empty channel tokens.
    /// </summary>
    public static string[] SplitChannels(string channelSpec)
    {
        if (string.IsNullOrWhiteSpace(channelSpec))
        {
            return System.Array.Empty<string>();
        }

        string[] raw = channelSpec.Split(ChannelSeparators, System.StringSplitOptions.RemoveEmptyEntries);
        List<string> cleaned = new List<string>(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            string token = raw[i].Trim();
            if (!string.IsNullOrEmpty(token))
            {
                cleaned.Add(token);
            }
        }

        return cleaned.ToArray();
    }

    /// <summary>
    /// Returns true if two channel specifications share at least one channel token (case-insensitive).
    /// Enables a single lever to activate multiple doors across shared or multiple named channels.
    /// </summary>
    public static bool ChannelsOverlap(string channelSpecA, string channelSpecB)
    {
        string[] listA = SplitChannels(channelSpecA);
        string[] listB = SplitChannels(channelSpecB);
        if (listA.Length == 0 || listB.Length == 0)
        {
            return false;
        }

        for (int i = 0; i < listA.Length; i++)
        {
            for (int j = 0; j < listB.Length; j++)
            {
                if (string.Equals(listA[i], listB[j], System.StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public NetworkVariable<bool> IsPulled = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private readonly NetworkVariable<FixedString64Bytes> netLeverName = new NetworkVariable<FixedString64Bytes>(
        "Security Lever",
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private readonly NetworkVariable<FixedString128Bytes> netMechanismChannel = new NetworkVariable<FixedString128Bytes>(
        "",
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    /// <summary>The lever currently targeted by the local player's crosshair.</summary>
    public static DungeonLever FocusedLever
    {
        get;
        private set;
    }

    private static readonly List<DungeonLever> activeLevers = new List<DungeonLever>();
    private static Texture2D promptTexture;

    private float autoResetTimer;
    private Quaternion targetHandleRotation;

    private void Awake()
    {
        EnsureComponentsAndVisuals();
    }

    public override void OnNetworkSpawn()
    {
        if (!activeLevers.Contains(this))
        {
            activeLevers.Add(this);
        }

        if (IsServer)
        {
            netLeverName.Value = leverName ?? "";
            netMechanismChannel.Value = mechanismChannel ?? "";
        }
        else
        {
            SyncConfigFromNetworkVariables();
            netLeverName.OnValueChanged += OnNetNameChanged;
            netMechanismChannel.OnValueChanged += OnNetChannelChanged;
        }

        IsPulled.OnValueChanged += OnPulledStateChanged;
        UpdateVisuals(IsPulled.Value, false);

        if (IsServer && !string.IsNullOrEmpty(mechanismChannel))
        {
            DungeonDoor.EvaluateDoorsForChannel(mechanismChannel);
        }
    }

    private void SyncConfigFromNetworkVariables()
    {
        string syncedName = netLeverName.Value.ToString();
        if (!string.IsNullOrEmpty(syncedName))
        {
            leverName = syncedName;
        }
        mechanismChannel = netMechanismChannel.Value.ToString();
    }

    private void OnNetNameChanged(FixedString64Bytes prev, FixedString64Bytes curr)
    {
        SyncConfigFromNetworkVariables();
    }

    private void OnNetChannelChanged(FixedString128Bytes prev, FixedString128Bytes curr)
    {
        SyncConfigFromNetworkVariables();
    }

    public override void OnNetworkDespawn()
    {
        IsPulled.OnValueChanged -= OnPulledStateChanged;
        netLeverName.OnValueChanged -= OnNetNameChanged;
        netMechanismChannel.OnValueChanged -= OnNetChannelChanged;

        if (activeLevers.Contains(this))
        {
            activeLevers.Remove(this);
        }

        if (FocusedLever == this)
        {
            FocusedLever = null;
        }

        if (IsServer && !string.IsNullOrEmpty(mechanismChannel))
        {
            DungeonDoor.EvaluateDoorsForChannel(mechanismChannel);
        }
    }

    public override void OnDestroy()
    {
        base.OnDestroy();

        if (activeLevers.Contains(this))
        {
            activeLevers.Remove(this);
        }

        if (FocusedLever == this)
        {
            FocusedLever = null;
        }

        if (IsServer && !string.IsNullOrEmpty(mechanismChannel))
        {
            DungeonDoor.EvaluateDoorsForChannel(mechanismChannel);
        }
    }

    private void Update()
    {
        // Smoothly animate handle rotation towards target
        if (handlePivot != null)
        {
            handlePivot.localRotation = Quaternion.Slerp(
                handlePivot.localRotation,
                targetHandleRotation,
                Time.deltaTime * 14f
            );
        }

        // Server-side timed auto-reset (for co-op coordination puzzles)
        if (IsServer && resetDelay > 0f && IsPulled.Value)
        {
            autoResetTimer -= Time.deltaTime;
            if (autoResetTimer <= 0f)
            {
                IsPulled.Value = false;
            }
        }

        // Client crosshair aim-detection and [E] interaction
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsClient)
        {
            UpdateTargeting();
        }
    }

    private void UpdateTargeting()
    {
        UpdateFocusedLever();

        if (FocusedLever == this)
        {
            if (ArmoryShopUI.Instance != null && ArmoryShopUI.Instance.IsOpen)
            {
                return;
            }

            GameObject localPlayer = GetLocalPlayerObject();
            if (localPlayer == null)
            {
                return;
            }

            RagdollController ragdoll = localPlayer.GetComponent<RagdollController>();
            if (ragdoll != null && ragdoll.IsRagdolled.Value)
            {
                return;
            }

            PlayerHealth health = localPlayer.GetComponent<PlayerHealth>();
            if (health != null && health.IsDead.Value)
            {
                return;
            }

            if (Keyboard.current != null && Keyboard.current.eKey.wasPressedThisFrame)
            {
                PullServerRpc(NetworkManager.Singleton.LocalClientId);
            }
        }
    }

    private static void UpdateFocusedLever()
    {
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsClient)
        {
            FocusedLever = null;
            return;
        }

        GameObject localPlayer = GetLocalPlayerObject();
        if (localPlayer == null)
        {
            FocusedLever = null;
            return;
        }

        Camera cam = GetActiveCamera();
        if (cam == null)
        {
            FocusedLever = null;
            return;
        }

        Ray aimRay = new Ray(cam.transform.position, cam.transform.forward);
        float maxDistance = 3.8f;
        Transform playerTransform = localPlayer.transform;

        DungeonLever targetedLever = null;

        // 1. Direct crosshair raycast
        RaycastHit[] rayHits = Physics.RaycastAll(aimRay, maxDistance, ~0, QueryTriggerInteraction.Collide);
        System.Array.Sort(rayHits, (a, b) => a.distance.CompareTo(b.distance));

        for (int i = 0; i < rayHits.Length; i++)
        {
            RaycastHit hit = rayHits[i];
            if (hit.collider == null || hit.transform.IsChildOf(playerTransform))
            {
                continue;
            }

            DungeonLever hitLever = hit.collider.GetComponentInParent<DungeonLever>();
            if (hitLever != null)
            {
                targetedLever = hitLever;
                break;
            }
            else if (!hit.collider.isTrigger)
            {
                break;
            }
        }

        // 2. Fallback spherecast for forgiving aim near lever
        if (targetedLever == null)
        {
            RaycastHit[] sphereHits = Physics.SphereCastAll(aimRay, 0.25f, maxDistance, ~0, QueryTriggerInteraction.Collide);
            System.Array.Sort(sphereHits, (a, b) => a.distance.CompareTo(b.distance));

            for (int i = 0; i < sphereHits.Length; i++)
            {
                RaycastHit hit = sphereHits[i];
                if (hit.collider == null || hit.transform.IsChildOf(playerTransform))
                {
                    continue;
                }

                DungeonLever hitLever = hit.collider.GetComponentInParent<DungeonLever>();
                if (hitLever != null)
                {
                    Vector3 toLever = hitLever.transform.position - cam.transform.position;
                    float dot = Vector3.Dot(cam.transform.forward, toLever.normalized);

                    if (dot > 0.65f)
                    {
                        targetedLever = hitLever;
                        break;
                    }
                }
                else if (!hit.collider.isTrigger)
                {
                    break;
                }
            }
        }

        FocusedLever = targetedLever;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void PullServerRpc(ulong collectorClientId)
    {
        if (NetworkManager.Singleton == null)
        {
            return;
        }

        if (!NetworkManager.Singleton.ConnectedClients.TryGetValue(collectorClientId, out NetworkClient client))
        {
            return;
        }

        if (client.PlayerObject == null)
        {
            return;
        }

        PlayerHealth playerHealth = client.PlayerObject.GetComponent<PlayerHealth>();
        if (playerHealth != null && playerHealth.IsDead.Value)
        {
            return;
        }

        float dist = Vector3.Distance(transform.position, client.PlayerObject.transform.position);
        if (dist > interactionDistance + 2.5f)
        {
            return;
        }

        if (toggleable)
        {
            IsPulled.Value = !IsPulled.Value;
        }
        else
        {
            IsPulled.Value = true;
        }

        if (resetDelay > 0f && IsPulled.Value)
        {
            autoResetTimer = resetDelay;
        }

        Debug.Log($"[DungeonLever] Lever '{leverName}' pulled by Player {collectorClientId}. State: {IsPulled.Value}");
    }

    private void OnPulledStateChanged(bool oldValue, bool newValue)
    {
        UpdateVisuals(newValue, true);
        OnLeverToggled?.Invoke(newValue);

        if (!string.IsNullOrEmpty(mechanismChannel))
        {
            OnMechanismToggled?.Invoke(mechanismChannel, newValue);

            if (IsServer)
            {
                DungeonDoor.EvaluateDoorsForChannel(mechanismChannel);
            }
        }
    }

    /// <summary>
    /// Checks if all active levers on the specified channel are currently pulled (ON).
    /// Returns total active lever count and count of pulled levers.
    /// </summary>
    public static bool AreAllLeversPulledForChannel(string channel, out int pulledCount, out int totalCount)
    {
        pulledCount = 0;
        totalCount = 0;

        if (string.IsNullOrEmpty(channel))
        {
            return false;
        }

        for (int i = 0; i < activeLevers.Count; i++)
        {
            DungeonLever lever = activeLevers[i];
            if (lever == null)
            {
                continue;
            }

            if (ChannelsOverlap(lever.MechanismChannel, channel))
            {
                totalCount++;
                if (lever.IsPulled.Value)
                {
                    pulledCount++;
                }
            }
        }

        return totalCount > 0 && pulledCount >= totalCount;
    }

    private void UpdateVisuals(bool pulled, bool playSound)
    {
        // Target handle rotation: Up (-40 deg) when off, Down (+40 deg) when pulled
        targetHandleRotation = pulled ? Quaternion.Euler(40f, 0f, 0f) : Quaternion.Euler(-40f, 0f, 0f);

        // Update status light color
        if (statusLightRenderer != null)
        {
            Color lightCol = pulled ? activeColor : inactiveColor;
            MaterialHelper.ApplyMaterial(statusLightRenderer, lightCol);
        }
    }

    private void OnGUI()
    {
        if (FocusedLever != this)
        {
            return;
        }

        if (ArmoryShopUI.Instance != null && ArmoryShopUI.Instance.IsOpen)
        {
            return;
        }

        Camera cam = GetActiveCamera();
        if (cam == null)
        {
            return;
        }

        Color accentColor = IsPulled.Value ? activeColor : new Color(0.2f, 0.85f, 1f);

        int pulled = 0;
        int total = 0;
        bool hasMultiLevers = false;
        if (!string.IsNullOrEmpty(mechanismChannel))
        {
            AreAllLeversPulledForChannel(mechanismChannel, out pulled, out total);
            hasMultiLevers = total > 1;
        }

        // 1. Floating 3D world tag
        Vector3 worldPoint = transform.position + Vector3.up * 0.42f;
        Vector3 screenPos = cam.WorldToScreenPoint(worldPoint);
        if (screenPos.z > 0f)
        {
            float tagX = screenPos.x;
            float tagY = Screen.height - screenPos.y;

            GUIStyle tagStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                alignment = TextAnchor.MiddleCenter,
                fontStyle = FontStyle.Bold,
                wordWrap = false
            };
            tagStyle.normal.textColor = accentColor;

            string statusTag = IsPulled.Value ? "ACTIVE" : "READY";
            if (hasMultiLevers)
            {
                statusTag = $"{statusTag} ({pulled}/{total} ACTIVATED)";
            }
            GUI.Label(new Rect(tagX - 160f, tagY - 12f, 320f, 24f), $"{leverName} [{statusTag}]", tagStyle);
        }

        // 2. Centered HUD action prompt
        string multiInfo = hasMultiLevers ? $"  ({pulled}/{total} ACTIVATED)" : "";
        string actionText = IsPulled.Value ? $"[E] RESET {leverName.ToUpper()}{multiInfo}" : $"[E] PULL {leverName.ToUpper()}{multiInfo}";
        GUIStyle promptStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 13,
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            wordWrap = true
        };
        promptStyle.normal.textColor = new Color(1f, 0.95f, 0.75f);

        Rect promptRect = GameHUD.ComputeCenteredBoxRect(actionText, promptStyle, 260f, Screen.height * 0.5f + 48f, 32f, 12f, 34f);
        DrawPromptRect(promptRect, new Color(0.06f, 0.08f, 0.12f, 0.92f));
        DrawPromptRect(new Rect(promptRect.x - 1f, promptRect.y - 1f, promptRect.width + 2f, 2f), accentColor);

        GUI.Label(promptRect, actionText, promptStyle);
    }

    private static void DrawPromptRect(Rect rect, Color color)
    {
        if (promptTexture == null)
        {
            promptTexture = new Texture2D(1, 1);
            promptTexture.SetPixel(0, 0, Color.white);
            promptTexture.Apply();
        }

        Color prev = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(rect, promptTexture);
        GUI.color = prev;
    }

    private static Camera GetActiveCamera()
    {
        PlayerController[] pcs = FindObjectsByType<PlayerController>(FindObjectsInactive.Exclude);
        for (int i = 0; i < pcs.Length; i++)
        {
            if (pcs[i] != null && pcs[i].IsOwner)
            {
                Camera playerCam = pcs[i].GetComponentInChildren<Camera>();
                if (playerCam != null && playerCam.isActiveAndEnabled)
                {
                    return playerCam;
                }
            }
        }

        Camera main = Camera.main;
        if (main != null && main.isActiveAndEnabled)
        {
            return main;
        }

        return Camera.allCamerasCount > 0 ? Camera.allCameras[0] : null;
    }

    private static GameObject GetLocalPlayerObject()
    {
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.LocalClient != null)
        {
            NetworkObject netObj = NetworkManager.Singleton.LocalClient.PlayerObject;
            if (netObj != null)
            {
                return netObj.gameObject;
            }
        }

        PlayerController[] pcs = FindObjectsByType<PlayerController>(FindObjectsInactive.Exclude);
        for (int i = 0; i < pcs.Length; i++)
        {
            if (pcs[i] != null && pcs[i].IsOwner)
            {
                return pcs[i].gameObject;
            }
        }

        return null;
    }

    /// <summary>
    /// Constructs procedural industrial lever meshes if not already assigned.
    /// Allows creating functional levers directly from code without manual modeling.
    /// </summary>
    public void EnsureComponentsAndVisuals()
    {
        // Collider for raycast targeting
        BoxCollider box = GetComponent<BoxCollider>();
        if (box == null)
        {
            box = gameObject.AddComponent<BoxCollider>();
        }
        box.size = new Vector3(0.5f, 0.65f, 0.45f);
        box.center = new Vector3(0f, 0f, 0.15f);

        // 1. Base Plate
        Transform baseTr = transform.Find("BasePlate");
        if (baseTr == null)
        {
            GameObject baseObj = GameObject.CreatePrimitive(PrimitiveType.Cube);
            baseObj.name = "BasePlate";
            baseObj.transform.parent = transform;
            baseObj.transform.localPosition = Vector3.zero;
            baseObj.transform.localRotation = Quaternion.identity;
            baseObj.transform.localScale = new Vector3(0.4f, 0.55f, 0.12f);

            Destroy(baseObj.GetComponent<Collider>());
            Renderer rend = baseObj.GetComponent<Renderer>();
            if (rend != null)
            {
                MaterialHelper.ApplyMaterial(rend, new Color(0.22f, 0.22f, 0.25f));
            }
        }

        // 2. Status Light
        Transform lightTr = transform.Find("StatusLight");
        if (lightTr == null)
        {
            GameObject lightObj = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            lightObj.name = "StatusLight";
            lightObj.transform.parent = transform;
            lightObj.transform.localPosition = new Vector3(0f, 0.2f, 0.07f);
            lightObj.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            lightObj.transform.localScale = new Vector3(0.08f, 0.02f, 0.08f);

            Destroy(lightObj.GetComponent<Collider>());
            statusLightRenderer = lightObj.GetComponent<Renderer>();
            if (statusLightRenderer != null)
            {
                MaterialHelper.ApplyMaterial(statusLightRenderer, inactiveColor);
            }
        }
        else
        {
            statusLightRenderer = lightTr.GetComponent<Renderer>();
        }

        // 3. Handle Pivot & Stick
        Transform pivotTr = transform.Find("HandlePivot");
        if (pivotTr == null)
        {
            GameObject pivotObj = new GameObject("HandlePivot");
            pivotObj.transform.parent = transform;
            pivotObj.transform.localPosition = new Vector3(0f, -0.05f, 0.07f);
            pivotObj.transform.localRotation = Quaternion.Euler(-40f, 0f, 0f);
            handlePivot = pivotObj.transform;

            // Lever Arm Rod
            GameObject rod = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            rod.name = "Rod";
            rod.transform.parent = handlePivot;
            rod.transform.localPosition = new Vector3(0f, 0.14f, 0f);
            rod.transform.localRotation = Quaternion.identity;
            rod.transform.localScale = new Vector3(0.045f, 0.14f, 0.045f);

            Destroy(rod.GetComponent<Collider>());
            Renderer rodRend = rod.GetComponent<Renderer>();
            if (rodRend != null)
            {
                MaterialHelper.ApplyMaterial(rodRend, new Color(0.6f, 0.62f, 0.65f));
            }

            // Knob / Grip Ball
            GameObject knob = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            knob.name = "Knob";
            knob.transform.parent = handlePivot;
            knob.transform.localPosition = new Vector3(0f, 0.28f, 0f);
            knob.transform.localRotation = Quaternion.identity;
            knob.transform.localScale = new Vector3(0.11f, 0.11f, 0.11f);

            Destroy(knob.GetComponent<Collider>());
            Renderer knobRend = knob.GetComponent<Renderer>();
            if (knobRend != null)
            {
                MaterialHelper.ApplyMaterial(knobRend, new Color(1f, 0.75f, 0.1f)); // Industrial Yellow
            }
        }
        else
        {
            handlePivot = pivotTr;
        }

        targetHandleRotation = Quaternion.Euler(-40f, 0f, 0f);
    }
}
