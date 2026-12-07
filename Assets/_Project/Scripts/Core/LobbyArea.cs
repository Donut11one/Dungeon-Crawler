using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Independent staging lobby area.
/// Builds a dedicated 3D staging bunker/elevator room completely separate from the dungeon.
/// Manages player spawning in the lobby, mutual ready agreement before diving,
/// and returning players to the lobby upon extraction or round reset.
/// </summary>
public class LobbyArea : NetworkBehaviour
{
    public static LobbyArea Instance { get; private set; }

    public const float DefaultLobbyElevationY = 80f;
    public static readonly Vector3 DefaultLobbyCenter = new Vector3(0f, DefaultLobbyElevationY, -80f);

    [Header("Lobby Placement")]
    [SerializeField] private Vector3 lobbyCenter = new Vector3(0f, DefaultLobbyElevationY, -80f);
    [SerializeField, Tooltip("Minimum world Y elevation enforced so the starting bunker stays clear above extended dungeon maps (overrides older serialized y=0 scene values).")]
    private float minimumElevationY = DefaultLobbyElevationY;
    [SerializeField] private float roomWidth = 16f;
    [SerializeField] private float roomDepth = 12f;
    [SerializeField] private float wallHeight = 4f;
    [SerializeField] private float wallThickness = 0.3f;

    [Header("Colors")]
    [SerializeField] private Color floorColor = new Color(0.28f, 0.30f, 0.33f);
    [SerializeField] private Color wallColor = new Color(0.38f, 0.40f, 0.44f);
    [SerializeField] private Color ceilingColor = new Color(0.22f, 0.23f, 0.25f);
    [SerializeField] private Color elevatorColor = new Color(0.15f, 0.85f, 1.0f);

    [Header("Bunker Lighting")]
    [SerializeField] private Color bunkerLightColor = new Color(1.0f, 0.95f, 0.86f);
    [SerializeField] private float ceilingFixtureIntensity = 9.5f;
    [SerializeField] private float ceilingFixtureRange = 20f;
    [SerializeField] private float bunkerFillIntensity = 7.0f;
    [SerializeField] private float bunkerFillRange = 22f;

    [Header("Ready System")]
    public NetworkVariable<int> ReadyCount = new NetworkVariable<int>(
        0,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    public NetworkVariable<int> TotalPlayers = new NetworkVariable<int>(
        0,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    public NetworkVariable<float> DiveCountdown = new NetworkVariable<float>(
        -1f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private GameObject lobbyRoot;
    private readonly List<Vector3> lobbySpawnPoints = new();
    private GameObject elevatorPad;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;

        EnsureMinimumElevation();
        SetupSpawnPoints();
    }

    private void OnValidate()
    {
        EnsureMinimumElevation();
    }

    private void EnsureMinimumElevation()
    {
        if (lobbyCenter.y < minimumElevationY)
        {
            lobbyCenter.y = minimumElevationY;
        }
    }

    private void SetupSpawnPoints()
    {
        EnsureMinimumElevation();
        lobbySpawnPoints.Clear();
        lobbySpawnPoints.Add(lobbyCenter + new Vector3(-3f, 1f, -2f));
        lobbySpawnPoints.Add(lobbyCenter + new Vector3( 3f, 1f, -2f));
        lobbySpawnPoints.Add(lobbyCenter + new Vector3(-1f, 1f, -4f));
        lobbySpawnPoints.Add(lobbyCenter + new Vector3( 1f, 1f, -4f));
    }

    public Vector3 GetLobbySpawnPoint(int index)
    {
        if (lobbySpawnPoints.Count == 0)
        {
            SetupSpawnPoints();
        }
        return lobbySpawnPoints[index % lobbySpawnPoints.Count];
    }

    private void Start()
    {
        BuildLobbyGeometry();
    }

    public override void OnNetworkSpawn()
    {
        BuildLobbyGeometry();
    }

    private void Update()
    {
        if (!IsServer)
        {
            return;
        }

        if (GameManager.Instance == null || NetworkManager.Singleton == null)
        {
            return;
        }

        // Only manage ready countdown when actively in the Lobby
        if (GameManager.Instance.CurrentState.Value != GameManager.GameState.Lobby)
        {
            if (DiveCountdown.Value >= 0f)
            {
                DiveCountdown.Value = -1f;
            }
            return;
        }

        int total = NetworkManager.Singleton.ConnectedClientsList.Count;
        int ready = 0;

        foreach (NetworkClient client in NetworkManager.Singleton.ConnectedClientsList)
        {
            if (client.PlayerObject == null)
            {
                continue;
            }

            PlayerController pc = client.PlayerObject.GetComponent<PlayerController>();
            if (pc != null && pc.IsReadyToDive.Value)
            {
                ready++;
            }
        }

        TotalPlayers.Value = total;
        ReadyCount.Value = ready;

        // Both/all players must agree before diving!
        if (ready >= total && total > 0)
        {
            if (DiveCountdown.Value < 0f)
            {
                DiveCountdown.Value = 3.5f;
            }

            DiveCountdown.Value -= Time.deltaTime;

            if (DiveCountdown.Value <= 0f)
            {
                DiveCountdown.Value = -1f;

                // Reset all ready states before launching
                foreach (NetworkClient client in NetworkManager.Singleton.ConnectedClientsList)
                {
                    if (client.PlayerObject != null)
                    {
                        PlayerController pc = client.PlayerObject.GetComponent<PlayerController>();
                        if (pc != null)
                        {
                            pc.IsReadyToDive.Value = false;
                        }
                    }
                }

                LaunchExpedition();
            }
        }
        else
        {
            // If someone is not ready or cancels/steps off, abort the countdown
            if (DiveCountdown.Value >= 0f)
            {
                DiveCountdown.Value = -1f;
            }
        }
    }

    /// <summary>
    /// Builds the 3D staging bunker environment with walls, floor, props, and elevator pad.
    /// Runs on both Host and Clients so geometry is visible to all players.
    /// </summary>
    private void BuildLobbyGeometry()
    {
        if (lobbyRoot != null)
        {
            return;
        }

        EnsureMinimumElevation();
        SetupSpawnPoints();

        lobbyRoot = new GameObject("LobbyArea");
        Transform root = lobbyRoot.transform;

        // 1. Floor
        CreatePrimitive(root, "LobbyFloor",
            lobbyCenter,
            new Vector3(roomWidth, 0.2f, roomDepth),
            floorColor);

        // 2. Ceiling
        CreatePrimitive(root, "LobbyCeiling",
            lobbyCenter + new Vector3(0f, wallHeight, 0f),
            new Vector3(roomWidth, 0.2f, roomDepth),
            ceilingColor);

        // 3. Walls
        float halfW = roomWidth * 0.5f;
        float halfD = roomDepth * 0.5f;
        float halfH = wallHeight * 0.5f;

        // North wall (solid)
        CreatePrimitive(root, "LobbyWall_N",
            lobbyCenter + new Vector3(0f, halfH, halfD),
            new Vector3(roomWidth, wallHeight, wallThickness),
            wallColor);

        // South wall (solid)
        CreatePrimitive(root, "LobbyWall_S",
            lobbyCenter + new Vector3(0f, halfH, -halfD),
            new Vector3(roomWidth, wallHeight, wallThickness),
            wallColor);

        // East wall (solid)
        CreatePrimitive(root, "LobbyWall_E",
            lobbyCenter + new Vector3(halfW, halfH, 0f),
            new Vector3(wallThickness, wallHeight, roomDepth),
            wallColor);

        // West wall (solid)
        CreatePrimitive(root, "LobbyWall_W",
            lobbyCenter + new Vector3(-halfW, halfH, 0f),
            new Vector3(wallThickness, wallHeight, roomDepth),
            wallColor);

        // 4. Props & Décor
        BuildProps(root);

        // 5. Dive Elevator Platform (Trigger zone to enter dungeon)
        BuildDiveElevator(root);

        // 6. Facility Armory Shop (Quartermaster NPC opposite the dive pad)
        BuildShopAlcove(root);
    }

    private void BuildProps(Transform root)
    {
        // Supply lockers along west wall
        for (int i = -1; i <= 1; i++)
        {
            Vector3 lockerPos = lobbyCenter + new Vector3(-roomWidth * 0.5f + 0.6f, 1.5f, i * 2.2f);
            CreatePrimitive(root, $"Locker_{i}",
                lockerPos,
                new Vector3(0.6f, 3f, 1.2f),
                new Color(0.2f, 0.25f, 0.28f));
        }

        // Cargo crates along east wall
        Vector3 cratePos1 = lobbyCenter + new Vector3(roomWidth * 0.5f - 1.2f, 0.6f, -2f);
        CreatePrimitive(root, "Crate_1", cratePos1, new Vector3(1.2f, 1.2f, 1.2f), new Color(0.5f, 0.35f, 0.2f));

        Vector3 cratePos2 = lobbyCenter + new Vector3(roomWidth * 0.5f - 1.2f, 0.6f, -0.6f);
        CreatePrimitive(root, "Crate_2", cratePos2, new Vector3(1.2f, 1.2f, 1.2f), new Color(0.45f, 0.3f, 0.18f));

        Vector3 cratePos3 = lobbyCenter + new Vector3(roomWidth * 0.5f - 1.2f, 1.6f, -1.3f);
        CreatePrimitive(root, "Crate_Top", cratePos3, new Vector3(1f, 0.8f, 1f), new Color(0.55f, 0.38f, 0.22f));

        // Overhead staging sign
        Vector3 signPos = lobbyCenter + new Vector3(0f, wallHeight - 0.5f, -roomDepth * 0.5f + 0.3f);
        GameObject sign = CreatePrimitive(root, "FacilitySign",
            signPos,
            new Vector3(6f, 0.8f, 0.1f),
            new Color(0.1f, 0.6f, 0.9f));
        sign.GetComponent<Collider>().enabled = false;

        // Overhead bunker ceiling lighting (2x2 industrial fixtures + 360-degree fill lights)
        Vector3[] fixtureOffsets =
        {
            new Vector3(-3.8f, wallHeight - 0.12f, 2.8f),
            new Vector3( 3.8f, wallHeight - 0.12f, 2.8f),
            new Vector3(-3.8f, wallHeight - 0.12f, -2.6f),
            new Vector3( 3.8f, wallHeight - 0.12f, -2.6f)
        };

        for (int i = 0; i < fixtureOffsets.Length; i++)
        {
            GameObject fixtureObj = FacilityLightFixture.CreateFixture(
                root,
                $"BunkerLight_{i + 1}",
                lobbyCenter + fixtureOffsets[i],
                Quaternion.identity,
                FacilityLightType.FluorescentCeiling,
                LightFlickerMode.Steady
            );

            FacilityLightFixture fixture = fixtureObj.GetComponent<FacilityLightFixture>();
            if (fixture != null)
            {
                fixture.Initialize(
                    FacilityLightType.FluorescentCeiling,
                    LightFlickerMode.Steady,
                    ceilingFixtureIntensity,
                    ceilingFixtureRange,
                    bunkerLightColor
                );
            }
        }

        // Omnidirectional shadowless bounce fill lights so ceiling, walls, lockers, and corners stay clearly visible
        CreateBunkerPointLight(root, "BunkerFillLight_North", lobbyCenter + new Vector3(0f, wallHeight - 1.0f, 2.4f), bunkerLightColor, bunkerFillIntensity, bunkerFillRange);
        CreateBunkerPointLight(root, "BunkerFillLight_South", lobbyCenter + new Vector3(0f, wallHeight - 1.0f, -2.4f), bunkerLightColor, bunkerFillIntensity, bunkerFillRange);
        CreateBunkerPointLight(root, "BunkerFillLight_West", lobbyCenter + new Vector3(-roomWidth * 0.5f + 2.2f, wallHeight - 1.3f, 0f), bunkerLightColor, bunkerFillIntensity * 0.65f, bunkerFillRange * 0.8f);
        CreateBunkerPointLight(root, "BunkerFillLight_East", lobbyCenter + new Vector3(roomWidth * 0.5f - 2.2f, wallHeight - 1.3f, 0f), bunkerLightColor, bunkerFillIntensity * 0.65f, bunkerFillRange * 0.8f);
    }

    private void CreateBunkerPointLight(Transform parent, string lightName, Vector3 worldPos, Color color, float intensity, float range)
    {
        GameObject lightObj = new GameObject(lightName);
        lightObj.transform.SetParent(parent, false);
        lightObj.transform.position = worldPos;

        Light pointLight = lightObj.AddComponent<Light>();
        pointLight.type = LightType.Point;
        pointLight.color = color;
        pointLight.intensity = intensity;
        pointLight.range = range;
        pointLight.shadows = LightShadows.None;
    }

    private void BuildDiveElevator(Transform root)
    {
        Vector3 elevatorPos = lobbyCenter + new Vector3(0f, 0.1f, roomDepth * 0.5f - 2.5f);

        // Glowing platform base
        elevatorPad = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        elevatorPad.name = "DungeonElevatorPad";
        elevatorPad.transform.parent = root;
        elevatorPad.transform.position = elevatorPos;
        elevatorPad.transform.localScale = new Vector3(4f, 0.15f, 4f);

        Renderer rend = elevatorPad.GetComponent<Renderer>();
        if (rend != null)
        {
            rend.material = MaterialHelper.CreateLitMaterial(rend, elevatorColor);
        }

        // Replace default capsule collider with a tall trigger volume
        Destroy(elevatorPad.GetComponent<CapsuleCollider>());
        BoxCollider trigger = elevatorPad.AddComponent<BoxCollider>();
        trigger.isTrigger = true;
        trigger.size = new Vector3(1f, 20f, 1f);

        // Attach the elevator trigger logic
        elevatorPad.AddComponent<LobbyDiveTrigger>();

        // Cyan pad glow light so the dive elevator stands out clearly
        CreateBunkerPointLight(root, "ElevatorPadLight", elevatorPos + new Vector3(0f, 1.4f, 0f), new Color(0.35f, 0.90f, 1.0f), 3.6f, 10f);

        // Overhead elevator sign
        Vector3 signPos = elevatorPos + new Vector3(0f, wallHeight - 0.6f, 0f);
        GameObject signObj = CreatePrimitive(root, "ElevatorSign",
            signPos,
            new Vector3(5f, 0.6f, 0.1f),
            new Color(1f, 0.7f, 0.1f));
        signObj.GetComponent<Collider>().enabled = false;
    }

    private void BuildShopAlcove(Transform root)
    {
        float baseY = lobbyCenter.y;
        float southZ = lobbyCenter.z - roomDepth * 0.5f;

        // 1. Shop Counter
        Vector3 counterPos = new Vector3(lobbyCenter.x, baseY + 0.5f, southZ + 1.4f);
        CreatePrimitive(root, "ShopCounter_Base",
            counterPos,
            new Vector3(3.8f, 1.0f, 0.8f),
            new Color(0.25f, 0.28f, 0.32f));

        // Counter top rim
        CreatePrimitive(root, "ShopCounter_Top",
            counterPos + new Vector3(0f, 0.52f, 0f),
            new Vector3(4.0f, 0.08f, 0.95f),
            new Color(0.18f, 0.20f, 0.22f));

        // Cash register / terminal on counter
        CreatePrimitive(root, "ShopTerminal",
            counterPos + new Vector3(1.1f, 0.65f, 0f),
            new Vector3(0.5f, 0.25f, 0.4f),
            new Color(0.15f, 0.75f, 0.95f));

        // 2. Framing Pillars & Canopy
        CreatePrimitive(root, "ShopPillar_L",
            new Vector3(lobbyCenter.x - 2.0f, baseY + 1.8f, southZ + 1.4f),
            new Vector3(0.35f, 3.6f, 0.8f),
            new Color(0.22f, 0.25f, 0.28f));

        CreatePrimitive(root, "ShopPillar_R",
            new Vector3(lobbyCenter.x + 2.0f, baseY + 1.8f, southZ + 1.4f),
            new Vector3(0.35f, 3.6f, 0.8f),
            new Color(0.22f, 0.25f, 0.28f));

        CreatePrimitive(root, "ShopCanopy",
            new Vector3(lobbyCenter.x, baseY + 3.6f, southZ + 1.0f),
            new Vector3(4.4f, 0.25f, 1.6f),
            new Color(0.20f, 0.22f, 0.25f));

        // 3. Back Shelves against South wall
        CreatePrimitive(root, "ShopShelves_Back",
            new Vector3(lobbyCenter.x, baseY + 1.8f, southZ + 0.35f),
            new Vector3(3.6f, 3.2f, 0.4f),
            new Color(0.18f, 0.19f, 0.22f));

        // Weapon crate props on shelf
        CreatePrimitive(root, "ShopCrate_1",
            new Vector3(lobbyCenter.x - 1.0f, baseY + 1.4f, southZ + 0.55f),
            new Vector3(0.8f, 0.5f, 0.6f),
            new Color(0.45f, 0.35f, 0.2f));

        CreatePrimitive(root, "ShopCrate_2",
            new Vector3(lobbyCenter.x + 1.0f, baseY + 1.4f, southZ + 0.55f),
            new Vector3(0.9f, 0.4f, 0.5f),
            new Color(0.3f, 0.45f, 0.3f));

        // 4. Overhead Illuminated Sign
        Vector3 signPos = new Vector3(lobbyCenter.x, baseY + 3.3f, southZ + 1.85f);
        GameObject signObj = CreatePrimitive(root, "ArmorySign",
            signPos,
            new Vector3(4.0f, 0.6f, 0.1f),
            new Color(1f, 0.75f, 0.15f));
        signObj.GetComponent<Collider>().enabled = false;

        // 5. Warm Point Light on shop
        CreateBunkerPointLight(root, "ShopLight", new Vector3(lobbyCenter.x, baseY + 2.9f, southZ + 1.55f), new Color(1.0f, 0.90f, 0.72f), 4.5f, 12.0f);

        // 6. Quartermaster Vendor NPC Model
        Vector3 npcPos = new Vector3(lobbyCenter.x, baseY, southZ + 0.75f);
        GameObject npcObj = new GameObject("QuartermasterKnox");
        npcObj.transform.parent = root;
        npcObj.transform.position = npcPos;
        npcObj.transform.rotation = Quaternion.identity; // Facing +Z (towards the pad)

        // Body primitives
        CreatePrimitive(npcObj.transform, "NPC_Legs",
            npcPos + new Vector3(0f, 0.45f, 0f),
            new Vector3(0.65f, 0.9f, 0.4f),
            new Color(0.20f, 0.22f, 0.25f));

        CreatePrimitive(npcObj.transform, "NPC_Torso",
            npcPos + new Vector3(0f, 1.35f, 0f),
            new Vector3(0.75f, 0.9f, 0.45f),
            new Color(0.70f, 0.50f, 0.15f)); // Hazard vest

        CreatePrimitive(npcObj.transform, "NPC_Head",
            npcPos + new Vector3(0f, 2.05f, 0f),
            new Vector3(0.42f, 0.42f, 0.42f),
            new Color(0.30f, 0.33f, 0.36f)); // Helmet

        CreatePrimitive(npcObj.transform, "NPC_Visor",
            npcPos + new Vector3(0f, 2.05f, 0.22f),
            new Vector3(0.32f, 0.14f, 0.1f),
            new Color(0.15f, 0.85f, 1.0f)); // Glowing cyan visor

        CreatePrimitive(npcObj.transform, "NPC_ArmL",
            npcPos + new Vector3(-0.48f, 1.15f, 0.25f),
            new Vector3(0.22f, 0.5f, 0.5f),
            new Color(0.30f, 0.33f, 0.36f));

        CreatePrimitive(npcObj.transform, "NPC_ArmR",
            npcPos + new Vector3(0.48f, 1.15f, 0.25f),
            new Vector3(0.22f, 0.5f, 0.5f),
            new Color(0.30f, 0.33f, 0.36f));

        // Add Solid Box Collider to NPC
        BoxCollider npcCol = npcObj.AddComponent<BoxCollider>();
        npcCol.center = new Vector3(0f, 1.1f, 0f);
        npcCol.size = new Vector3(0.9f, 2.2f, 0.6f);

        // Attach ShopNPC interaction script
        npcObj.AddComponent<ShopNPC>();

        // Ensure ArmoryShopUI exists in scene
        if (FindAnyObjectByType<ArmoryShopUI>() == null)
        {
            GameObject uiObj = new GameObject("ArmoryShopUI");
            uiObj.transform.parent = root;
            uiObj.AddComponent<ArmoryShopUI>();
        }
    }

    private GameObject CreatePrimitive(Transform parent, string label,
                                       Vector3 pos, Vector3 scale, Color color)
    {
        GameObject obj = GameObject.CreatePrimitive(PrimitiveType.Cube);
        obj.name = label;
        obj.transform.parent = parent;
        obj.transform.position = pos;
        obj.transform.localScale = scale;
        obj.isStatic = true;

        Renderer rend = obj.GetComponent<Renderer>();
        if (rend != null)
        {
            rend.material = MaterialHelper.CreateLitMaterial(rend, color);
        }

        return obj;
    }

    /// <summary>
    /// Returns true if the given world-space position lies inside the staging lobby bunker bounds.
    /// </summary>
    public bool IsPointInsideLobby(Vector3 worldPos)
    {
        float halfW = (roomWidth * 0.5f) + wallThickness + 0.5f;
        float halfD = (roomDepth * 0.5f) + wallThickness + 0.5f;
        float minY = lobbyCenter.y - 2.0f;
        float maxY = lobbyCenter.y + wallHeight + 2.0f;

        return Mathf.Abs(worldPos.x - lobbyCenter.x) <= halfW
            && Mathf.Abs(worldPos.z - lobbyCenter.z) <= halfD
            && worldPos.y >= minY
            && worldPos.y <= maxY;
    }

    /// <summary>
    /// Finds a clean, non-overlapping floor spot in the staging bunker in front of the Armory Shop
    /// to deposit scrap/items rescued from the extraction zone.
    /// </summary>
    public Vector3 GetLootReturnPoint(List<Vector3> occupiedPositions)
    {
        // Grid spans in front of the Armory Shop counter (z ~ -82.4 to -79.8) cleanly clear of walls/dive pad
        const int cols = 6;
        const int maxSlots = 36;
        const float spacingX = 0.85f;
        const float spacingZ = 0.72f;

        for (int idx = 0; idx < maxSlots; idx++)
        {
            int col = idx % cols;
            int row = idx / cols;

            float xOffset = (col - (cols - 1) * 0.5f) * spacingX;
            float zOffset = -2.4f + row * spacingZ;
            Vector3 candidate = lobbyCenter + new Vector3(xOffset, 0.55f, zOffset);

            bool crowded = false;
            if (occupiedPositions != null)
            {
                for (int j = 0; j < occupiedPositions.Count; j++)
                {
                    Vector2 deltaXZ = new Vector2(occupiedPositions[j].x - candidate.x, occupiedPositions[j].z - candidate.z);
                    if (deltaXZ.sqrMagnitude < 0.25f)
                    {
                        crowded = true;
                        break;
                    }
                }
            }

            if (!crowded)
            {
                return candidate;
            }
        }

        int fallbackIdx = occupiedPositions != null ? occupiedPositions.Count : 0;
        return lobbyCenter + new Vector3(((fallbackIdx % 5) - 2) * 0.6f, 0.75f, -1.6f);
    }

    /// <summary>
    /// Server: Initiates the dive by teleporting all connected players into the dungeon
    /// and starting the game round.
    /// </summary>
    public void LaunchExpedition()
    {
        if (!IsServer)
        {
            return;
        }

        if (GameManager.Instance == null)
        {
            return;
        }

        if (GameManager.Instance.CurrentState.Value != GameManager.GameState.Lobby)
        {
            return;
        }

        Debug.Log("[LobbyArea] All contractors ready! Launching expedition dive into dungeon.");
        GameManager.Instance.StartRound();
    }
}
