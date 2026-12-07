using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Networked security blast door.
/// Linked to levers via mechanism channels (e.g. "MainHall_NorthGate").
/// When the linked lever is pulled, the door slides open, enabling passages and NavMesh navigation.
/// When the lever is reset or door is closed, it slides shut and carves a NavMeshObstacle,
/// blocking players, monsters, and projectiles.
/// </summary>
public class DungeonDoor : NetworkBehaviour
{
    [Header("Door Settings")]
    [SerializeField] private string doorName = "Security Blast Door";
    [Tooltip("Mechanism channel(s) listening for levers (supports single channel or comma-separated channels).")]
    [SerializeField] private string mechanismChannel = "";
    [SerializeField] private int requiredLevers = 0; // 0 = require all linked levers on this channel (e.g. 2 of 2)
    [Tooltip("If enabled, this door starts OPEN and closes when its linked lever(s) are activated.")]
    [SerializeField] private bool startsOpen = false;
    [Tooltip("If enabled, once triggered by linked lever(s), this door latches in its triggered state (e.g. Big Door stays open even after players un-flick booth levers).")]
    [SerializeField] private bool latchOnceTriggered = false;
    [SerializeField] private float slideSpeed = 3.6f;
    [SerializeField] private Vector3 openLocalOffset = new Vector3(0f, 3.4f, 0f);

    [Header("Visual Parts")]
    [SerializeField] private Transform doorPanel;
    [SerializeField] private Renderer statusLightRenderer;
    [SerializeField] private Color openColor = new Color(0.2f, 1f, 0.2f);
    [SerializeField] private Color closedColor = new Color(1f, 0.2f, 0.2f);

    [Header("Navigation & Physics")]
    [SerializeField] private NavMeshObstacle navObstacle;
    [SerializeField] private AudioSource audioSource;

    public string MechanismChannel
    {
        get
        {
            return mechanismChannel;
        }
    }

    public string DoorName
    {
        get
        {
            return doorName;
        }
    }

    public bool StartsOpen
    {
        get
        {
            return startsOpen;
        }
    }

    public bool LatchOnceTriggered
    {
        get
        {
            return latchOnceTriggered;
        }
    }

    public int RequiredLevers
    {
        get
        {
            return requiredLevers;
        }
    }

    public void SetRequiredLevers(int count)
    {
        requiredLevers = count;
        if (IsServer && IsSpawned)
        {
            netRequiredLevers.Value = requiredLevers;
            ReevaluateStateServer();
        }
    }

    public void SetMechanismChannel(string channel)
    {
        mechanismChannel = channel;
        if (IsServer && IsSpawned)
        {
            netMechanismChannel.Value = mechanismChannel ?? "";
            ReevaluateStateServer();
        }
    }

    public void SetStartsOpen(bool startOpen)
    {
        startsOpen = startOpen;
        if (!Application.isPlaying)
        {
            ApplyImmediateVisualState(startsOpen);
        }
        else if (IsServer && IsSpawned)
        {
            netStartsOpen.Value = startsOpen;
            if (!string.IsNullOrEmpty(mechanismChannel))
            {
                ReevaluateStateServer();
            }
            else
            {
                IsOpen.Value = startsOpen;
            }
        }
    }

    public void SetLatchOnceTriggered(bool latch)
    {
        latchOnceTriggered = latch;
        if (IsServer && IsSpawned)
        {
            netLatchOnceTriggered.Value = latchOnceTriggered;
            ReevaluateStateServer();
        }
    }

    public void Configure(string name, string channel, bool startOpen, int leversNeeded = 0, bool latchTriggered = false)
    {
        doorName = name;
        mechanismChannel = channel;
        startsOpen = startOpen;
        requiredLevers = leversNeeded;
        latchOnceTriggered = latchTriggered;

        if (!Application.isPlaying)
        {
            ApplyImmediateVisualState(startsOpen);
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        activeDoors.Clear();
        FocusedDoor = null;
        promptTexture = null;
    }

    public NetworkVariable<bool> IsOpen = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private readonly NetworkVariable<FixedString64Bytes> netDoorName = new NetworkVariable<FixedString64Bytes>(
        "Security Blast Door",
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private readonly NetworkVariable<FixedString128Bytes> netMechanismChannel = new NetworkVariable<FixedString128Bytes>(
        "",
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private readonly NetworkVariable<bool> netStartsOpen = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private readonly NetworkVariable<bool> netLatchOnceTriggered = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private readonly NetworkVariable<int> netRequiredLevers = new NetworkVariable<int>(
        0,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    /// <summary>The door currently targeted by the local player's crosshair.</summary>
    public static DungeonDoor FocusedDoor
    {
        get;
        private set;
    }

    private static readonly List<DungeonDoor> activeDoors = new List<DungeonDoor>();
    private static Texture2D promptTexture;
    private Vector3 targetLocalPosition;
    private bool hasLatchedTriggered;

    private void Awake()
    {
        EnsureComponentsAndVisuals();
        if (!Application.isPlaying)
        {
            ApplyImmediateVisualState(startsOpen);
        }
    }

    private void OnValidate()
    {
        if (!Application.isPlaying)
        {
            ApplyImmediateVisualState(startsOpen);
        }
    }

    public override void OnNetworkSpawn()
    {
        EnsureComponentsAndVisuals();

        if (!activeDoors.Contains(this))
        {
            activeDoors.Add(this);
        }

        hasLatchedTriggered = false;

        if (IsServer)
        {
            netDoorName.Value = doorName ?? "";
            netMechanismChannel.Value = mechanismChannel ?? "";
            netStartsOpen.Value = startsOpen;
            netLatchOnceTriggered.Value = latchOnceTriggered;
            netRequiredLevers.Value = requiredLevers;

            if (!string.IsNullOrEmpty(mechanismChannel))
            {
                ReevaluateStateServer();
            }
            else
            {
                IsOpen.Value = startsOpen;
            }
        }
        else
        {
            SyncConfigFromNetworkVariables();
            netDoorName.OnValueChanged += OnNetNameChanged;
            netMechanismChannel.OnValueChanged += OnNetChannelChanged;
            netStartsOpen.OnValueChanged += OnNetBoolConfigChanged;
            netLatchOnceTriggered.OnValueChanged += OnNetBoolConfigChanged;
            netRequiredLevers.OnValueChanged += OnNetIntConfigChanged;
        }

        IsOpen.OnValueChanged += OnOpenStateChanged;
        DungeonLever.OnMechanismToggled += HandleMechanismToggled;

        ApplyImmediateVisualState(IsOpen.Value);
    }

    private void SyncConfigFromNetworkVariables()
    {
        string syncedName = netDoorName.Value.ToString();
        if (!string.IsNullOrEmpty(syncedName))
        {
            doorName = syncedName;
        }

        mechanismChannel = netMechanismChannel.Value.ToString();
        startsOpen = netStartsOpen.Value;
        latchOnceTriggered = netLatchOnceTriggered.Value;
        requiredLevers = netRequiredLevers.Value;
    }

    private void OnNetNameChanged(FixedString64Bytes prev, FixedString64Bytes curr)
    {
        SyncConfigFromNetworkVariables();
    }

    private void OnNetChannelChanged(FixedString128Bytes prev, FixedString128Bytes curr)
    {
        SyncConfigFromNetworkVariables();
    }

    private void OnNetBoolConfigChanged(bool prev, bool curr)
    {
        SyncConfigFromNetworkVariables();
    }

    private void OnNetIntConfigChanged(int prev, int curr)
    {
        SyncConfigFromNetworkVariables();
    }

    public override void OnNetworkDespawn()
    {
        IsOpen.OnValueChanged -= OnOpenStateChanged;
        netDoorName.OnValueChanged -= OnNetNameChanged;
        netMechanismChannel.OnValueChanged -= OnNetChannelChanged;
        netStartsOpen.OnValueChanged -= OnNetBoolConfigChanged;
        netLatchOnceTriggered.OnValueChanged -= OnNetBoolConfigChanged;
        netRequiredLevers.OnValueChanged -= OnNetIntConfigChanged;
        DungeonLever.OnMechanismToggled -= HandleMechanismToggled;

        if (activeDoors.Contains(this))
        {
            activeDoors.Remove(this);
        }

        if (FocusedDoor == this)
        {
            FocusedDoor = null;
        }
    }

    public override void OnDestroy()
    {
        base.OnDestroy();

        DungeonLever.OnMechanismToggled -= HandleMechanismToggled;

        if (activeDoors.Contains(this))
        {
            activeDoors.Remove(this);
        }

        if (FocusedDoor == this)
        {
            FocusedDoor = null;
        }
    }

    private void HandleMechanismToggled(string channel, bool isPulled)
    {
        if (!IsServer)
        {
            return;
        }

        if (string.IsNullOrEmpty(mechanismChannel) || string.IsNullOrEmpty(channel))
        {
            return;
        }

        if (DungeonLever.ChannelsOverlap(mechanismChannel, channel))
        {
            ReevaluateStateServer();
        }
    }

    /// <summary>
    /// Evaluates whether this door should be open based on all linked levers on its mechanismChannel.
    /// If requiredLevers == 0, ALL linked levers on the channel must be pulled simultaneously (e.g. 2 of 2).
    /// If requiredLevers > 0, at least that many levers must be pulled.
    /// Doors configured with startsOpen=true invert this behavior: they start OPEN and CLOSE when activated.
    /// </summary>
    public void ReevaluateStateServer()
    {
        if (!IsServer || string.IsNullOrEmpty(mechanismChannel))
        {
            return;
        }

        DungeonLever.AreAllLeversPulledForChannel(mechanismChannel, out int pulledCount, out int totalCount);
        int needed = requiredLevers > 0 ? requiredLevers : totalCount;
        bool activated = totalCount > 0 && pulledCount >= needed;

        if (latchOnceTriggered)
        {
            if (activated)
            {
                hasLatchedTriggered = true;
            }
            activated = hasLatchedTriggered;
        }

        bool shouldOpen = startsOpen ? !activated : activated;

        if (IsOpen.Value != shouldOpen)
        {
            IsOpen.Value = shouldOpen;
            Debug.Log($"[DungeonDoor] Door '{doorName}' (Channel: {mechanismChannel}, StartsOpen={startsOpen}) state updated: {pulledCount}/{totalCount} levers ON (needed {needed}). Open={shouldOpen}");
        }
    }

    /// <summary>
    /// Static notification invoked whenever any lever on the specified channel(s) changes state, spawns, or despawns.
    /// </summary>
    public static void EvaluateDoorsForChannel(string channel)
    {
        if (string.IsNullOrEmpty(channel))
        {
            return;
        }

        for (int i = 0; i < activeDoors.Count; i++)
        {
            DungeonDoor door = activeDoors[i];
            if (door != null && DungeonLever.ChannelsOverlap(door.MechanismChannel, channel))
            {
                door.ReevaluateStateServer();
            }
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void ToggleDoorServerRpc()
    {
        if (!IsServer)
        {
            return;
        }

        IsOpen.Value = !IsOpen.Value;
    }

    public void SetDoorOpenServer(bool open)
    {
        if (IsServer)
        {
            IsOpen.Value = open;
        }
    }

    private void OnOpenStateChanged(bool previous, bool current)
    {
        UpdateVisualsAndObstacle(current, true);
    }

    private void ApplyImmediateVisualState(bool open)
    {
        UpdateVisualsAndObstacle(open, false);
        if (doorPanel != null)
        {
            doorPanel.localPosition = targetLocalPosition;
        }
    }

    private void UpdateVisualsAndObstacle(bool open, bool playSound)
    {
        targetLocalPosition = open ? openLocalOffset : Vector3.zero;

        if (statusLightRenderer != null)
        {
            MaterialHelper.ApplyMaterial(statusLightRenderer, open ? openColor : closedColor);
        }

        if (navObstacle != null)
        {
            // When door is open, disable obstacle so AI paths freely
            // When door is closed, enable obstacle carving to block pathfinding
            navObstacle.carving = !open;
            navObstacle.enabled = !open;
        }

        if (playSound)
        {
            PlayDoorSound(open);
        }
    }

    private void Update()
    {
        // Smoothly slide the door panel between closed and open positions
        if (doorPanel != null)
        {
            doorPanel.localPosition = Vector3.MoveTowards(
                doorPanel.localPosition,
                targetLocalPosition,
                slideSpeed * Time.deltaTime
            );
        }

        // Crosshair focus detection for HUD interaction prompt
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsClient)
        {
            UpdateFocusedDoor();
        }
    }

    private static void UpdateFocusedDoor()
    {
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsClient)
        {
            FocusedDoor = null;
            return;
        }

        GameObject localPlayer = GetLocalPlayerObject();
        if (localPlayer == null)
        {
            FocusedDoor = null;
            return;
        }

        Camera cam = GetActiveCamera();
        if (cam == null)
        {
            FocusedDoor = null;
            return;
        }

        Ray aimRay = new Ray(cam.transform.position, cam.transform.forward);
        float maxDistance = 4.2f;
        Transform playerTransform = localPlayer.transform;

        RaycastHit[] hits = Physics.RaycastAll(aimRay, maxDistance, ~0, QueryTriggerInteraction.Collide);
        System.Array.Sort(hits, (a, b) =>
        {
            return a.distance.CompareTo(b.distance);
        });

        for (int i = 0; i < hits.Length; i++)
        {
            RaycastHit hit = hits[i];
            if (hit.collider == null || hit.transform.IsChildOf(playerTransform))
            {
                continue;
            }

            DungeonDoor door = hit.collider.GetComponentInParent<DungeonDoor>();
            if (door != null && activeDoors.Contains(door))
            {
                FocusedDoor = door;
                return;
            }

            // If we hit an opaque obstacle that isn't a door, stop line of sight
            if (!hit.collider.isTrigger)
            {
                break;
            }
        }

        // Proximity cone fallback
        DungeonDoor bestDoor = null;
        float bestDot = 0.65f;

        for (int i = 0; i < activeDoors.Count; i++)
        {
            DungeonDoor candidate = activeDoors[i];
            if (candidate == null)
            {
                continue;
            }

            Vector3 toDoor = candidate.transform.position - cam.transform.position;
            float dist = toDoor.magnitude;
            if (dist > maxDistance)
            {
                continue;
            }

            float dot = Vector3.Dot(cam.transform.forward, toDoor.normalized);
            if (dot > bestDot)
            {
                bestDot = dot;
                bestDoor = candidate;
            }
        }

        FocusedDoor = bestDoor;
    }

    private void OnGUI()
    {
        if (FocusedDoor != this)
        {
            return;
        }

        if (ArmoryShopUI.Instance != null && ArmoryShopUI.Instance.IsOpen)
        {
            return;
        }

        DrawInteractionPrompt();
    }

    private void DrawInteractionPrompt()
    {
        string statusText;
        Color textColor;

        if (IsOpen.Value)
        {
            if (latchOnceTriggered && !startsOpen)
            {
                statusText = $"{doorName.ToUpper()} [PERMANENTLY UNLOCKED / OPEN]";
                textColor = new Color(0.3f, 1f, 0.4f);
            }
            else if (startsOpen && !string.IsNullOrEmpty(mechanismChannel))
            {
                statusText = $"{doorName.ToUpper()} [OPEN // CLOSES ON LEVER: {mechanismChannel.ToUpper()}]";
                textColor = new Color(0.3f, 1f, 0.7f);
            }
            else
            {
                statusText = $"{doorName.ToUpper()} [UNLOCKED / OPEN]";
                textColor = new Color(0.3f, 1f, 0.4f);
            }
        }
        else
        {
            if (!string.IsNullOrEmpty(mechanismChannel))
            {
                int pulled = 0;
                int total = 0;
                DungeonLever.AreAllLeversPulledForChannel(mechanismChannel, out pulled, out total);
                int needed = requiredLevers > 0 ? requiredLevers : total;

                if (startsOpen)
                {
                    if (latchOnceTriggered)
                    {
                        statusText = $"{doorName.ToUpper()} [PERMANENTLY SEALED]";
                    }
                    else
                    {
                        statusText = total > 1
                            ? $"[SEALED BY LEVERS] RESET LEVER TO OPEN: ({pulled}/{needed} ACTIVE)"
                            : $"[SEALED BY LEVER] RESET LEVER TO OPEN: {mechanismChannel.ToUpper()}";
                    }
                    textColor = new Color(1f, 0.55f, 0.25f);
                }
                else if (total > 1)
                {
                    statusText = $"[SECURITY LOCK] REQUIRES BOTH LEVERS: ({pulled}/{needed} ACTIVATED)";
                    textColor = pulled > 0 ? new Color(1f, 0.85f, 0.2f) : new Color(1f, 0.35f, 0.3f);
                }
                else
                {
                    statusText = $"[LOCKED] LINKED TO LEVER: {mechanismChannel.ToUpper()}";
                    textColor = new Color(1f, 0.4f, 0.3f);
                }
            }
            else
            {
                statusText = $"{doorName.ToUpper()} [CLOSED / LOCKED]";
                textColor = new Color(1f, 0.3f, 0.3f);
            }
        }

        GUIStyle style = new GUIStyle(GUI.skin.label)
        {
            fontSize = 13,
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            wordWrap = true
        };
        style.normal.textColor = textColor;

        Rect promptRect = GameHUD.ComputeCenteredBoxRect(statusText, style, 320f, Screen.height * 0.5f + 55f, 32f, 12f, 36f);
        DrawPromptRect(promptRect, new Color(0.05f, 0.05f, 0.08f, 0.92f));
        DrawPromptRect(new Rect(promptRect.x - 1f, promptRect.y - 1f, promptRect.width + 2f, 2f), textColor);
        GUI.Label(promptRect, statusText, style);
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

    private void PlayDoorSound(bool open)
    {
        if (audioSource == null)
        {
            audioSource = GetComponent<AudioSource>();
        }

        if (audioSource != null)
        {
            audioSource.pitch = open ? 1.05f : 0.85f;
            audioSource.Play();
        }
    }

    /// <summary>
    /// Builds and verifies all physical sub-objects (posts, frame lintel, sliding door slab,
    /// status light, colliders, and NavMeshObstacle).
    /// </summary>
    public void EnsureComponentsAndVisuals()
    {
        // 1. AudioSource
        if (audioSource == null)
        {
            audioSource = GetComponent<AudioSource>();
            if (audioSource == null)
            {
                audioSource = gameObject.AddComponent<AudioSource>();
                audioSource.playOnAwake = false;
                audioSource.spatialBlend = 1f;
                audioSource.minDistance = 3f;
                audioSource.maxDistance = 22f;
                audioSource.rolloffMode = AudioRolloffMode.Linear;
            }
        }

        // 2. NavMeshObstacle on root
        if (navObstacle == null)
        {
            navObstacle = GetComponent<NavMeshObstacle>();
            if (navObstacle == null)
            {
                navObstacle = gameObject.AddComponent<NavMeshObstacle>();
            }
            navObstacle.shape = NavMeshObstacleShape.Box;
            navObstacle.size = new Vector3(3.4f, 3.8f, 0.6f);
            navObstacle.center = new Vector3(0f, 1.9f, 0f);
            navObstacle.carving = !startsOpen;
            navObstacle.enabled = !startsOpen;
        }

        // 3. Frame Posts & Lintel
        Transform frame = transform.Find("DoorFrame");
        if (frame == null)
        {
            GameObject frameObj = new GameObject("DoorFrame");
            frameObj.transform.parent = transform;
            frameObj.transform.localPosition = Vector3.zero;
            frameObj.transform.localRotation = Quaternion.identity;
            frame = frameObj.transform;

            Color frameCol = new Color(0.22f, 0.22f, 0.25f);

            // Left Post
            CreateCubePrimitive(frame, "Post_Left", new Vector3(-1.7f, 1.9f, 0f), new Vector3(0.35f, 3.8f, 0.5f), frameCol);
            // Right Post
            CreateCubePrimitive(frame, "Post_Right", new Vector3(1.7f, 1.9f, 0f), new Vector3(0.35f, 3.8f, 0.5f), frameCol);
            // Top Lintel
            CreateCubePrimitive(frame, "Lintel_Top", new Vector3(0f, 3.75f, 0f), new Vector3(3.75f, 0.45f, 0.55f), frameCol);
        }

        // 4. Sliding Door Panel
        if (doorPanel == null)
        {
            Transform existingPanel = transform.Find("SlidingPanel");
            if (existingPanel != null)
            {
                doorPanel = existingPanel;
            }
            else
            {
                GameObject panelObj = new GameObject("SlidingPanel");
                panelObj.transform.parent = transform;
                panelObj.transform.localPosition = Vector3.zero;
                panelObj.transform.localRotation = Quaternion.identity;
                doorPanel = panelObj.transform;

                // Main heavy door slab
                Color doorMetalCol = new Color(0.35f, 0.34f, 0.36f);
                GameObject slab = CreateCubePrimitive(
                    doorPanel,
                    "DoorSlab",
                    new Vector3(0f, 1.7f, 0f),
                    new Vector3(3.1f, 3.4f, 0.24f),
                    doorMetalCol
                );

                // Add BoxCollider for physical bullet/player/monster collision
                BoxCollider slabCol = slab.GetComponent<BoxCollider>();
                if (slabCol == null)
                {
                    slabCol = slab.AddComponent<BoxCollider>();
                }
                slabCol.isTrigger = false;

                // Center hazard band decoration
                Color hazardCol = new Color(0.85f, 0.65f, 0.12f);
                CreateCubePrimitive(
                    doorPanel,
                    "HazardBand",
                    new Vector3(0f, 1.7f, 0f),
                    new Vector3(2.8f, 0.35f, 0.27f),
                    hazardCol
                );
            }
        }

        // 5. Status Light
        if (statusLightRenderer == null)
        {
            Transform existingLight = transform.Find("StatusLight");
            if (existingLight != null)
            {
                statusLightRenderer = existingLight.GetComponent<Renderer>();
            }
            else
            {
                GameObject lightObj = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                lightObj.name = "StatusLight";
                lightObj.transform.parent = transform;
                lightObj.transform.localPosition = new Vector3(0f, 3.5f, -0.28f);
                lightObj.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                lightObj.transform.localScale = new Vector3(0.25f, 0.06f, 0.25f);

                Collider col = lightObj.GetComponent<Collider>();
                if (col != null)
                {
                    DestroyImmediate(col);
                }

                statusLightRenderer = lightObj.GetComponent<Renderer>();
                if (statusLightRenderer != null)
                {
                    MaterialHelper.ApplyMaterial(statusLightRenderer, startsOpen ? openColor : closedColor);
                }
            }
        }
    }

    private static GameObject CreateCubePrimitive(Transform parent, string name, Vector3 pos, Vector3 scale, Color color)
    {
        GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cube.name = name;
        cube.transform.parent = parent;
        cube.transform.localPosition = pos;
        cube.transform.localRotation = Quaternion.identity;
        cube.transform.localScale = scale;

        Renderer rend = cube.GetComponent<Renderer>();
        if (rend != null)
        {
            MaterialHelper.ApplyMaterial(rend, color);
        }

        return cube;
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

    private static Camera GetActiveCamera()
    {
        Camera mainCam = Camera.main;
        if (mainCam != null && mainCam.isActiveAndEnabled)
        {
            return mainCam;
        }

        Camera[] cams = FindObjectsByType<Camera>(FindObjectsInactive.Exclude);
        for (int i = 0; i < cams.Length; i++)
        {
            if (cams[i] != null && cams[i].isActiveAndEnabled)
            {
                return cams[i];
            }
        }

        return null;
    }
}
