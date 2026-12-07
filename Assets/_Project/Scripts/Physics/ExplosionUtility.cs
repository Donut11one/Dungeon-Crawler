using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Shared server-authoritative explosion handler used by RPG rockets, placed land mines,
/// and chain-detonating explosives. Ensures consistent radial damage falloff, ragdoll launch
/// impulses, loose prop physics, and explosive chain reactions without duplicating logic.
/// </summary>
public static class ExplosionUtility
{
    private sealed class ExplosionTargetInfo
    {
        public Transform Root;
        public NetworkObject NetObj;
        public EnemyHealth EnemyHealth;
        public PlayerHealth PlayerHealth;
        public IDamageable Damageable;
        public Rigidbody BodyRb;
        public Vector3 ClosestPoint;
        public float ClosestDistance;
    }

    public static void ApplyServerExplosion(
        Vector3 center,
        Vector3 surfaceNormal,
        int baseDamage,
        float minDamageRatio,
        float blastRadius,
        float knockbackSpeed,
        float upwardLift,
        float ragdollDuration,
        float propExplosionForce,
        Transform attackerRoot = null,
        NetworkObject attackerNetObj = null,
        float selfDamageMultiplier = 1f,
        float selfKnockbackMultiplier = 1f,
        PlacedLandmine ignoredSourceMine = null)
    {
        Collider[] overlapped = Physics.OverlapSphere(center, blastRadius, ~0, QueryTriggerInteraction.Ignore);
        Dictionary<Transform, ExplosionTargetInfo> targets = new Dictionary<Transform, ExplosionTargetInfo>();
        HashSet<Rigidbody> looseProps = new HashSet<Rigidbody>();
        HashSet<PlacedLandmine> chainMines = new HashSet<PlacedLandmine>();

        for (int i = 0; i < overlapped.Length; i++)
        {
            Collider col = overlapped[i];
            if (col == null)
            {
                continue;
            }

            PlacedLandmine hitMine = col.GetComponentInParent<PlacedLandmine>();
            if (hitMine != null)
            {
                if (hitMine != ignoredSourceMine)
                {
                    chainMines.Add(hitMine);
                }
                continue;
            }

            Vector3 closestPt = col.ClosestPoint(center);
            float dist = Vector3.Distance(center, closestPt);

            EnemyHealth enemyHealth = col.GetComponentInParent<EnemyHealth>();
            PlayerHealth playerHealth = col.GetComponentInParent<PlayerHealth>();
            IDamageable damageable = enemyHealth != null
                ? (IDamageable)enemyHealth
                : (playerHealth != null ? (IDamageable)playerHealth : col.GetComponentInParent<IDamageable>());

            if (enemyHealth == null && playerHealth == null && damageable == null)
            {
                Rigidbody propRb = col.attachedRigidbody ?? col.GetComponentInParent<Rigidbody>();
                if (propRb != null && !propRb.isKinematic)
                {
                    looseProps.Add(propRb);
                }
                continue;
            }

            NetworkObject netObj = col.GetComponentInParent<NetworkObject>();
            Transform entityRoot = netObj != null
                ? netObj.transform
                : (enemyHealth != null ? enemyHealth.transform : (playerHealth != null ? playerHealth.transform : col.transform.root));

            if (!targets.TryGetValue(entityRoot, out ExplosionTargetInfo info))
            {
                info = new ExplosionTargetInfo
                {
                    Root = entityRoot,
                    NetObj = netObj,
                    EnemyHealth = enemyHealth,
                    PlayerHealth = playerHealth,
                    Damageable = damageable,
                    BodyRb = entityRoot.GetComponent<Rigidbody>(),
                    ClosestPoint = closestPt,
                    ClosestDistance = dist
                };
                targets[entityRoot] = info;
            }
            else if (dist < info.ClosestDistance)
            {
                info.ClosestDistance = dist;
                info.ClosestPoint = closestPt;
            }
        }

        int safeBaseDamage = Mathf.Max(1, baseDamage);

        foreach (var kvp in targets)
        {
            ExplosionTargetInfo info = kvp.Value;
            float falloff = Mathf.Clamp01(1f - (info.ClosestDistance / Mathf.Max(0.1f, blastRadius)));
            float damageFactor = Mathf.Lerp(minDamageRatio, 1.0f, falloff);
            float forceScale = Mathf.Lerp(0.45f, 1.15f, falloff);

            bool isSelf = (attackerRoot != null && info.Root == attackerRoot)
                       || (attackerNetObj != null && info.NetObj == attackerNetObj);
            if (isSelf)
            {
                damageFactor *= selfDamageMultiplier;
                forceScale *= selfKnockbackMultiplier;
            }

            int finalDamage = Mathf.Max(1, Mathf.RoundToInt(safeBaseDamage * damageFactor));

            Vector3 bodyCenter = info.Root.position + Vector3.up * 0.9f;
            Vector3 away = bodyCenter - center;
            away.y = 0f;

            Vector3 horizDir;
            if (away.sqrMagnitude > 0.01f)
            {
                horizDir = away.normalized;
            }
            else
            {
                Vector3 fallbackHoriz = new Vector3(surfaceNormal.x, 0f, surfaceNormal.z);
                if (fallbackHoriz.sqrMagnitude > 0.01f)
                {
                    horizDir = fallbackHoriz.normalized;
                }
                else
                {
                    Vector2 randCircle = Random.insideUnitCircle.normalized;
                    horizDir = new Vector3(randCircle.x, 0f, randCircle.y);
                }
            }

            float targetMass = info.BodyRb != null && info.BodyRb.mass > 1f ? info.BodyRb.mass : 60f;
            Vector3 launchImpulse = (horizDir * (knockbackSpeed * forceScale) + Vector3.up * (upwardLift * forceScale)) * targetMass;
            Vector3 spinTorque = new Vector3(Random.Range(-1f, 1f), Random.Range(-0.8f, 0.8f), Random.Range(-1f, 1f)).normalized
                * (Random.Range(10f, 17f) * forceScale);

            if (info.EnemyHealth != null)
            {
                info.EnemyHealth.ApplyExplosionDamage(finalDamage, launchImpulse, spinTorque, ragdollDuration);
            }
            else if (info.PlayerHealth != null)
            {
                info.PlayerHealth.ApplyExplosionDamage(finalDamage, launchImpulse, spinTorque, ragdollDuration);
            }
            else if (info.Damageable != null)
            {
                info.Damageable.TakeDamage(finalDamage, launchImpulse.normalized * 12f, isHeavyHit: true);
            }
        }

        // Launch loose physical scrap props, dropped pickups, and crates in the blast wave
        foreach (Rigidbody propRb in looseProps)
        {
            if (propRb == null)
            {
                continue;
            }

            propRb.AddExplosionForce(propExplosionForce, center, blastRadius, 1.5f, ForceMode.Impulse);
            propRb.AddTorque(Random.insideUnitSphere * 14f, ForceMode.VelocityChange);
        }

        // Trigger chain detonations on nearby armed land mines
        foreach (PlacedLandmine mine in chainMines)
        {
            if (mine != null)
            {
                mine.TriggerChainDetonationServer();
            }
        }
    }

    public static void SpawnExplosionVisuals(Vector3 center, float blastRadius)
    {
        RpgRocketProjectile.SpawnExplosionVisuals(center, blastRadius);
    }
}
