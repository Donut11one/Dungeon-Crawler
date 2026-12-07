using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Networked extraction zone with a built-in enclosed containment bay so dropped items stay inside.
/// Players enter the bay and press [E] to initiate extraction.
/// </summary>
public class ExtractionPoint : MonoBehaviour
{
    [Header("Visual Animation")]
    [SerializeField] private float pulseSpeed = 2f;
    [SerializeField] private float pulseScale = 0.035f;
    [SerializeField] private float padRadius = 2.22f;

    [Header("Containment Bay")]
    [SerializeField] private float enclosureRadius = 2.15f;
    [SerializeField] private float lowerWallHeight = 0.56f;
    [SerializeField] private float totalWallHeight = 0.92f;
    [SerializeField] private float thresholdCurbHeight = 0.16f;

    private Transform padDiscTransform;
    private Vector3 padDiscBaseScale = new Vector3(4.06f, 0.015f, 4.06f);
    private Renderer zoneRenderer;
    private static Texture2D promptTexture;

    private void Awake()
    {
        EnsureContainmentEnclosure(false);
    }

    private void Update()
    {
        if (GameManager.Instance == null)
        {
            return;
        }

        if (GameManager.Instance.CurrentState.Value != GameManager.GameState.Playing)
        {
            return;
        }

        // Pulse only the visual glowing floor disc (never scale the root or enclosure colliders)
        if (padDiscTransform != null)
        {
            float pulse = 1f + Mathf.Sin(Time.time * pulseSpeed) * pulseScale;
            padDiscTransform.localScale = new Vector3(
                padDiscBaseScale.x * pulse,
                padDiscBaseScale.y,
                padDiscBaseScale.z * pulse
            );
        }

        // Check if local player is standing on the pad and wants to extract
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsClient)
        {
            UpdateLocalPlayerInteraction();
        }
    }

    /// <summary>
    /// Ensures the extraction point has a clean unit-scale root, a glowing pad disc,
    /// and a 3D enclosed containment bay (7 walls + translucent glass + walkable ramped entrance sill)
    /// so dropped scrap and items stay inside without blocking players.
    /// </summary>
    public void EnsureContainmentEnclosure(bool forceRebuild = false)
    {
        // Guard against legacy stretched primitive cylinder scales on the root transform
        transform.localScale = Vector3.one;

        MeshRenderer rootRend = GetComponent<MeshRenderer>();
        if (rootRend != null)
        {
            rootRend.enabled = false;
        }

        Collider[] rootCols = GetComponents<Collider>();
        SphereCollider triggerSphere = null;
        for (int i = 0; i < rootCols.Length; i++)
        {
            Collider c = rootCols[i];
            if (c == null)
            {
                continue;
            }

            if (c is SphereCollider sc && triggerSphere == null)
            {
                triggerSphere = sc;
                triggerSphere.isTrigger = true;
                triggerSphere.radius = padRadius;
                triggerSphere.center = Vector3.up * 0.45f;
            }
            else
            {
                c.enabled = false;
            }
        }

        if (triggerSphere == null)
        {
            triggerSphere = gameObject.AddComponent<SphereCollider>();
            triggerSphere.isTrigger = true;
            triggerSphere.radius = padRadius;
            triggerSphere.center = Vector3.up * 0.45f;
        }

        Transform existingEnclosure = transform.Find("ExtractionEnclosure");
        if (existingEnclosure != null)
        {
            if (!forceRebuild)
            {
                padDiscTransform = existingEnclosure.Find("PadGlowDisc");
                if (padDiscTransform != null)
                {
                    padDiscBaseScale = padDiscTransform.localScale;
                    zoneRenderer = padDiscTransform.GetComponent<Renderer>();
                }
                return;
            }

            if (Application.isPlaying)
            {
                existingEnclosure.gameObject.SetActive(false);
                existingEnclosure.SetParent(null, false);
                Destroy(existingEnclosure.gameObject);
            }
            else
            {
                DestroyImmediate(existingEnclosure.gameObject);
            }
        }

        TryAutoOrientTowardRoomDoorway();

        float localFloorY = DetectLocalFloorY();

        GameObject enclosureRoot = new GameObject("ExtractionEnclosure");
        enclosureRoot.transform.SetParent(transform, false);
        enclosureRoot.transform.localPosition = Vector3.zero;
        enclosureRoot.transform.localRotation = Quaternion.identity;
        enclosureRoot.transform.localScale = Vector3.one;

        // 1. Glowing floor extraction disc inside the enclosure (visual only, no collider)
        GameObject padDisc = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        padDisc.name = "PadGlowDisc";
        padDisc.transform.SetParent(enclosureRoot.transform, false);
        float discDiameter = (enclosureRadius - 0.12f) * 2f;
        padDisc.transform.localPosition = new Vector3(0f, localFloorY + 0.015f, 0f);
        padDisc.transform.localRotation = Quaternion.identity;
        padDisc.transform.localScale = new Vector3(discDiameter, 0.015f, discDiameter);

        Collider discCol = padDisc.GetComponent<Collider>();
        if (discCol != null)
        {
            if (Application.isPlaying)
            {
                Destroy(discCol);
            }
            else
            {
                DestroyImmediate(discCol);
            }
        }

        padDiscTransform = padDisc.transform;
        padDiscBaseScale = padDiscTransform.localScale;
        zoneRenderer = padDisc.GetComponent<Renderer>();
        if (zoneRenderer != null)
        {
            Material mat = MaterialHelper.CreateLitMaterial(zoneRenderer, new Color(0.12f, 0.9f, 0.45f));
            if (mat != null)
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", new Color(0.10f, 0.85f, 0.35f) * 0.65f);
            }
            if (Application.isPlaying)
            {
                zoneRenderer.material = mat;
            }
            else
            {
                zoneRenderer.sharedMaterial = mat;
            }
        }

        // 2. 7 enclosed octagonal sides (skipping side 0 at +Z which is the walkable doorway entrance)
        Color lowerWallCol = new Color(0.15f, 0.19f, 0.18f);
        Color postCol = new Color(0.21f, 0.25f, 0.24f);
        Color railCol = new Color(0.24f, 0.28f, 0.27f);
        Color glassCol = new Color(0.14f, 0.92f, 0.48f, 0.32f);
        Color beaconCol = new Color(0.15f, 1.0f, 0.42f);

        float sideWidth = 2f * enclosureRadius * Mathf.Tan(22.5f * Mathf.Deg2Rad) + 0.12f;
        float glassHeight = Mathf.Max(0.12f, totalWallHeight - lowerWallHeight);

        for (int i = 1; i < 8; i++)
        {
            float angleDeg = i * 45f;
            Quaternion segRot = Quaternion.Euler(0f, angleDeg, 0f);
            Vector3 radialDir = segRot * Vector3.forward;
            Vector3 wallBase = radialDir * enclosureRadius;

            CreateEnclosurePart(
                enclosureRoot.transform,
                $"ContainmentWall_{i}",
                wallBase + Vector3.up * (localFloorY + lowerWallHeight * 0.5f),
                segRot,
                new Vector3(sideWidth, lowerWallHeight, 0.14f),
                lowerWallCol,
                false,
                false
            );

            CreateEnclosurePart(
                enclosureRoot.transform,
                $"ContainmentGlass_{i}",
                wallBase + Vector3.up * (localFloorY + lowerWallHeight + glassHeight * 0.5f),
                segRot,
                new Vector3(sideWidth - 0.06f, glassHeight, 0.06f),
                glassCol,
                true,
                false
            );

            CreateEnclosurePart(
                enclosureRoot.transform,
                $"ContainmentRail_{i}",
                wallBase + Vector3.up * (localFloorY + totalWallHeight + 0.025f),
                segRot,
                new Vector3(sideWidth, 0.05f, 0.09f),
                railCol,
                false,
                false
            );
        }

        // 3. Structural octagonal vertex bollards (two taller glowing beacons framing the +Z doorway)
        float vertexRadius = enclosureRadius / Mathf.Cos(22.5f * Mathf.Deg2Rad);
        for (int v = 0; v < 8; v++)
        {
            float angleDeg = 22.5f + v * 45f;
            Quaternion postRot = Quaternion.Euler(0f, angleDeg, 0f);
            Vector3 postPosXZ = (postRot * Vector3.forward) * vertexRadius;
            bool isDoorwayPillar = (v == 0 || v == 7);
            float postH = isDoorwayPillar ? 1.24f : (totalWallHeight + 0.12f);
            float postThickness = isDoorwayPillar ? 0.18f : 0.15f;

            CreateEnclosurePart(
                enclosureRoot.transform,
                isDoorwayPillar ? $"DoorwayBollard_{v}" : $"CornerPost_{v}",
                postPosXZ + Vector3.up * (localFloorY + postH * 0.5f),
                postRot,
                new Vector3(postThickness, postH, postThickness),
                postCol,
                false,
                false
            );

            CreateEnclosurePart(
                enclosureRoot.transform,
                isDoorwayPillar ? $"DoorwayBeacon_{v}" : $"PostCap_{v}",
                postPosXZ + Vector3.up * (localFloorY + postH + 0.045f),
                postRot,
                new Vector3(postThickness + 0.01f, 0.09f, postThickness + 0.01f),
                beaconCol,
                false,
                true
            );
        }

        // 4. Front (+Z) walkable threshold curb + beveled ramps (blocks loose rolling items, effortless to walk across)
        float rampWidth = 2f * enclosureRadius * Mathf.Tan(22.5f * Mathf.Deg2Rad) + 0.04f;
        float crestZ = enclosureRadius;
        float crestDepth = 0.12f;
        Color curbCol = new Color(0.22f, 0.34f, 0.26f);

        CreateEnclosurePart(
            enclosureRoot.transform,
            "DoorwayThresholdCrest",
            new Vector3(0f, localFloorY + thresholdCurbHeight * 0.5f, crestZ),
            Quaternion.identity,
            new Vector3(rampWidth, thresholdCurbHeight, crestDepth),
            curbCol,
            false,
            false
        );

        // Inner sloped retention face (normal.y ~0.89 so players walk out effortlessly while items stay inside)
        BuildBeveledRamp(
            enclosureRoot.transform,
            "DoorwayInnerRamp",
            rampWidth,
            crestZ - crestDepth * 0.5f - 0.32f,
            crestZ - crestDepth * 0.5f,
            thresholdCurbHeight,
            localFloorY,
            curbCol
        );

        // Outer gentle approach ramp (normal.y ~0.95)
        BuildBeveledRamp(
            enclosureRoot.transform,
            "DoorwayOuterRamp",
            rampWidth,
            crestZ + crestDepth * 0.5f + 0.50f,
            crestZ + crestDepth * 0.5f,
            thresholdCurbHeight,
            localFloorY,
            curbCol
        );
    }

    private void TryAutoOrientTowardRoomDoorway()
    {
        if (Quaternion.Angle(transform.rotation, Quaternion.identity) > 1f)
        {
            return;
        }

        DungeonRoom room = GetComponentInParent<DungeonRoom>();
        if (room == null)
        {
            DungeonRoom[] rooms = FindObjectsByType<DungeonRoom>(FindObjectsInactive.Exclude);
            float bestDistSq = 64f;
            for (int i = 0; i < rooms.Length; i++)
            {
                if (rooms[i] == null)
                {
                    continue;
                }

                float dSq = (rooms[i].transform.position - transform.position).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    room = rooms[i];
                }
            }
        }

        if (room != null && room.Doorways != null && room.Doorways.Count > 0)
        {
            WallSide side = room.Doorways[0].side;
            Vector3 localDir = side switch
            {
                WallSide.North => Vector3.forward,
                WallSide.South => Vector3.back,
                WallSide.East => Vector3.right,
                _ => Vector3.left
            };

            Vector3 worldDir = room.transform.TransformDirection(localDir);
            worldDir.y = 0f;
            if (worldDir.sqrMagnitude > 0.001f)
            {
                transform.rotation = Quaternion.LookRotation(worldDir.normalized, Vector3.up);
            }
        }
    }

    private float DetectLocalFloorY()
    {
        Physics.SyncTransforms();

        RaycastHit[] hits = Physics.RaycastAll(
            transform.position + Vector3.up * 0.6f,
            Vector3.down,
            1.6f,
            ~0,
            QueryTriggerInteraction.Ignore
        );

        float closestDist = float.MaxValue;
        float detectedWorldY = transform.position.y + 0.05f;
        bool found = false;

        for (int i = 0; i < hits.Length; i++)
        {
            RaycastHit hit = hits[i];
            if (hit.collider == null || hit.transform.IsChildOf(transform))
            {
                continue;
            }

            if (hit.normal.y >= 0.7f && hit.distance < closestDist)
            {
                closestDist = hit.distance;
                detectedWorldY = hit.point.y;
                found = true;
            }
        }

        if (!found)
        {
            return 0f;
        }

        return detectedWorldY - transform.position.y;
    }

    private static void BuildBeveledRamp(
        Transform parent,
        string name,
        float width,
        float floorEdgeZ,
        float crestEdgeZ,
        float height,
        float localFloorY,
        Color color)
    {
        float dz = crestEdgeZ - floorEdgeZ;
        float horizontalRun = Mathf.Abs(dz);
        if (horizontalRun < 0.05f)
        {
            return;
        }

        const float slabThickness = 0.08f;
        float slopeLength = Mathf.Sqrt(horizontalRun * horizontalRun + height * height);
        float slopeAngle = Mathf.Atan2(height, horizontalRun) * Mathf.Rad2Deg;
        float signedPitch = dz >= 0f ? -slopeAngle : slopeAngle;
        Quaternion rot = Quaternion.Euler(signedPitch, 0f, 0f);

        Vector3 topMidpoint = new Vector3(0f, localFloorY + height * 0.5f, (floorEdgeZ + crestEdgeZ) * 0.5f);
        Vector3 centerPos = topMidpoint - (rot * Vector3.up) * (slabThickness * 0.5f);

        CreateEnclosurePart(
            parent,
            name,
            centerPos,
            rot,
            new Vector3(width, slabThickness, slopeLength),
            color,
            false,
            false
        );
    }

    private static GameObject CreateEnclosurePart(
        Transform parent,
        string name,
        Vector3 localPos,
        Quaternion localRot,
        Vector3 localScale,
        Color color,
        bool transparent,
        bool emissive)
    {
        GameObject part = GameObject.CreatePrimitive(PrimitiveType.Cube);
        part.name = name;
        part.transform.SetParent(parent, false);
        part.transform.localPosition = localPos;
        part.transform.localRotation = localRot;
        part.transform.localScale = localScale;

        Renderer rend = part.GetComponent<Renderer>();
        if (rend != null)
        {
            if (transparent)
            {
                MaterialHelper.ApplyTransparentMaterial(rend, color);
                rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
            else if (emissive)
            {
                Material mat = MaterialHelper.CreateLitMaterial(rend, color);
                if (mat != null)
                {
                    mat.EnableKeyword("_EMISSION");
                    mat.SetColor("_EmissionColor", color * 1.1f);
                }
                if (Application.isPlaying)
                {
                    rend.material = mat;
                }
                else
                {
                    rend.sharedMaterial = mat;
                }
            }
            else
            {
                MaterialHelper.ApplyMaterial(rend, color);
            }
        }

        return part;
    }

    private void UpdateLocalPlayerInteraction()
    {
        GameObject localPlayer = GetLocalPlayer();
        if (localPlayer == null)
        {
            return;
        }

        ulong localId = NetworkManager.Singleton.LocalClientId;
        if (GameManager.Instance.IsPlayerExtracted(localId))
        {
            return;
        }

        PlayerHealth ph = localPlayer.GetComponent<PlayerHealth>();
        if (ph != null && ph.IsDead.Value)
        {
            return;
        }

        RagdollController ragdoll = localPlayer.GetComponent<RagdollController>();
        if (ragdoll != null && ragdoll.IsRagdolled.Value)
        {
            return;
        }

        if (IsPlayerOnPad(localPlayer))
        {
            if (Keyboard.current != null && Keyboard.current.eKey.wasPressedThisFrame)
            {
                GameManager.Instance.RequestExtractionServerRpc(localId);
            }
        }
    }

    public bool IsPlayerOnPad(GameObject player)
    {
        if (player == null)
        {
            return false;
        }

        return IsWorldPointInExtractionZone(player.transform.position, 0f);
    }

    /// <summary>
    /// Returns true if a world-space point (player or dropped scrap/item) sits on or directly over the extraction pad.
    /// </summary>
    public bool IsWorldPointInExtractionZone(Vector3 worldPos, float extraRadius = 0.06f)
    {
        Vector3 diff = worldPos - transform.position;
        float horizontalDist = new Vector2(diff.x, diff.z).magnitude;
        return horizontalDist <= (padRadius + extraRadius)
            && diff.y >= -1.0f
            && diff.y <= 3.8f;
    }

    /// <summary>
    /// Scans all active floor items/scrap currently resting inside this extraction zone.
    /// </summary>
    public void GetLootSummaryInZone(out int itemCount, out int totalScrapValue)
    {
        itemCount = 0;
        totalScrapValue = 0;

        WorldItemPickup[] pickups = FindObjectsByType<WorldItemPickup>(FindObjectsInactive.Exclude);
        if (pickups == null)
        {
            return;
        }

        for (int i = 0; i < pickups.Length; i++)
        {
            WorldItemPickup pickup = pickups[i];
            if (pickup == null || pickup.IsCollected.Value)
            {
                continue;
            }

            if (IsWorldPointInExtractionZone(pickup.transform.position))
            {
                itemCount++;
                totalScrapValue += pickup.GetStackScrapValue();
            }
        }
    }

    private void OnGUI()
    {
        if (GameManager.Instance == null || GameManager.Instance.CurrentState.Value != GameManager.GameState.Playing)
        {
            return;
        }

        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsClient)
        {
            return;
        }

        ulong localId = NetworkManager.Singleton.LocalClientId;
        if (GameManager.Instance.IsPlayerExtracted(localId))
        {
            return;
        }

        GameObject localPlayer = GetLocalPlayer();
        if (localPlayer == null || !IsPlayerOnPad(localPlayer))
        {
            return;
        }

        PlayerHealth ph = localPlayer.GetComponent<PlayerHealth>();
        if (ph != null && ph.IsDead.Value)
        {
            return;
        }

        RagdollController ragdoll = localPlayer.GetComponent<RagdollController>();
        if (ragdoll != null && ragdoll.IsRagdolled.Value)
        {
            return;
        }

        if (ArmoryShopUI.Instance != null && ArmoryShopUI.Instance.IsOpen)
        {
            return;
        }

        // Draw HUD prompt with live count/value of floor items placed inside the extraction zone
        GetLootSummaryInZone(out int padItems, out int padScrapValue);
        string promptText;
        if (padItems > 0 && padScrapValue > 0)
        {
            string itemLabel = padItems == 1 ? "ITEM" : "ITEMS";
            promptText = $"[E] INITIATE EXTRACTION (SECURES +${padScrapValue} SCRAP IN {padItems} PAD {itemLabel})";
        }
        else if (padItems > 0)
        {
            string itemLabel = padItems == 1 ? "ITEM" : "ITEMS";
            promptText = $"[E] INITIATE EXTRACTION (SECURES {padItems} PAD {itemLabel} TO BUNKER)";
        }
        else
        {
            promptText = "[E] INITIATE EXTRACTION (BRING HELD & PAD LOOT TO BUNKER)";
        }

        GUIStyle promptStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 14,
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            wordWrap = true
        };
        promptStyle.normal.textColor = new Color(0.4f, 1f, 0.5f);

        Rect promptRect = GameHUD.ComputeCenteredBoxRect(promptText, promptStyle, 320f, Screen.height * 0.5f + 85f, 32f, 12f, 36f);
        DrawPromptRect(promptRect, new Color(0.04f, 0.12f, 0.06f, 0.94f));
        DrawPromptRect(new Rect(promptRect.x - 1f, promptRect.y - 1f, promptRect.width + 2f, 2f), new Color(0.2f, 1f, 0.35f));

        GUI.Label(promptRect, promptText, promptStyle);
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

    private static GameObject GetLocalPlayer()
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
}
