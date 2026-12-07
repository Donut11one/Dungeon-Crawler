using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Dedicated explosive ranged combat controller (RPG Launcher).
/// Provides responsive rocket firing, single-shot chamber ammo tracking, and procedural launcher audio.
/// </summary>
public class PlayerRangedCombat : NetworkBehaviour
{
    private const int WeaponKindRpg = 2;

    private const float DefaultRpgExplosionRadius = 6.5f;
    private const float DefaultRpgKnockbackSpeed = 24f;
    private const float DefaultRpgUpwardLift = 11f;
    private const float DefaultRpgRagdollDuration = 3.2f;

    private const int RpgMaxMag = 1;

    [Header("RPG & Explosion Settings")]
    [SerializeField] private float rpgRocketSpeed = 30f;
    [SerializeField] private float rpgReloadTime = 1.05f;
    [SerializeField, Tooltip("Explosion blast radius in meters (easy to tweak in Inspector or Item_RPG asset).")]
    private float rpgExplosionRadius = DefaultRpgExplosionRadius;
    [SerializeField, Tooltip("Horizontal ragdoll launch velocity at blast center (scaled by target mass).")]
    private float rpgExplosionKnockbackSpeed = DefaultRpgKnockbackSpeed;
    [SerializeField, Tooltip("Vertical upward ragdoll velocity at blast center (scaled by target mass).")]
    private float rpgExplosionUpwardLift = DefaultRpgUpwardLift;
    [SerializeField, Tooltip("Seconds living targets remain ragdolled from an RPG blast.")]
    private float rpgExplosionRagdollDuration = DefaultRpgRagdollDuration;
    [SerializeField, Range(0.1f, 1.0f)] private float rpgExplosionMinDamageRatio = 0.30f;
    [SerializeField] private float rpgPropExplosionForce = 680f;
    [SerializeField] private float rpgSelfDamageMultiplier = 0.35f;
    [SerializeField] private float rpgSelfKnockbackMultiplier = 0.85f;

    [Header("Hit Detection Layer Mask")]
    [SerializeField] private LayerMask hitMask = ~0;

    private int optimisticRightAmmo = -1;
    private string optimisticRightItemId = string.Empty;
    private float optimisticExpireTime;

    private float fireTimer;
    private float reloadTimer;
    private float currentReloadDuration;
    private bool isReloading;
    private string lastRightHandItemId = string.Empty;
    private string lastLeftHandItemId = string.Empty;

    private PlayerInventory inventory;
    private PlayerController playerController;
    private RagdollController ragdollController;
    private FirstPersonViewmodel viewmodel;
    private Camera playerCam;
    private AudioSource audioSource;
    private float cameraRecoilOffset = 0f;
    private GameManager.GameState lastKnownGameState = GameManager.GameState.Lobby;

    public bool IsInLobby
    {
        get
        {
            return GameManager.Instance == null || GameManager.Instance.CurrentState.Value == GameManager.GameState.Lobby;
        }
    }

    public bool IsHoldingRangedWeapon
    {
        get
        {
            if (inventory == null)
            {
                return false;
            }
            ItemData active = inventory.GetRightHandItem();
            return active != null && active.Type == ItemType.RangedWeapon;
        }
    }

    public int CurrentAmmo
    {
        get
        {
            if (inventory == null)
            {
                return 0;
            }

            InventorySlot rightSlot = inventory.GetRightHandSlot();
            if (rightSlot.IsEmpty)
            {
                return 0;
            }

            string rightId = rightSlot.itemId.ToString();
            ItemData active = ItemRegistry.GetItem(rightId);
            if (active == null || active.Type != ItemType.RangedWeapon)
            {
                return 0;
            }

            if (rightId == "rpg" && IsInLobby)
            {
                return RpgMaxMag;
            }

            if (optimisticRightAmmo >= 0 && Time.time < optimisticExpireTime && optimisticRightItemId == rightId)
            {
                return optimisticRightAmmo;
            }

            return Mathf.Max(0, rightSlot.ammo);
        }
    }

    public int MaxAmmo
    {
        get
        {
            if (inventory == null)
            {
                return 0;
            }
            ItemData active = inventory.GetRightHandItem();
            if (active == null || active.Type != ItemType.RangedWeapon)
            {
                return 0;
            }

            return active.ItemId == "rpg" ? RpgMaxMag : 0;
        }
    }

    public bool CanReloadWeapon(ItemData weapon)
    {
        if (weapon == null)
        {
            return false;
        }

        if (weapon.ItemId != "rpg" && weapon.ItemId != "rpg_rocket")
        {
            return false;
        }

        return CanReloadRpgWithHeldRocket();
    }

    /// <summary>
    /// True if and only if the player is in the dungeon holding an expended RPG Launcher in one hand
    /// and a found RPG Rocket in the other hand.
    /// </summary>
    public bool CanReloadRpgWithHeldRocket()
    {
        if (IsInLobby || inventory == null)
        {
            return false;
        }

        return inventory.TryGetRpgReloadSlots(out _, out _);
    }

    public void OnRightHandSlotSynced()
    {
        optimisticRightAmmo = -1;
        optimisticRightItemId = string.Empty;
    }

    public void LoadFreshRpgAmmo()
    {
        OnRightHandSlotSynced();
        if (IsServer && inventory != null)
        {
            inventory.RefillAllRpgAmmoServer();
        }
    }

    [Rpc(SendTo.Owner)]
    public void LoadFreshRpgAmmoClientRpc()
    {
        OnRightHandSlotSynced();
    }

    public bool IsReloading
    {
        get
        {
            return isReloading;
        }
    }

    public float ReloadProgress
    {
        get
        {
            if (!isReloading || currentReloadDuration <= 0f)
            {
                return 1f;
            }
            return Mathf.Clamp01(1f - (reloadTimer / currentReloadDuration));
        }
    }

    private void Awake()
    {
        inventory = GetComponent<PlayerInventory>();
        playerController = GetComponent<PlayerController>();
        ragdollController = GetComponent<RagdollController>();
        viewmodel = GetComponent<FirstPersonViewmodel>();
        playerCam = GetComponentInChildren<Camera>();

        audioSource = gameObject.AddComponent<AudioSource>();
        audioSource.spatialBlend = 0f; // 2D local player weapon audio
        audioSource.volume = 0.85f;

        if (playerCam != null)
        {
            playerCam.transform.localRotation = Quaternion.identity;
        }
    }

    private void OnDisable()
    {
        cameraRecoilOffset = 0f;
        if (playerCam != null)
        {
            playerCam.transform.localRotation = Quaternion.identity;
        }
    }

    public override void OnNetworkSpawn()
    {
        OnRightHandSlotSynced();
        lastKnownGameState = GameManager.Instance != null ? GameManager.Instance.CurrentState.Value : GameManager.GameState.Lobby;
    }

    private void Update()
    {
        if (!IsOwner)
        {
            return;
        }

        if (GameManager.Instance != null)
        {
            GameManager.GameState currentState = GameManager.Instance.CurrentState.Value;
            if (currentState != lastKnownGameState)
            {
                lastKnownGameState = currentState;
                if (currentState == GameManager.GameState.Lobby || currentState == GameManager.GameState.Playing)
                {
                    LoadFreshRpgAmmo();
                }
            }
        }

        if (playerCam == null)
        {
            playerCam = GetComponentInChildren<Camera>();
        }

        if (viewmodel == null)
        {
            viewmodel = GetComponent<FirstPersonViewmodel>();
        }

        // Smooth spring recovery for camera recoil offset
        if (cameraRecoilOffset > 0.001f)
        {
            cameraRecoilOffset = Mathf.Lerp(cameraRecoilOffset, 0f, Time.deltaTime * 18f);
            if (cameraRecoilOffset < 0.001f)
            {
                cameraRecoilOffset = 0f;
            }

            if (playerCam != null)
            {
                playerCam.transform.localRotation = Quaternion.Euler(-cameraRecoilOffset, 0f, 0f);
            }
        }
        else if (playerCam != null && playerCam.transform.localRotation != Quaternion.identity)
        {
            playerCam.transform.localRotation = Quaternion.identity;
        }

        // Detect if either hand changed (e.g. swapped hands or dropped rocket/launcher)
        ItemData activeRightItem = inventory != null ? inventory.GetRightHandItem() : null;
        ItemData activeLeftItem = inventory != null ? inventory.GetLeftHandItem() : null;
        string currentRightId = activeRightItem != null ? activeRightItem.ItemId : string.Empty;
        string currentLeftId = activeLeftItem != null ? activeLeftItem.ItemId : string.Empty;
        if (currentRightId != lastRightHandItemId || currentLeftId != lastLeftHandItemId)
        {
            lastRightHandItemId = currentRightId;
            lastLeftHandItemId = currentLeftId;
            if (isReloading)
            {
                CancelReload();
            }
        }

        // Update fire cooldown timer
        if (fireTimer > 0f)
        {
            fireTimer -= Time.deltaTime;
        }

        if (isReloading)
        {
            if (ragdollController != null && ragdollController.IsRagdolled.Value)
            {
                CancelReload();
            }
            else if (!CanReloadRpgWithHeldRocket())
            {
                CancelReload();
            }
            else
            {
                reloadTimer -= Time.deltaTime;
                if (reloadTimer <= 0f)
                {
                    CompleteReload();
                }
            }
        }

        if (playerController != null && !playerController.CanControl)
        {
            if (isReloading)
            {
                CancelReload();
            }
            return;
        }

        if (ragdollController != null && ragdollController.IsRagdolled.Value)
        {
            return;
        }

        if (Cursor.lockState != CursorLockMode.Locked)
        {
            return;
        }

        // [R] Key: Reload expended RPG if and only if holding RPG in one hand and RPG Rocket in the other
        if (Keyboard.current != null && Keyboard.current.rKey.wasPressedThisFrame)
        {
            if (!isReloading && CanReloadRpgWithHeldRocket())
            {
                StartReload();
                return;
            }
        }

        // Allow Left-Click while holding RPG Rocket in Right Hand + expended RPG in Left Hand
        if (!IsHoldingRangedWeapon)
        {
            if (activeRightItem != null && activeRightItem.ItemId == "rpg_rocket" &&
                Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame &&
                !isReloading && CanReloadRpgWithHeldRocket())
            {
                StartReload();
            }
            return;
        }

        ItemData activeWeapon = inventory.GetRightHandItem();
        if (activeWeapon == null)
        {
            return;
        }

        // Left Click: Fire Explosive Launcher (or begin reload if empty and rocket is held in other hand)
        if (Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame)
        {
            if (isReloading)
            {
                return;
            }

            if (CurrentAmmo <= 0)
            {
                PlaySound(ProceduralWeaponAudio.GetEmptyClickClip(), 0.6f);
                if (CanReloadRpgWithHeldRocket())
                {
                    StartReload();
                }
            }
            else if (fireTimer <= 0f)
            {
                FireWeapon(activeWeapon);
            }
        }
    }

    /// <summary>
    /// Synchronizes local optimistic ammo state when the Right Hand item swaps, drops, or changes.
    /// </summary>
    public void OnRightHandItemChanged()
    {
        ItemData activeRightItem = inventory != null ? inventory.GetRightHandItem() : null;
        ItemData activeLeftItem = inventory != null ? inventory.GetLeftHandItem() : null;
        lastRightHandItemId = activeRightItem != null ? activeRightItem.ItemId : string.Empty;
        lastLeftHandItemId = activeLeftItem != null ? activeLeftItem.ItemId : string.Empty;
        OnRightHandSlotSynced();
        CancelReload();
    }

    private void StartReload()
    {
        if (!CanReloadRpgWithHeldRocket())
        {
            return;
        }

        isReloading = true;
        currentReloadDuration = Mathf.Max(0.25f, rpgReloadTime);
        reloadTimer = currentReloadDuration;

        PlaySound(ProceduralWeaponAudio.GetReloadClip(), 0.75f);

        if (viewmodel != null)
        {
            viewmodel.TriggerReloadAnimation(currentReloadDuration);
        }
    }

    private void CancelReload()
    {
        if (!isReloading)
        {
            return;
        }

        isReloading = false;
        reloadTimer = 0f;
        if (viewmodel != null)
        {
            viewmodel.CancelReloadAnimation();
        }
    }

    private void CompleteReload()
    {
        isReloading = false;
        reloadTimer = 0f;

        if (!CanReloadRpgWithHeldRocket() || inventory == null)
        {
            return;
        }

        if (inventory.TryGetRpgReloadSlots(out int launcherIdx, out _))
        {
            if (launcherIdx == PlayerInventory.RightHandSlotIndex)
            {
                optimisticRightAmmo = RpgMaxMag;
                optimisticRightItemId = "rpg";
                optimisticExpireTime = Time.time + 0.6f;
            }
        }

        inventory.ReloadRpgWithRocketServerRpc();
        fireTimer = 0.25f;
        PlaySound(ProceduralWeaponAudio.GetReloadClip(), 0.65f);
    }

    private void FireWeapon(ItemData weapon)
    {
        if (weapon == null || weapon.ItemId != "rpg")
        {
            return;
        }

        int currentAmmo = CurrentAmmo;

        // 1. Deduct per-item slot ammo & cooldown
        if (!IsInLobby)
        {
            int nextAmmo = Mathf.Max(0, currentAmmo - 1);
            ApplyRightHandAmmoChange(weapon.ItemId, nextAmmo);
        }
        fireTimer = weapon.AttackCooldown > 0f ? weapon.AttackCooldown : 2.20f;

        // 2. Play Audio & Viewmodel Recoil
        PlaySound(ProceduralWeaponAudio.GetRpgLaunchClip(), 0.98f);

        if (viewmodel != null)
        {
            viewmodel.TriggerRecoil(0.18f, 14f);
            viewmodel.TriggerMuzzleFlash(new Color(1f, 0.55f, 0.12f));
        }

        PlayCameraRecoil(4.5f);
        ExecuteRpgShot(weapon);
    }

    private void ApplyRightHandAmmoChange(string expectedItemId, int newAmmo)
    {
        optimisticRightAmmo = newAmmo;
        optimisticRightItemId = expectedItemId;
        optimisticExpireTime = Time.time + 0.5f;

        if (inventory != null)
        {
            inventory.SetRightHandAmmoServerRpc(newAmmo, expectedItemId);
        }
    }

    private void ExecuteRpgShot(ItemData weapon)
    {
        if (playerCam == null)
        {
            return;
        }

        Vector3 rayOrigin = playerCam.transform.position;
        Vector3 aimDir = playerCam.transform.forward;
        float maxRange = weapon.AttackRange > 1f ? weapon.AttackRange : 45f;

        Vector3 visualOrigin = rayOrigin + aimDir * 0.65f + playerCam.transform.right * 0.18f - playerCam.transform.up * 0.08f;

        // Catch point-blank impacts directly in front of the muzzle so rockets never tunnel through close walls.
        RaycastHit[] nearHits = Physics.SphereCastAll(rayOrigin, 0.14f, aimDir, 0.85f, hitMask, QueryTriggerInteraction.Ignore);
        RaycastHit closestNearHit = default;
        float bestNearDist = float.MaxValue;
        bool hasNearHit = false;

        for (int i = 0; i < nearHits.Length; i++)
        {
            if (nearHits[i].collider == null || nearHits[i].transform.root == transform.root)
            {
                continue;
            }
            if (nearHits[i].distance < bestNearDist)
            {
                bestNearDist = nearHits[i].distance;
                closestNearHit = nearHits[i];
                hasNearHit = true;
            }
        }

        if (hasNearHit)
        {
            DetonateRpgServerRpc(closestNearHit.point + closestNearHit.normal * 0.14f, closestNearHit.normal);
            return;
        }

        GameObject rocketObj = new GameObject("RpgRocket_Fired");
        rocketObj.transform.position = visualOrigin;
        rocketObj.transform.forward = aimDir;

        RpgRocketProjectile rocket = rocketObj.AddComponent<RpgRocketProjectile>();
        rocket.Initialize(aimDir, rpgRocketSpeed, maxRange, transform, this, visualOnly: false);

        FireRangedVisualClientRpc(visualOrigin, aimDir, WeaponKindRpg);
    }

    private void PlayCameraRecoil(float pitchUp)
    {
        cameraRecoilOffset = Mathf.Min(cameraRecoilOffset + pitchUp, 4.5f);
        if (playerCam != null)
        {
            playerCam.transform.localRotation = Quaternion.Euler(-cameraRecoilOffset, 0f, 0f);
        }
    }

    private void PlaySound(AudioClip clip, float volume)
    {
        if (audioSource != null && clip != null)
        {
            audioSource.PlayOneShot(clip, volume);
        }
    }

    [Rpc(SendTo.NotOwner)]
    private void FireRangedVisualClientRpc(Vector3 origin, Vector3 direction, int weaponKind)
    {
        if (weaponKind != WeaponKindRpg)
        {
            return;
        }

        AudioClip clip = ProceduralWeaponAudio.GetRpgLaunchClip();

        // Spawn synchronized visual-only rocket so peers see the warhead fly across the room.
        ItemData rpgData = ItemRegistry.GetItem("rpg");
        float maxRange = rpgData != null && rpgData.AttackRange > 1f ? rpgData.AttackRange : 45f;
        GameObject visualRocketObj = new GameObject("RpgRocket_Visual");
        visualRocketObj.transform.position = origin;
        visualRocketObj.transform.forward = direction;

        RpgRocketProjectile visualRocket = visualRocketObj.AddComponent<RpgRocketProjectile>();
        visualRocket.Initialize(direction, rpgRocketSpeed, maxRange, transform, null, visualOnly: true);

        AudioSource.PlayClipAtPoint(clip, origin, 0.85f);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void DetonateRpgServerRpc(Vector3 detonatePos, Vector3 surfaceNormal)
    {
        ItemData rpgWeapon = ItemRegistry.GetItem("rpg");
        float maxRange = rpgWeapon != null && rpgWeapon.AttackRange > 1f ? rpgWeapon.AttackRange : 45f;
        if (Vector3.Distance(transform.position, detonatePos) > maxRange + 14f)
        {
            return;
        }

        ResolveExplosionSettings(
            rpgWeapon,
            out float radius,
            out float knockbackSpeed,
            out float upwardLift,
            out float ragdollDuration);

        ApplyServerExplosion(detonatePos, surfaceNormal, rpgWeapon, radius, knockbackSpeed, upwardLift, ragdollDuration);
        SpawnRpgExplosionVfxClientRpc(detonatePos, radius);
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void SpawnRpgExplosionVfxClientRpc(Vector3 center, float blastRadius)
    {
        RpgRocketProjectile.SpawnExplosionVisuals(center, blastRadius);
    }

    private void ResolveExplosionSettings(
        ItemData weapon,
        out float radius,
        out float knockbackSpeed,
        out float upwardLift,
        out float ragdollDuration)
    {
        radius = weapon != null && weapon.IsExplosive && weapon.ExplosionRadius > 0f
            ? weapon.ExplosionRadius
            : rpgExplosionRadius;
        if (Mathf.Abs(rpgExplosionRadius - DefaultRpgExplosionRadius) > 0.01f)
        {
            radius = rpgExplosionRadius;
        }

        knockbackSpeed = weapon != null && weapon.IsExplosive && weapon.ExplosionRagdollForce > 0f
            ? weapon.ExplosionRagdollForce
            : rpgExplosionKnockbackSpeed;
        if (Mathf.Abs(rpgExplosionKnockbackSpeed - DefaultRpgKnockbackSpeed) > 0.01f)
        {
            knockbackSpeed = rpgExplosionKnockbackSpeed;
        }

        upwardLift = weapon != null && weapon.IsExplosive && weapon.ExplosionUpwardLift > 0f
            ? weapon.ExplosionUpwardLift
            : rpgExplosionUpwardLift;
        if (Mathf.Abs(rpgExplosionUpwardLift - DefaultRpgUpwardLift) > 0.01f)
        {
            upwardLift = rpgExplosionUpwardLift;
        }

        ragdollDuration = weapon != null && weapon.IsExplosive && weapon.ExplosionRagdollDuration > 0f
            ? weapon.ExplosionRagdollDuration
            : rpgExplosionRagdollDuration;
        if (Mathf.Abs(rpgExplosionRagdollDuration - DefaultRpgRagdollDuration) > 0.01f)
        {
            ragdollDuration = rpgExplosionRagdollDuration;
        }

        radius = Mathf.Max(0.5f, radius);
        knockbackSpeed = Mathf.Max(0f, knockbackSpeed);
        upwardLift = Mathf.Max(0f, upwardLift);
        ragdollDuration = Mathf.Max(0.25f, ragdollDuration);
    }

    private void ApplyServerExplosion(
        Vector3 center,
        Vector3 surfaceNormal,
        ItemData weapon,
        float blastRadius,
        float knockbackSpeed,
        float upwardLift,
        float ragdollDuration)
    {
        int baseDamage = weapon != null && weapon.Damage > 0 ? weapon.Damage : 115;

        ExplosionUtility.ApplyServerExplosion(
            center,
            surfaceNormal,
            baseDamage,
            rpgExplosionMinDamageRatio,
            blastRadius,
            knockbackSpeed,
            upwardLift,
            ragdollDuration,
            rpgPropExplosionForce,
            transform,
            NetworkObject,
            rpgSelfDamageMultiplier,
            rpgSelfKnockbackMultiplier
        );
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void RangedAttackServerRpc(ulong targetNetId, int damage, Vector3 knockbackImpulse, bool isHeavyHit)
    {
        if (NetworkManager.Singleton == null)
        {
            return;
        }

        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(targetNetId, out NetworkObject targetNetObj))
        {
            float dist = Vector3.Distance(transform.position, targetNetObj.transform.position);
            if (dist > 48f)
            {
                return;
            }

            IDamageable damageable = targetNetObj.GetComponent<IDamageable>();
            if (damageable == null)
            {
                damageable = targetNetObj.GetComponentInParent<IDamageable>();
            }
            if (damageable == null)
            {
                damageable = targetNetObj.GetComponentInChildren<IDamageable>();
            }

            if (damageable != null)
            {
                damageable.TakeDamage(damage, knockbackImpulse, isHeavyHit);
            }

            Rigidbody rb = targetNetObj.GetComponentInParent<Rigidbody>();
            if (rb != null)
            {
                rb.AddForce(knockbackImpulse * 12f, ForceMode.Impulse);
            }
        }
    }
}
