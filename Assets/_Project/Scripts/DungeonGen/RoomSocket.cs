using Unity.Netcode;
using UnityEngine;

public enum SocketType
{
    WallMount,
    Doorway,
    FloorPad,
    CeilingMount,
    Prop
}

/// <summary>
/// Modular socket / attachment point placed inside dungeon rooms.
/// Allows rooms to be built as modular prefabs or runtime layouts with sockets
/// for levers, doors, traps, chests, or puzzle mechanisms.
/// </summary>
public class RoomSocket : MonoBehaviour
{
    [Header("Socket Configuration")]
    [SerializeField] private string socketId = "Socket";
    [SerializeField] private SocketType socketType = SocketType.WallMount;
    [SerializeField] private GameObject contentPrefab;
    [SerializeField] private string mechanismChannel = "";
    [SerializeField] private bool autoSpawnOnServer = true;
    [SerializeField] private bool doorStartsOpen = false;
    [SerializeField] private bool doorLatchOnceTriggered = false;
    [SerializeField] private int doorRequiredLevers = 0;
    [SerializeField] private string doorDisplayName = "";
    [SerializeField] private Vector3 instanceLocalScale = Vector3.one;
    [SerializeField] private float leverResetDelay = 0f;
    [SerializeField] private bool leverToggleable = true;
    [SerializeField] private string leverDisplayName = "";

    private GameObject spawnedInstance;

    public string SocketId
    {
        get
        {
            return socketId;
        }
    }

    public SocketType Type
    {
        get
        {
            return socketType;
        }
    }

    public GameObject ContentPrefab
    {
        get
        {
            return contentPrefab;
        }
        set
        {
            contentPrefab = value;
        }
    }

    public string MechanismChannel
    {
        get
        {
            return mechanismChannel;
        }
        set
        {
            mechanismChannel = value;
        }
    }

    public bool AutoSpawnOnServer
    {
        get
        {
            return autoSpawnOnServer;
        }
    }

    public GameObject SpawnedInstance
    {
        get
        {
            return spawnedInstance;
        }
    }

    public void Initialize(
        string id,
        SocketType type,
        GameObject prefab,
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
        socketId = id;
        socketType = type;
        contentPrefab = prefab;
        mechanismChannel = channel;
        autoSpawnOnServer = autoSpawn;
        doorStartsOpen = startsOpen;
        doorLatchOnceTriggered = latchTriggered;
        doorRequiredLevers = requiredLevers;
        doorDisplayName = displayName ?? "";
        leverDisplayName = displayName ?? "";
        leverToggleable = toggleable;
        instanceLocalScale = localScale.HasValue && localScale.Value.sqrMagnitude > 0.0001f ? localScale.Value : Vector3.one;
        leverResetDelay = Mathf.Max(0f, resetDelay);
    }

    /// <summary>
    /// Instantiates and configures the socket's content prefab.
    /// Spawns the NetworkObject if server-authoritative.
    /// </summary>
    public GameObject SpawnContent(bool isServer)
    {
        if (contentPrefab == null)
        {
            return null;
        }

        if (spawnedInstance != null)
        {
            return spawnedInstance;
        }

        spawnedInstance = Instantiate(contentPrefab, transform.position, transform.rotation);
        spawnedInstance.name = $"{contentPrefab.name}_{socketId}";
        if (instanceLocalScale.sqrMagnitude > 0.0001f)
        {
            spawnedInstance.transform.localScale = instanceLocalScale;
        }

        // If the spawned object has a DungeonLever, apply its saved settings
        DungeonLever lever = spawnedInstance.GetComponent<DungeonLever>();
        if (lever != null)
        {
            lever.Configure(
                !string.IsNullOrEmpty(leverDisplayName) ? leverDisplayName : lever.LeverName,
                !string.IsNullOrEmpty(mechanismChannel) ? mechanismChannel : lever.MechanismChannel,
                leverResetDelay > 0f ? leverResetDelay : lever.ResetDelay,
                leverToggleable
            );
        }

        // If the spawned object has a DungeonDoor, apply its saved settings
        DungeonDoor door = spawnedInstance.GetComponent<DungeonDoor>();
        if (door != null)
        {
            door.Configure(
                !string.IsNullOrEmpty(doorDisplayName) ? doorDisplayName : door.DoorName,
                !string.IsNullOrEmpty(mechanismChannel) ? mechanismChannel : door.MechanismChannel,
                doorStartsOpen,
                doorRequiredLevers,
                doorLatchOnceTriggered
            );
        }

        // Spawn across network if running on server
        if (isServer)
        {
            NetworkObject netObj = spawnedInstance.GetComponent<NetworkObject>();
            if (netObj != null && !netObj.IsSpawned)
            {
                netObj.Spawn();
            }
        }

        return spawnedInstance;
    }

    /// <summary>
    /// Cleans up the spawned instance on round reset.
    /// </summary>
    public void DespawnContent(bool isServer)
    {
        if (spawnedInstance == null)
        {
            return;
        }

        if (isServer)
        {
            NetworkObject netObj = spawnedInstance.GetComponent<NetworkObject>();
            if (netObj != null && netObj.IsSpawned)
            {
                netObj.Despawn(true);
            }
            else
            {
                Destroy(spawnedInstance);
            }
        }
        else
        {
            Destroy(spawnedInstance);
        }

        spawnedInstance = null;
    }

#if UNITY_EDITOR
    private void OnDrawGizmosSelected()
    {
        Gizmos.color = socketType switch
        {
            SocketType.WallMount => Color.yellow,
            SocketType.Doorway => Color.cyan,
            SocketType.FloorPad => Color.green,
            SocketType.CeilingMount => Color.magenta,
            _ => Color.white
        };

        Gizmos.DrawWireCube(transform.position, new Vector3(0.4f, 0.4f, 0.4f));
        Gizmos.DrawRay(transform.position, transform.forward * 0.7f);
    }
#endif
}
