using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Manages ragdoll state transitions for Rigidbody-based characters.
/// When triggered, disables all Animators/legacy Animations, disables standing
/// limb/head colliders while keeping torso floor support, activates 1:1 world-scale
/// connected bone physics proxies with limp CharacterJoints under gravity, and restores
/// original bone poses, standing colliders, constraints, and Animators on recovery/respawn.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public class RagdollController : NetworkBehaviour
{
    private const float MinBoneSegmentSpacing = 0.1f;
    private const float MaxLaunchVelocity = 20f;

    [Header("Ragdoll Settings")]
    [SerializeField] private float recoveryTime = 2.5f;
    [SerializeField] private float ragdollDrag = 0.85f;
    [SerializeField] private float ragdollAngularDrag = 0.85f;

    [Header("Bone Ragdoll Settings")]
    [SerializeField] private bool enableBoneRagdoll = true;
    [SerializeField] private float boneLinearDrag = 0.4f;
    [SerializeField] private float boneAngularDrag = 0.75f;
    [SerializeField] private int boneSolverIterations = 16;

    public NetworkVariable<bool> IsRagdolled = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    public NetworkVariable<float> RemainingRecoveryTime = new NetworkVariable<float>(
        0f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private sealed class BoneEntry
    {
        public Transform bone;
        public Transform proxyTransform;
        public Vector3 restLocalPosition;
        public Quaternion restLocalRotation;
        public Vector3 restLocalScale;
        public Vector3 limbDirectionHint;
        public float segmentLength;
        public int parentEntryIndex;
        public bool isHead;
        public bool isTorsoSegment;
        public bool isDistal;
        public Rigidbody rb;
        public Collider collider;
        public CharacterJoint joint;
    }

    private sealed class RendererVisibilityEntry
    {
        public SkinnedMeshRenderer renderer;
        public bool originalUpdateWhenOffscreen;
    }

    private static PhysicsMaterial sharedRagdollMaterial;

    private Rigidbody rb;
    private RigidbodyConstraints normalConstraints;
    private float normalDrag;
    private float normalAngularDrag;
    private int normalSolverIterations = 6;
    private float ragdollTimer;

    private bool hasBoneRig;
    private bool isRagdollPhysicsActive;
    private Transform torsoAnchorBone;
    private Transform ragdollContainer;

    private readonly List<BoneEntry> boneEntries = new List<BoneEntry>();
    private readonly List<RendererVisibilityEntry> bodyRenderers = new List<RendererVisibilityEntry>();
    private readonly List<Collider> disabledStandingColliders = new List<Collider>();
    private readonly List<Collider> torsoAnchorColliders = new List<Collider>();
    private readonly List<Animator> disabledAnimators = new List<Animator>();
    private readonly List<Animation> disabledLegacyAnimations = new List<Animation>();

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        if (rb != null)
        {
            normalConstraints = rb.constraints;
            normalDrag = rb.linearDamping;
            normalAngularDrag = rb.angularDamping;
            normalSolverIterations = rb.solverIterations;
        }

        BuildBoneRigIfNeeded();
    }

    public override void OnNetworkSpawn()
    {
        IsRagdolled.OnValueChanged += OnRagdollStateChanged;

        if (IsRagdolled.Value)
        {
            EnterRagdoll();
        }
    }

    public override void OnNetworkDespawn()
    {
        IsRagdolled.OnValueChanged -= OnRagdollStateChanged;

        if (isRagdollPhysicsActive)
        {
            ExitRagdoll(snapToFloor: false);
        }
    }

    public override void OnDestroy()
    {
        if (ragdollContainer != null)
        {
            Destroy(ragdollContainer.gameObject);
            ragdollContainer = null;
        }

        base.OnDestroy();
    }

    private void Update()
    {
        if (!IsServer)
        {
            return;
        }

        if (IsRagdolled.Value)
        {
            ragdollTimer -= Time.deltaTime;
            RemainingRecoveryTime.Value = Mathf.Max(0f, ragdollTimer);

            if (ragdollTimer <= 0f)
            {
                // Don't auto-recover if dead
                PlayerHealth health = GetComponent<PlayerHealth>();
                if (health != null && health.IsDead.Value)
                {
                    return;
                }

                EnemyHealth enemyHealth = GetComponent<EnemyHealth>();
                if (enemyHealth != null && enemyHealth.IsDead.Value)
                {
                    return;
                }

                IsRagdolled.Value = false;
                RemainingRecoveryTime.Value = 0f;
            }
        }
    }

    private void LateUpdate()
    {
        if (!isRagdollPhysicsActive || !hasBoneRig)
        {
            return;
        }

        SyncBonesToProxies();
    }

    /// <summary>
    /// Server-only: Trigger ragdoll with a knockback impulse and recovery cooldown.
    /// </summary>
    /// <param name="force">Impulse force to apply.</param>
    /// <param name="duration">How long before recovery. Uses default recoveryTime if &lt;= 0.</param>
    public void TriggerRagdoll(Vector3 force, float duration = -1f)
    {
        TriggerRagdoll(force, duration, Vector3.zero);
    }

    /// <summary>
    /// Server-only: Trigger ragdoll with both linear launch force and angular spin impulse.
    /// </summary>
    public void TriggerRagdoll(Vector3 force, float duration, Vector3 angularVelocityImpulse)
    {
        if (!IsServer)
        {
            return;
        }

        ragdollTimer = duration > 0f ? duration : recoveryTime;
        RemainingRecoveryTime.Value = ragdollTimer;
        IsRagdolled.Value = true;

        ApplyRagdollForceClientRpc(force, angularVelocityImpulse);
    }

    /// <summary>
    /// Force exit ragdoll immediately (e.g. on respawn).
    /// </summary>
    public void RecoverImmediately()
    {
        if (!IsServer)
        {
            return;
        }

        ragdollTimer = 0f;
        RemainingRecoveryTime.Value = 0f;
        IsRagdolled.Value = false;
    }

    /// <summary>
    /// Client &amp; Server: Force exit ragdoll immediately to restore bones, constraints, upright rotation, and animator.
    /// </summary>
    public void ForceRecoverClient()
    {
        ragdollTimer = 0f;
        ExitRagdoll(snapToFloor: true);
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ApplyRagdollForceClientRpc(Vector3 force, Vector3 angularVelocityImpulse)
    {
        EnterRagdoll();

        if (rb != null)
        {
            rb.AddForce(force, ForceMode.Impulse);

            if (angularVelocityImpulse.sqrMagnitude > 0.001f)
            {
                rb.AddTorque(angularVelocityImpulse, ForceMode.VelocityChange);
            }
        }

        ApplyForceToBones(force, angularVelocityImpulse);
    }

    private void OnRagdollStateChanged(bool previous, bool current)
    {
        if (current)
        {
            EnterRagdoll();
        }
        else
        {
            ExitRagdoll(snapToFloor: true);
        }
    }

    private void EnterRagdoll()
    {
        if (isRagdollPhysicsActive)
        {
            return;
        }

        BuildBoneRigIfNeeded();

        DisableAllCharacterAnimators();
        SetStandingCollidersRagdollMode(ragdollActive: true);

        if (rb != null)
        {
            rb.constraints = RigidbodyConstraints.None;
            rb.linearDamping = ragdollDrag;
            rb.angularDamping = ragdollAngularDrag;
            rb.solverIterations = Mathf.Max(normalSolverIterations, boneSolverIterations);
            rb.ResetCenterOfMass();
            rb.ResetInertiaTensor();
        }

        // Disable NavMeshAgent if present (enemies)
        NavMeshAgent agent = GetComponent<NavMeshAgent>();
        if (agent != null)
        {
            agent.enabled = false;
        }

        if (hasBoneRig)
        {
            SetBodyRenderersOffscreenUpdate(enabledOffscreen: true);
            ActivateBoneProxies();
            IgnoreAllSelfCollisions();
            ConfigureConnectedBoneJoints();
        }

        isRagdollPhysicsActive = true;
    }

    private void ExitRagdoll(bool snapToFloor = true)
    {
        if (isRagdollPhysicsActive)
        {
            DeactivateAndRestoreBoneRig();
            SetBodyRenderersOffscreenUpdate(enabledOffscreen: false);
            SetStandingCollidersRagdollMode(ragdollActive: false);
            isRagdollPhysicsActive = false;
        }

        // 1. Calculate upright rotation (keep yaw facing direction, clear pitch & roll)
        float currentYaw = transform.eulerAngles.y;
        Quaternion uprightRotation = Quaternion.Euler(0f, currentYaw, 0f);
        transform.rotation = uprightRotation;

        // 2. Prevent ground/floor clipping:
        // Find physical floor surface while ignoring own colliders, actors, and ceilings
        if (snapToFloor)
        {
            if (BasicEnemyAI.TryFindFloorY(transform.position, transform, out float floorY))
            {
                transform.position = new Vector3(transform.position.x, floorY, transform.position.z);
            }
            else
            {
                transform.position += Vector3.up * 0.1f;
            }
        }

        // 3. Reset physics velocity and restore constraints
        if (rb != null)
        {
            rb.position = transform.position;
            rb.rotation = uprightRotation;
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.linearDamping = normalDrag;
            rb.angularDamping = normalAngularDrag;
            rb.constraints = normalConstraints;
            rb.solverIterations = normalSolverIterations;
            rb.ResetCenterOfMass();
            rb.ResetInertiaTensor();
        }

        RestoreAllCharacterAnimators();

        // 4. Reset player camera and mouse look, and grant get-up grace period
        PlayerController playerController = GetComponent<PlayerController>();
        if (playerController != null)
        {
            playerController.ResetAfterRagdoll(currentYaw);
        }

        PlayerHealth playerHealth = GetComponent<PlayerHealth>();
        if (playerHealth != null)
        {
            playerHealth.GrantGetUpGracePeriod(1.5f);
        }

        // 5. Re-enable NavMeshAgent if present (enemies)
        NavMeshAgent agent = GetComponent<NavMeshAgent>();
        if (agent != null)
        {
            agent.Warp(transform.position);
            agent.enabled = true;
        }
    }

    private void DisableAllCharacterAnimators()
    {
        disabledAnimators.Clear();
        Animator[] anims = GetComponentsInChildren<Animator>(true);
        for (int i = 0; i < anims.Length; i++)
        {
            Animator anim = anims[i];
            if (anim == null || IsUnderCameraOrViewmodel(anim.transform))
            {
                continue;
            }

            if (anim.enabled)
            {
                disabledAnimators.Add(anim);
                anim.enabled = false;
            }
        }

        disabledLegacyAnimations.Clear();
        Animation[] legacyAnims = GetComponentsInChildren<Animation>(true);
        for (int i = 0; i < legacyAnims.Length; i++)
        {
            Animation leg = legacyAnims[i];
            if (leg == null || IsUnderCameraOrViewmodel(leg.transform))
            {
                continue;
            }

            if (leg.enabled)
            {
                disabledLegacyAnimations.Add(leg);
                leg.enabled = false;
            }
        }
    }

    private void RestoreAllCharacterAnimators()
    {
        for (int i = 0; i < disabledAnimators.Count; i++)
        {
            Animator anim = disabledAnimators[i];
            if (anim == null)
            {
                continue;
            }

            anim.enabled = true;
            if (anim.gameObject.activeInHierarchy)
            {
                anim.Rebind();
                anim.Update(0f);
            }
        }
        disabledAnimators.Clear();

        for (int i = 0; i < disabledLegacyAnimations.Count; i++)
        {
            Animation leg = disabledLegacyAnimations[i];
            if (leg != null)
            {
                leg.enabled = true;
            }
        }
        disabledLegacyAnimations.Clear();
    }

    private void BuildBoneRigIfNeeded()
    {
        if (hasBoneRig || !enableBoneRagdoll)
        {
            return;
        }

        SkinnedMeshRenderer[] allSkinned = GetComponentsInChildren<SkinnedMeshRenderer>(true);
        HashSet<Transform> uniqueBones = new HashSet<Transform>();
        bodyRenderers.Clear();

        for (int i = 0; i < allSkinned.Length; i++)
        {
            SkinnedMeshRenderer smr = allSkinned[i];
            if (smr == null || IsUnderCameraOrViewmodel(smr.transform))
            {
                continue;
            }

            bodyRenderers.Add(new RendererVisibilityEntry
            {
                renderer = smr,
                originalUpdateWhenOffscreen = smr.updateWhenOffscreen
            });

            Transform[] smrBones = smr.bones;
            if (smrBones == null)
            {
                continue;
            }

            for (int b = 0; b < smrBones.Length; b++)
            {
                Transform bone = smrBones[b];
                if (bone != null && bone.IsChildOf(transform) && !IsUnderCameraOrViewmodel(bone))
                {
                    uniqueBones.Add(bone);
                }
            }
        }

        if (uniqueBones.Count < 3)
        {
            hasBoneRig = false;
            return;
        }

        torsoAnchorBone = FindTorsoAnchorBone(uniqueBones);
        if (torsoAnchorBone == null)
        {
            hasBoneRig = false;
            return;
        }

        List<Transform> orderedBones = CollectAllBonesPreOrder(torsoAnchorBone, uniqueBones);
        EnsureRagdollContainer();
        ragdollContainer.gameObject.SetActive(false);

        PhysicsMaterial physMat = GetSharedRagdollMaterial();
        boneEntries.Clear();
        Dictionary<Transform, int> keptBoneIndices = new Dictionary<Transform, int>();

        for (int i = 0; i < orderedBones.Count; i++)
        {
            Transform bone = orderedBones[i];
            if (bone == torsoAnchorBone)
            {
                continue;
            }

            string lowerName = bone.name.ToLowerInvariant();
            if (IsSkippedDistalTwigBone(lowerName))
            {
                continue;
            }

            int parentPhysicsIdx = FindNearestKeptAncestorIndex(bone, torsoAnchorBone, keptBoneIndices);
            Transform referenceParent = parentPhysicsIdx >= 0 ? boneEntries[parentPhysicsIdx].bone : torsoAnchorBone;
            bool isHeadBone = lowerName.Contains("head");
            bool isTorsoChild = IsTorsoBoneName(lowerName);
            bool isSocketRoot = (parentPhysicsIdx < 0) || (boneEntries[parentPhysicsIdx].isTorsoSegment && !isTorsoChild);
            bool isImportantEndpoint = isHeadBone || lowerName.Contains("hand") || lowerName.Contains("ankle") || lowerName.Contains("foot");
            float distFromRef = Vector3.Distance(bone.position, referenceParent.position);

            if (!isSocketRoot && !isImportantEndpoint && !isTorsoChild && distFromRef < MinBoneSegmentSpacing)
            {
                continue;
            }

            Vector3 limbDirWorld = ComputeChildDirectionWorld(bone, orderedBones, referenceParent);
            float segLen = ComputeSegmentLengthWorld(bone, orderedBones);

            BoneEntry entry = CreateBoneEntry(
                bone,
                parentPhysicsIdx,
                isHeadBone,
                isTorsoChild,
                isImportantEndpoint && !isSocketRoot,
                limbDirWorld,
                segLen,
                physMat
            );

            keptBoneIndices[bone] = boneEntries.Count;
            boneEntries.Add(entry);
        }

        hasBoneRig = boneEntries.Count > 0;
    }

    private BoneEntry CreateBoneEntry(
        Transform bone,
        int parentEntryIndex,
        bool isHead,
        bool isTorsoSegment,
        bool isDistal,
        Vector3 limbDirWorld,
        float segmentLength,
        PhysicsMaterial physMat)
    {
        GameObject proxyGo = new GameObject($"Proxy_{bone.name}");
        Transform proxyTr = proxyGo.transform;
        proxyTr.SetParent(ragdollContainer, worldPositionStays: false);
        proxyTr.localScale = Vector3.one;
        proxyTr.SetPositionAndRotation(bone.position, bone.rotation);

        Rigidbody proxyRb = proxyGo.AddComponent<Rigidbody>();
        proxyRb.mass = isTorsoSegment ? 12f : (isHead ? 4f : (isDistal ? 2f : 4f));
        proxyRb.linearDamping = boneLinearDrag;
        proxyRb.angularDamping = boneAngularDrag;
        proxyRb.useGravity = true;
        proxyRb.interpolation = RigidbodyInterpolation.Interpolate;
        proxyRb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
        proxyRb.solverIterations = boneSolverIterations;
        proxyRb.solverVelocityIterations = Mathf.Max(6, boneSolverIterations / 2);
        proxyRb.isKinematic = true;

        Collider proxyCol = CreateProxyCollider(proxyTr, isHead, isTorsoSegment, isDistal, limbDirWorld, segmentLength, physMat);
        proxyCol.enabled = false;

        return new BoneEntry
        {
            bone = bone,
            proxyTransform = proxyTr,
            restLocalPosition = bone.localPosition,
            restLocalRotation = bone.localRotation,
            restLocalScale = bone.localScale,
            limbDirectionHint = limbDirWorld,
            segmentLength = segmentLength,
            parentEntryIndex = parentEntryIndex,
            isHead = isHead,
            isTorsoSegment = isTorsoSegment,
            isDistal = isDistal,
            rb = proxyRb,
            collider = proxyCol,
            joint = null
        };
    }

    private static Collider CreateProxyCollider(
        Transform proxyTr,
        bool isHead,
        bool isTorsoSegment,
        bool isDistal,
        Vector3 limbDirWorld,
        float segmentLength,
        PhysicsMaterial physMat)
    {
        float worldRadius = isHead ? 0.14f : (isTorsoSegment ? 0.15f : (isDistal ? 0.05f : 0.065f));

        if (isHead || segmentLength < 0.09f)
        {
            SphereCollider sc = proxyTr.gameObject.AddComponent<SphereCollider>();
            sc.radius = worldRadius;
            sc.center = isHead
                ? proxyTr.InverseTransformDirection(limbDirWorld) * (worldRadius * 0.5f)
                : Vector3.zero;
            sc.sharedMaterial = physMat;
            return sc;
        }

        CapsuleCollider cc = proxyTr.gameObject.AddComponent<CapsuleCollider>();
        Vector3 localDir = proxyTr.InverseTransformDirection(limbDirWorld);
        int directionAxis = GetDominantAxisIndex(localDir);
        float worldHeight = Mathf.Max(worldRadius * 2.1f, Mathf.Clamp(segmentLength * 0.85f, 0.12f, 0.4f));

        cc.direction = directionAxis;
        cc.radius = worldRadius;
        cc.height = worldHeight;
        cc.center = localDir.sqrMagnitude > 0.0001f
            ? localDir.normalized * (segmentLength * 0.42f)
            : Vector3.zero;
        cc.sharedMaterial = physMat;
        return cc;
    }

    private void ActivateBoneProxies()
    {
        EnsureRagdollContainer();
        ragdollContainer.gameObject.SetActive(true);

        Vector3 rootVel = rb != null ? rb.linearVelocity : Vector3.zero;

        for (int i = 0; i < boneEntries.Count; i++)
        {
            BoneEntry entry = boneEntries[i];
            if (entry.bone == null || entry.proxyTransform == null)
            {
                continue;
            }

            entry.proxyTransform.SetPositionAndRotation(entry.bone.position, entry.bone.rotation);

            if (entry.collider != null)
            {
                entry.collider.enabled = true;
            }
            if (entry.rb != null)
            {
                entry.rb.position = entry.bone.position;
                entry.rb.rotation = entry.bone.rotation;
                entry.rb.linearDamping = boneLinearDrag;
                entry.rb.angularDamping = boneAngularDrag;
                entry.rb.isKinematic = false;
                entry.rb.linearVelocity = rootVel;
                entry.rb.angularVelocity = Random.insideUnitSphere * 2f;
            }
        }
    }

    private void ConfigureConnectedBoneJoints()
    {
        for (int i = 0; i < boneEntries.Count; i++)
        {
            BoneEntry entry = boneEntries[i];
            if (entry.proxyTransform == null || entry.rb == null)
            {
                continue;
            }

            if (entry.joint != null)
            {
                entry.joint.connectedBody = null;
                Destroy(entry.joint);
                entry.joint = null;
            }

            Rigidbody connectedRb = entry.parentEntryIndex >= 0 && boneEntries[entry.parentEntryIndex].rb != null
                ? boneEntries[entry.parentEntryIndex].rb
                : rb;

            if (connectedRb == null)
            {
                continue;
            }

            CharacterJoint cj = entry.proxyTransform.gameObject.AddComponent<CharacterJoint>();
            cj.connectedBody = connectedRb;
            cj.anchor = Vector3.zero;
            cj.autoConfigureConnectedAnchor = false;
            cj.connectedAnchor = connectedRb.transform.InverseTransformPoint(entry.proxyTransform.position);

            Vector3 worldAxis = entry.limbDirectionHint.sqrMagnitude > 0.001f
                ? entry.limbDirectionHint.normalized
                : Vector3.up;
            Vector3 localAxis = entry.proxyTransform.InverseTransformDirection(worldAxis);
            Vector3 worldPerp = Mathf.Abs(Vector3.Dot(worldAxis, Vector3.up)) < 0.9f
                ? Vector3.Cross(worldAxis, Vector3.up).normalized
                : Vector3.Cross(worldAxis, Vector3.right).normalized;
            Vector3 localSwing = entry.proxyTransform.InverseTransformDirection(worldPerp);

            cj.axis = localAxis.sqrMagnitude > 0.0001f ? localAxis.normalized : Vector3.right;
            cj.swingAxis = localSwing.sqrMagnitude > 0.0001f ? localSwing.normalized : Vector3.forward;

            float twistLimit = entry.isTorsoSegment ? 25f : (entry.isHead ? 35f : 45f);
            float swingLimit = entry.isTorsoSegment ? 45f : (entry.isHead ? 65f : 85f);

            cj.lowTwistLimit = new SoftJointLimit { limit = -twistLimit };
            cj.highTwistLimit = new SoftJointLimit { limit = twistLimit };
            cj.swing1Limit = new SoftJointLimit { limit = swingLimit };
            cj.swing2Limit = new SoftJointLimit { limit = swingLimit };
            cj.enableProjection = true;
            cj.projectionDistance = 0.002f;
            cj.projectionAngle = 5f;
            cj.enableCollision = false;

            entry.joint = cj;
        }
    }

    private void SyncBonesToProxies()
    {
        for (int i = 0; i < boneEntries.Count; i++)
        {
            BoneEntry entry = boneEntries[i];
            if (entry.bone == null || entry.proxyTransform == null)
            {
                continue;
            }

            // Lock each bone's local offset at its anatomical socket so parts never detach or stretch,
            // while inheriting full physical ragdoll rotation from its connected CharacterJoint proxy.
            entry.bone.localPosition = entry.restLocalPosition;
            entry.bone.rotation = entry.proxyTransform.rotation;
        }
    }

    private void ApplyForceToBones(Vector3 force, Vector3 angularVelocityImpulse)
    {
        if (!hasBoneRig || boneEntries.Count == 0)
        {
            return;
        }

        float rootMass = rb != null ? Mathf.Max(1f, rb.mass) : 60f;
        Vector3 baseVelocity = Vector3.ClampMagnitude(force / rootMass, MaxLaunchVelocity);

        for (int i = 0; i < boneEntries.Count; i++)
        {
            BoneEntry entry = boneEntries[i];
            if (entry.rb == null || entry.rb.isKinematic)
            {
                continue;
            }

            Vector3 limbVel = Vector3.ClampMagnitude(baseVelocity * Random.Range(0.9f, 1.1f), MaxLaunchVelocity);
            entry.rb.AddForce(limbVel, ForceMode.VelocityChange);

            Vector3 whipSpin = angularVelocityImpulse * Random.Range(0.5f, 1.2f) + Random.insideUnitSphere * Random.Range(4f, 10f);
            entry.rb.AddTorque(whipSpin, ForceMode.VelocityChange);
        }
    }

    private void DeactivateAndRestoreBoneRig()
    {
        if (!hasBoneRig)
        {
            return;
        }

        for (int i = 0; i < boneEntries.Count; i++)
        {
            BoneEntry entry = boneEntries[i];
            if (entry.joint != null)
            {
                entry.joint.connectedBody = null;
                Destroy(entry.joint);
                entry.joint = null;
            }

            if (entry.rb != null)
            {
                if (!entry.rb.isKinematic)
                {
                    entry.rb.linearVelocity = Vector3.zero;
                    entry.rb.angularVelocity = Vector3.zero;
                }
                entry.rb.isKinematic = true;
            }

            if (entry.collider != null)
            {
                entry.collider.enabled = false;
            }
        }

        if (ragdollContainer != null)
        {
            ragdollContainer.gameObject.SetActive(false);
        }

        for (int i = 0; i < boneEntries.Count; i++)
        {
            BoneEntry entry = boneEntries[i];
            if (entry.bone == null)
            {
                continue;
            }

            entry.bone.localPosition = entry.restLocalPosition;
            entry.bone.localRotation = entry.restLocalRotation;
            entry.bone.localScale = entry.restLocalScale;
        }
    }

    private void SetStandingCollidersRagdollMode(bool ragdollActive)
    {
        if (ragdollActive)
        {
            disabledStandingColliders.Clear();
            torsoAnchorColliders.Clear();

            Collider[] allColliders = GetComponentsInChildren<Collider>(true);
            Collider largestFallback = null;
            float largestBoundsVolume = -1f;

            for (int i = 0; i < allColliders.Length; i++)
            {
                Collider col = allColliders[i];
                if (col == null || col.isTrigger || !col.enabled || IsUnderCameraOrViewmodel(col.transform))
                {
                    continue;
                }

                if (!hasBoneRig)
                {
                    torsoAnchorColliders.Add(col);
                    continue;
                }

                bool isRootCol = col.transform == transform;
                string lowerName = col.gameObject.name.ToLowerInvariant();
                bool isTorsoHull = IsTorsoBoneName(lowerName);

                if (isRootCol || isTorsoHull)
                {
                    torsoAnchorColliders.Add(col);
                }
                else
                {
                    Vector3 ext = col.bounds.size;
                    float volume = ext.x * ext.y * ext.z;
                    if (volume > largestBoundsVolume)
                    {
                        largestBoundsVolume = volume;
                        largestFallback = col;
                    }

                    col.enabled = false;
                    disabledStandingColliders.Add(col);
                }
            }

            if (torsoAnchorColliders.Count == 0 && largestFallback != null)
            {
                largestFallback.enabled = true;
                disabledStandingColliders.Remove(largestFallback);
                torsoAnchorColliders.Add(largestFallback);
            }
        }
        else
        {
            for (int i = 0; i < disabledStandingColliders.Count; i++)
            {
                Collider col = disabledStandingColliders[i];
                if (col != null)
                {
                    col.enabled = true;
                }
            }
            disabledStandingColliders.Clear();
            torsoAnchorColliders.Clear();
        }
    }

    private void IgnoreAllSelfCollisions()
    {
        for (int i = 0; i < boneEntries.Count; i++)
        {
            Collider colA = boneEntries[i].collider;
            if (colA == null || !colA.enabled)
            {
                continue;
            }

            for (int t = 0; t < torsoAnchorColliders.Count; t++)
            {
                Collider torsoCol = torsoAnchorColliders[t];
                if (torsoCol != null && torsoCol.enabled)
                {
                    Physics.IgnoreCollision(colA, torsoCol, true);
                }
            }

            for (int j = i + 1; j < boneEntries.Count; j++)
            {
                Collider colB = boneEntries[j].collider;
                if (colB != null && colB.enabled)
                {
                    Physics.IgnoreCollision(colA, colB, true);
                }
            }
        }
    }

    private void SetBodyRenderersOffscreenUpdate(bool enabledOffscreen)
    {
        for (int i = 0; i < bodyRenderers.Count; i++)
        {
            RendererVisibilityEntry entry = bodyRenderers[i];
            if (entry.renderer == null)
            {
                continue;
            }

            entry.renderer.updateWhenOffscreen = enabledOffscreen ? true : entry.originalUpdateWhenOffscreen;
        }
    }

    private void EnsureRagdollContainer()
    {
        if (ragdollContainer != null)
        {
            return;
        }

        GameObject containerGo = new GameObject($"{gameObject.name}_RagdollProxies");
        ragdollContainer = containerGo.transform;
        ragdollContainer.localScale = Vector3.one;
    }

    private bool IsUnderCameraOrViewmodel(Transform tr)
    {
        Transform walk = tr;
        while (walk != null && walk != transform)
        {
            if (walk.GetComponent<Camera>() != null
                || walk.name == "CameraHolder"
                || walk.name == "PlayerCamera"
                || walk.name == "ViewmodelRoot"
                || walk.name == "LeftViewmodelRoot")
            {
                return true;
            }
            walk = walk.parent;
        }
        return false;
    }

    private static Transform FindTorsoAnchorBone(HashSet<Transform> uniqueBones)
    {
        Transform bestTorso = null;
        int bestTorsoDepth = int.MaxValue;
        Transform bestFallback = null;
        int bestFallbackDepth = int.MaxValue;

        foreach (Transform bone in uniqueBones)
        {
            bool parentInBones = false;
            Transform walk = bone.parent;
            while (walk != null)
            {
                if (uniqueBones.Contains(walk))
                {
                    parentInBones = true;
                    break;
                }
                walk = walk.parent;
            }

            int depth = 0;
            Transform d = bone.parent;
            while (d != null)
            {
                depth++;
                d = d.parent;
            }

            if (IsTorsoBoneName(bone.name.ToLowerInvariant()) && depth < bestTorsoDepth)
            {
                bestTorsoDepth = depth;
                bestTorso = bone;
            }

            if (!parentInBones && depth < bestFallbackDepth)
            {
                bestFallbackDepth = depth;
                bestFallback = bone;
            }
        }

        return bestTorso != null ? bestTorso : bestFallback;
    }

    private static List<Transform> CollectAllBonesPreOrder(Transform torsoAnchor, HashSet<Transform> validBones)
    {
        List<Transform> ordered = new List<Transform>();
        HashSet<Transform> visited = new HashSet<Transform>();

        CollectHierarchyPreOrder(torsoAnchor, validBones, visited, ordered);

        foreach (Transform bone in validBones)
        {
            if (visited.Contains(bone))
            {
                continue;
            }

            Transform topRoot = bone;
            Transform walk = bone.parent;
            while (walk != null)
            {
                if (validBones.Contains(walk))
                {
                    topRoot = walk;
                }
                walk = walk.parent;
            }

            if (!visited.Contains(topRoot))
            {
                CollectHierarchyPreOrder(topRoot, validBones, visited, ordered);
            }
        }

        return ordered;
    }

    private static void CollectHierarchyPreOrder(
        Transform current,
        HashSet<Transform> validBones,
        HashSet<Transform> visited,
        List<Transform> result)
    {
        if (current == null || visited.Contains(current))
        {
            return;
        }

        if (validBones.Contains(current))
        {
            visited.Add(current);
            result.Add(current);
        }

        for (int i = 0; i < current.childCount; i++)
        {
            CollectHierarchyPreOrder(current.GetChild(i), validBones, visited, result);
        }
    }

    private static int FindNearestKeptAncestorIndex(
        Transform bone,
        Transform torsoAnchor,
        Dictionary<Transform, int> keptIndices)
    {
        Transform walk = bone.parent;
        while (walk != null && walk != torsoAnchor)
        {
            if (keptIndices.TryGetValue(walk, out int idx))
            {
                return idx;
            }
            walk = walk.parent;
        }
        return -1;
    }

    private static Vector3 ComputeChildDirectionWorld(Transform bone, List<Transform> orderedBones, Transform fallbackParent)
    {
        for (int i = 0; i < bone.childCount; i++)
        {
            Transform child = bone.GetChild(i);
            Vector3 diff = child.position - bone.position;
            if (diff.sqrMagnitude > 0.0004f)
            {
                return diff.normalized;
            }
        }

        if (fallbackParent != null)
        {
            Vector3 fromParent = bone.position - fallbackParent.position;
            if (fromParent.sqrMagnitude > 0.0004f)
            {
                return fromParent.normalized;
            }
        }

        return bone.up;
    }

    private static float ComputeSegmentLengthWorld(Transform bone, List<Transform> orderedBones)
    {
        float bestDist = 0f;
        for (int i = 0; i < bone.childCount; i++)
        {
            Transform child = bone.GetChild(i);
            if (!orderedBones.Contains(child))
            {
                continue;
            }

            float d = Vector3.Distance(bone.position, child.position);
            if (d > bestDist)
            {
                bestDist = d;
            }
        }

        if (bestDist <= 0.001f && bone.childCount > 0)
        {
            bestDist = Vector3.Distance(bone.position, bone.GetChild(0).position);
        }

        return bestDist;
    }

    private static bool IsSkippedDistalTwigBone(string lowerName)
    {
        return lowerName.Contains("thumb")
            || lowerName.Contains("finger")
            || lowerName.Contains("index")
            || lowerName.Contains("middle")
            || lowerName.Contains("ring")
            || lowerName.Contains("pinky")
            || lowerName.Contains("toe")
            || lowerName.Contains("tip")
            || lowerName.Contains("eye")
            || lowerName.Contains("jaw")
            || lowerName.Contains("ear");
    }

    private static bool IsTorsoBoneName(string lowerName)
    {
        return lowerName.Contains("body")
            || lowerName.Contains("torso")
            || lowerName.Contains("chest")
            || lowerName.Contains("pelvis")
            || lowerName.Contains("hips")
            || lowerName.Contains("spine");
    }

    private static int GetDominantAxisIndex(Vector3 localDir)
    {
        float ax = Mathf.Abs(localDir.x);
        float ay = Mathf.Abs(localDir.y);
        float az = Mathf.Abs(localDir.z);
        if (ax >= ay && ax >= az)
        {
            return 0;
        }
        return ay >= az ? 1 : 2;
    }

    private static PhysicsMaterial GetSharedRagdollMaterial()
    {
        if (sharedRagdollMaterial == null)
        {
            sharedRagdollMaterial = new PhysicsMaterial("RagdollBoneMat")
            {
                bounciness = 0.2f,
                dynamicFriction = 0.6f,
                staticFriction = 0.6f,
                bounceCombine = PhysicsMaterialCombine.Average,
                frictionCombine = PhysicsMaterialCombine.Average
            };
        }
        return sharedRagdollMaterial;
    }
}
