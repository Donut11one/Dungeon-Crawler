using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Player action states synchronized across the network.
/// Ranged shooting is handled directly by PlayerRangedCombat.
/// </summary>
public enum PlayerCombatState
{
    Ready = 0,
    Attacking = 1,
    Cooldown = 2
}

/// <summary>
/// Handles Left-Click usage for equipped non-ranged utility items (medkits and flashlights).
/// Melee attacks (fists and melee weapons) are disabled in favor of ranged-only combat.
/// </summary>
public class PlayerAttack : NetworkBehaviour
{
    [Header("Suit State Visual Colors")]
    [SerializeField] private Color readyColor = new Color(0.28f, 0.32f, 0.36f);
    [SerializeField] private Color attackColor = new Color(1.0f, 0.25f, 0.10f);
    [SerializeField] private Color cooldownColor = new Color(0.20f, 0.60f, 0.95f);

    public NetworkVariable<PlayerCombatState> CurrentCombatState = new NetworkVariable<PlayerCombatState>(
        PlayerCombatState.Ready,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Owner
    );

    private PlayerInventory inventory;
    private RagdollController ragdollController;
    private GrabThrow grabThrow;
    private PlayerController playerController;
    private Renderer bodyRenderer;
    private MaterialPropertyBlock propBlock;

    private float useCooldownTimer;
    private float totalCooldown;

    public bool IsAttacking
    {
        get
        {
            return false;
        }
    }

    public bool IsOnCooldown
    {
        get
        {
            return useCooldownTimer > 0f;
        }
    }

    public float AttackTimer
    {
        get
        {
            return useCooldownTimer;
        }
    }

    public float TotalCooldown
    {
        get
        {
            return totalCooldown;
        }
    }

    public float CooldownProgress
    {
        get
        {
            return totalCooldown > 0f ? Mathf.Clamp01(1f - (useCooldownTimer / totalCooldown)) : 1f;
        }
    }

    private void Awake()
    {
        inventory = GetComponent<PlayerInventory>();
        ragdollController = GetComponent<RagdollController>();
        grabThrow = GetComponent<GrabThrow>();
        playerController = GetComponent<PlayerController>();
        bodyRenderer = FindBodyRenderer();
    }

    public override void OnNetworkSpawn()
    {
        CurrentCombatState.OnValueChanged += OnCombatStateChanged;
        UpdateStateVisuals(CurrentCombatState.Value);
    }

    public override void OnNetworkDespawn()
    {
        CurrentCombatState.OnValueChanged -= OnCombatStateChanged;
    }

    private void OnCombatStateChanged(PlayerCombatState previous, PlayerCombatState current)
    {
        UpdateStateVisuals(current);
    }

    private void SetCombatState(PlayerCombatState state)
    {
        if (IsOwner && CurrentCombatState.Value != state)
        {
            CurrentCombatState.Value = state;
            UpdateStateVisuals(state);
        }
    }

    private void Update()
    {
        if (!IsOwner)
        {
            return;
        }

        if (playerController != null && !playerController.CanControl)
        {
            return;
        }

        if (ragdollController != null && ragdollController.IsRagdolled.Value)
        {
            if (CurrentCombatState.Value != PlayerCombatState.Ready)
            {
                SetCombatState(PlayerCombatState.Ready);
            }
            useCooldownTimer = 0f;
            return;
        }

        if (useCooldownTimer > 0f)
        {
            useCooldownTimer -= Time.deltaTime;
            if (useCooldownTimer <= 0f)
            {
                useCooldownTimer = 0f;
                SetCombatState(PlayerCombatState.Ready);
            }
        }

        // Cannot use items while carrying physical objects or browsing menus
        if (grabThrow != null && grabThrow.IsHoldingObject)
        {
            return;
        }

        if (Cursor.lockState != CursorLockMode.Locked)
        {
            return;
        }

        if (Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame && useCooldownTimer <= 0f)
        {
            // Only the Right Hand item can be used; Left Hand only holds items.
            ItemData equipped = inventory != null ? inventory.GetRightHandItem() : null;
            if (equipped == null)
            {
                return;
            }

            // 1. Usable consumables (First Aid Kit)
            if (equipped.Type == ItemType.Consumable)
            {
                if (inventory.UseSelectedItem())
                {
                    useCooldownTimer = equipped.AttackCooldown;
                    totalCooldown = equipped.AttackCooldown;
                }
                return;
            }

            // 2. Usable utility tools (Flashlight beam toggle & Land Mine placement)
            if (equipped.Type == ItemType.Tool)
            {
                if (equipped.ItemId == "flashlight" && inventory.UseSelectedItem())
                {
                    useCooldownTimer = 0.25f;
                    totalCooldown = 0.25f;
                }
                else if (equipped.ItemId == PlacedLandmine.LandmineItemId && inventory.UseSelectedItem())
                {
                    useCooldownTimer = equipped.AttackCooldown;
                    totalCooldown = equipped.AttackCooldown;
                }
                return;
            }
        }
    }

    /// <summary>
    /// Checks whether the player is permitted to swap hand items.
    /// </summary>
    public bool CanSwapItem()
    {
        return true;
    }

    /// <summary>
    /// Called when the Right Hand item changes or swaps.
    /// </summary>
    public void OnItemSwapped()
    {
        if (CurrentCombatState.Value != PlayerCombatState.Ready)
        {
            SetCombatState(PlayerCombatState.Ready);
        }
    }

    private void UpdateStateVisuals(PlayerCombatState state)
    {
        if (bodyRenderer == null)
        {
            bodyRenderer = FindBodyRenderer();
            if (bodyRenderer == null)
            {
                return;
            }
        }

        if (propBlock == null)
        {
            propBlock = new MaterialPropertyBlock();
        }

        Color targetColor;
        switch (state)
        {
            case PlayerCombatState.Attacking:
                targetColor = attackColor;
                break;
            case PlayerCombatState.Cooldown:
                targetColor = cooldownColor;
                break;
            case PlayerCombatState.Ready:
            default:
                targetColor = readyColor;
                break;
        }

        bodyRenderer.GetPropertyBlock(propBlock);
        propBlock.SetColor("_BaseColor", targetColor);
        propBlock.SetColor("_Color", targetColor);
        bodyRenderer.SetPropertyBlock(propBlock);
    }

    private Renderer FindBodyRenderer()
    {
        Transform bodyTr = transform.Find("Body");
        if (bodyTr != null)
        {
            Renderer rend = bodyTr.GetComponent<Renderer>();
            if (rend != null)
            {
                return rend;
            }
        }

        return GetComponentInChildren<Renderer>();
    }
}
