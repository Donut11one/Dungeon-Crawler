using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Client-driven visual &amp; collision rocket projectile fired by the RPG Launcher.
/// Uses shooter-confirmed server detonation: the shooter's instance notifies the server
/// on impact/detonation, while remote clients simulate matching visual rockets until
/// the server broadcasts the synchronized explosion VFX.
/// </summary>
public class RpgRocketProjectile : MonoBehaviour
{
    private const float RocketHitRadius = 0.14f;
    private const float MaxRocketLifetime = 6.0f;

    private static readonly List<RpgRocketProjectile> ActiveVisualRockets = new List<RpgRocketProjectile>();

    private Vector3 flightDirection;
    private float speed = 30f;
    private float maxTravelRange = 45f;
    private float traveledDistance;
    private float elapsedTime;
    private bool isVisualOnly;
    private bool hasDetonated;
    private bool initialized;

    private Transform shooterRoot;
    private PlayerRangedCombat combatOwner;
    private TrailRenderer smokeTrail;
    private Material trailMaterial;

    public void Initialize(
        Vector3 direction,
        float rocketSpeed,
        float maxRange,
        Transform shooter,
        PlayerRangedCombat combat,
        bool visualOnly)
    {
        flightDirection = direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector3.forward;
        speed = rocketSpeed > 1f ? rocketSpeed : 30f;
        maxTravelRange = maxRange > 1f ? maxRange : 45f;
        shooterRoot = shooter != null ? shooter.root : null;
        combatOwner = combat;
        isVisualOnly = visualOnly;

        transform.rotation = Quaternion.LookRotation(flightDirection);
        BuildVisuals();

        if (isVisualOnly && !ActiveVisualRockets.Contains(this))
        {
            ActiveVisualRockets.Add(this);
        }

        initialized = true;
    }

    private void OnDestroy()
    {
        if (isVisualOnly)
        {
            ActiveVisualRockets.Remove(this);
        }
        if (trailMaterial != null)
        {
            Destroy(trailMaterial);
        }
    }

    /// <summary>
    /// Cleans up the matching visual-only rocket when the authoritative server explosion arrives.
    /// </summary>
    public static void ClearNearestVisualRocket(Vector3 detonatePos)
    {
        RpgRocketProjectile closest = null;
        float bestDistSq = 9f; // Within 3m of expected detonation path

        for (int i = ActiveVisualRockets.Count - 1; i >= 0; i--)
        {
            RpgRocketProjectile rocket = ActiveVisualRockets[i];
            if (rocket == null)
            {
                ActiveVisualRockets.RemoveAt(i);
                continue;
            }

            float distSq = (rocket.transform.position - detonatePos).sqrMagnitude;
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                closest = rocket;
            }
        }

        if (closest != null)
        {
            ActiveVisualRockets.Remove(closest);
            Destroy(closest.gameObject);
        }
    }

    private void Update()
    {
        if (!initialized || hasDetonated)
        {
            return;
        }

        float dt = Time.deltaTime;
        elapsedTime += dt;

        if (elapsedTime >= MaxRocketLifetime)
        {
            DetonateAt(transform.position, -flightDirection);
            return;
        }

        Vector3 prevPos = transform.position;
        float stepDist = speed * dt;
        Vector3 nextPos = prevPos + flightDirection * stepDist;

        if (TryFindImpact(prevPos, flightDirection, stepDist, out RaycastHit hit))
        {
            transform.position = hit.point;
            Vector3 safePos = hit.point + hit.normal * 0.14f;
            DetonateAt(safePos, hit.normal);
            return;
        }

        transform.position = nextPos;
        traveledDistance += stepDist;

        if (traveledDistance >= maxTravelRange)
        {
            DetonateAt(transform.position, -flightDirection);
        }
    }

    private bool TryFindImpact(Vector3 origin, Vector3 dir, float distance, out RaycastHit bestHit)
    {
        RaycastHit[] hits = Physics.SphereCastAll(
            origin,
            RocketHitRadius,
            dir,
            distance + 0.05f,
            ~0,
            QueryTriggerInteraction.Ignore);

        float closestDist = float.MaxValue;
        bestHit = default;
        bool found = false;

        for (int i = 0; i < hits.Length; i++)
        {
            Collider col = hits[i].collider;
            if (col == null)
            {
                continue;
            }

            if (shooterRoot != null && col.transform.root == shooterRoot)
            {
                continue;
            }

            if (hits[i].distance < closestDist)
            {
                closestDist = hits[i].distance;
                bestHit = hits[i];
                found = true;
            }
        }

        return found;
    }

    private void DetonateAt(Vector3 detonatePos, Vector3 surfaceNormal)
    {
        if (hasDetonated)
        {
            return;
        }

        hasDetonated = true;

        if (!isVisualOnly && combatOwner != null)
        {
            combatOwner.DetonateRpgServerRpc(detonatePos, surfaceNormal);
        }

        Destroy(gameObject);
    }

    private void BuildVisuals()
    {
        GameObject rocketPrefab = Resources.Load<GameObject>("Items/RpgRocketVisual");
        if (rocketPrefab != null)
        {
            GameObject visual = Instantiate(rocketPrefab, transform);
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = Quaternion.identity;
            visual.transform.localScale = Vector3.one;

            Collider[] colliders = visual.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                Destroy(colliders[i]);
            }

            Renderer[] renderers = visual.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                renderers[i].shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }
        else
        {
            BuildFallbackRocketMesh();
        }

        // Fiery exhaust trail behind the warhead
        smokeTrail = gameObject.AddComponent<TrailRenderer>();
        smokeTrail.time = 0.36f;
        smokeTrail.startWidth = 0.14f;
        smokeTrail.endWidth = 0.02f;
        smokeTrail.minVertexDistance = 0.06f;
        smokeTrail.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        Shader spriteShader = Shader.Find("Sprites/Default");
        if (spriteShader != null)
        {
            trailMaterial = new Material(spriteShader);
            smokeTrail.material = trailMaterial;
        }

        Gradient trailGrad = new Gradient();
        trailGrad.SetKeys(
            new[]
            {
                new GradientColorKey(new Color(1.0f, 0.72f, 0.18f), 0.0f),
                new GradientColorKey(new Color(0.95f, 0.35f, 0.08f), 0.35f),
                new GradientColorKey(new Color(0.35f, 0.35f, 0.35f), 1.0f)
            },
            new[]
            {
                new GradientAlphaKey(0.95f, 0.0f),
                new GradientAlphaKey(0.65f, 0.45f),
                new GradientAlphaKey(0.0f, 1.0f)
            });
        smokeTrail.colorGradient = trailGrad;

        GameObject lightObj = new GameObject("RocketExhaustLight");
        lightObj.transform.SetParent(transform, false);
        lightObj.transform.localPosition = new Vector3(0f, 0f, -0.25f);
        Light exhaustLight = lightObj.AddComponent<Light>();
        exhaustLight.type = LightType.Point;
        exhaustLight.color = new Color(1f, 0.55f, 0.12f);
        exhaustLight.intensity = 3.5f;
        exhaustLight.range = 6.0f;
    }

    private void BuildFallbackRocketMesh()
    {
        GameObject body = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        body.transform.SetParent(transform, false);
        body.transform.localPosition = Vector3.zero;
        body.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        body.transform.localScale = new Vector3(0.11f, 0.22f, 0.11f);
        Destroy(body.GetComponent<Collider>());

        Renderer bodyRend = body.GetComponent<Renderer>();
        if (bodyRend != null)
        {
            bodyRend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            MaterialHelper.ApplyMaterial(bodyRend, new Color(0.28f, 0.34f, 0.24f));
        }

        GameObject tip = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        tip.transform.SetParent(transform, false);
        tip.transform.localPosition = new Vector3(0f, 0f, 0.22f);
        tip.transform.localScale = new Vector3(0.12f, 0.12f, 0.16f);
        Destroy(tip.GetComponent<Collider>());

        Renderer tipRend = tip.GetComponent<Renderer>();
        if (tipRend != null)
        {
            tipRend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            MaterialHelper.ApplyMaterial(tipRend, new Color(0.85f, 0.25f, 0.1f));
        }
    }

    /// <summary>
    /// Spawns synchronized fiery explosion visuals, shockwave ring (matching blast radius), and audio.
    /// </summary>
    public static void SpawnExplosionVisuals(Vector3 center, float blastRadius)
    {
        ClearNearestVisualRocket(center);

        float safeRadius = Mathf.Max(1.0f, blastRadius);
        GameObject vfxRoot = new GameObject("RpgExplosionVfx");
        vfxRoot.transform.position = center;

        RpgExplosionVfxRunner runner = vfxRoot.AddComponent<RpgExplosionVfxRunner>();
        runner.Play(safeRadius);
    }
}

/// <summary>
/// Self-cleaning runner that animates an RPG blast's fireball, shockwave sphere, flash light, debris sparks, and sound.
/// </summary>
public class RpgExplosionVfxRunner : MonoBehaviour
{
    private const float TotalDuration = 0.72f;
    private const int SparkCount = 16;

    private float targetRadius = 6.5f;
    private float elapsed;

    private Transform fireballTransform;
    private Material fireballMat;

    private Transform shockwaveTransform;
    private Material shockwaveMat;

    private Light flashLight;

    private Transform[] sparks;
    private Vector3[] sparkVelocities;
    private Material sparkMat;

    public void Play(float blastRadius)
    {
        targetRadius = Mathf.Max(1.0f, blastRadius);

        Shader transparentShader = Shader.Find("Sprites/Default");

        // 1. Expanding incandescent fireball core
        GameObject fireball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        fireball.name = "FireballCore";
        fireball.transform.SetParent(transform, false);
        Destroy(fireball.GetComponent<Collider>());
        fireballTransform = fireball.transform;

        Renderer fireRend = fireball.GetComponent<Renderer>();
        if (fireRend != null)
        {
            fireRend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            fireballMat = transparentShader != null ? new Material(transparentShader) : MaterialHelper.CreateLitMaterial(fireRend, new Color(1f, 0.48f, 0.08f, 0.92f));
            fireballMat.color = new Color(1.0f, 0.52f, 0.10f, 0.95f);
            fireRend.material = fireballMat;
        }

        // 2. Outer shockwave sphere visualizing the configured blast radius
        GameObject shockwave = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        shockwave.name = "BlastShockwave";
        shockwave.transform.SetParent(transform, false);
        Destroy(shockwave.GetComponent<Collider>());
        shockwaveTransform = shockwave.transform;

        Renderer shockRend = shockwave.GetComponent<Renderer>();
        if (shockRend != null)
        {
            shockRend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            shockwaveMat = transparentShader != null ? new Material(transparentShader) : MaterialHelper.CreateLitMaterial(shockRend, new Color(1f, 0.78f, 0.35f, 0.35f));
            shockwaveMat.color = new Color(1.0f, 0.78f, 0.35f, 0.35f);
            shockRend.material = shockwaveMat;
        }

        // 3. Intense orange-amber point flash
        GameObject lightObj = new GameObject("ExplosionFlashLight");
        lightObj.transform.SetParent(transform, false);
        flashLight = lightObj.AddComponent<Light>();
        flashLight.type = LightType.Point;
        flashLight.color = new Color(1.0f, 0.56f, 0.16f);
        flashLight.intensity = 14f;
        flashLight.range = targetRadius * 2.6f;

        // 4. Shrapnel & fiery ember sparks
        sparks = new Transform[SparkCount];
        sparkVelocities = new Vector3[SparkCount];
        if (transparentShader != null)
        {
            sparkMat = new Material(transparentShader);
            sparkMat.color = new Color(1.0f, 0.68f, 0.18f, 1.0f);
        }

        for (int i = 0; i < SparkCount; i++)
        {
            GameObject spark = GameObject.CreatePrimitive(PrimitiveType.Cube);
            spark.transform.SetParent(transform, false);
            spark.transform.localScale = Vector3.one * 0.18f;
            Destroy(spark.GetComponent<Collider>());

            Renderer sparkRend = spark.GetComponent<Renderer>();
            if (sparkRend != null)
            {
                sparkRend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                if (sparkMat != null)
                {
                    sparkRend.sharedMaterial = sparkMat;
                }
                else
                {
                    MaterialHelper.ApplyMaterial(sparkRend, new Color(1.0f, 0.65f, 0.15f));
                }
            }

            Vector3 dir = Random.onUnitSphere;
            dir.y = Mathf.Abs(dir.y) * 0.75f + 0.25f;
            dir.Normalize();

            sparks[i] = spark.transform;
            sparkVelocities[i] = dir * Random.Range(targetRadius * 1.4f, targetRadius * 2.8f);
        }

        // 5. Spatialized sub-bass explosion audio
        AudioSource audioSource = gameObject.AddComponent<AudioSource>();
        audioSource.clip = ProceduralWeaponAudio.GetRpgExplosionClip();
        audioSource.spatialBlend = 0.85f;
        audioSource.minDistance = 6f;
        audioSource.maxDistance = 55f;
        audioSource.rolloffMode = AudioRolloffMode.Linear;
        audioSource.volume = 1.0f;
        audioSource.pitch = Random.Range(0.94f, 1.06f);
        audioSource.Play();
    }

    private void Update()
    {
        float dt = Time.deltaTime;
        elapsed += dt;

        float t = Mathf.Clamp01(elapsed / TotalDuration);

        if (fireballTransform != null)
        {
            float coreDiameter = Mathf.Lerp(0.5f, targetRadius * 1.05f, 1f - Mathf.Pow(1f - t, 3f));
            fireballTransform.localScale = Vector3.one * coreDiameter;

            if (fireballMat != null)
            {
                Color c = Color.Lerp(new Color(1.0f, 0.72f, 0.18f), new Color(0.85f, 0.22f, 0.04f), t);
                c.a = Mathf.Clamp01(1f - t * 1.25f) * 0.9f;
                fireballMat.color = c;
            }
        }

        if (shockwaveTransform != null)
        {
            float ringProgress = Mathf.Clamp01(t / 0.55f);
            float shockDiameter = Mathf.Lerp(0.8f, targetRadius * 2.0f, 1f - Mathf.Pow(1f - ringProgress, 2f));
            shockwaveTransform.localScale = Vector3.one * shockDiameter;

            if (shockwaveMat != null)
            {
                Color c = new Color(1.0f, 0.78f, 0.38f, Mathf.Clamp01(1f - ringProgress) * 0.26f);
                shockwaveMat.color = c;
            }
        }

        if (flashLight != null)
        {
            flashLight.intensity = Mathf.Lerp(14f, 0f, Mathf.Clamp01(t * 1.6f));
        }

        if (sparks != null)
        {
            float sparkScale = Mathf.Max(0.01f, (1f - t) * 0.20f);
            for (int i = 0; i < sparks.Length; i++)
            {
                if (sparks[i] == null)
                {
                    continue;
                }

                sparkVelocities[i] += Vector3.down * 18f * dt;
                sparks[i].position += sparkVelocities[i] * dt;
                sparks[i].localScale = Vector3.one * sparkScale;
                sparks[i].Rotate(360f * dt, 240f * dt, 0f);
            }
        }

        if (elapsed >= 1.1f)
        {
            if (fireballMat != null)
            {
                Destroy(fireballMat);
            }
            if (shockwaveMat != null)
            {
                Destroy(shockwaveMat);
            }
            if (sparkMat != null)
            {
                Destroy(sparkMat);
            }

            Destroy(gameObject);
        }
    }
}
