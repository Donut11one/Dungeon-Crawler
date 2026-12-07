using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;
using Random = UnityEngine.Random;

/// <summary>
/// Enemy AI with aggro range detection, combat state transitions, and distinct visual states.
/// Server-authoritative: only the server runs AI decision logic.
/// Synchronizes CombatState across the network to drive visual color changes
/// (Idle, Chasing, Attacking, Cooldown), making future animation hooking seamless.
/// </summary>
public class BasicEnemyAI : NetworkBehaviour
{
    public enum CombatState
    {
        Idle = 0,
        Chasing = 1,
        Attacking = 2,
        Cooldown = 3
    }

    [Header("Behavior")]
    [SerializeField] private bool canMove = true;
    [SerializeField] private bool canAttack = true;

    [Header("Aggro & Detection")]
    [SerializeField] private float aggroRange = 12f;
    [SerializeField] private float loseTargetRange = 18f;
    [SerializeField] private float directProximityRange = 4.5f;
    [SerializeField] private float visionAngle = 180f;
    [SerializeField] private float chaseSpeed = 4.2f;
    [SerializeField] private float wanderSpeed = 2.2f;

    [Header("Swarm & Pack Behavior")]
    [SerializeField] private bool isSwarmAlert = false;
    [SerializeField] private float swarmAlertRadius = 18f;

    [Header("Attack & Cooldown")]
    [SerializeField] private float attackRange = 2.2f;
    [SerializeField] private float attackCooldown = 10.0f;
    [SerializeField] private float attackWindup = 0.35f;
    [SerializeField] private float attackRecovery = 1.2f;
    [SerializeField] private int attackDamage = 20;
    [SerializeField] private float attackKnockback = 8f;

    [Header("Wander")]
    [SerializeField] private float wanderRadius = 7f;
    [SerializeField] private float wanderInterval = 3.5f;

    [Header("State Visual Colors")]
    [SerializeField] private Color idleBodyColor = new Color(0.55f, 0.15f, 0.15f);
    [SerializeField] private Color idleEyeColor = Color.yellow;

    [SerializeField] private Color chaseBodyColor = new Color(0.95f, 0.35f, 0.05f);
    [SerializeField] private Color chaseEyeColor = new Color(1f, 0.05f, 0.05f);

    [SerializeField] private Color attackBodyColor = new Color(1f, 0.1f, 0.45f);
    [SerializeField] private Color attackEyeColor = new Color(1f, 1f, 0.3f);

    [SerializeField] private Color cooldownBodyColor = new Color(0.2f, 0.5f, 0.85f);
    [SerializeField] private Color cooldownEyeColor = new Color(0.2f, 0.85f, 1f);

    [Header("Stun & Heavy Attack Visuals")]
    [SerializeField] private Color stunBodyColor = new Color(0.85f, 0.75f, 0.15f);
    [SerializeField] private Color stunEyeColor = Color.white;
    [SerializeField] private Color heavyWindupBodyColor = new Color(1f, 0.05f, 0.25f);
    [SerializeField] private Color heavyWindupEyeColor = new Color(1f, 0.95f, 0.1f);

    public NetworkVariable<CombatState> CurrentCombatState = new NetworkVariable<CombatState>(
        CombatState.Idle,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    public NetworkVariable<bool> IsAggroed = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    public NetworkVariable<bool> IsStunned = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    public NetworkVariable<bool> IsHeavyWindup = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    /// <summary>
    /// Event fired whenever the combat state transitions.
    /// Hook future Animator triggers or sound effects here.
    /// </summary>
    public event Action<CombatState> OnCombatStateChangedEvent;

    private NavMeshAgent agent;
    private RagdollController ragdollController;
    private EnemyHealth enemyHealth;
    private float attackTimer;
    private float attackPauseTimer;
    private float windupTimer;
    private float stunTimer;
    private bool isAttacking;
    private bool isCurrentAttackHeavy;
    private int attackCount;
    private float wanderTimer;
    private Transform currentTarget;

    private Renderer bodyRenderer;
    private readonly List<Renderer> eyeRenderers = new();
    private MaterialPropertyBlock propBlock;
    private static readonly RaycastHit[] groundRayHits = new RaycastHit[16];

    private void Awake()
    {
        agent = GetComponent<NavMeshAgent>();
        if (agent != null)
        {
            agent.baseOffset = 0f;
        }
        ragdollController = GetComponent<RagdollController>();
        enemyHealth = GetComponent<EnemyHealth>();
        propBlock = new MaterialPropertyBlock();

        CacheRenderers();
    }

    private void Start()
    {
        SnapToGround();
    }

    private void CacheRenderers()
    {
        eyeRenderers.Clear();
        Renderer[] allRenderers = GetComponentsInChildren<Renderer>();
        foreach (Renderer rend in allRenderers)
        {
            if (rend.gameObject.name.Contains("Eye"))
            {
                eyeRenderers.Add(rend);
            }
            else if (rend.gameObject.name.Contains("Body"))
            {
                bodyRenderer = rend;
            }
        }

        if (bodyRenderer == null)
        {
            bodyRenderer = GetComponent<Renderer>();
        }
    }

    private static readonly List<BasicEnemyAI> activeEnemies = new List<BasicEnemyAI>();

    public override void OnNetworkSpawn()
    {
        if (!activeEnemies.Contains(this))
        {
            activeEnemies.Add(this);
        }

        CurrentCombatState.OnValueChanged += OnCombatStateChanged;
        IsStunned.OnValueChanged += OnStunStateChanged;
        IsHeavyWindup.OnValueChanged += OnHeavyWindupChanged;

        // Apply current visual state on spawn
        UpdateStateVisuals(CurrentCombatState.Value);
    }

    public override void OnNetworkDespawn()
    {
        CurrentCombatState.OnValueChanged -= OnCombatStateChanged;
        IsStunned.OnValueChanged -= OnStunStateChanged;
        IsHeavyWindup.OnValueChanged -= OnHeavyWindupChanged;

        if (activeEnemies.Contains(this))
        {
            activeEnemies.Remove(this);
        }
    }

    public override void OnDestroy()
    {
        base.OnDestroy();

        if (activeEnemies.Contains(this))
        {
            activeEnemies.Remove(this);
        }
    }

    private void OnStunStateChanged(bool previous, bool current)
    {
        UpdateStateVisuals(CurrentCombatState.Value);
    }

    private void OnHeavyWindupChanged(bool previous, bool current)
    {
        UpdateStateVisuals(CurrentCombatState.Value);
    }

    private void OnCombatStateChanged(CombatState previous, CombatState current)
    {
        UpdateStateVisuals(current);
        OnCombatStateChangedEvent?.Invoke(current);
    }

    private void SetCombatState(CombatState newState)
    {
        if (CurrentCombatState.Value != newState)
        {
            CurrentCombatState.Value = newState;
            IsAggroed.Value = (newState != CombatState.Idle);
        }
    }

    private void UpdateStateVisuals(CombatState state)
    {
        Color bodyColor;
        Color eyeColor;

        if (IsStunned.Value)
        {
            bodyColor = stunBodyColor;
            eyeColor = stunEyeColor;
        }
        else if (IsHeavyWindup.Value)
        {
            bodyColor = heavyWindupBodyColor;
            eyeColor = heavyWindupEyeColor;
        }
        else
        {
            switch (state)
            {
                case CombatState.Attacking:
                    bodyColor = attackBodyColor;
                    eyeColor = attackEyeColor;
                    break;
                case CombatState.Cooldown:
                    bodyColor = cooldownBodyColor;
                    eyeColor = cooldownEyeColor;
                    break;
                case CombatState.Chasing:
                    bodyColor = chaseBodyColor;
                    eyeColor = chaseEyeColor;
                    break;
                case CombatState.Idle:
                default:
                    bodyColor = idleBodyColor;
                    eyeColor = idleEyeColor;
                    break;
            }
        }

        if (bodyRenderer != null)
        {
            ApplyColor(bodyRenderer, bodyColor);
        }

        foreach (Renderer eyeRend in eyeRenderers)
        {
            if (eyeRend != null)
            {
                ApplyColor(eyeRend, eyeColor);
            }
        }
    }

    /// <summary>
    /// Applies movement speeds, ranges, attack stats, and base colors from JSON-loaded EnemyData.
    /// </summary>
    public void ApplyEnemyData(EnemyData data)
    {
        if (data == null)
        {
            return;
        }

        chaseSpeed = data.chaseSpeed;
        wanderSpeed = data.wanderSpeed;
        aggroRange = data.aggroRange;
        loseTargetRange = data.loseTargetRange;
        directProximityRange = data.directProximityRange;
        visionAngle = data.visionAngle > 0f ? data.visionAngle : 180f;
        wanderRadius = data.wanderRadius > 0f ? data.wanderRadius : 7f;
        wanderInterval = data.wanderInterval > 0f ? data.wanderInterval : 3.5f;
        isSwarmAlert = data.isSwarmAlert;
        swarmAlertRadius = data.swarmAlertRadius > 0f ? data.swarmAlertRadius : 18f;

        attackRange = data.attackRange;
        attackDamage = data.attackDamage;
        attackCooldown = data.attackCooldown;
        attackWindup = data.attackWindup;
        attackRecovery = data.attackRecovery;
        attackKnockback = data.attackKnockback;

        idleBodyColor = data.GetBodyColor();
        idleEyeColor = data.GetEyeColor();

        float scale = data.modelScale > 0.1f ? data.modelScale : 1f;
        transform.localScale = Vector3.one * scale;

        // Replace any legacy CapsuleCollider with character-fitted MeshCollider
        CapsuleCollider legacyCapsule = GetComponent<CapsuleCollider>();
        if (legacyCapsule != null)
        {
            Destroy(legacyCapsule);
        }

        CharacterMeshCollider meshColGen = GetComponent<CharacterMeshCollider>();
        if (meshColGen == null)
        {
            meshColGen = gameObject.AddComponent<CharacterMeshCollider>();
        }
        meshColGen.EnsureColliderReady(evaluateIdleAnimator: true);

        if (agent != null)
        {
            float estRadius = 0.45f * scale;
            float estHeight = 1.8f * scale;

            if (meshColGen.TryGetCombinedWorldBounds(out Bounds b) && b.size.sqrMagnitude > 0.01f)
            {
                estRadius = Mathf.Clamp(Mathf.Min(b.extents.x, b.extents.z), 0.3f, 0.7f);
                estHeight = Mathf.Clamp(b.size.y, 0.6f, 2.8f);
            }

            agent.radius = estRadius;
            agent.height = estHeight;
            if (agent.enabled)
            {
                agent.speed = wanderSpeed;
            }
        }

        SnapToGround();
        UpdateStateVisuals(CurrentCombatState.Value);
    }

    /// <summary>
    /// Snaps the enemy firmly to the floor surface using self-excluding physics raycasting
    /// and vertically bounded NavMesh warping (never snapping onto its own capsule or a roof).
    /// </summary>
    public void SnapToGround()
    {
        if (NetworkObject != null && IsSpawned && !IsServer)
        {
            return;
        }

        Vector3 currentPos = transform.position;
        float groundY = currentPos.y;
        bool foundGround = TryFindFloorY(currentPos, transform, out groundY);

        if (!foundGround && NavMesh.SamplePosition(currentPos, out NavMeshHit fallbackNavHit, 4f, NavMesh.AllAreas))
        {
            groundY = fallbackNavHit.position.y;
            foundGround = true;
        }

        if (foundGround)
        {
            transform.position = new Vector3(currentPos.x, groundY, currentPos.z);
        }

        // Warp NavMeshAgent to nearby floor NavMesh without ever jumping vertically onto a ceiling/roof
        if (agent != null && agent.enabled)
        {
            if (NavMesh.SamplePosition(transform.position, out NavMeshHit navHit, 2.5f, NavMesh.AllAreas) &&
                (!foundGround || Mathf.Abs(navHit.position.y - groundY) <= 1.25f))
            {
                agent.Warp(navHit.position);
            }
        }

        // Keep Rigidbody in sync
        Rigidbody rb = GetComponent<Rigidbody>();
        if (rb != null)
        {
            rb.position = transform.position;
        }
    }

    /// <summary>
    /// Finds the highest solid floor below (referencePos + 1.4m), ignoring selfRoot,
    /// other actors, and dungeon ceiling/roof slabs.
    /// </summary>
    public static bool TryFindFloorY(Vector3 referencePos, Transform selfRoot, out float floorY)
    {
        Vector3 rayStart = referencePos + Vector3.up * 1.4f;
        int hitCount = Physics.RaycastNonAlloc(rayStart, Vector3.down, groundRayHits, 10f, ~0, QueryTriggerInteraction.Ignore);

        float closestDist = float.MaxValue;
        floorY = referencePos.y;
        bool found = false;

        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = groundRayHits[i];
            Collider col = hit.collider;
            if (col == null)
            {
                continue;
            }

            if (selfRoot != null && col.transform.IsChildOf(selfRoot))
            {
                continue;
            }

            if (col.GetComponentInParent<EnemyHealth>() != null || col.GetComponentInParent<PlayerController>() != null)
            {
                continue;
            }

            if (col.gameObject.name.IndexOf("Ceiling", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                continue;
            }

            if (hit.distance < closestDist)
            {
                closestDist = hit.distance;
                floorY = hit.point.y;
                found = true;
            }
        }

        return found;
    }

    private void ApplyColor(Renderer rend, Color color)
    {
        if (rend == null)
        {
            return;
        }

        if (propBlock == null)
        {
            propBlock = new MaterialPropertyBlock();
        }

        rend.GetPropertyBlock(propBlock);
        propBlock.SetColor("_BaseColor", color);
        propBlock.SetColor("_Color", color);
        rend.SetPropertyBlock(propBlock);

        if (rend.material != null)
        {
            rend.material.color = color;
        }
    }

    private void Update()
    {
        if (!IsServer)
        {
            return;
        }

        // Don't act while dead
        if (enemyHealth != null && enemyHealth.IsDead.Value)
        {
            CancelAttack();
            SetCombatState(CombatState.Idle);
            if (agent != null && agent.enabled)
            {
                agent.enabled = false;
            }
            return;
        }

        // Don't act while ragdolled
        if (ragdollController != null && ragdollController.IsRagdolled.Value)
        {
            CancelAttack();
            return;
        }

        if (!canMove && !canAttack)
        {
            return;
        }

        // Handle stun timer: halts movement, prevents attacking, stays dazed
        if (stunTimer > 0f)
        {
            stunTimer -= Time.deltaTime;
            if (agent != null && agent.enabled && agent.isOnNavMesh)
            {
                agent.isStopped = true;
                agent.velocity = Vector3.zero;
            }

            if (stunTimer <= 0f)
            {
                stunTimer = 0f;
                IsStunned.Value = false;
                if (agent != null && agent.enabled && agent.isOnNavMesh)
                {
                    agent.isStopped = false;
                }
            }
            return;
        }

        // Decrement attack cooldown timer
        if (attackTimer > 0f)
        {
            attackTimer -= Time.deltaTime;
        }

        // If in post-attack recovery pause: remain stationary until recovery expires
        if (attackPauseTimer > 0f)
        {
            SetCombatState(CombatState.Cooldown);
            attackPauseTimer -= Time.deltaTime;

            if (agent != null && agent.enabled && agent.isOnNavMesh)
            {
                agent.isStopped = true;
                agent.velocity = Vector3.zero;
            }

            if (attackPauseTimer <= 0f && agent != null && agent.enabled && agent.isOnNavMesh)
            {
                agent.isStopped = false;
            }
            return;
        }

        // If in attack wind-up: telegraph strike and face target
        if (isAttacking)
        {
            SetCombatState(CombatState.Attacking);
            HandleAttackWindup();
            return;
        }

        // Re-evaluate target
        EvaluateTarget();

        if (currentTarget != null)
        {
            float dist = Vector3.Distance(transform.position, currentTarget.position);

            if (dist <= attackRange && attackTimer <= 0f)
            {
                StartAttack();
            }
            else
            {
                SetCombatState(CombatState.Chasing);
                Chase();
            }
        }
        else
        {
            SetCombatState(CombatState.Idle);
            Wander();
        }
    }

    private void EvaluateTarget()
    {
        // 1. If currently aggroed on a target, check if we should lose them
        if (currentTarget != null)
        {
            PlayerHealth targetHealth = currentTarget.GetComponent<PlayerHealth>();
            if (targetHealth == null || targetHealth.IsDead.Value)
            {
                currentTarget = null;
            }
            else
            {
                float distToTarget = Vector3.Distance(transform.position, currentTarget.position);
                if (distToTarget > loseTargetRange)
                {
                    currentTarget = null;
                }
            }
        }

        // 2. If no target, scan for nearby living players within aggro range
        if (currentTarget == null)
        {
            Transform closestPlayer = FindAggroablePlayer();
            if (closestPlayer != null)
            {
                currentTarget = closestPlayer;
                OnAggroTriggered(closestPlayer);
            }
        }
    }

    private Transform FindAggroablePlayer()
    {
        if (NetworkManager.Singleton == null)
        {
            return null;
        }

        Transform closest = null;
        float closestDist = float.MaxValue;
        Vector3 eyePos = transform.position + Vector3.up * (1.2f * transform.localScale.y);
        CharacterMeshCollider cmc = GetComponent<CharacterMeshCollider>();
        if (cmc != null && cmc.TryGetCombinedWorldBounds(out Bounds eyeBounds))
        {
            eyePos = new Vector3(transform.position.x, Mathf.Lerp(eyeBounds.min.y, eyeBounds.max.y, 0.75f), transform.position.z);
        }

        foreach (NetworkClient client in NetworkManager.Singleton.ConnectedClientsList)
        {
            if (client.PlayerObject == null)
            {
                continue;
            }

            // Skip dead players
            PlayerHealth health = client.PlayerObject.GetComponent<PlayerHealth>();
            if (health != null && health.IsDead.Value)
            {
                continue;
            }

            // Skip extracted players
            if (GameManager.Instance != null && GameManager.Instance.IsPlayerExtracted(client.ClientId))
            {
                continue;
            }

            Transform playerT = client.PlayerObject.transform;
            float dist = Vector3.Distance(transform.position, playerT.position);

            if (dist > aggroRange)
            {
                continue;
            }

            // Direct proximity hearing: instantly detect if within directProximityRange
            bool detected = dist <= directProximityRange;

            // Otherwise, require line of sight AND forward field of view (if visionAngle < 360)
            if (!detected)
            {
                Vector3 playerTargetPos = playerT.position + Vector3.up * 1.0f;
                Vector3 toPlayer = playerTargetPos - eyePos;

                if (visionAngle < 360f)
                {
                    Vector3 forward = transform.forward;
                    forward.y = 0f;
                    Vector3 flatToPlayer = toPlayer;
                    flatToPlayer.y = 0f;

                    if (flatToPlayer.sqrMagnitude > 0.001f)
                    {
                        float angle = Vector3.Angle(forward, flatToPlayer.normalized);
                        if (angle > visionAngle * 0.5f)
                        {
                            continue;
                        }
                    }
                }

                if (!Physics.Raycast(eyePos, toPlayer.normalized, dist, ~0, QueryTriggerInteraction.Ignore))
                {
                    detected = true;
                }
                else
                {
                    if (Physics.Raycast(eyePos, toPlayer.normalized, out RaycastHit hit, dist, ~0, QueryTriggerInteraction.Ignore))
                    {
                        if (hit.collider != null && hit.collider.transform.IsChildOf(playerT))
                        {
                            detected = true;
                        }
                    }
                }
            }

            if (detected && dist < closestDist)
            {
                closestDist = dist;
                closest = playerT;
            }
        }

        return closest;
    }

    /// <summary>
    /// Called when the enemy takes damage. Immediately alerts and aggros onto the nearest player.
    /// </summary>
    public void AlertToAttacker(Vector3 hitDirection)
    {
        if (!IsServer)
        {
            return;
        }

        Transform closest = FindAggroablePlayer();
        if (closest != null)
        {
            currentTarget = closest;
            SetCombatState(CombatState.Chasing);
            OnAggroTriggered(closest);
        }
    }

    /// <summary>
    /// Handles aggro propagation based on archetype:
    /// - Swarms (isSwarmAlert = true): Shrieks and alerts all nearby allies of the same type.
    /// - Solo Stalkers (isSwarmAlert = false): Keeps completely silent and fights alone; nearby allies do not aggro.
    /// </summary>
    private void OnAggroTriggered(Transform target)
    {
        if (!IsServer || target == null)
        {
            return;
        }

        if (isSwarmAlert)
        {
            AlertSwarmMembers(target);
        }
    }

    private void AlertSwarmMembers(Transform target)
    {
        if (!isSwarmAlert || target == null)
        {
            return;
        }

        string myEnemyId = enemyHealth != null ? enemyHealth.EnemyId.Value.ToString() : "";

        for (int i = 0; i < activeEnemies.Count; i++)
        {
            BasicEnemyAI ally = activeEnemies[i];
            if (ally == null || ally == this)
            {
                continue;
            }

            if (ally.enemyHealth != null && ally.enemyHealth.IsDead.Value)
            {
                continue;
            }

            if (!ally.isSwarmAlert)
            {
                continue;
            }

            string allyEnemyId = ally.enemyHealth != null ? ally.enemyHealth.EnemyId.Value.ToString() : "";
            if (!string.Equals(myEnemyId, allyEnemyId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            float dist = Vector3.Distance(transform.position, ally.transform.position);
            if (dist <= swarmAlertRadius)
            {
                ally.JoinSwarmAggro(target);
            }
        }
    }

    /// <summary>
    /// Called when an allied swarm member rallies this unit to attack a player.
    /// </summary>
    public void JoinSwarmAggro(Transform target)
    {
        if (!IsServer || target == null)
        {
            return;
        }

        if (enemyHealth != null && enemyHealth.IsDead.Value)
        {
            return;
        }

        if (currentTarget == null || CurrentCombatState.Value == CombatState.Idle)
        {
            currentTarget = target;
            SetCombatState(CombatState.Chasing);
        }
    }

    private void Chase()
    {
        if (!canMove || agent == null || !agent.enabled || !agent.isOnNavMesh)
        {
            return;
        }

        if (currentTarget != null)
        {
            agent.speed = chaseSpeed;
            agent.SetDestination(currentTarget.position);
        }
    }

    /// <summary>
    /// Stuns the enemy when hit by the player. Interrupts active attacks,
    /// resets the attack cooldown timer, and halts movement for the duration.
    /// Living enemies do not ragdoll on player hits.
    /// </summary>
    public void Stun(float duration = 0.65f)
    {
        if (!IsServer)
        {
            return;
        }

        if (enemyHealth != null && enemyHealth.IsDead.Value)
        {
            return;
        }

        CancelAttack();

        // Reset attack timer so the enemy is delayed before their next strike
        attackTimer = Mathf.Max(attackTimer, attackCooldown);

        stunTimer = Mathf.Max(stunTimer, duration);
        IsStunned.Value = true;

        if (agent != null && agent.enabled && agent.isOnNavMesh)
        {
            agent.isStopped = true;
            agent.velocity = Vector3.zero;
        }
    }

    private void StartAttack()
    {
        if (!canAttack || currentTarget == null)
        {
            return;
        }

        // Do not attack a player who is already knocked down in ragdoll
        RagdollController targetRagdoll = currentTarget.GetComponent<RagdollController>();
        if (targetRagdoll != null && targetRagdoll.IsRagdolled.Value)
        {
            // Maintain at least a 2.5s window after the player stands up before another attack can start,
            // and never overwrite a longer attackCooldown.
            attackTimer = Mathf.Max(attackTimer, 2.5f);
            return;
        }

        attackCount++;
        // Heavy attacks with big windups happen periodically (e.g. every 3rd attack, or 50% for high knockback brutes)
        bool doHeavy = (attackCount % 3 == 0) || (attackKnockback >= 12f && attackCount % 2 == 1);
        isCurrentAttackHeavy = doHeavy;
        IsHeavyWindup.Value = doHeavy;

        isAttacking = true;
        windupTimer = doHeavy ? Mathf.Max(1.15f, attackWindup * 2.8f) : Mathf.Max(0.35f, attackWindup);
        SetCombatState(CombatState.Attacking);

        if (agent != null && agent.enabled && agent.isOnNavMesh)
        {
            agent.isStopped = true;
            agent.velocity = Vector3.zero;
        }
    }

    private void HandleAttackWindup()
    {
        if (currentTarget == null)
        {
            CancelAttack();
            return;
        }

        // Rotate towards target during windup. If charging a big heavy hit, rotate slowly so player can dodge!
        Vector3 lookDir = currentTarget.position - transform.position;
        lookDir.y = 0f;
        if (lookDir.sqrMagnitude > 0.001f)
        {
            float turnSpeed = isCurrentAttackHeavy ? 2.2f : 10f;
            transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(lookDir), Time.deltaTime * turnSpeed);
        }

        windupTimer -= Time.deltaTime;
        if (windupTimer <= 0f)
        {
            ExecuteAttackStrike();
        }
    }

    private void ExecuteAttackStrike()
    {
        isAttacking = false;
        bool wasHeavy = isCurrentAttackHeavy;
        isCurrentAttackHeavy = false;
        IsHeavyWindup.Value = false;

        attackTimer = attackCooldown;
        attackPauseTimer = wasHeavy ? attackRecovery * 1.35f : attackRecovery;
        SetCombatState(CombatState.Cooldown);

        if (agent != null && agent.enabled && agent.isOnNavMesh)
        {
            agent.isStopped = true;
            agent.velocity = Vector3.zero;
        }

        if (currentTarget == null)
        {
            return;
        }

        // Verify target is still within strike range and not downed
        float dist = Vector3.Distance(transform.position, currentTarget.position);
        float reach = wasHeavy ? attackRange + 0.8f : attackRange + 0.4f;
        if (dist <= reach)
        {
            RagdollController targetRagdoll = currentTarget.GetComponent<RagdollController>();
            if (targetRagdoll != null && targetRagdoll.IsRagdolled.Value)
            {
                return;
            }

            IDamageable damageable = currentTarget.GetComponent<IDamageable>();
            if (damageable != null)
            {
                Vector3 hitDir = (currentTarget.position - transform.position).normalized;
                if (wasHeavy)
                {
                    // Big Heavy Hit with big windup: knocks down!
                    hitDir.y = 0.5f;
                    int heavyDmg = Mathf.RoundToInt(attackDamage * 1.6f);
                    float heavyKb = Mathf.Max(14f, attackKnockback * 1.5f);
                    damageable.TakeDamage(heavyDmg, hitDir * heavyKb, true);
                }
                else
                {
                    // Normal Hit: does NOT knock down!
                    hitDir.y = 0.2f;
                    damageable.TakeDamage(attackDamage, hitDir * 5f, false);
                }
            }
        }
    }

    private void CancelAttack()
    {
        isAttacking = false;
        isCurrentAttackHeavy = false;
        IsHeavyWindup.Value = false;
        windupTimer = 0f;
        attackPauseTimer = 0f;
        if (agent != null && agent.enabled && agent.isOnNavMesh)
        {
            agent.isStopped = false;
        }
    }

    private void Wander()
    {
        if (!canMove || agent == null || !agent.enabled || !agent.isOnNavMesh)
        {
            return;
        }

        agent.speed = wanderSpeed;

        wanderTimer -= Time.deltaTime;
        bool reachedDest = !agent.pathPending && agent.hasPath && agent.remainingDistance < 1.2f;

        if (wanderTimer <= 0f || reachedDest || !agent.hasPath)
        {
            wanderTimer = wanderInterval;

            Vector3 targetPoint = Vector3.zero;
            bool foundPoint = false;

            // For hallway wanderers with large wander radius (e.g. 20-25m),
            // probe forward corridor directions to traverse halls smoothly
            if (wanderRadius >= 15f)
            {
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    float angleOffset = (attempt - 1.5f) * 45f;
                    Vector3 dir = Quaternion.Euler(0f, angleOffset, 0f) * transform.forward;
                    Vector3 testPos = transform.position + dir * Random.Range(wanderRadius * 0.5f, wanderRadius);

                    if (NavMesh.SamplePosition(testPos, out NavMeshHit navHit, 6f, NavMesh.AllAreas))
                    {
                        NavMeshPath testPath = new NavMeshPath();
                        if (agent.CalculatePath(navHit.position, testPath) && testPath.status == NavMeshPathStatus.PathComplete)
                        {
                            targetPoint = navHit.position;
                            foundPoint = true;
                            break;
                        }
                    }
                }
            }

            if (!foundPoint)
            {
                Vector3 randomDir = Random.insideUnitSphere * wanderRadius;
                randomDir += transform.position;

                if (NavMesh.SamplePosition(randomDir, out NavMeshHit hit, wanderRadius, NavMesh.AllAreas))
                {
                    targetPoint = hit.position;
                    foundPoint = true;
                }
            }

            if (foundPoint)
            {
                agent.SetDestination(targetPoint);
            }
        }
    }
}
