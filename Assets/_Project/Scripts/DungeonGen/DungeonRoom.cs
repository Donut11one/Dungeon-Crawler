using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Modular room component attached to all dungeon rooms.
/// Can be placed on procedurally generated room roots or authored room prefabs.
/// Manages modular sockets (levers, doors, traps, chests) and handles their lifecycle.
/// </summary>
public class DungeonRoom : MonoBehaviour
{
    [Header("Room Identity")]
    [SerializeField] private string roomId = "Room";
    [SerializeField] private string roomLabel = "Room";
    [SerializeField] private Vector3 roomDimensions = new Vector3(10f, 4f, 10f);

    [Header("Sockets")]
    [SerializeField] private List<RoomSocket> sockets = new List<RoomSocket>();

    [Header("Doorways")]
    [SerializeField] private List<DoorwayDefinition> doorways = new List<DoorwayDefinition>();

    [Header("Appearance Overrides")]
    [SerializeField] private Material roomWallMaterial;

    public Material RoomWallMaterial
    {
        get
        {
            return roomWallMaterial;
        }
        set
        {
            roomWallMaterial = value;
        }
    }

    private readonly List<GameObject> spawnedFeatures = new List<GameObject>();

    public List<DoorwayDefinition> Doorways
    {
        get
        {
            return doorways;
        }
    }

    public void SetDoorways(IEnumerable<DoorwayDefinition> defs)
    {
        doorways.Clear();
        if (defs != null)
        {
            doorways.AddRange(defs);
        }
    }

    public bool HasDoorway(WallSide side)
    {
        for (int i = 0; i < doorways.Count; i++)
        {
            if (doorways[i].side == side)
            {
                return true;
            }
        }

        return false;
    }

    public DoorwayDefinition GetDoorway(WallSide side)
    {
        for (int i = 0; i < doorways.Count; i++)
        {
            if (doorways[i].side == side)
            {
                return doorways[i];
            }
        }

        return null;
    }

    public void ToggleDoorway(WallSide side, float width = 3.2f)
    {
        for (int i = 0; i < doorways.Count; i++)
        {
            if (doorways[i].side == side)
            {
                doorways.RemoveAt(i);
                RebuildWalls();
                return;
            }
        }

        doorways.Add(new DoorwayDefinition(side, width, 0f, false, ""));
        RebuildWalls();
    }

    public void SetDoorwayState(WallSide side, bool hasDoorway, float width = 3.2f)
    {
        bool current = HasDoorway(side);
        if (current == hasDoorway)
        {
            return;
        }

        if (hasDoorway)
        {
            doorways.Add(new DoorwayDefinition(side, width, 0f, false, ""));
        }
        else
        {
            for (int i = doorways.Count - 1; i >= 0; i--)
            {
                if (doorways[i].side == side)
                {
                    doorways.RemoveAt(i);
                }
            }
        }

        RebuildWalls();
    }

    public void RebuildWalls(float wallHeight = -1f, float doorWidth = 3.2f, Color? wallColor = null)
    {
        float resolvedHeight = wallHeight > 0f ? wallHeight : (roomDimensions.y > 0f ? roomDimensions.y : 4f);
        Color col = wallColor ?? new Color(0.35f, 0.32f, 0.30f);

        List<GameObject> toDestroy = new List<GameObject>();
        for (int i = 0; i < transform.childCount; i++)
        {
            Transform child = transform.GetChild(i);
            if (child.name.StartsWith("WallN") || child.name.StartsWith("WallS") ||
                child.name.StartsWith("WallE") || child.name.StartsWith("WallW"))
            {
                if (!wallColor.HasValue)
                {
                    Renderer existingRend = child.GetComponent<Renderer>();
                    if (existingRend != null && existingRend.sharedMaterial != null)
                    {
                        col = existingRend.sharedMaterial.color;
                    }
                }
                toDestroy.Add(child.gameObject);
            }
        }

        for (int i = 0; i < toDestroy.Count; i++)
        {
#if UNITY_EDITOR
            UnityEditor.Undo.DestroyObjectImmediate(toDestroy[i]);
#else
            Destroy(toDestroy[i]);
#endif
        }

        float roomW = roomDimensions.x;
        float roomD = roomDimensions.z;

        BuildWallSide(WallSide.North, roomW, roomD, resolvedHeight, col);
        BuildWallSide(WallSide.South, roomW, roomD, resolvedHeight, col);
        BuildWallSide(WallSide.East, roomW, roomD, resolvedHeight, col);
        BuildWallSide(WallSide.West, roomW, roomD, resolvedHeight, col);
    }

    /// <summary>
    /// Resizes Floor and Ceiling meshes to match current roomDimensions and rebuilds perimeter walls.
    /// </summary>
    public void ApplyDimensionsToGeometry(float doorWidth = 3.2f)
    {
        float w = Mathf.Max(1f, roomDimensions.x);
        float h = Mathf.Max(1f, roomDimensions.y);
        float d = Mathf.Max(1f, roomDimensions.z);

        Transform floor = transform.Find("Floor");
        if (floor != null)
        {
            floor.localPosition = Vector3.zero;
            floor.localScale = new Vector3(w, 0.2f, d);
        }

        Transform ceiling = transform.Find("Ceiling");
        if (ceiling != null)
        {
            ceiling.localPosition = new Vector3(0f, h, 0f);
            ceiling.localScale = new Vector3(w, 0.2f, d);
        }

        RebuildWalls(h, doorWidth, null);
    }

    private void BuildWallSide(WallSide side, float roomW, float roomD, float wallHeight, Color wallCol)
    {
        DoorwayDefinition door = GetDoorway(side);
        bool nsWall = side == WallSide.North || side == WallSide.South;
        float span = nsWall ? roomW : roomD;

        Vector3 wallCentre = side switch
        {
            WallSide.North => new Vector3(0f, wallHeight * 0.5f, roomD * 0.5f),
            WallSide.South => new Vector3(0f, wallHeight * 0.5f, -roomD * 0.5f),
            WallSide.East => new Vector3(roomW * 0.5f, wallHeight * 0.5f, 0f),
            _ => new Vector3(-roomW * 0.5f, wallHeight * 0.5f, 0f)
        };

        Vector3 spanAxis = nsWall ? Vector3.right : Vector3.forward;

        if (door == null)
        {
            Vector3 scale = nsWall
                ? new Vector3(span, wallHeight, 0.3f)
                : new Vector3(0.3f, wallHeight, span);
            CreatePrimitiveWall($"Wall{side}", wallCentre, scale, wallCol);
            return;
        }

        float halfSpan = span * 0.5f;
        float halfDoor = door.width * 0.5f;
        float dc = door.offset;

        float gapL = Mathf.Clamp(dc - halfDoor, -halfSpan, halfSpan);
        float gapR = Mathf.Clamp(dc + halfDoor, -halfSpan, halfSpan);

        float leftLen = gapL + halfSpan;
        if (leftLen > 0.05f)
        {
            float centreOfs = -halfSpan + leftLen * 0.5f;
            Vector3 pos = wallCentre + spanAxis * centreOfs;
            Vector3 scale = nsWall
                ? new Vector3(leftLen, wallHeight, 0.3f)
                : new Vector3(0.3f, wallHeight, leftLen);
            CreatePrimitiveWall($"Wall{side}_L", pos, scale, wallCol);
        }

        float rightLen = halfSpan - gapR;
        if (rightLen > 0.05f)
        {
            float centreOfs = halfSpan - rightLen * 0.5f;
            Vector3 pos = wallCentre + spanAxis * centreOfs;
            Vector3 scale = nsWall
                ? new Vector3(rightLen, wallHeight, 0.3f)
                : new Vector3(0.3f, wallHeight, rightLen);
            CreatePrimitiveWall($"Wall{side}_R", pos, scale, wallCol);
        }
    }

    private GameObject CreatePrimitiveWall(string wallName, Vector3 localPos, Vector3 localScale, Color color)
    {
        GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cube.name = wallName;
        cube.transform.SetParent(transform, false);
        cube.transform.localPosition = localPos;
        cube.transform.localRotation = Quaternion.identity;
        cube.transform.localScale = localScale;
        cube.isStatic = true;

        Renderer rend = cube.GetComponent<Renderer>();
        if (rend != null)
        {
            Material matToUse = roomWallMaterial;
            float tile = 4f;
            DungeonBuilder db = FindAnyObjectByType<DungeonBuilder>();
            if (db != null)
            {
                if (matToUse == null)
                {
                    matToUse = db.WallMaterial;
                }
                tile = db.TextureTileSize;
            }

            if (matToUse != null)
            {
                MaterialHelper.ApplyCustomMaterial(rend, matToUse, color, localScale, tile);
            }
            else
            {
                MaterialHelper.ApplyMaterial(rend, color);
            }
        }

#if UNITY_EDITOR
        UnityEditor.Undo.RegisterCreatedObjectUndo(cube, "Create Wall");
#endif
        return cube;
    }

    public Vector3 GetWallCenterLocal(WallSide side, float wallHeight = 4f)
    {
        return side switch
        {
            WallSide.North => new Vector3(0f, 0f, roomDimensions.z * 0.5f),
            WallSide.South => new Vector3(0f, 0f, -roomDimensions.z * 0.5f),
            WallSide.East => new Vector3(roomDimensions.x * 0.5f, 0f, 0f),
            _ => new Vector3(-roomDimensions.x * 0.5f, 0f, 0f)
        };
    }

    public Vector3 GetWallCenterWorld(WallSide side, float wallHeight = 4f)
    {
        return transform.position + transform.rotation * GetWallCenterLocal(side, wallHeight);
    }

    public string RoomId
    {
        get
        {
            return roomId;
        }
    }

    public string RoomLabel
    {
        get
        {
            return roomLabel;
        }
    }

    public Vector3 Dimensions
    {
        get
        {
            return roomDimensions;
        }
    }

    public IReadOnlyList<RoomSocket> Sockets
    {
        get
        {
            return sockets;
        }
    }

    public void Configure(string id, string label, Vector3 dimensions)
    {
        roomId = id;
        roomLabel = label;
        roomDimensions = dimensions;
        name = label;
    }

    /// <summary>
    /// Modularly adds a socket attachment point to this room at runtime.
    /// Useful for procedurally configured rooms or runtime room builder scripts.
    /// </summary>
    public RoomSocket AddSocket(
        string socketId,
        SocketType type,
        Vector3 localPosition,
        Quaternion localRotation,
        GameObject contentPrefab = null,
        string channel = "",
        bool autoSpawn = true,
        bool startsOpen = false,
        float resetDelay = 0f,
        bool latchTriggered = false,
        Vector3? localScale = null,
        int requiredLevers = 0,
        string displayName = "",
        bool toggleable = true
    )
    {
        GameObject socketObj = new GameObject($"Socket_{socketId}");
        socketObj.transform.parent = transform;
        socketObj.transform.localPosition = localPosition;
        socketObj.transform.localRotation = localRotation;

        RoomSocket socket = socketObj.AddComponent<RoomSocket>();
        socket.Initialize(
            socketId,
            type,
            contentPrefab,
            channel,
            autoSpawn,
            startsOpen,
            resetDelay,
            latchTriggered,
            localScale,
            requiredLevers,
            displayName,
            toggleable
        );

        if (!sockets.Contains(socket))
        {
            sockets.Add(socket);
        }

        return socket;
    }

    /// <summary>
    /// Spawns all modular features registered in this room's sockets.
    /// Supports both code-generated sockets and sockets authored inside room prefabs.
    /// </summary>
    public void SpawnRoomFeatures(bool isServer)
    {
        // Discover any pre-authored sockets placed in children (e.g., from room prefabs)
        RoomSocket[] childSockets = GetComponentsInChildren<RoomSocket>(true);
        for (int i = 0; i < childSockets.Length; i++)
        {
            if (!sockets.Contains(childSockets[i]))
            {
                sockets.Add(childSockets[i]);
            }
        }

        for (int i = 0; i < sockets.Count; i++)
        {
            RoomSocket socket = sockets[i];
            if (socket == null || !socket.AutoSpawnOnServer)
            {
                continue;
            }

            GameObject instance = socket.SpawnContent(isServer);
            if (instance != null && !spawnedFeatures.Contains(instance))
            {
                spawnedFeatures.Add(instance);
            }
        }
    }

    /// <summary>
    /// Despawns and cleans up all spawned socket features on round reset.
    /// </summary>
    public void ResetRoomFeatures(bool isServer)
    {
        for (int i = 0; i < sockets.Count; i++)
        {
            if (sockets[i] != null)
            {
                sockets[i].DespawnContent(isServer);
            }
        }

        spawnedFeatures.Clear();
    }

    /// <summary>
    /// Retrieves a socket by its unique ID.
    /// </summary>
    public RoomSocket GetSocket(string targetSocketId)
    {
        for (int i = 0; i < sockets.Count; i++)
        {
            if (sockets[i] != null && sockets[i].SocketId == targetSocketId)
            {
                return sockets[i];
            }
        }

        return null;
    }
}
