using System.Collections.Generic;
using UnityEngine;

public enum WallSide
{
    North,
    South,
    East,
    West
}

[System.Serializable]
public class DoorwayDefinition
{
    public WallSide side = WallSide.North;
    public float width = 3.2f;
    public float offset = 0f;
    public bool hasDoor = false;
    public string doorChannel = "";
    public bool doorStartsOpen = false;
    public bool doorLatchOnceTriggered = false;

    public DoorwayDefinition()
    {
    }

    public DoorwayDefinition(
        WallSide side,
        float width = 3.2f,
        float offset = 0f,
        bool hasDoor = false,
        string doorChannel = "",
        bool doorStartsOpen = false,
        bool doorLatchOnceTriggered = false
    )
    {
        this.side = side;
        this.width = width;
        this.offset = offset;
        this.hasDoor = hasDoor;
        this.doorChannel = doorChannel;
        this.doorStartsOpen = doorStartsOpen;
        this.doorLatchOnceTriggered = doorLatchOnceTriggered;
    }
}

[System.Serializable]
public class LeverPlacementData
{
    public string leverName = "Security Lever";
    public Vector3 localPosition = Vector3.zero;
    public Vector3 localEulerAngles = Vector3.zero;
    public Vector3 localScale = Vector3.one;
    public string mechanismChannel = "";
    public float resetDelay = 0f;
    public bool toggleable = true;

    public LeverPlacementData()
    {
    }

    public LeverPlacementData(
        string name,
        Vector3 pos,
        Vector3 rot,
        string channel,
        float reset = 0f,
        Vector3? scale = null,
        bool canToggle = true
    )
    {
        leverName = name;
        localPosition = pos;
        localEulerAngles = rot;
        localScale = scale ?? Vector3.one;
        mechanismChannel = channel;
        resetDelay = reset;
        toggleable = canToggle;
    }
}

[System.Serializable]
public class DoorPlacementData
{
    public string doorName = "Security Blast Door";
    public Vector3 localPosition = Vector3.zero;
    public Vector3 localEulerAngles = Vector3.zero;
    public Vector3 localScale = Vector3.one;
    public string mechanismChannel = "";
    public bool startsOpen = false;
    public bool latchOnceTriggered = false;
    public int requiredLevers = 0;

    public DoorPlacementData()
    {
    }

    public DoorPlacementData(
        string name,
        Vector3 pos,
        Vector3 rot,
        string channel,
        bool open = false,
        bool latchTriggered = false,
        Vector3? scale = null,
        int leversNeeded = 0
    )
    {
        doorName = name;
        localPosition = pos;
        localEulerAngles = rot;
        localScale = scale ?? Vector3.one;
        mechanismChannel = channel;
        startsOpen = open;
        latchOnceTriggered = latchTriggered;
        requiredLevers = leversNeeded;
    }
}

[System.Serializable]
public class EnemyPlacementData
{
    public Vector3 localPosition = Vector3.zero;
    public string enemyId = "";

    public EnemyPlacementData()
    {
    }

    public EnemyPlacementData(Vector3 pos, string id = "")
    {
        localPosition = pos;
        enemyId = id;
    }
}

[System.Serializable]
public class ItemSpawnPlacementData
{
    public string itemId = "rpg_rocket";
    public Vector3 localPosition = Vector3.zero;
    public Vector3 localEulerAngles = Vector3.zero;
    public int count = 1;

    public ItemSpawnPlacementData()
    {
    }

    public ItemSpawnPlacementData(string id, Vector3 pos, Vector3 rot, int qty = 1)
    {
        itemId = id;
        localPosition = pos;
        localEulerAngles = rot;
        count = Mathf.Max(1, qty);
    }
}

[System.Serializable]
public class PropPlacementData
{
    public string propName = "Prop";
    public Vector3 localPosition = Vector3.zero;
    public Vector3 localEulerAngles = Vector3.zero;
    public Vector3 localScale = Vector3.one;
    public Color color = new Color(0.35f, 0.32f, 0.30f);

    public PropPlacementData()
    {
    }

    public PropPlacementData(string name, Vector3 pos, Vector3 rot, Vector3 scale, Color col)
    {
        propName = name;
        localPosition = pos;
        localEulerAngles = rot;
        localScale = scale;
        color = col;
    }
}

[System.Serializable]
public class LightFixturePlacementData
{
    public string fixtureName = "CeilingLight";
    public Vector3 localPosition = Vector3.zero;
    public Vector3 localEulerAngles = Vector3.zero;
    public FacilityLightType lightType = FacilityLightType.FluorescentCeiling;
    public LightFlickerMode flickerMode = LightFlickerMode.Steady;

    public LightFixturePlacementData()
    {
    }

    public LightFixturePlacementData(string name, Vector3 pos, Vector3 rot, FacilityLightType type, LightFlickerMode flicker)
    {
        fixtureName = name;
        localPosition = pos;
        localEulerAngles = rot;
        lightType = type;
        flickerMode = flicker;
    }
}

[System.Serializable]
public class RoomLayoutData
{
    public string roomId = "Room";
    public string roomLabel = "Room";
    public Vector3 position = Vector3.zero;
    public Vector3 rotation = Vector3.zero;
    public Vector3 localScale = Vector3.one;
    public Vector3 dimensions = new Vector3(10f, 4f, 10f);

    public Color floorColor = new Color(0.25f, 0.25f, 0.28f);
    public Color wallColor = new Color(0.35f, 0.32f, 0.30f);
    public Color ceilingColor = new Color(0.20f, 0.20f, 0.22f);
    public Material roomWallMaterial;

    public bool useCustomWalls = false;
    public List<PropPlacementData> walls = new List<PropPlacementData>();
    public bool useCustomFloorCeiling = false;
    public List<PropPlacementData> structuralSurfaces = new List<PropPlacementData>();
    public bool hasCustomLights = false;

    public List<DoorwayDefinition> doorways = new List<DoorwayDefinition>();
    public List<LeverPlacementData> levers = new List<LeverPlacementData>();
    public List<DoorPlacementData> doors = new List<DoorPlacementData>();
    public List<PropPlacementData> props = new List<PropPlacementData>();
    public List<LightFixturePlacementData> lights = new List<LightFixturePlacementData>();
    public List<Vector3> coinSpawns = new List<Vector3>();
    public List<EnemyPlacementData> enemySpawns = new List<EnemyPlacementData>();
    public List<ItemSpawnPlacementData> itemSpawns = new List<ItemSpawnPlacementData>();
    public List<Vector3> playerSpawns = new List<Vector3>();

    public bool hasExtractionPoint = false;
    public Vector3 extractionLocalPosition = Vector3.zero;
}

/// <summary>
/// ScriptableObject asset defining a complete dungeon layout.
/// Used by level designers and developers to create and tune maps, rooms,
/// doorways, unlockable doors, levers, enemies, and extraction zones
/// without writing any code.
/// </summary>
[CreateAssetMenu(fileName = "NewDungeonLayout", menuName = "Dungeon Crawler/Dungeon Layout")]
public class DungeonLayoutData : ScriptableObject
{
    [Header("Layout Info")]
    public string layoutName = "Custom Dungeon Facility";
    public float defaultWallHeight = 4f;
    public float defaultWallThickness = 0.3f;
    public float defaultDoorWidth = 3.2f;

    [Header("Rooms")]
    public List<RoomLayoutData> rooms = new List<RoomLayoutData>();

    public RoomLayoutData AddRoom(string id, string label, Vector3 pos, Vector3 rot, Vector3 dims)
    {
        RoomLayoutData r = new RoomLayoutData
        {
            roomId = id,
            roomLabel = label,
            position = pos,
            rotation = rot,
            dimensions = dims
        };
        rooms.Add(r);
        return r;
    }

    public RoomLayoutData AddRoom(string id, string label, Vector3 pos, Vector3 dims)
    {
        return AddRoom(id, label, pos, Vector3.zero, dims);
    }

    public bool RemoveRoom(string id)
    {
        for (int i = 0; i < rooms.Count; i++)
        {
            if (rooms[i].roomId == id)
            {
                rooms.RemoveAt(i);
                return true;
            }
        }
        return false;
    }

    public RoomLayoutData GetRoom(string id)
    {
        for (int i = 0; i < rooms.Count; i++)
        {
            if (rooms[i].roomId == id)
            {
                return rooms[i];
            }
        }
        return null;
    }

    /// <summary>
    /// Returns all distinct mechanism channels used by levers and doors in this layout.
    /// </summary>
    public List<string> GetAllChannels()
    {
        HashSet<string> channels = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);

        for (int r = 0; r < rooms.Count; r++)
        {
            RoomLayoutData room = rooms[r];
            for (int l = 0; l < room.levers.Count; l++)
            {
                AddChannels(channels, room.levers[l].mechanismChannel);
            }

            for (int d = 0; d < room.doors.Count; d++)
            {
                AddChannels(channels, room.doors[d].mechanismChannel);
            }

            for (int dw = 0; dw < room.doorways.Count; dw++)
            {
                if (room.doorways[dw].hasDoor)
                {
                    AddChannels(channels, room.doorways[dw].doorChannel);
                }
            }
        }

        return new List<string>(channels);
    }

    /// <summary>
    /// Validates layout consistency: checks for orphan levers (no doors) or orphan doors (no levers).
    /// </summary>
    public List<string> ValidateLayout()
    {
        List<string> issues = new List<string>();
        HashSet<string> leverChannels = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        HashSet<string> doorChannels = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);

        for (int r = 0; r < rooms.Count; r++)
        {
            RoomLayoutData room = rooms[r];
            for (int l = 0; l < room.levers.Count; l++)
            {
                AddChannels(leverChannels, room.levers[l].mechanismChannel);
            }

            for (int d = 0; d < room.doors.Count; d++)
            {
                AddChannels(doorChannels, room.doors[d].mechanismChannel);
            }

            for (int dw = 0; dw < room.doorways.Count; dw++)
            {
                if (room.doorways[dw].hasDoor)
                {
                    AddChannels(doorChannels, room.doorways[dw].doorChannel);
                }
            }
        }

        foreach (string leverCh in leverChannels)
        {
            if (!doorChannels.Contains(leverCh))
            {
                issues.Add($"Warning: Lever Channel '{leverCh}' has no corresponding door.");
            }
        }

        foreach (string doorCh in doorChannels)
        {
            if (!leverChannels.Contains(doorCh))
            {
                issues.Add($"Warning: Door Channel '{doorCh}' has no lever linked to it.");
            }
        }

        return issues;
    }

    private static void AddChannels(HashSet<string> target, string channelSpec)
    {
        string[] tokens = DungeonLever.SplitChannels(channelSpec);
        for (int i = 0; i < tokens.Length; i++)
        {
            target.Add(tokens[i]);
        }
    }

#if UNITY_EDITOR
    public static DungeonLayoutData CreateDefaultFacilityLayoutAsset(string assetPath)
    {
        string dir = System.IO.Path.GetDirectoryName(assetPath).Replace('\\', '/');
        if (!UnityEditor.AssetDatabase.IsValidFolder("Assets/_Project/ScriptableObjects"))
        {
            UnityEditor.AssetDatabase.CreateFolder("Assets/_Project", "ScriptableObjects");
        }
        if (!UnityEditor.AssetDatabase.IsValidFolder(dir))
        {
            UnityEditor.AssetDatabase.CreateFolder("Assets/_Project/ScriptableObjects", "Dungeon");
        }

        DungeonLayoutData layout = ScriptableObject.CreateInstance<DungeonLayoutData>();
        layout.layoutName = "Containment Facility Sublevel 1";

        // 1. Main Hall
        RoomLayoutData main = layout.AddRoom("MainHall", "Main Hall", Vector3.zero, new Vector3(16f, 4f, 16f));
        main.doorways.Add(new DoorwayDefinition(WallSide.North, 3.2f, 0f, true, "MainHall_NorthGate", false));
        main.doorways.Add(new DoorwayDefinition(WallSide.East, 3.2f, 0f, false, ""));
        main.doorways.Add(new DoorwayDefinition(WallSide.West, 3.2f, 0f, false, ""));
        main.levers.Add(new LeverPlacementData("Security Lever", new Vector3(3.0f, 1.4f, 7.85f), new Vector3(0f, 180f, 0f), "MainHall_NorthGate"));
        main.playerSpawns.Add(new Vector3(-3f, 1f, -3f));
        main.playerSpawns.Add(new Vector3(3f, 1f, -3f));
        main.playerSpawns.Add(new Vector3(0f, 1f, 3f));

        // 2. North Corridor
        RoomLayoutData nCorr = layout.AddRoom("NorthCorridor", "North Corridor", new Vector3(0f, 0f, 15f), new Vector3(4f, 4f, 14f));
        nCorr.doorways.Add(new DoorwayDefinition(WallSide.South, 3.2f, 0f, false, ""));
        nCorr.doorways.Add(new DoorwayDefinition(WallSide.North, 3.2f, 0f, false, ""));
        nCorr.enemySpawns.Add(new EnemyPlacementData(new Vector3(0f, 0.5f, 0f), "scrap_scavenger"));

        // 3. North Storage
        RoomLayoutData nStore = layout.AddRoom("NorthStorage", "North Storage", new Vector3(0f, 0f, 26f), new Vector3(10f, 4f, 8f));
        nStore.doorways.Add(new DoorwayDefinition(WallSide.South, 3.2f, 0f, false, ""));
        nStore.enemySpawns.Add(new EnemyPlacementData(new Vector3(0f, 0.5f, 0f), "flesh_brute"));

        // 4. East Corridor
        RoomLayoutData eCorr = layout.AddRoom("EastCorridor", "East Corridor", new Vector3(15f, 0f, 0f), new Vector3(14f, 4f, 4f));
        eCorr.doorways.Add(new DoorwayDefinition(WallSide.West, 3.2f, 0f, false, ""));
        eCorr.doorways.Add(new DoorwayDefinition(WallSide.East, 3.2f, 0f, false, ""));

        // 5. East Chamber
        RoomLayoutData eChamb = layout.AddRoom("EastChamber", "East Extraction Chamber", new Vector3(26f, 0f, 0f), new Vector3(8f, 4f, 10f));
        eChamb.doorways.Add(new DoorwayDefinition(WallSide.West, 3.2f, 0f, false, ""));
        eChamb.enemySpawns.Add(new EnemyPlacementData(new Vector3(0f, 0.5f, 3f), "shadow_stalker"));
        eChamb.hasExtractionPoint = true;
        eChamb.extractionLocalPosition = Vector3.zero;

        // 6. West Corridor
        RoomLayoutData wCorr = layout.AddRoom("WestCorridor", "West Corridor", new Vector3(-14f, 0f, 0f), new Vector3(12f, 4f, 4f));
        wCorr.doorways.Add(new DoorwayDefinition(WallSide.East, 3.2f, 0f, false, ""));
        wCorr.doorways.Add(new DoorwayDefinition(WallSide.West, 3.2f, 0f, false, ""));

        // 7. West Dead End
        RoomLayoutData wDead = layout.AddRoom("WestDeadEnd", "West Dead End", new Vector3(-23f, 0f, 0f), new Vector3(6f, 4f, 6f));
        wDead.doorways.Add(new DoorwayDefinition(WallSide.East, 3.2f, 0f, false, ""));
        wDead.enemySpawns.Add(new EnemyPlacementData(new Vector3(0f, 0.5f, 0f), "swarm_crawler"));

        UnityEditor.AssetDatabase.CreateAsset(layout, assetPath);
        UnityEditor.AssetDatabase.SaveAssets();

        return layout;
    }
#endif
}
