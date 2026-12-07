using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// First-person player controller using Rigidbody-based movement.
/// Rigidbody allows seamless ragdoll transitions — when ragdolled,
/// physics takes over; when recovered, player regains control.
/// Only processes input on the owning client.
/// Supports walking, sprinting, jumping with input buffering, and air control.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public class PlayerController : NetworkBehaviour
{
    [Header("Movement")]
    [SerializeField] private float moveSpeed = 6f;
    [SerializeField] private float sprintMultiplier = 1.5f;
    [SerializeField] private float airAcceleration = 25f;

    [Header("Jumping")]
    [SerializeField] private float jumpForce = 5.5f;
    [SerializeField] private float jumpCooldown = 0.2f;
    [SerializeField] private LayerMask groundMask = ~0;

    [Header("Look")]
    [SerializeField] private float lookSensitivity = 0.15f;
    [SerializeField] private float maxLookAngle = 85f;

    [Header("References")]
    [SerializeField] private Transform cameraHolder;

    [Header("First Person Visuals")]
    [Tooltip("If true, the local player's body mesh is hidden from their own camera (ShadowsOnly). If false, the body mesh is visible to the player.")]
    [SerializeField] private bool hideBodyFromOwner = false;

    public bool HideBodyFromOwner
    {
        get
        {
            return hideBodyFromOwner;
        }
        set
        {
            hideBodyFromOwner = value;
            ApplyBodyVisibility();
        }
    }

    public NetworkVariable<float> CameraPitch = new NetworkVariable<float>(
        0f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Owner
    );

    public NetworkVariable<bool> IsReadyToDive = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void SetReadyServerRpc(bool ready)
    {
        IsReadyToDive.Value = ready;
        Debug.Log($"[PlayerController] Player {OwnerClientId} Ready state set to {ready}");
    }

    public bool IsGrounded
    {
        get
        {
            return CheckGrounded();
        }
    }

    private Rigidbody rb;
    private RagdollController ragdollController;
    private Camera playerCamera;
    private AudioListener audioListener;
    private float xRotation;
    private float currentYaw;
    private Vector2Int lastScreenSize;
    private int skipLookFrames;

    private float jumpBufferTimer;
    private float jumpCooldownTimer;
    private readonly RaycastHit[] groundHits = new RaycastHit[8];

    private Vector3 wallContactNormal = Vector3.zero;
    private bool hasWallContact = false;

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        ragdollController = GetComponent<RagdollController>();
        playerCamera = GetComponentInChildren<Camera>();
        audioListener = GetComponentInChildren<AudioListener>();
        currentYaw = transform.eulerAngles.y;
        lastScreenSize = new Vector2Int(Screen.width, Screen.height);

        // Ensure first-person viewmodel and ranged combat modules exist
        if (GetComponent<FirstPersonViewmodel>() == null)
        {
            gameObject.AddComponent<FirstPersonViewmodel>();
        }

        if (GetComponent<PlayerRangedCombat>() == null)
        {
            gameObject.AddComponent<PlayerRangedCombat>();
        }

        // Respect manual/custom colliders if already configured; only auto-setup CharacterMeshCollider if none exist
        CharacterMeshCollider meshColGen = GetComponent<CharacterMeshCollider>();
        bool hasRootCustomCollider = GetComponent<CapsuleCollider>() != null ||
                                     GetComponent<BoxCollider>() != null ||
                                     GetComponent<SphereCollider>() != null;

        if (meshColGen != null)
        {
            meshColGen.EnsureColliderReady(evaluateIdleAnimator: false);
        }
        else if (!hasRootCustomCollider)
        {
            Collider[] existingCols = GetComponentsInChildren<Collider>(true);
            bool hasExistingCollider = false;
            if (existingCols != null)
            {
                for (int i = 0; i < existingCols.Length; i++)
                {
                    if (existingCols[i] != null && !existingCols[i].isTrigger)
                    {
                        hasExistingCollider = true;
                        break;
                    }
                }
            }

            if (!hasExistingCollider)
            {
                meshColGen = gameObject.AddComponent<CharacterMeshCollider>();
                meshColGen.EnsureColliderReady(evaluateIdleAnimator: false);
            }
        }

        // Apply zero-friction PhysicsMaterial across all fitted character colliders to avoid wall snagging
        Collider[] cols = GetComponentsInChildren<Collider>(true);
        if (cols != null && cols.Length > 0)
        {
            PhysicsMaterial frictionless = new PhysicsMaterial("PlayerFrictionless")
            {
                dynamicFriction = 0f,
                staticFriction = 0f,
                frictionCombine = PhysicsMaterialCombine.Minimum,
                bounciness = 0f,
                bounceCombine = PhysicsMaterialCombine.Minimum
            };

            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] != null && !cols[i].isTrigger && cols[i].sharedMaterial == null)
                {
                    cols[i].material = frictionless;
                }
            }
        }
    }

    public override void OnNetworkSpawn()
    {
        CameraPitch.OnValueChanged += OnCameraPitchChanged;
        ApplyBodyVisibility();

        if (!IsOwner)
        {
            // Apply current pitch from network on spawn
            if (cameraHolder != null)
            {
                cameraHolder.localRotation = Quaternion.Euler(CameraPitch.Value, 0f, 0f);
            }

            // Disable camera and audio on non-owner instances
            if (playerCamera != null)
            {
                playerCamera.enabled = false;
            }
            if (audioListener != null)
            {
                audioListener.enabled = false;
            }

            // Non-owners are moved purely by NetworkTransform, so disable local physics
            if (rb != null)
            {
                rb.isKinematic = true;
            }
            return;
        }

        currentYaw = transform.eulerAngles.y;
        lastScreenSize = new Vector2Int(Screen.width, Screen.height);
        skipLookFrames = 3;

        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;

        // Reset camera locally to first-person view
        if (playerCamera != null)
        {
            playerCamera.transform.localPosition = Vector3.zero;
            playerCamera.transform.localRotation = Quaternion.identity;
            playerCamera.enabled = true;
            playerCamera.tag = "MainCamera";
            playerCamera.backgroundColor = Color.black;
            playerCamera.clearFlags = CameraClearFlags.SolidColor;
        }

        // Deactivate scene static camera so player's camera is the active viewpoint
        Camera[] sceneCameras = FindObjectsByType<Camera>(FindObjectsInactive.Exclude);
        foreach (Camera cam in sceneCameras)
        {
            if (cam != null && cam != playerCamera && cam.transform.parent != transform)
            {
                cam.gameObject.SetActive(false);
            }
        }

        // Configure local body visibility for camera
        ApplyBodyVisibility();

        // Set up rigidbody for FPS movement on owner
        if (rb != null)
        {
            rb.isKinematic = false;
            rb.freezeRotation = true;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.linearDamping = 0f; // Zero damping so gravity and jumping are crisp and realistic
        }

        GameSettings.OnSettingsChanged -= ApplyUserSettings;
        GameSettings.OnSettingsChanged += ApplyUserSettings;
        ApplyUserSettings();
    }

    public override void OnNetworkDespawn()
    {
        CameraPitch.OnValueChanged -= OnCameraPitchChanged;
        GameSettings.OnSettingsChanged -= ApplyUserSettings;

        if (IsOwner)
        {
            Camera[] sceneCameras = FindObjectsByType<Camera>(FindObjectsInactive.Include);
            foreach (Camera cam in sceneCameras)
            {
                if (cam != null && cam != playerCamera && cam.gameObject.name == "Main Camera")
                {
                    cam.gameObject.SetActive(true);
                }
            }
        }
    }

    private void ApplyUserSettings()
    {
        if (!IsOwner)
        {
            return;
        }

        GameSettings.EnsureInitialized();
        if (playerCamera != null)
        {
            playerCamera.fieldOfView = GameSettings.FieldOfView;
        }
    }

    private void OnCameraPitchChanged(float previous, float current)
    {
        if (!IsOwner && cameraHolder != null)
        {
            cameraHolder.localRotation = Quaternion.Euler(current, 0f, 0f);
        }
    }

    /// <summary>
    /// Applies visibility settings to the body renderers based on owner state and hideBodyFromOwner.
    /// </summary>
    public void ApplyBodyVisibility()
    {
        Transform bodyTr = transform.Find("Body");
        if (bodyTr != null)
        {
            Renderer[] bodyRends = bodyTr.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < bodyRends.Length; i++)
            {
                if (bodyRends[i] != null)
                {
                    bodyRends[i].enabled = true;
                    bodyRends[i].shadowCastingMode = (IsOwner && hideBodyFromOwner)
                        ? UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly
                        : UnityEngine.Rendering.ShadowCastingMode.On;
                }
            }
        }
    }

    private void OnValidate()
    {
        if (Application.isPlaying && IsSpawned)
        {
            ApplyBodyVisibility();
        }
    }

    /// <summary>
    /// Explicitly synchronize yaw state with the current transform rotation.
    /// Used after teleports, resets, or recovering from ragdoll.
    /// </summary>
    public void SyncYawFromTransform()
    {
        currentYaw = transform.eulerAngles.y;
        if (rb != null)
        {
            rb.rotation = Quaternion.Euler(0f, currentYaw, 0f);
        }
    }

    public bool CanControl
    {
        get
        {
            if (IsRagdolled())
            {
                return false;
            }

            if (InGameMenuUI.Instance != null && InGameMenuUI.Instance.IsOpen)
            {
                return false;
            }

            if (ArmoryShopUI.Instance != null && ArmoryShopUI.Instance.IsOpen)
            {
                return false;
            }

            if (GameManager.Instance != null)
            {
                if (GameManager.Instance.CurrentState.Value == GameManager.GameState.RoundOver)
                {
                    return false;
                }

                if (GameManager.Instance.CurrentState.Value == GameManager.GameState.Playing &&
                    GameManager.Instance.IsPlayerExtracted(OwnerClientId))
                {
                    return false;
                }
            }

            PlayerHealth ph = GetComponent<PlayerHealth>();
            if (ph != null && ph.IsDead.Value)
            {
                return false;
            }

            return true;
        }
    }

    public bool CanLockCursor()
    {
        if (InGameMenuUI.Instance != null && InGameMenuUI.Instance.IsOpen)
        {
            return false;
        }

        if (ArmoryShopUI.Instance != null && ArmoryShopUI.Instance.IsOpen)
        {
            return false;
        }

        if (GameManager.Instance != null)
        {
            if (GameManager.Instance.CurrentState.Value == GameManager.GameState.RoundOver)
            {
                return false;
            }

            if (GameManager.Instance.CurrentState.Value == GameManager.GameState.Playing &&
                GameManager.Instance.IsPlayerExtracted(OwnerClientId))
            {
                return false;
            }
        }

        return true;
    }

    private void Update()
    {
        if (!IsOwner)
        {
            return;
        }

        // Left-click / right-click cursor recapture: clicking the game window re-locks the cursor
        if (Cursor.lockState != CursorLockMode.Locked && CanLockCursor())
        {
            if (Mouse.current != null && (Mouse.current.leftButton.wasPressedThisFrame || Mouse.current.rightButton.wasPressedThisFrame))
            {
                LockCursor();
            }
        }

        if (IsRagdolled())
        {
            return;
        }

        if (!CanControl)
        {
            if (rb != null && !rb.isKinematic)
            {
                rb.linearVelocity = new Vector3(0f, rb.linearVelocity.y, 0f);
            }
            return;
        }

        // Detect resolution or display size changes
        Vector2Int currentScreenSize = new Vector2Int(Screen.width, Screen.height);
        if (currentScreenSize != lastScreenSize)
        {
            lastScreenSize = currentScreenSize;
            skipLookFrames = 2; // Discard cursor warping delta from resolution switch
        }

        HandleLook();

        // Capture jump input in Update so key presses are never missed between physics ticks
        if (Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame)
        {
            jumpBufferTimer = 0.15f; // 150ms input buffer
        }
    }

    private void FixedUpdate()
    {
        if (!IsOwner)
        {
            return;
        }
        if (IsRagdolled())
        {
            return;
        }

        if (!CanControl)
        {
            return;
        }

        HandleJump();
        HandleMovement();
    }

    private bool IsRagdolled()
    {
        return ragdollController != null && ragdollController.IsRagdolled.Value;
    }

    private void HandleJump()
    {
        if (jumpCooldownTimer > 0f)
        {
            jumpCooldownTimer -= Time.fixedDeltaTime;
        }

        if (jumpBufferTimer > 0f)
        {
            jumpBufferTimer -= Time.fixedDeltaTime;

            if (CheckGrounded() && jumpCooldownTimer <= 0f)
            {
                // Crisp vertical jump velocity
                rb.linearVelocity = new Vector3(rb.linearVelocity.x, jumpForce, rb.linearVelocity.z);
                jumpCooldownTimer = jumpCooldown;
                jumpBufferTimer = 0f;
            }
        }
    }

    private void HandleMovement()
    {
        Vector2 input = Vector2.zero;

        if (Keyboard.current != null)
        {
            if (Keyboard.current.wKey.isPressed)
            {
                input.y += 1f;
            }
            if (Keyboard.current.sKey.isPressed)
            {
                input.y -= 1f;
            }
            if (Keyboard.current.aKey.isPressed)
            {
                input.x -= 1f;
            }
            if (Keyboard.current.dKey.isPressed)
            {
                input.x += 1f;
            }
        }

        float speed = moveSpeed;

        if (Keyboard.current != null && Keyboard.current.leftShiftKey.isPressed)
        {
            speed *= sprintMultiplier;
        }

        Vector3 moveDir = (transform.right * input.x + transform.forward * input.y).normalized;
        Vector3 targetVelocity = moveDir * speed;

        bool grounded = CheckGrounded();

        if (grounded)
        {
            // Deflect velocity along steep walls/corners so player slides smoothly instead of getting stuck
            if (hasWallContact && input.sqrMagnitude > 0.01f)
            {
                float dot = Vector3.Dot(moveDir, wallContactNormal);
                if (dot < 0f)
                {
                    Vector3 slideDir = Vector3.ProjectOnPlane(moveDir, wallContactNormal);
                    if (slideDir.sqrMagnitude > 0.01f)
                    {
                        moveDir = slideDir.normalized;
                        targetVelocity = moveDir * speed;
                    }
                    else
                    {
                        // Direct head-on push into an inside corner apex: cancel push into walls
                        targetVelocity = Vector3.zero;
                    }
                }
            }

            // Crisp, instantaneous ground movement with no sliding
            rb.linearVelocity = new Vector3(targetVelocity.x, rb.linearVelocity.y, targetVelocity.z);
        }
        else
        {
            // Mid-air: preserve momentum, allow smooth air steering
            if (input.sqrMagnitude > 0.01f)
            {
                // In air, also deflect steering away from wall normals so player never sticks or wedges mid-air
                if (hasWallContact)
                {
                    float dot = Vector3.Dot(moveDir, wallContactNormal);
                    if (dot < 0f)
                    {
                        Vector3 airSlideDir = Vector3.ProjectOnPlane(moveDir, wallContactNormal);
                        moveDir = airSlideDir.sqrMagnitude > 0.01f ? airSlideDir.normalized : Vector3.zero;
                        targetVelocity = moveDir * speed;
                    }
                }

                Vector3 currentHoriz = new Vector3(rb.linearVelocity.x, 0f, rb.linearVelocity.z);
                Vector3 newHoriz = Vector3.MoveTowards(currentHoriz, targetVelocity, airAcceleration * Time.fixedDeltaTime);
                rb.linearVelocity = new Vector3(newHoriz.x, rb.linearVelocity.y, newHoriz.z);
            }
        }
    }

    private void OnCollisionEnter(Collision collision)
    {
        EvaluateCollisionNormals(collision);
    }

    private void OnCollisionStay(Collision collision)
    {
        EvaluateCollisionNormals(collision);
    }

    private void OnCollisionExit(Collision collision)
    {
        hasWallContact = false;
        wallContactNormal = Vector3.zero;
    }

    private void EvaluateCollisionNormals(Collision collision)
    {
        if (ragdollController != null && ragdollController.IsRagdolled.Value)
        {
            hasWallContact = false;
            return;
        }

        Vector3 accumulatedNormal = Vector3.zero;
        int wallCount = 0;

        for (int i = 0; i < collision.contactCount; i++)
        {
            ContactPoint contact = collision.GetContact(i);
            // Steep surface (wall, pillar, doorframe, corner): normal.y < 0.55f
            if (contact.normal.y < 0.55f)
            {
                accumulatedNormal += contact.normal;
                wallCount++;
            }
        }

        if (wallCount > 0)
        {
            accumulatedNormal.y = 0f;
            if (accumulatedNormal.sqrMagnitude > 0.001f)
            {
                wallContactNormal = accumulatedNormal.normalized;
                hasWallContact = true;
                return;
            }
        }

        hasWallContact = false;
        wallContactNormal = Vector3.zero;
    }

    public bool CheckGrounded()
    {
        float footY = transform.position.y;
        CharacterMeshCollider cmc = GetComponent<CharacterMeshCollider>();
        if (cmc != null && cmc.TryGetCombinedWorldBounds(out Bounds colBounds))
        {
            footY = Mathf.Min(transform.position.y + 0.15f, colBounds.min.y);
        }
        else
        {
            Collider rootCol = GetComponent<Collider>();
            if (rootCol != null && rootCol.enabled && !rootCol.isTrigger)
            {
                footY = Mathf.Min(transform.position.y + 0.15f, rootCol.bounds.min.y);
            }
        }
        Vector3 origin = new Vector3(transform.position.x, footY + 0.35f, transform.position.z);
        float radius = 0.26f;
        float castDistance = 0.25f;

        int count = Physics.SphereCastNonAlloc(
            origin,
            radius,
            Vector3.down,
            groundHits,
            castDistance,
            groundMask,
            QueryTriggerInteraction.Ignore
        );

        for (int i = 0; i < count; i++)
        {
            Collider col = groundHits[i].collider;
            if (col != null && !col.isTrigger && !col.transform.IsChildOf(transform))
            {
                // Must be a walkable surface (normal pointing generally upward, not a steep wall or ceiling)
                if (groundHits[i].normal.y >= 0.55f)
                {
                    return true;
                }
            }
        }

        // Direct center raycast fallback for narrow ledges or edges
        Vector3 rayOrigin = new Vector3(transform.position.x, footY + 0.2f, transform.position.z);
        if (Physics.Raycast(rayOrigin, Vector3.down, out RaycastHit hit, 0.35f, groundMask, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider != null && !hit.collider.isTrigger && !hit.collider.transform.IsChildOf(transform))
            {
                if (hit.normal.y >= 0.55f)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void HandleLook()
    {
        if (Cursor.lockState != CursorLockMode.Locked)
        {
            return;
        }

        if (Mouse.current == null)
        {
            return;
        }

        if (skipLookFrames > 0)
        {
            skipLookFrames--;
            return;
        }

        Vector2 mouseDelta = Mouse.current.delta.ReadValue();

        // Clamp mouse delta to suppress anomalous single-frame hardware spikes or cursor warping
        float clampedDeltaX = Mathf.Clamp(mouseDelta.x, -80f, 80f);
        float clampedDeltaY = Mathf.Clamp(mouseDelta.y, -80f, 80f);

        float effectiveSensitivity = lookSensitivity * GameSettings.SensitivityMultiplier;
        float mouseX = clampedDeltaX * effectiveSensitivity;
        float mouseY = clampedDeltaY * effectiveSensitivity * (GameSettings.InvertY ? -1f : 1f);

        // Up / Down (Pitch)
        xRotation -= mouseY;
        xRotation = Mathf.Clamp(xRotation, -maxLookAngle, maxLookAngle);

        if (cameraHolder != null)
        {
            cameraHolder.localRotation = Quaternion.Euler(xRotation, 0f, 0f);
        }

        // Left / Right (Yaw)
        currentYaw += mouseX;
        currentYaw = Mathf.Repeat(currentYaw, 360f);

        Quaternion targetRotation = Quaternion.Euler(0f, currentYaw, 0f);
        transform.rotation = targetRotation;

        // Keep Rigidbody rotation strictly synchronized with transform.rotation
        // so PhysX interpolation never pulls or snaps the transform back to a stale rotation!
        if (rb != null)
        {
            rb.rotation = targetRotation;
        }

        if (IsSpawned)
        {
            CameraPitch.Value = xRotation;
        }
    }

    /// <summary>
    /// Resets orientation, physics constraints, and camera after recovering from ragdoll.
    /// </summary>
    public void ResetAfterRagdoll(float newYaw)
    {
        xRotation = 0f;
        currentYaw = newYaw;
        jumpBufferTimer = 0f;
        jumpCooldownTimer = 0.2f;

        if (IsOwner && IsSpawned)
        {
            CameraPitch.Value = 0f;
        }

        if (cameraHolder != null)
        {
            cameraHolder.localRotation = Quaternion.identity;
        }

        if (playerCamera != null)
        {
            playerCamera.transform.localRotation = Quaternion.identity;
        }

        Quaternion uprightRotation = Quaternion.Euler(0f, currentYaw, 0f);
        transform.rotation = uprightRotation;

        if (rb != null)
        {
            rb.freezeRotation = true;
            rb.rotation = uprightRotation;
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.linearDamping = 0f;
        }
    }

    /// <summary>
    /// Locks cursor to the game view and prevents single-frame mouse look spikes.
    /// </summary>
    public void LockCursor()
    {
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
        skipLookFrames = 3;
    }

    /// <summary>
    /// Called when returning to the staging lobby to re-lock cursor and reset movement states.
    /// </summary>
    public void OnReturnedToLobby()
    {
        if (!IsOwner)
        {
            return;
        }

        if (CanLockCursor())
        {
            LockCursor();
        }

        skipLookFrames = 3;
        jumpBufferTimer = 0f;
        jumpCooldownTimer = 0.2f;

        if (rb != null)
        {
            rb.freezeRotation = true;
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }

        PlayerRangedCombat ranged = GetComponent<PlayerRangedCombat>();
        if (ranged != null)
        {
            ranged.LoadFreshRpgAmmo();
        }
    }

    /// <summary>
    /// Reacts to game state changes to enforce cursor locking.
    /// </summary>
    public void OnGameStateChanged(GameManager.GameState state)
    {
        if (!IsOwner)
        {
            return;
        }

        if (state == GameManager.GameState.Lobby || state == GameManager.GameState.Playing)
        {
            PlayerRangedCombat ranged = GetComponent<PlayerRangedCombat>();
            if (ranged != null)
            {
                ranged.LoadFreshRpgAmmo();
            }

            if (CanLockCursor())
            {
                LockCursor();
            }
        }
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        if (!IsOwner)
        {
            return;
        }

        if (hasFocus && CanLockCursor())
        {
            LockCursor();
        }
    }
}
