#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Unified in-scene visual map builder tool for level designers and developers.
/// Renders an in-scene floating toolbar and handles 3D click-to-place placement
/// for thematic rooms, unlockable blast doors, interactive wall levers,
/// monster spawns, and extraction pads directly in the Unity Scene View.
/// Saves and loads complete dungeon layouts directly to/from DungeonLayoutData assets.
/// </summary>
[InitializeOnLoad]
public class DungeonMapBuilderTool : EditorWindow
{
    private const string CoopAutoWireSessionKey = "DungeonCoopPuzzleAutoWired_v1";

    static DungeonMapBuilderTool()
    {
        EditorApplication.playModeStateChanged -= HandlePlayModeStateChanged;
        EditorApplication.playModeStateChanged += HandlePlayModeStateChanged;
        EditorApplication.delayCall -= EnsureUnwiredCoopRoomWiredOnce;
        EditorApplication.delayCall += EnsureUnwiredCoopRoomWiredOnce;
    }

    private static void EnsureUnwiredCoopRoomWiredOnce()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode || Application.isPlaying)
        {
            return;
        }

        if (SessionState.GetBool(CoopAutoWireSessionKey, false))
        {
            return;
        }
        SessionState.SetBool(CoopAutoWireSessionKey, true);

        DungeonLever[] allLevers = FindObjectsByType<DungeonLever>(FindObjectsInactive.Exclude);
        DungeonDoor[] allDoors = FindObjectsByType<DungeonDoor>(FindObjectsInactive.Exclude);
        if (allLevers == null || allLevers.Length < 2 || allDoors == null || allDoors.Length < 3)
        {
            return;
        }

        DungeonLever leverA = null;
        DungeonLever leverB = null;
        for (int i = 0; i < allLevers.Length && leverA == null; i++)
        {
            DungeonLever a = allLevers[i];
            if (a == null)
            {
                continue;
            }
            string[] tokensA = DungeonLever.SplitChannels(a.MechanismChannel);
            if (tokensA.Length != 1 || string.Equals(tokensA[0], "MainHall_NorthGate", System.StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            for (int j = i + 1; j < allLevers.Length; j++)
            {
                DungeonLever b = allLevers[j];
                if (b == null)
                {
                    continue;
                }
                string[] tokensB = DungeonLever.SplitChannels(b.MechanismChannel);
                if (tokensB.Length == 1 &&
                    string.Equals(tokensA[0], tokensB[0], System.StringComparison.OrdinalIgnoreCase) &&
                    Vector3.Distance(a.transform.position, b.transform.position) <= 26f)
                {
                    leverA = a;
                    leverB = b;
                    break;
                }
            }
        }

        if (leverA == null || leverB == null)
        {
            return;
        }

        Vector3 midpoint = (leverA.transform.position + leverB.transform.position) * 0.5f;
        DungeonDoor bigDoor = FindBigDoor(leverA, leverB, midpoint, allDoors);
        if (bigDoor == null || !DungeonLever.ChannelsOverlap(leverA.MechanismChannel, bigDoor.MechanismChannel))
        {
            return;
        }

        List<DungeonDoor> unlinkedOpenEntrances = new List<DungeonDoor>();
        for (int d = 0; d < allDoors.Length; d++)
        {
            DungeonDoor door = allDoors[d];
            if (door == null || door == bigDoor || !door.StartsOpen)
            {
                continue;
            }

            if (Vector3.Distance(door.transform.position, midpoint) > 26f)
            {
                continue;
            }

            bool hasMatchingLever = false;
            for (int l = 0; l < allLevers.Length; l++)
            {
                if (allLevers[l] != null && DungeonLever.ChannelsOverlap(allLevers[l].MechanismChannel, door.MechanismChannel))
                {
                    hasMatchingLever = true;
                    break;
                }
            }

            if (!hasMatchingLever)
            {
                unlinkedOpenEntrances.Add(door);
            }
        }

        if (unlinkedOpenEntrances.Count < 2)
        {
            return;
        }

        UnityEngine.SceneManagement.Scene activeScene = EditorSceneManager.GetActiveScene();
        bool sceneWasDirty = activeScene.isDirty;

        ApplyCoopRoomWiring(leverA, leverB, bigDoor, unlinkedOpenEntrances[0], unlinkedOpenEntrances[1], out string summary);

        DungeonBuilder builder = FindAnyObjectByType<DungeonBuilder>();
        DungeonLayoutData targetAsset = (builder != null && builder.ActiveLayout != null)
            ? builder.ActiveLayout
            : ResolveOrCreateDefaultLayoutAsset();

        if (targetAsset != null)
        {
            SaveSceneToLayoutAsset(targetAsset, 4f, silent: true);
        }

        if (!sceneWasDirty && activeScene.IsValid())
        {
            EditorSceneManager.SaveScene(activeScene);
        }

        Debug.Log($"[MapBuilder] Automatically wired Co-op Puzzle Room:\n{summary}");
    }

    private static void HandlePlayModeStateChanged(PlayModeStateChange state)
    {
        if (state != PlayModeStateChange.ExitingEditMode)
        {
            return;
        }

        DungeonBuilder builder = FindAnyObjectByType<DungeonBuilder>();
        if (builder == null)
        {
            return;
        }

        if (builder.MapSource != DungeonMapSource.DesignedAsset &&
            builder.MapSource != DungeonMapSource.AutoDetect)
        {
            return;
        }

        DungeonRoom[] sceneRooms = FindObjectsByType<DungeonRoom>(FindObjectsInactive.Exclude);
        DungeonDoor[] sceneDoors = FindObjectsByType<DungeonDoor>(FindObjectsInactive.Exclude);
        DungeonLever[] sceneLevers = FindObjectsByType<DungeonLever>(FindObjectsInactive.Exclude);

        // Do not overwrite layout asset if the scene preview was intentionally cleared
        if ((sceneRooms == null || sceneRooms.Length == 0) &&
            (sceneDoors == null || sceneDoors.Length == 0) &&
            (sceneLevers == null || sceneLevers.Length == 0))
        {
            return;
        }

        DungeonLayoutData targetAsset = builder.ActiveLayout != null
            ? builder.ActiveLayout
            : ResolveOrCreateDefaultLayoutAsset();

        if (targetAsset != null)
        {
            SaveSceneToLayoutAsset(targetAsset, 4f, silent: true);
        }
    }
    public enum BuilderToolMode
    {
        Select = 0,
        Room = 1,
        Door = 2,
        Prop = 3,
        Lever = 3, // Backward compatibility alias
        Enemy = 4,
        ExtractionPad = 5,
        PlayerSpawn = 6,
        Erase = 7,
        FoundItem = 8
    }

    public enum PropPlacementType
    {
        SecurityLever = 0,
        FluorescentCeilingLight = 1,
        WarmBunkerLight = 2,
        EmergencyBulkheadLight = 3,
        WarningStrobeRed = 4,
        SupplyCrate = 5,
        StorageLocker = 6
    }

    public enum ThematicRoomPreset
    {
        StartingHub_16x16 = 0,
        ExtractionChamber_10x12 = 1,
        ContainmentCell_10x10 = 2,
        CoopPuzzleVault_12x10 = 3,
        StorageDepot_12x12 = 4,
        ConnectingCorridor_4x14 = 5,
        CrossroadsJunction_12x12 = 6,
        CustomBlankRoom = 7
    }

    // ── Tool State ───────────────────────────────────────────────────────────
    private BuilderToolMode currentMode = BuilderToolMode.Select;
    private PropPlacementType selectedPropType = PropPlacementType.SecurityLever;
    private LightFlickerMode selectedLightFlicker = LightFlickerMode.Steady;
    private ThematicRoomPreset roomPreset = ThematicRoomPreset.StartingHub_16x16;
    private Vector2 customRoomSize = new Vector2(10f, 10f);
    private float wallHeight = 4f;
    private float doorWidth = 3.2f;

    // Doorway cut flags for Custom Blank Room
    private bool cutDoorNorth = true;
    private bool cutDoorSouth = false;
    private bool cutDoorEast = false;
    private bool cutDoorWest = false;

    // Mechanism channel linking
    private string activeChannel = "MainHall_NorthGate";
    private float leverResetDelay = 0f;
    private bool doorStartsOpen = false;
    private bool doorLatchOnceTriggered = false;

    // Grid snapping & rotation
    private bool snapToGrid = true;
    private float snapStep = 1.0f;
    private float placementRotationY = 0f;

    // Monster Archetype selection
    private string selectedEnemyId = "flesh_brute";
    private int enemyArchetypeIndex = 0;
    private string[] availableEnemyIds = new string[]
    {
        "flesh_brute"
    };

    // Found Item selection
    private string selectedFoundItemId = "rpg_rocket";
    private int foundItemIndex = 0;
    private string[] availableFoundItemIds = new string[]
    {
        "rpg_rocket"
    };

    // Layout asset link
    private DungeonLayoutData targetLayoutAsset;

    // Prefab references
    private GameObject doorPrefab;
    private GameObject leverPrefab;
    private GameObject enemyPrefab;

    [MenuItem("Tools/Dungeon Crawler/Scene Map Builder", false, 1)]
    public static void OpenWindow()
    {
        DungeonMapBuilderTool window = GetWindow<DungeonMapBuilderTool>("Scene Map Builder");
        window.minSize = new Vector2(360f, 520f);
        window.Show();
    }

    private void OnEnable()
    {
        SceneView.duringSceneGui += OnSceneGUI;
        LoadPrefabs();
        RefreshEnemyArchetypes();
        RefreshFoundItems();
        ApplyPresetDoorwayDefaults(roomPreset);

        if (targetLayoutAsset == null)
        {
            DungeonBuilder builder = FindAnyObjectByType<DungeonBuilder>();
            if (builder != null && builder.ActiveLayout != null)
            {
                targetLayoutAsset = builder.ActiveLayout;
            }
            else
            {
                targetLayoutAsset = AssetDatabase.LoadAssetAtPath<DungeonLayoutData>(
                    "Assets/_Project/ScriptableObjects/Dungeon/DefaultDungeonLayout.asset"
                );
            }
        }
    }

    private void OnDisable()
    {
        SceneView.duringSceneGui -= OnSceneGUI;
    }

    private void OnSelectionChange()
    {
        Repaint();
    }

    private void LoadPrefabs()
    {
        doorPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Prefabs/Dungeon/DoorPrefab.prefab");
        leverPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Prefabs/Dungeon/LeverPrefab.prefab");
        enemyPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Prefabs/Entities/Enemy_FleshBrute.prefab");
        if (enemyPrefab == null)
        {
            enemyPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Prefabs/Entities/EnemyPrefab.prefab");
        }

        if (doorPrefab == null)
        {
            DoorPrefabCreator.EnsureDoorPrefab(true);
            doorPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Prefabs/Dungeon/DoorPrefab.prefab");
        }
        if (leverPrefab == null)
        {
            LeverPrefabCreator.EnsureLeverPrefab(true);
            leverPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Prefabs/Dungeon/LeverPrefab.prefab");
        }
    }

    private void RefreshEnemyArchetypes()
    {
        EnemyRegistry.Initialize();
        List<EnemyData> enemies = EnemyRegistry.GetAllEnemies();
        if (enemies != null && enemies.Count > 0)
        {
            availableEnemyIds = new string[enemies.Count];
            int matchedIndex = -1;
            for (int i = 0; i < enemies.Count; i++)
            {
                availableEnemyIds[i] = enemies[i].enemyId;
                if (availableEnemyIds[i] == selectedEnemyId)
                {
                    matchedIndex = i;
                }
            }

            if (matchedIndex < 0)
            {
                enemyArchetypeIndex = 0;
                selectedEnemyId = availableEnemyIds[0];
            }
            else
            {
                enemyArchetypeIndex = matchedIndex;
            }
        }
    }

    private void RefreshFoundItems()
    {
        ItemRegistry.Initialize();
        List<string> ids = new List<string> { "rpg_rocket" };
        List<ItemData> allItems = ItemRegistry.GetAllItems();
        if (allItems != null)
        {
            for (int i = 0; i < allItems.Count; i++)
            {
                ItemData item = allItems[i];
                if (item != null && !string.IsNullOrEmpty(item.ItemId) && !ids.Contains(item.ItemId))
                {
                    ids.Add(item.ItemId);
                }
            }
        }

        availableFoundItemIds = ids.ToArray();
        int matchedIndex = ids.IndexOf(selectedFoundItemId);
        if (matchedIndex < 0)
        {
            foundItemIndex = 0;
            selectedFoundItemId = availableFoundItemIds[0];
        }
        else
        {
            foundItemIndex = matchedIndex;
        }
    }

    // ── Editor Window GUI ────────────────────────────────────────────────────
    private void OnGUI()
    {
        EditorGUILayout.Space(6f);
        EditorGUILayout.LabelField("Dungeon Scene Map Builder", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox(
            "Use the toolbar floating inside the Scene View to click and place items directly onto the map.\n" +
            "Hotkeys: [R] Rotate 90° | [G] Toggle Snap | [Esc] Select tool",
            MessageType.Info
        );

        EditorGUILayout.Space(6f);
        DrawToolSelectorGUI();

        EditorGUILayout.Space(8f);
        DrawActiveToolSettingsGUI();

        EditorGUILayout.Space(8f);
        DrawMaterialsAndThemesGUI();

        EditorGUILayout.Space(8f);
        DrawChannelLinkingGUI();

        EditorGUILayout.Space(8f);
        DrawGridAndRotationGUI();

        EditorGUILayout.Space(8f);
        DrawSceneActionsGUI();
    }

    private void DrawToolSelectorGUI()
    {
        EditorGUILayout.LabelField("Active Placement Tool", EditorStyles.boldLabel);

        EditorGUILayout.BeginHorizontal();
        DrawToolButton("✋ Select", BuilderToolMode.Select, new Color(0.7f, 0.7f, 0.7f));
        DrawToolButton("🏢 Room", BuilderToolMode.Room, new Color(0.3f, 0.8f, 1f));
        DrawToolButton("🚪 Door", BuilderToolMode.Door, new Color(0.3f, 0.9f, 0.5f));
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.BeginHorizontal();
        DrawToolButton("📦 Props (Lever/Light)", BuilderToolMode.Prop, new Color(1f, 0.8f, 0.2f));
        DrawToolButton("👾 Monster", BuilderToolMode.Enemy, new Color(1f, 0.4f, 0.4f));
        DrawToolButton("🎯 Extraction", BuilderToolMode.ExtractionPad, new Color(0.4f, 1f, 0.6f));
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.BeginHorizontal();
        DrawToolButton("🚩 Player Spawn", BuilderToolMode.PlayerSpawn, new Color(0.5f, 0.7f, 1f));
        DrawToolButton("🚀 Found Item", BuilderToolMode.FoundItem, new Color(1f, 0.6f, 0.2f));
        DrawToolButton("🧹 Erase", BuilderToolMode.Erase, new Color(1f, 0.3f, 0.3f));
        EditorGUILayout.EndHorizontal();
    }

    private void DrawToolButton(string label, BuilderToolMode mode, Color activeColor)
    {
        bool isSelected = currentMode == mode;
        GUI.backgroundColor = isSelected ? activeColor : Color.white;
        if (GUILayout.Button(label, GUILayout.Height(30f)))
        {
            currentMode = mode;
            SceneView.RepaintAll();
        }
        GUI.backgroundColor = Color.white;
    }

    private void DrawActiveToolSettingsGUI()
    {
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);
        EditorGUILayout.LabelField($"Tool Configuration: {currentMode}", EditorStyles.boldLabel);

        switch (currentMode)
        {
            case BuilderToolMode.Room:
                ThematicRoomPreset prevPreset = roomPreset;
                roomPreset = (ThematicRoomPreset)EditorGUILayout.EnumPopup("Preset", roomPreset);
                if (roomPreset != prevPreset)
                {
                    ApplyPresetDoorwayDefaults(roomPreset);
                }

                if (roomPreset == ThematicRoomPreset.CustomBlankRoom)
                {
                    customRoomSize = EditorGUILayout.Vector2Field("Size (W, D)", customRoomSize);
                }
                else
                {
                    DrawPresetDescription(roomPreset);
                }

                EditorGUILayout.Space(2f);
                EditorGUILayout.LabelField("Doorway Openings:", EditorStyles.boldLabel);
                EditorGUILayout.HelpBox("Check which walls have open doorways cut into them. Rotate room with [R].", MessageType.None);
                EditorGUILayout.BeginHorizontal();
                cutDoorNorth = EditorGUILayout.ToggleLeft("N", cutDoorNorth, GUILayout.Width(45f));
                cutDoorSouth = EditorGUILayout.ToggleLeft("S", cutDoorSouth, GUILayout.Width(45f));
                cutDoorEast = EditorGUILayout.ToggleLeft("E", cutDoorEast, GUILayout.Width(45f));
                cutDoorWest = EditorGUILayout.ToggleLeft("W", cutDoorWest, GUILayout.Width(45f));
                EditorGUILayout.EndHorizontal();
                break;

            case BuilderToolMode.Door:
                activeChannel = EditorGUILayout.TextField("Lever Channel(s)", activeChannel);
                doorStartsOpen = EditorGUILayout.Toggle("Start Open (Close on Lever)", doorStartsOpen);
                doorLatchOnceTriggered = EditorGUILayout.Toggle("Stay Triggered (One-Time)", doorLatchOnceTriggered);
                EditorGUILayout.HelpBox("Click any doorway opening to place a blast door. Share one channel across multiple doors (or separate multiple channels with commas) to link several doors. Enable 'Start Open' to close the door when flicked, and 'Stay Triggered' so a Vault/Big Door stays open permanently once unlocked.", MessageType.None);
                break;

            case BuilderToolMode.Prop:
                selectedPropType = (PropPlacementType)EditorGUILayout.EnumPopup("Prop Subtype", selectedPropType);
                EditorGUILayout.Space(2f);

                switch (selectedPropType)
                {
                    case PropPlacementType.SecurityLever:
                        activeChannel = EditorGUILayout.TextField("Target Channel(s)", activeChannel);
                        leverResetDelay = EditorGUILayout.FloatField("Reset Delay (0 = Toggle)", leverResetDelay);
                        EditorGUILayout.HelpBox("Click near any wall to place a lever. Give multiple doors the same channel, or enter comma-separated channels (e.g. GateA, GateB) to activate multiple doors.", MessageType.None);
                        break;

                    case PropPlacementType.FluorescentCeilingLight:
                        selectedLightFlicker = (LightFlickerMode)EditorGUILayout.EnumPopup("Flicker Behavior", selectedLightFlicker);
                        EditorGUILayout.HelpBox("Click near the ceiling to place an industrial fluorescent tube fixture casting real-time local light.", MessageType.None);
                        break;

                    case PropPlacementType.WarmBunkerLight:
                        selectedLightFlicker = (LightFlickerMode)EditorGUILayout.EnumPopup("Flicker Behavior", selectedLightFlicker);
                        EditorGUILayout.HelpBox("Click near the ceiling to place a warm tungsten bunker ceiling fixture.", MessageType.None);
                        break;

                    case PropPlacementType.EmergencyBulkheadLight:
                        selectedLightFlicker = (LightFlickerMode)EditorGUILayout.EnumPopup("Flicker Behavior", selectedLightFlicker);
                        EditorGUILayout.HelpBox("Click near any wall/doorway to place an amber emergency bulkhead cage light.", MessageType.None);
                        break;

                    case PropPlacementType.WarningStrobeRed:
                        selectedLightFlicker = (LightFlickerMode)EditorGUILayout.EnumPopup("Flicker Behavior", selectedLightFlicker);
                        EditorGUILayout.HelpBox("Click near any wall/ceiling to place a containment breach red strobe alert light.", MessageType.None);
                        break;

                    case PropPlacementType.SupplyCrate:
                        EditorGUILayout.HelpBox("Click on the floor to place an industrial wooden cargo crate prop.", MessageType.None);
                        break;

                    case PropPlacementType.StorageLocker:
                        EditorGUILayout.HelpBox("Click near any wall to place a facility metal storage locker prop.", MessageType.None);
                        break;
                }
                break;

            case BuilderToolMode.Enemy:
                if (availableEnemyIds != null && availableEnemyIds.Length > 0)
                {
                    enemyArchetypeIndex = EditorGUILayout.Popup("Archetype", enemyArchetypeIndex, availableEnemyIds);
                    selectedEnemyId = availableEnemyIds[Mathf.Clamp(enemyArchetypeIndex, 0, availableEnemyIds.Length - 1)];
                }
                break;

            case BuilderToolMode.FoundItem:
                if (availableFoundItemIds == null || availableFoundItemIds.Length == 0)
                {
                    RefreshFoundItems();
                }
                if (availableFoundItemIds != null && availableFoundItemIds.Length > 0)
                {
                    foundItemIndex = EditorGUILayout.Popup("Found Item", foundItemIndex, availableFoundItemIds);
                    selectedFoundItemId = availableFoundItemIds[Mathf.Clamp(foundItemIndex, 0, availableFoundItemIds.Length - 1)];
                }
                EditorGUILayout.HelpBox(
                    "Click anywhere on a floor, crate, or room surface to spawn a found item pickup (defaults to 'rpg_rocket'). Spawns fresh each expedition and never drops from enemies.",
                    MessageType.None
                );
                break;

            case BuilderToolMode.Erase:
                EditorGUILayout.HelpBox("Click any placed object in the Scene View to delete it.", MessageType.Warning);
                break;

            case BuilderToolMode.Select:
            default:
                EditorGUILayout.HelpBox("Select mode active. Click any tool above to start placing objects, or select a placed Door/Lever below to edit.", MessageType.None);
                DrawSelectedMechanismInspector();
                break;
        }

        EditorGUILayout.EndVertical();
    }

    private void DrawSelectedMechanismInspector()
    {
        if (Selection.activeGameObject == null)
        {
            return;
        }

        DungeonDoor selectedDoor = Selection.activeGameObject.GetComponentInParent<DungeonDoor>();
        if (selectedDoor != null)
        {
            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField("Selected Blast Door", EditorStyles.boldLabel);

            EditorGUI.BeginChangeCheck();
            string newChannel = EditorGUILayout.TextField("Lever Channel(s)", selectedDoor.MechanismChannel);
            bool newStartOpen = EditorGUILayout.Toggle("Start Open (Close on Lever)", selectedDoor.StartsOpen);
            bool newLatch = EditorGUILayout.Toggle("Stay Triggered (One-Time)", selectedDoor.LatchOnceTriggered);
            int newRequired = EditorGUILayout.IntField("Required Levers (0 = All)", selectedDoor.RequiredLevers);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(selectedDoor, "Edit Blast Door Settings");
                selectedDoor.SetMechanismChannel(newChannel);
                selectedDoor.SetRequiredLevers(Mathf.Max(0, newRequired));
                selectedDoor.SetLatchOnceTriggered(newLatch);
                selectedDoor.SetStartsOpen(newStartOpen);
                EditorUtility.SetDirty(selectedDoor);
                SceneView.RepaintAll();
            }

            DrawLinkedLeversReadout(selectedDoor);
            DrawAutoWireCoopButton();
            return;
        }

        DungeonLever selectedLever = Selection.activeGameObject.GetComponentInParent<DungeonLever>();
        if (selectedLever != null)
        {
            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField("Selected Security Lever", EditorStyles.boldLabel);

            EditorGUI.BeginChangeCheck();
            string newChannel = EditorGUILayout.TextField("Target Channel(s)", selectedLever.MechanismChannel);
            float newDelay = EditorGUILayout.FloatField("Reset Delay (0 = Toggle)", selectedLever.ResetDelay);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(selectedLever, "Edit Security Lever Settings");
                selectedLever.SetMechanismChannel(newChannel);
                selectedLever.SetResetDelay(newDelay);
                EditorUtility.SetDirty(selectedLever);
                SceneView.RepaintAll();
            }

            DrawLinkedDoorsReadout(selectedLever);
            DrawAutoWireCoopButton();
        }
    }

    private void DrawLinkedDoorsReadout(DungeonLever lever)
    {
        DungeonDoor[] allDoors = FindObjectsByType<DungeonDoor>(FindObjectsInactive.Exclude);
        System.Text.StringBuilder sb = new System.Text.StringBuilder();
        int count = 0;

        if (allDoors != null && !string.IsNullOrEmpty(lever.MechanismChannel))
        {
            for (int i = 0; i < allDoors.Length; i++)
            {
                DungeonDoor door = allDoors[i];
                if (door != null && DungeonLever.ChannelsOverlap(lever.MechanismChannel, door.MechanismChannel))
                {
                    count++;
                    string behavior = door.StartsOpen ? "Starts OPEN -> Closes" : "Starts CLOSED -> Opens";
                    if (door.LatchOnceTriggered)
                    {
                        behavior += " (One-Time)";
                    }
                    sb.AppendLine($"• {door.name} [{door.MechanismChannel}] ({behavior})");
                }
            }
        }

        string msg = count > 0
            ? $"Linked Doors ({count}):\n{sb.ToString().TrimEnd()}"
            : "Linked Doors (0): No doors match this lever's Target Channel(s).";
        EditorGUILayout.HelpBox(msg, count > 0 ? MessageType.Info : MessageType.Warning);
    }

    private void DrawLinkedLeversReadout(DungeonDoor door)
    {
        DungeonLever[] allLevers = FindObjectsByType<DungeonLever>(FindObjectsInactive.Exclude);
        System.Text.StringBuilder sb = new System.Text.StringBuilder();
        int count = 0;

        if (allLevers != null && !string.IsNullOrEmpty(door.MechanismChannel))
        {
            for (int i = 0; i < allLevers.Length; i++)
            {
                DungeonLever lever = allLevers[i];
                if (lever != null && DungeonLever.ChannelsOverlap(lever.MechanismChannel, door.MechanismChannel))
                {
                    count++;
                    sb.AppendLine($"• {lever.name} [{lever.MechanismChannel}]");
                }
            }
        }

        string msg = count > 0
            ? $"Linked Levers ({count}):\n{sb.ToString().TrimEnd()}"
            : "Linked Levers (0): No levers target this door's Lever Channel(s).";
        EditorGUILayout.HelpBox(msg, count > 0 ? MessageType.Info : MessageType.Warning);
    }

    private void DrawAutoWireCoopButton()
    {
        EditorGUILayout.Space(4f);
        GUI.backgroundColor = new Color(0.25f, 0.85f, 1f);
        if (GUILayout.Button("🤝 Auto-Wire Selected 2-Player Co-op Room", GUILayout.Height(26f)))
        {
            AutoWireCoopRoomFromWindow();
        }
        GUI.backgroundColor = Color.white;
    }

    private void DrawPresetDescription(ThematicRoomPreset preset)
    {
        string desc = preset switch
        {
            ThematicRoomPreset.StartingHub_16x16 => "🚀 Starting Hub: Safe starting airlock with 4 player spawns, and exit security door.",
            ThematicRoomPreset.ExtractionChamber_10x12 => "🎯 Extraction Chamber: Extraction pad at center, emergency lighting.",
            ThematicRoomPreset.ContainmentCell_10x10 => "🔒 Containment Cell: Locked blast door, exterior lever, and containment monster inside.",
            ThematicRoomPreset.CoopPuzzleVault_12x10 => "🤝 Co-op Puzzle Vault: Sealed vault with 2 timed levers (4s delay).",
            ThematicRoomPreset.StorageDepot_12x12 => "📦 Storage Depot: Warehouse with 4 corner pillars and 1 lurking monster.",
            ThematicRoomPreset.ConnectingCorridor_4x14 => "🛤️ Connecting Corridor: 4x14 hallway with North and South doorways for chase routes.",
            ThematicRoomPreset.CrossroadsJunction_12x12 => "➕ Crossroads Junction: 4-way intersection connecting four branches of the dungeon.",
            _ => ""
        };
        EditorGUILayout.HelpBox(desc, MessageType.None);
    }

    private void DrawMaterialsAndThemesGUI()
    {
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);
        EditorGUILayout.LabelField("🎨 Facility Wall & Surface Materials", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox(
            "Assign a Wall, Floor, or Ceiling material here to apply textures facility-wide.\n" +
            "Clicking 'Apply Materials to All Walls' instantly paints all existing walls across the entire dungeon.",
            MessageType.None
        );

        DungeonBuilder builder = FindAnyObjectByType<DungeonBuilder>();
        if (builder != null)
        {
            Material currentWall = builder.WallMaterial;
            Material newWall = (Material)EditorGUILayout.ObjectField("Wall Material", currentWall, typeof(Material), false);
            if (newWall != currentWall)
            {
                builder.WallMaterial = newWall;
                EditorUtility.SetDirty(builder);
                builder.ApplyMaterialsToAllSceneSurfaces();
            }

            Material currentFloor = builder.FloorMaterial;
            Material newFloor = (Material)EditorGUILayout.ObjectField("Floor Material", currentFloor, typeof(Material), false);
            if (newFloor != currentFloor)
            {
                builder.FloorMaterial = newFloor;
                EditorUtility.SetDirty(builder);
                builder.ApplyMaterialsToAllSceneSurfaces();
            }

            Material currentCeiling = builder.CeilingMaterial;
            Material newCeiling = (Material)EditorGUILayout.ObjectField("Ceiling Material", currentCeiling, typeof(Material), false);
            if (newCeiling != currentCeiling)
            {
                builder.CeilingMaterial = newCeiling;
                EditorUtility.SetDirty(builder);
                builder.ApplyMaterialsToAllSceneSurfaces();
            }

            float currentTile = builder.TextureTileSize;
            float newTile = EditorGUILayout.FloatField("Texture Tile Size (m)", currentTile);
            if (Mathf.Abs(newTile - currentTile) > 0.01f)
            {
                builder.TextureTileSize = Mathf.Max(0.5f, newTile);
                EditorUtility.SetDirty(builder);
                builder.ApplyMaterialsToAllSceneSurfaces();
            }

            EditorGUILayout.Space(4f);
            GUI.backgroundColor = new Color(0.4f, 0.9f, 0.6f);
            if (GUILayout.Button("🎨 Apply Materials & Tiling to All Surfaces in Scene", GUILayout.Height(28f)))
            {
                builder.ApplyMaterialsToAllSceneSurfaces();
                EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
                if (SceneView.lastActiveSceneView != null)
                {
                    SceneView.lastActiveSceneView.ShowNotification(new GUIContent("🎨 Applied Materials & Tiling to All Surfaces!"));
                }
            }
            GUI.backgroundColor = Color.white;

            EditorGUILayout.Space(4f);
            bool isDark = RenderSettings.ambientLight.grayscale < 0.05f;
            GUI.backgroundColor = isDark ? new Color(1f, 0.85f, 0.3f) : new Color(0.25f, 0.35f, 0.5f);
            string lightToggleBtn = isDark ? "💡 Switch to Bright Edit Mode" : "🌙 Switch to Dark Horror Atmosphere";
            if (GUILayout.Button(lightToggleBtn, GUILayout.Height(26f)))
            {
                if (isDark)
                {
                    RenderSettings.ambientLight = new Color(0.4f, 0.4f, 0.45f);
                    RenderSettings.ambientIntensity = 1f;
                }
                else
                {
                    DungeonLightingManager.ApplyDarkAtmosphere();
                }
                SceneView.RepaintAll();
            }
            GUI.backgroundColor = Color.white;
        }
        else
        {
            EditorGUILayout.HelpBox("No DungeonBuilder found in scene. Click 'Create Dungeon Root' below first.", MessageType.Warning);
        }

        EditorGUILayout.EndVertical();
    }

    private void DrawChannelLinkingGUI()
    {
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);
        EditorGUILayout.LabelField("Mechanism Channel Linking", EditorStyles.boldLabel);

        EditorGUILayout.BeginHorizontal();
        activeChannel = EditorGUILayout.TextField("Active Channel", activeChannel);
        if (GUILayout.Button("New", GUILayout.Width(48f)))
        {
            activeChannel = $"Gate_{Random.Range(10, 99)}";
        }
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.HelpBox(
            $"Doors and Levers placed with channel '{activeChannel}' automatically link together. Dotted glowing lines in the Scene View visualize active links.",
            MessageType.None
        );

        GUI.backgroundColor = new Color(0.25f, 0.85f, 1f);
        if (GUILayout.Button("🤝 Auto-Wire Co-op Room (Select Any Lever or Door)", GUILayout.Height(26f)))
        {
            AutoWireCoopRoomFromWindow();
        }
        GUI.backgroundColor = Color.white;

        EditorGUILayout.EndVertical();
    }

    private void DrawGridAndRotationGUI()
    {
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);
        EditorGUILayout.LabelField("Placement Controls", EditorStyles.boldLabel);

        EditorGUILayout.BeginHorizontal();
        snapToGrid = EditorGUILayout.Toggle("Grid Snap", snapToGrid);
        if (snapToGrid)
        {
            snapStep = EditorGUILayout.FloatField("Step (m)", snapStep, GUILayout.Width(120f));
        }
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.BeginHorizontal();
        EditorGUILayout.LabelField($"Rotation: {placementRotationY:F0}°");
        if (GUILayout.Button("Rotate 90° [R]", GUILayout.Width(110f)))
        {
            placementRotationY = (placementRotationY + 90f) % 360f;
            SceneView.RepaintAll();
        }
        if (GUILayout.Button("Reset", GUILayout.Width(50f)))
        {
            placementRotationY = 0f;
            SceneView.RepaintAll();
        }
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.EndVertical();
    }

    private void DrawSceneActionsGUI()
    {
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);
        EditorGUILayout.LabelField("Map File Operations", EditorStyles.boldLabel);

        targetLayoutAsset = (DungeonLayoutData)EditorGUILayout.ObjectField("Active Layout Asset", targetLayoutAsset, typeof(DungeonLayoutData), false);

        EditorGUILayout.BeginHorizontal();
        GUI.backgroundColor = new Color(0.2f, 0.85f, 0.4f);
        if (GUILayout.Button("💾 SAVE MAP", GUILayout.Height(32f)))
        {
            SaveSceneToLayoutAsset();
        }

        GUI.backgroundColor = new Color(0.3f, 0.75f, 1f);
        if (GUILayout.Button("📁 LOAD MAP", GUILayout.Height(32f)))
        {
            LoadLayoutAssetIntoScene();
        }

        GUI.backgroundColor = new Color(1f, 0.8f, 0.2f);
        if (GUILayout.Button("➕ NEW MAP", GUILayout.Height(32f)))
        {
            CreateNewMapAsset();
        }
        GUI.backgroundColor = Color.white;
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.Space(2f);
        if (GUILayout.Button("🧭 Bake NavMesh", GUILayout.Height(26f)))
        {
            BakeSceneNavMesh();
        }

        EditorGUILayout.EndVertical();
    }

    // ── Scene View Interactive GUI ───────────────────────────────────────────
    private void OnSceneGUI(SceneView sceneView)
    {
        DrawSceneViewToolbar(sceneView);
        DrawChannelConnectionLines();

        if (currentMode == BuilderToolMode.Select)
        {
            return;
        }

        // Prevent Unity default selection gizmos from consuming the click
        int controlId = GUIUtility.GetControlID(FocusType.Passive);
        HandleUtility.AddDefaultControl(controlId);

        Event e = Event.current;
        Ray worldRay = HandleUtility.GUIPointToWorldRay(e.mousePosition);

        Vector3 hitPoint;
        Vector3 hitNormal;
        bool hasHit = RaycastSceneOrFloor(worldRay, out hitPoint, out hitNormal);

        if (!hasHit)
        {
            return;
        }

        Vector3 snappedPoint = SnapPosition(hitPoint);

        // Handle Hotkeys
        if (e.type == EventType.KeyDown)
        {
            if (e.keyCode == KeyCode.R)
            {
                placementRotationY = (placementRotationY + 90f) % 360f;
                e.Use();
                sceneView.Repaint();
                return;
            }
            if (e.keyCode == KeyCode.G)
            {
                snapToGrid = !snapToGrid;
                e.Use();
                sceneView.Repaint();
                return;
            }
            if (e.keyCode == KeyCode.Escape)
            {
                currentMode = BuilderToolMode.Select;
                e.Use();
                sceneView.Repaint();
                return;
            }
        }

        // Draw 3D Ghost Preview
        DrawPlacementGhost(snappedPoint, hitNormal);

        // Handle Left-Click Placement / Erase
        if (e.type == EventType.MouseDown && e.button == 0 && !e.alt)
        {
            ExecutePlacementOrErase(snappedPoint, hitNormal);
            e.Use();
            sceneView.Repaint();
        }
    }

    private void DrawSceneViewToolbar(SceneView sceneView)
    {
        Handles.BeginGUI();

        float barWidth = sceneView.position.width - 24f;
        GUILayout.BeginArea(new Rect(12f, 10f, barWidth, 42f));
        EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);

        GUIStyle titleStyle = new GUIStyle(EditorStyles.boldLabel)
        {
            fontSize = 12
        };
        titleStyle.normal.textColor = Color.white;
        EditorGUILayout.LabelField("MAP BUILDER", titleStyle, GUILayout.Width(92f));

        EnsureLayoutAssetTarget();
        string activeMapName = targetLayoutAsset != null ? targetLayoutAsset.layoutName : "None";
        GUIStyle mapLabelStyle = new GUIStyle(EditorStyles.miniBoldLabel)
        {
            normal = { textColor = new Color(0.4f, 1f, 0.7f) }
        };
        EditorGUILayout.LabelField($"[{activeMapName}]", mapLabelStyle, GUILayout.Width(140f));

        DrawSceneToolbarButton("Select", BuilderToolMode.Select);
        DrawSceneToolbarButton("Room", BuilderToolMode.Room);
        DrawSceneToolbarButton("Door", BuilderToolMode.Door);
        DrawSceneToolbarButton("Props", BuilderToolMode.Prop);
        if (currentMode == BuilderToolMode.Prop)
        {
            selectedPropType = (PropPlacementType)EditorGUILayout.EnumPopup(selectedPropType, EditorStyles.toolbarDropDown, GUILayout.Width(140f));
        }
        DrawSceneToolbarButton("Monster", BuilderToolMode.Enemy);
        DrawSceneToolbarButton("Item", BuilderToolMode.FoundItem);
        DrawSceneToolbarButton("Extraction", BuilderToolMode.ExtractionPad);
        DrawSceneToolbarButton("Erase", BuilderToolMode.Erase);

        GUILayout.FlexibleSpace();

        if (GUILayout.Button($"Rot: {placementRotationY:F0}° [R]", EditorStyles.toolbarButton, GUILayout.Width(82f)))
        {
            placementRotationY = (placementRotationY + 90f) % 360f;
        }

        snapToGrid = GUILayout.Toggle(snapToGrid, "Snap [G]", EditorStyles.toolbarButton, GUILayout.Width(62f));

        // 💾 Prominent Green SAVE MAP Button
        GUI.backgroundColor = new Color(0.2f, 0.9f, 0.4f);
        if (GUILayout.Button("💾 SAVE MAP", EditorStyles.toolbarButton, GUILayout.Width(88f)))
        {
            SaveSceneToLayoutAsset();
        }

        GUI.backgroundColor = new Color(0.3f, 0.75f, 1f);
        if (GUILayout.Button("📁 LOAD", EditorStyles.toolbarButton, GUILayout.Width(58f)))
        {
            LoadLayoutAssetIntoScene();
        }

        GUI.backgroundColor = new Color(1f, 0.8f, 0.2f);
        if (GUILayout.Button("➕ NEW", EditorStyles.toolbarButton, GUILayout.Width(54f)))
        {
            CreateNewMapAsset();
        }
        GUI.backgroundColor = Color.white;

        EditorGUILayout.EndHorizontal();
        GUILayout.EndArea();

        if (currentMode == BuilderToolMode.Room)
        {
            GUILayout.BeginArea(new Rect(12f, 44f, barWidth, 26f));
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            EditorGUILayout.LabelField("Preset:", EditorStyles.miniBoldLabel, GUILayout.Width(46f));
            ThematicRoomPreset newPreset = (ThematicRoomPreset)EditorGUILayout.EnumPopup(roomPreset, EditorStyles.toolbarPopup, GUILayout.Width(170f));
            if (newPreset != roomPreset)
            {
                roomPreset = newPreset;
                ApplyPresetDoorwayDefaults(roomPreset);
            }

            GUILayout.Space(12f);
            EditorGUILayout.LabelField("Openings:", EditorStyles.miniBoldLabel, GUILayout.Width(62f));
            cutDoorNorth = GUILayout.Toggle(cutDoorNorth, "N", EditorStyles.toolbarButton, GUILayout.Width(26f));
            cutDoorSouth = GUILayout.Toggle(cutDoorSouth, "S", EditorStyles.toolbarButton, GUILayout.Width(26f));
            cutDoorEast = GUILayout.Toggle(cutDoorEast, "E", EditorStyles.toolbarButton, GUILayout.Width(26f));
            cutDoorWest = GUILayout.Toggle(cutDoorWest, "W", EditorStyles.toolbarButton, GUILayout.Width(26f));

            GUILayout.Space(12f);
            EditorGUILayout.LabelField("Press [R] to rotate openings in 90° increments", EditorStyles.miniLabel);
            EditorGUILayout.EndHorizontal();
            GUILayout.EndArea();
        }
        else if (currentMode == BuilderToolMode.Door)
        {
            GUILayout.BeginArea(new Rect(12f, 44f, barWidth, 26f));
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            EditorGUILayout.LabelField("Channel:", EditorStyles.miniBoldLabel, GUILayout.Width(54f));
            activeChannel = EditorGUILayout.TextField(activeChannel, EditorStyles.toolbarTextField, GUILayout.Width(140f));
            doorStartsOpen = GUILayout.Toggle(doorStartsOpen, "Start Open", EditorStyles.toolbarButton, GUILayout.Width(76f));
            GUILayout.Space(10f);
            EditorGUILayout.LabelField("✨ Magnetic Snap: Move mouse near doorway opening to auto-align", EditorStyles.miniLabel);
            EditorGUILayout.EndHorizontal();
            GUILayout.EndArea();
        }
        else if (currentMode == BuilderToolMode.FoundItem)
        {
            if (availableFoundItemIds == null || availableFoundItemIds.Length == 0)
            {
                RefreshFoundItems();
            }

            GUILayout.BeginArea(new Rect(12f, 44f, barWidth, 26f));
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            EditorGUILayout.LabelField("Found Item:", EditorStyles.miniBoldLabel, GUILayout.Width(72f));
            if (availableFoundItemIds != null && availableFoundItemIds.Length > 0)
            {
                foundItemIndex = EditorGUILayout.Popup(foundItemIndex, availableFoundItemIds, EditorStyles.toolbarPopup, GUILayout.Width(170f));
                selectedFoundItemId = availableFoundItemIds[Mathf.Clamp(foundItemIndex, 0, availableFoundItemIds.Length - 1)];
            }
            GUILayout.Space(10f);
            EditorGUILayout.LabelField("Click any floor/crate to place a found pickup spawn (default: rpg_rocket)", EditorStyles.miniLabel);
            EditorGUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        Handles.EndGUI();
    }

    private void DrawSceneToolbarButton(string label, BuilderToolMode mode)
    {
        bool active = currentMode == mode;
        GUI.backgroundColor = active ? new Color(0.2f, 0.85f, 0.4f) : Color.white;
        if (GUILayout.Button(label, EditorStyles.toolbarButton, GUILayout.Width(62f)))
        {
            currentMode = mode;
        }
        GUI.backgroundColor = Color.white;
    }

    private bool RaycastSceneOrFloor(Ray ray, out Vector3 hitPoint, out Vector3 hitNormal)
    {
        RaycastHit hit;
        if (Physics.Raycast(ray, out hit, 200f))
        {
            hitPoint = hit.point;
            hitNormal = hit.normal;
            return true;
        }

        Plane groundPlane = new Plane(Vector3.up, Vector3.zero);
        float enter;
        if (groundPlane.Raycast(ray, out enter))
        {
            hitPoint = ray.GetPoint(enter);
            hitNormal = Vector3.up;
            return true;
        }

        hitPoint = Vector3.zero;
        hitNormal = Vector3.up;
        return false;
    }

    private Vector3 SnapPosition(Vector3 raw)
    {
        if (!snapToGrid || snapStep <= 0.05f)
        {
            return raw;
        }

        return new Vector3(
            Mathf.Round(raw.x / snapStep) * snapStep,
            raw.y,
            Mathf.Round(raw.z / snapStep) * snapStep
        );
    }

    private void DrawPlacementGhost(Vector3 pos, Vector3 normal)
    {
        Quaternion rot = Quaternion.Euler(0f, placementRotationY, 0f);

        switch (currentMode)
        {
            case BuilderToolMode.Room:
                Vector2 roomDimensions = GetCurrentRoomDimensions();
                Handles.color = new Color(0.2f, 0.8f, 1f, 0.8f);
                Vector3 center = pos + new Vector3(0f, wallHeight * 0.5f, 0f);
                Matrix4x4 savedRoomM = Handles.matrix;
                Handles.matrix = Matrix4x4.TRS(center, rot, Vector3.one);
                Handles.DrawWireCube(Vector3.zero, new Vector3(roomDimensions.x, wallHeight, roomDimensions.y));

                // Bright green doorway opening portals on the ghost preview
                Handles.color = new Color(0.2f, 1f, 0.4f, 0.95f);
                if (cutDoorNorth)
                {
                    Handles.DrawWireCube(new Vector3(0f, 0f, roomDimensions.y * 0.5f), new Vector3(doorWidth, wallHeight * 0.9f, 0.4f));
                }
                if (cutDoorSouth)
                {
                    Handles.DrawWireCube(new Vector3(0f, 0f, -roomDimensions.y * 0.5f), new Vector3(doorWidth, wallHeight * 0.9f, 0.4f));
                }
                if (cutDoorEast)
                {
                    Handles.DrawWireCube(new Vector3(roomDimensions.x * 0.5f, 0f, 0f), new Vector3(0.4f, wallHeight * 0.9f, doorWidth));
                }
                if (cutDoorWest)
                {
                    Handles.DrawWireCube(new Vector3(-roomDimensions.x * 0.5f, 0f, 0f), new Vector3(0.4f, wallHeight * 0.9f, doorWidth));
                }
                Handles.matrix = savedRoomM;

                Handles.color = new Color(0.2f, 0.8f, 1f, 0.2f);
                Handles.DrawSolidDisc(pos, Vector3.up, 1.2f);
                break;

            case BuilderToolMode.Door:
                Vector3 doorGhostPos = pos;
                Quaternion doorGhostRot = rot;
                if (TryFindClosestDoorway(pos, 2.5f, out Vector3 snappedDoorPos, out Quaternion snappedDoorRot))
                {
                    doorGhostPos = snappedDoorPos;
                    doorGhostRot = snappedDoorRot;
                    Handles.color = new Color(0.2f, 1f, 0.4f, 0.95f);
                }
                else
                {
                    Handles.color = new Color(0.3f, 1f, 0.5f, 0.85f);
                }

                Matrix4x4 savedDoorM = Handles.matrix;
                Handles.matrix = Matrix4x4.TRS(doorGhostPos + new Vector3(0f, 1.9f, 0f), doorGhostRot, Vector3.one);
                Handles.DrawWireCube(Vector3.zero, new Vector3(3.2f, 3.8f, 0.6f));
                Handles.matrix = savedDoorM;
                break;

            case BuilderToolMode.Prop:
                switch (selectedPropType)
                {
                    case PropPlacementType.SecurityLever:
                        Handles.color = new Color(1f, 0.85f, 0.2f, 0.95f);
                        Handles.DrawWireCube(pos + new Vector3(0f, 0.2f, 0f), new Vector3(0.5f, 0.65f, 0.4f));
                        Handles.DrawLine(pos, pos + rot * Vector3.forward * 0.8f);
                        break;

                    case PropPlacementType.FluorescentCeilingLight:
                        Vector3 fluorPos = new Vector3(pos.x, wallHeight - 0.12f, pos.z);
                        Handles.color = new Color(0.7f, 0.92f, 1f, 0.95f);
                        Matrix4x4 savedM1 = Handles.matrix;
                        Handles.matrix = Matrix4x4.TRS(fluorPos, rot, Vector3.one);
                        Handles.DrawWireCube(Vector3.zero, new Vector3(0.5f, 0.15f, 1.8f));
                        Handles.matrix = savedM1;
                        Handles.color = new Color(0.7f, 0.92f, 1f, 0.35f);
                        Handles.DrawWireDisc(new Vector3(pos.x, 0.1f, pos.z), Vector3.up, 3.5f);
                        break;

                    case PropPlacementType.WarmBunkerLight:
                        Vector3 warmPos = new Vector3(pos.x, wallHeight - 0.12f, pos.z);
                        Handles.color = new Color(1f, 0.85f, 0.5f, 0.95f);
                        Matrix4x4 savedM2 = Handles.matrix;
                        Handles.matrix = Matrix4x4.TRS(warmPos, rot, Vector3.one);
                        Handles.DrawWireCube(Vector3.zero, new Vector3(0.5f, 0.15f, 1.8f));
                        Handles.matrix = savedM2;
                        Handles.color = new Color(1f, 0.85f, 0.5f, 0.35f);
                        Handles.DrawWireDisc(new Vector3(pos.x, 0.1f, pos.z), Vector3.up, 3.0f);
                        break;

                    case PropPlacementType.EmergencyBulkheadLight:
                        Vector3 bulkPos = new Vector3(pos.x, Mathf.Clamp(pos.y > 0.5f ? pos.y : 2.5f, 1.2f, wallHeight - 0.4f), pos.z);
                        Handles.color = new Color(1f, 0.55f, 0.15f, 0.95f);
                        Handles.DrawWireCube(bulkPos, new Vector3(0.35f, 0.35f, 0.35f));
                        Handles.color = new Color(1f, 0.55f, 0.15f, 0.35f);
                        Handles.DrawWireDisc(bulkPos, normal, 1.8f);
                        break;

                    case PropPlacementType.WarningStrobeRed:
                        Vector3 redPos = new Vector3(pos.x, Mathf.Clamp(pos.y > 0.5f ? pos.y : 2.5f, 1.2f, wallHeight - 0.4f), pos.z);
                        Handles.color = new Color(1f, 0.2f, 0.15f, 0.95f);
                        Handles.DrawWireCube(redPos, new Vector3(0.35f, 0.35f, 0.35f));
                        Handles.color = new Color(1f, 0.2f, 0.15f, 0.35f);
                        Handles.DrawWireDisc(redPos, normal, 2.0f);
                        break;

                    case PropPlacementType.SupplyCrate:
                        Handles.color = new Color(0.65f, 0.45f, 0.25f, 0.9f);
                        Handles.DrawWireCube(pos + Vector3.up * 0.6f, new Vector3(1.2f, 1.2f, 1.2f));
                        break;

                    case PropPlacementType.StorageLocker:
                        Handles.color = new Color(0.3f, 0.4f, 0.45f, 0.9f);
                        Matrix4x4 savedM3 = Handles.matrix;
                        Handles.matrix = Matrix4x4.TRS(pos + Vector3.up * 1.5f, rot, Vector3.one);
                        Handles.DrawWireCube(Vector3.zero, new Vector3(0.7f, 3.0f, 1.2f));
                        Handles.matrix = savedM3;
                        break;
                }
                break;

            case BuilderToolMode.Enemy:
                Handles.color = new Color(1f, 0.25f, 0.25f, 0.9f);
                Handles.DrawWireCube(pos + Vector3.up * 1f, new Vector3(0.8f, 2f, 0.8f));
                break;

            case BuilderToolMode.ExtractionPad:
                Handles.color = new Color(0.1f, 1f, 0.4f, 0.5f);
                Handles.DrawSolidDisc(pos + Vector3.up * 0.05f, Vector3.up, 1.5f);
                Handles.color = Color.white;
                Handles.DrawWireDisc(pos + Vector3.up * 0.05f, Vector3.up, 1.5f);
                break;

            case BuilderToolMode.PlayerSpawn:
                Handles.color = new Color(0.3f, 0.7f, 1f, 0.9f);
                Handles.DrawWireCube(pos + Vector3.up * 1f, new Vector3(0.6f, 2f, 0.6f));
                break;

            case BuilderToolMode.FoundItem:
                Handles.color = new Color(1f, 0.6f, 0.2f, 0.95f);
                Matrix4x4 savedItemM = Handles.matrix;
                Handles.matrix = Matrix4x4.TRS(pos + Vector3.up * 0.22f, rot, Vector3.one);
                Handles.DrawWireCube(Vector3.zero, new Vector3(0.22f, 0.22f, 0.54f));
                Handles.matrix = savedItemM;
                Handles.color = new Color(1f, 0.6f, 0.2f, 0.35f);
                Handles.DrawWireDisc(pos + Vector3.up * 0.04f, Vector3.up, 0.45f);
                break;

            case BuilderToolMode.Erase:
                Handles.color = new Color(1f, 0.15f, 0.15f, 0.9f);
                Handles.DrawWireDisc(pos + Vector3.up * 0.1f, Vector3.up, 1.2f);
                break;
        }
    }

    private void DrawChannelConnectionLines()
    {
        DungeonLever[] levers = FindObjectsByType<DungeonLever>(FindObjectsInactive.Exclude);
        DungeonDoor[] doors = FindObjectsByType<DungeonDoor>(FindObjectsInactive.Exclude);

        if (levers == null || doors == null)
        {
            return;
        }

        for (int l = 0; l < levers.Length; l++)
        {
            DungeonLever lever = levers[l];
            if (lever == null || string.IsNullOrEmpty(lever.MechanismChannel))
            {
                continue;
            }

            for (int d = 0; d < doors.Length; d++)
            {
                DungeonDoor door = doors[d];
                if (door == null || string.IsNullOrEmpty(door.MechanismChannel))
                {
                    continue;
                }

                if (DungeonLever.ChannelsOverlap(lever.MechanismChannel, door.MechanismChannel))
                {
                    bool isSelectedLink = Selection.activeGameObject != null &&
                        (Selection.activeGameObject.transform.IsChildOf(lever.transform) ||
                         lever.transform.IsChildOf(Selection.activeGameObject.transform) ||
                         Selection.activeGameObject.transform.IsChildOf(door.transform) ||
                         door.transform.IsChildOf(Selection.activeGameObject.transform));

                    Color lineColor = door.StartsOpen
                        ? new Color(1f, 0.55f, 0.2f, isSelectedLink ? 1f : 0.85f)
                        : new Color(0.3f, 1f, 0.4f, isSelectedLink ? 1f : 0.85f);

                    Handles.color = lineColor;
                    Vector3 start = lever.transform.position;
                    Vector3 end = door.transform.position + Vector3.up * 1.4f;
                    Handles.DrawDottedLine(start, end, 4f);

                    if (isSelectedLink)
                    {
                        Vector3 mid = (start + end) * 0.5f + Vector3.up * 0.2f;
                        string linkTag = door.StartsOpen ? "CLOSES DOOR" : "OPENS DOOR";
                        Handles.Label(mid, linkTag);
                    }
                }
            }
        }
    }

    private Vector2 GetCurrentRoomDimensions()
    {
        return roomPreset switch
        {
            ThematicRoomPreset.StartingHub_16x16 => new Vector2(16f, 16f),
            ThematicRoomPreset.ExtractionChamber_10x12 => new Vector2(10f, 12f),
            ThematicRoomPreset.ContainmentCell_10x10 => new Vector2(10f, 10f),
            ThematicRoomPreset.CoopPuzzleVault_12x10 => new Vector2(12f, 10f),
            ThematicRoomPreset.StorageDepot_12x12 => new Vector2(12f, 12f),
            ThematicRoomPreset.ConnectingCorridor_4x14 => new Vector2(4f, 14f),
            ThematicRoomPreset.CrossroadsJunction_12x12 => new Vector2(12f, 12f),
            ThematicRoomPreset.CustomBlankRoom => customRoomSize,
            _ => new Vector2(10f, 10f)
        };
    }

    // ── Click Execution ──────────────────────────────────────────────────────
    private void ExecutePlacementOrErase(Vector3 pos, Vector3 normal)
    {
        GameObject dungeonRoot = GetOrCreateDungeonRoot();

        if (currentMode == BuilderToolMode.Erase)
        {
            ExecuteEraseAt(pos);
            return;
        }

        Quaternion rot = Quaternion.Euler(0f, placementRotationY, 0f);

        DungeonRoom[] allRooms = FindObjectsByType<DungeonRoom>(FindObjectsInactive.Exclude);
        DungeonRoom targetRoom = FindClosestRoom(pos, allRooms);
        GameObject parentObj = targetRoom != null ? targetRoom.gameObject : dungeonRoot;

        switch (currentMode)
        {
            case BuilderToolMode.Room:
                PlacePresetRoom(dungeonRoot, pos);
                break;

            case BuilderToolMode.Door:
                Vector3 finalDoorPos = pos;
                Quaternion finalDoorRot = rot;
                if (TryFindClosestDoorway(pos, 2.5f, out Vector3 snappedDoorPos, out Quaternion snappedDoorRot))
                {
                    finalDoorPos = snappedDoorPos;
                    finalDoorRot = snappedDoorRot;
                }
                PlaceDoor(parentObj, finalDoorPos, finalDoorRot);
                break;

            case BuilderToolMode.Prop:
                PlaceProp(parentObj, pos, normal, rot);
                break;

            case BuilderToolMode.Enemy:
                PlaceEnemy(parentObj, pos);
                break;

            case BuilderToolMode.ExtractionPad:
                PlaceExtractionPad(parentObj, pos);
                break;

            case BuilderToolMode.PlayerSpawn:
                PlacePlayerSpawn(parentObj, pos);
                break;

            case BuilderToolMode.FoundItem:
                PlaceFoundItem(parentObj, pos, rot);
                break;
        }
    }

    private void ApplyPresetDoorwayDefaults(ThematicRoomPreset preset)
    {
        switch (preset)
        {
            case ThematicRoomPreset.StartingHub_16x16:
                cutDoorNorth = true;
                cutDoorSouth = false;
                cutDoorEast = true;
                cutDoorWest = true;
                break;

            case ThematicRoomPreset.ExtractionChamber_10x12:
                cutDoorNorth = false;
                cutDoorSouth = false;
                cutDoorEast = false;
                cutDoorWest = true;
                break;

            case ThematicRoomPreset.ContainmentCell_10x10:
                cutDoorNorth = false;
                cutDoorSouth = true;
                cutDoorEast = false;
                cutDoorWest = false;
                break;

            case ThematicRoomPreset.CoopPuzzleVault_12x10:
                cutDoorNorth = true;
                cutDoorSouth = false;
                cutDoorEast = false;
                cutDoorWest = false;
                break;

            case ThematicRoomPreset.StorageDepot_12x12:
                cutDoorNorth = false;
                cutDoorSouth = true;
                cutDoorEast = false;
                cutDoorWest = false;
                break;

            case ThematicRoomPreset.ConnectingCorridor_4x14:
                cutDoorNorth = true;
                cutDoorSouth = true;
                cutDoorEast = false;
                cutDoorWest = false;
                break;

            case ThematicRoomPreset.CrossroadsJunction_12x12:
                cutDoorNorth = true;
                cutDoorSouth = true;
                cutDoorEast = true;
                cutDoorWest = true;
                break;

            case ThematicRoomPreset.CustomBlankRoom:
            default:
                cutDoorNorth = true;
                cutDoorSouth = false;
                cutDoorEast = false;
                cutDoorWest = false;
                break;
        }
    }

    private bool TryFindClosestDoorway(Vector3 hitPos, float maxDistance, out Vector3 snappedPos, out Quaternion snappedRot)
    {
        snappedPos = hitPos;
        snappedRot = Quaternion.Euler(0f, placementRotationY, 0f);

        DungeonRoom[] rooms = FindObjectsByType<DungeonRoom>(FindObjectsInactive.Exclude);
        float bestDistSq = maxDistance * maxDistance;
        bool found = false;

        for (int r = 0; r < rooms.Length; r++)
        {
            DungeonRoom rm = rooms[r];
            if (rm.Doorways == null || rm.Doorways.Count == 0)
            {
                continue;
            }

            for (int d = 0; d < rm.Doorways.Count; d++)
            {
                WallSide side = rm.Doorways[d].side;
                Vector3 doorwayWorldCenter = rm.GetWallCenterWorld(side);
                float distSq = (doorwayWorldCenter - hitPos).sqrMagnitude;

                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    snappedPos = doorwayWorldCenter;
                    snappedRot = side switch
                    {
                        WallSide.North => rm.transform.rotation * Quaternion.identity,
                        WallSide.South => rm.transform.rotation * Quaternion.Euler(0f, 180f, 0f),
                        WallSide.East => rm.transform.rotation * Quaternion.Euler(0f, 90f, 0f),
                        _ => rm.transform.rotation * Quaternion.Euler(0f, -90f, 0f)
                    };
                    found = true;
                }
            }
        }

        return found;
    }

    private void PlacePresetRoom(GameObject dungeonRoot, Vector3 center)
    {
        Vector2 dims = GetCurrentRoomDimensions();
        string presetName = roomPreset.ToString().Split('_')[0];
        string roomLabel = $"{presetName}_{Random.Range(100, 999)}";

        GameObject roomObj = new GameObject(roomLabel);
        roomObj.transform.parent = dungeonRoot.transform;
        roomObj.transform.position = center;
        roomObj.transform.rotation = Quaternion.Euler(0f, placementRotationY, 0f);

        DungeonRoom room = roomObj.AddComponent<DungeonRoom>();
        room.Configure(roomLabel, roomLabel, new Vector3(dims.x, wallHeight, dims.y));

        Color floorCol = new Color(0.25f, 0.25f, 0.28f);
        Color wallCol = new Color(0.35f, 0.32f, 0.30f);
        Color ceilingCol = new Color(0.20f, 0.20f, 0.22f);

        // Floor & Ceiling
        CreatePrimitiveCube(roomObj.transform, "Floor", Vector3.zero, new Vector3(dims.x, 0.2f, dims.y), floorCol);
        CreatePrimitiveCube(roomObj.transform, "Ceiling", new Vector3(0f, wallHeight, 0f), new Vector3(dims.x, 0.2f, dims.y), ceilingCol);

        List<DoorwayDefinition> defs = new List<DoorwayDefinition>();

        if (cutDoorNorth)
        {
            defs.Add(new DoorwayDefinition(WallSide.North, doorWidth, 0f, false, ""));
        }
        if (cutDoorSouth)
        {
            defs.Add(new DoorwayDefinition(WallSide.South, doorWidth, 0f, false, ""));
        }
        if (cutDoorEast)
        {
            defs.Add(new DoorwayDefinition(WallSide.East, doorWidth, 0f, false, ""));
        }
        if (cutDoorWest)
        {
            defs.Add(new DoorwayDefinition(WallSide.West, doorWidth, 0f, false, ""));
        }

        Quaternion roomRot = Quaternion.Euler(0f, placementRotationY, 0f);

        switch (roomPreset)
        {
            case ThematicRoomPreset.StartingHub_16x16:
                PlacePlayerSpawn(roomObj, center + roomRot * new Vector3(-3f, 0f, -3f));
                PlacePlayerSpawn(roomObj, center + roomRot * new Vector3(3f, 0f, -3f));
                PlacePlayerSpawn(roomObj, center + roomRot * new Vector3(0f, 0f, 3f));

                PlaceLever(roomObj, center + roomRot * new Vector3(3.0f, 0f, 7.85f), roomRot * Vector3.back, roomRot * Quaternion.Euler(0f, 180f, 0f));

                if (cutDoorNorth)
                {
                    PlaceDoor(roomObj, center + roomRot * new Vector3(0f, 0f, 8f), roomRot * Quaternion.identity);
                }

                break;

            case ThematicRoomPreset.ExtractionChamber_10x12:
                PlaceExtractionPad(roomObj, center);
                break;

            case ThematicRoomPreset.ContainmentCell_10x10:
                string cellChannel = $"Cell_{Random.Range(10, 99)}";
                activeChannel = cellChannel;

                if (cutDoorSouth)
                {
                    PlaceDoor(roomObj, center + roomRot * new Vector3(0f, 0f, -5f), roomRot * Quaternion.Euler(0f, 180f, 0f));
                    PlaceLever(roomObj, center + roomRot * new Vector3(2.5f, 0f, -5.15f), roomRot * Vector3.forward, roomRot * Quaternion.identity);
                }

                PlaceEnemy(roomObj, center);
                break;

            case ThematicRoomPreset.CoopPuzzleVault_12x10:
                string vaultChannel = $"Vault_{Random.Range(10, 99)}";
                activeChannel = vaultChannel;

                if (cutDoorNorth)
                {
                    PlaceDoor(roomObj, center + roomRot * new Vector3(0f, 0f, 5f), roomRot * Quaternion.identity);
                }

                leverResetDelay = 4.0f;
                PlaceLever(roomObj, center + roomRot * new Vector3(-5.85f, 0f, 0f), roomRot * Vector3.right, roomRot * Quaternion.Euler(0f, 90f, 0f));
                PlaceLever(roomObj, center + roomRot * new Vector3(5.85f, 0f, 0f), roomRot * Vector3.left, roomRot * Quaternion.Euler(0f, -90f, 0f));
                leverResetDelay = 0f;
                break;

            case ThematicRoomPreset.StorageDepot_12x12:
                CreatePrimitiveCube(roomObj.transform, "Pillar_1", new Vector3(-3.5f, 2f, 3.5f), new Vector3(0.8f, 4f, 0.8f), wallCol);
                CreatePrimitiveCube(roomObj.transform, "Pillar_2", new Vector3(3.5f, 2f, 3.5f), new Vector3(0.8f, 4f, 0.8f), wallCol);
                CreatePrimitiveCube(roomObj.transform, "Pillar_3", new Vector3(-3.5f, 2f, -3.5f), new Vector3(0.8f, 4f, 0.8f), wallCol);
                CreatePrimitiveCube(roomObj.transform, "Pillar_4", new Vector3(3.5f, 2f, -3.5f), new Vector3(0.8f, 4f, 0.8f), wallCol);

                PlaceEnemy(roomObj, center + roomRot * new Vector3(0f, 0f, 2f));
                break;

            case ThematicRoomPreset.ConnectingCorridor_4x14:
                break;
        }

        room.SetDoorways(defs);
        room.RebuildWalls(wallHeight, doorWidth, wallCol);

        // Spawn facility ceiling light fixture in placed room
        Vector3 lightLocalPos = new Vector3(0f, wallHeight - 0.12f, 0f);
        FacilityLightFixture.CreateFixture(
            roomObj.transform,
            "CeilingLight",
            lightLocalPos,
            Quaternion.identity,
            FacilityLightType.FluorescentCeiling,
            LightFlickerMode.Steady
        );

        DungeonBuilder builder = FindAnyObjectByType<DungeonBuilder>();
        if (builder != null)
        {
            builder.ApplyMaterialsToAllSceneSurfaces();
        }

        Undo.RegisterCreatedObjectUndo(roomObj, "Place Room");
        Selection.activeGameObject = roomObj;
    }

    private void PlaceDoor(GameObject parent, Vector3 pos, Quaternion rot)
    {
        if (doorPrefab == null)
        {
            LoadPrefabs();
        }

        GameObject doorObj = (GameObject)PrefabUtility.InstantiatePrefab(doorPrefab, parent.transform);
        doorObj.transform.position = pos;
        doorObj.transform.rotation = rot;
        doorObj.name = $"BlastDoor_{activeChannel}";

        DungeonDoor door = doorObj.GetComponent<DungeonDoor>();
        if (door != null)
        {
            door.Configure($"Blast Door [{activeChannel}]", activeChannel, doorStartsOpen, 0, doorLatchOnceTriggered);
        }

        Undo.RegisterCreatedObjectUndo(doorObj, "Place Blast Door");
        Selection.activeGameObject = doorObj;
    }

    private void PlaceProp(GameObject parent, Vector3 pos, Vector3 normal, Quaternion rot)
    {
        switch (selectedPropType)
        {
            case PropPlacementType.SecurityLever:
                PlaceLever(parent, pos, normal, rot);
                break;

            case PropPlacementType.FluorescentCeilingLight:
                Vector3 fluorPos = new Vector3(pos.x, wallHeight - 0.12f, pos.z);
                GameObject fLight = FacilityLightFixture.CreateFixture(
                    parent.transform,
                    "CeilingLight_Fluorescent",
                    parent.transform.InverseTransformPoint(fluorPos),
                    Quaternion.Inverse(parent.transform.rotation) * rot,
                    FacilityLightType.FluorescentCeiling,
                    selectedLightFlicker
                );
                Undo.RegisterCreatedObjectUndo(fLight, "Place Fluorescent Light");
                Selection.activeGameObject = fLight;
                break;

            case PropPlacementType.WarmBunkerLight:
                Vector3 warmPos = new Vector3(pos.x, wallHeight - 0.12f, pos.z);
                GameObject wLight = FacilityLightFixture.CreateFixture(
                    parent.transform,
                    "CeilingLight_Warm",
                    parent.transform.InverseTransformPoint(warmPos),
                    Quaternion.Inverse(parent.transform.rotation) * rot,
                    FacilityLightType.WarmIncandescent,
                    selectedLightFlicker
                );
                Undo.RegisterCreatedObjectUndo(wLight, "Place Warm Bunker Light");
                Selection.activeGameObject = wLight;
                break;

            case PropPlacementType.EmergencyBulkheadLight:
                Quaternion bRot = Mathf.Abs(normal.y) < 0.3f ? Quaternion.LookRotation(normal, Vector3.up) : rot;
                Vector3 bPos = new Vector3(pos.x, Mathf.Clamp(pos.y > 0.5f ? pos.y : 2.5f, 1.2f, wallHeight - 0.4f), pos.z);
                GameObject bLight = FacilityLightFixture.CreateFixture(
                    parent.transform,
                    "EmergencyBulkhead_Amber",
                    parent.transform.InverseTransformPoint(bPos),
                    Quaternion.Inverse(parent.transform.rotation) * bRot,
                    FacilityLightType.EmergencyWallBulkhead,
                    selectedLightFlicker
                );
                Undo.RegisterCreatedObjectUndo(bLight, "Place Bulkhead Light");
                Selection.activeGameObject = bLight;
                break;

            case PropPlacementType.WarningStrobeRed:
                Quaternion sRot = Mathf.Abs(normal.y) < 0.3f ? Quaternion.LookRotation(normal, Vector3.up) : rot;
                Vector3 sPos = new Vector3(pos.x, Mathf.Clamp(pos.y > 0.5f ? pos.y : 2.5f, 1.2f, wallHeight - 0.4f), pos.z);
                GameObject sLight = FacilityLightFixture.CreateFixture(
                    parent.transform,
                    "WarningStrobe_Red",
                    parent.transform.InverseTransformPoint(sPos),
                    Quaternion.Inverse(parent.transform.rotation) * sRot,
                    FacilityLightType.WarningStrobeRed,
                    selectedLightFlicker
                );
                Undo.RegisterCreatedObjectUndo(sLight, "Place Red Strobe");
                Selection.activeGameObject = sLight;
                break;

            case PropPlacementType.SupplyCrate:
                GameObject crate = CreatePrimitiveCube(
                    parent.transform,
                    $"Crate_{Random.Range(100, 999)}",
                    parent.transform.InverseTransformPoint(pos + Vector3.up * 0.6f),
                    new Vector3(1.2f, 1.2f, 1.2f),
                    new Color(0.5f, 0.35f, 0.2f)
                );
                crate.transform.localRotation = Quaternion.Inverse(parent.transform.rotation) * rot;
                Undo.RegisterCreatedObjectUndo(crate, "Place Crate Prop");
                Selection.activeGameObject = crate;
                break;

            case PropPlacementType.StorageLocker:
                Quaternion lRot = Mathf.Abs(normal.y) < 0.3f ? Quaternion.LookRotation(normal, Vector3.up) : rot;
                GameObject locker = CreatePrimitiveCube(
                    parent.transform,
                    $"Locker_{Random.Range(100, 999)}",
                    parent.transform.InverseTransformPoint(pos + Vector3.up * 1.5f),
                    new Vector3(0.7f, 3.0f, 1.2f),
                    new Color(0.2f, 0.25f, 0.28f)
                );
                locker.transform.localRotation = Quaternion.Inverse(parent.transform.rotation) * lRot;
                Undo.RegisterCreatedObjectUndo(locker, "Place Locker Prop");
                Selection.activeGameObject = locker;
                break;
        }
    }

    private void PlaceLever(GameObject parent, Vector3 pos, Vector3 normal, Quaternion defaultRot)
    {
        if (leverPrefab == null)
        {
            LoadPrefabs();
        }

        Quaternion leverRot = defaultRot;
        Vector3 leverPos = pos;

        // Wall snapping
        if (Mathf.Abs(normal.y) < 0.3f)
        {
            leverRot = Quaternion.LookRotation(normal, Vector3.up);
            leverPos = new Vector3(pos.x, 1.4f, pos.z);
        }
        else
        {
            leverPos.y = 1.4f;
        }

        GameObject leverObj = (GameObject)PrefabUtility.InstantiatePrefab(leverPrefab, parent.transform);
        leverObj.transform.position = leverPos;
        leverObj.transform.rotation = leverRot;
        leverObj.name = $"Lever_{activeChannel}";

        DungeonLever lever = leverObj.GetComponent<DungeonLever>();
        if (lever != null)
        {
            lever.SetMechanismChannel(activeChannel);
            lever.SetResetDelay(leverResetDelay);
        }

        Undo.RegisterCreatedObjectUndo(leverObj, "Place Lever");
        Selection.activeGameObject = leverObj;
    }

    private GameObject GetEnemyPrefab(string enemyId)
    {
        DungeonBuilder builder = FindAnyObjectByType<DungeonBuilder>();
        if (builder != null)
        {
            GameObject p = builder.GetEnemyPrefabForArchetype(enemyId);
            if (p != null)
            {
                return p;
            }
        }

        if (!string.IsNullOrEmpty(enemyId))
        {
            EnemyData ed = EnemyRegistry.GetEnemy(enemyId);
            string[] candidates = new string[]
            {
                $"Assets/_Project/Prefabs/Entities/Enemy_{enemyId}.prefab",
                $"Assets/_Project/Prefabs/Entities/Enemy_{ed?.displayName.Replace(" ", "")}.prefab"
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                GameObject found = AssetDatabase.LoadAssetAtPath<GameObject>(candidates[i]);
                if (found != null)
                {
                    return found;
                }
            }
        }

        if (enemyPrefab == null)
        {
            LoadPrefabs();
        }
        return enemyPrefab;
    }

    private void PlaceEnemy(GameObject parent, Vector3 pos)
    {
        GameObject prefabToUse = GetEnemyPrefab(selectedEnemyId);
        if (prefabToUse == null)
        {
            prefabToUse = enemyPrefab;
        }

        EnemyData data = !string.IsNullOrEmpty(selectedEnemyId) ? EnemyRegistry.GetEnemy(selectedEnemyId) : null;
        int packCount = (data != null && data.packSpawnCount > 1) ? data.packSpawnCount : 1;

        for (int p = 0; p < packCount; p++)
        {
            Vector3 spawnPos = new Vector3(pos.x, pos.y + 0.5f, pos.z);
            if (p > 0)
            {
                Vector2 offset = Random.insideUnitCircle * (1.1f + p * 0.4f);
                spawnPos += new Vector3(offset.x, 0f, offset.y);
            }

            GameObject enemyObj = (GameObject)PrefabUtility.InstantiatePrefab(prefabToUse, parent.transform);
            enemyObj.transform.position = spawnPos;
            enemyObj.name = $"Enemy_{selectedEnemyId}";

            BasicEnemyAI ai = enemyObj.GetComponent<BasicEnemyAI>();
            if (ai != null)
            {
                ai.SnapToGround();
            }

            Undo.RegisterCreatedObjectUndo(enemyObj, "Place Enemy");
            if (p == 0)
            {
                Selection.activeGameObject = enemyObj;
            }
        }
    }

    private void PlaceExtractionPad(GameObject parent, Vector3 pos)
    {
        GameObject pad = new GameObject("ExtractionPoint");
        if (parent != null)
        {
            pad.transform.SetParent(parent.transform, false);
        }
        pad.transform.position = new Vector3(pos.x, pos.y + 0.05f, pos.z);
        pad.transform.localRotation = Quaternion.identity;
        pad.transform.localScale = Vector3.one;

        ExtractionPoint ep = pad.AddComponent<ExtractionPoint>();
        ep.EnsureContainmentEnclosure(false);

        Undo.RegisterCreatedObjectUndo(pad, "Place Extraction Pad");
        Selection.activeGameObject = pad;
    }

    private void PlacePlayerSpawn(GameObject parent, Vector3 pos)
    {
        GameObject marker = new GameObject($"PlayerSpawn_{Random.Range(10, 99)}");
        marker.transform.SetParent(parent.transform, false);
        marker.transform.position = new Vector3(pos.x, pos.y + 1f, pos.z);
        marker.transform.localRotation = Quaternion.identity;

        Undo.RegisterCreatedObjectUndo(marker, "Place Player Spawn");
        Selection.activeGameObject = marker;
    }

    private void PlaceFoundItem(GameObject parent, Vector3 pos, Quaternion rot)
    {
        string targetId = string.IsNullOrEmpty(selectedFoundItemId) ? "rpg_rocket" : selectedFoundItemId;
        GameObject marker = SpawnFoundItemMarkerInScene(parent, pos, rot, targetId);
        Undo.RegisterCreatedObjectUndo(marker, "Place Found Item");
        Selection.activeGameObject = marker;
    }

    private static GameObject SpawnFoundItemMarkerInScene(GameObject parent, Vector3 pos, Quaternion rot, string itemId)
    {
        GameObject marker = new GameObject($"ItemSpawn_{itemId}");
        if (parent != null)
        {
            marker.transform.SetParent(parent.transform, false);
        }
        marker.transform.position = new Vector3(pos.x, pos.y + 0.22f, pos.z);
        marker.transform.rotation = rot;

        WorldItemSpawner spawner = marker.AddComponent<WorldItemSpawner>();
        spawner.Configure(itemId, 1);
        return marker;
    }

    private void ExecuteEraseAt(Vector3 clickPos)
    {
        Collider[] hits = Physics.OverlapSphere(clickPos, 1.5f);
        if (hits == null || hits.Length == 0)
        {
            return;
        }

        // First prioritize specific placed items, doors, levers, enemies, and extraction pads before whole rooms
        GameObject targetToDelete = null;
        for (int i = 0; i < hits.Length; i++)
        {
            Transform tr = hits[i].transform;
            if (tr.GetComponentInParent<WorldItemSpawner>() != null)
            {
                targetToDelete = tr.GetComponentInParent<WorldItemSpawner>().gameObject;
                break;
            }
            if (tr.GetComponentInParent<DungeonDoor>() != null)
            {
                targetToDelete = tr.GetComponentInParent<DungeonDoor>().gameObject;
                break;
            }
            if (tr.GetComponentInParent<DungeonLever>() != null)
            {
                targetToDelete = tr.GetComponentInParent<DungeonLever>().gameObject;
                break;
            }
            if (tr.GetComponentInParent<EnemyHealth>() != null)
            {
                targetToDelete = tr.GetComponentInParent<EnemyHealth>().gameObject;
                break;
            }
            if (tr.GetComponentInParent<ExtractionPoint>() != null)
            {
                targetToDelete = tr.GetComponentInParent<ExtractionPoint>().gameObject;
                break;
            }
        }

        if (targetToDelete == null)
        {
            for (int i = 0; i < hits.Length; i++)
            {
                Transform tr = hits[i].transform;
                if (tr.GetComponentInParent<DungeonRoom>() != null)
                {
                    targetToDelete = tr.GetComponentInParent<DungeonRoom>().gameObject;
                    break;
                }
            }
        }

        if (targetToDelete != null)
        {
            Undo.DestroyObjectImmediate(targetToDelete);
        }
    }

    private static GameObject CreatePrimitiveCube(Transform parent, string name, Vector3 pos, Vector3 scale, Color color)
    {
        GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cube.name = name;
        cube.transform.SetParent(parent, false);
        cube.transform.localPosition = pos;
        cube.transform.localRotation = Quaternion.identity;
        cube.transform.localScale = scale;
        cube.isStatic = true;

        // Prevent ceilings from baking walkable NavMesh surfaces on top of rooms
        if (name.IndexOf("Ceiling", System.StringComparison.OrdinalIgnoreCase) >= 0)
        {
            Unity.AI.Navigation.NavMeshModifier ceilingMod = cube.AddComponent<Unity.AI.Navigation.NavMeshModifier>();
            ceilingMod.ignoreFromBuild = true;
        }

        Renderer rend = cube.GetComponent<Renderer>();
        if (rend != null)
        {
            MaterialHelper.ApplyMaterial(rend, color);
        }

        return cube;
    }

    private static GameObject GetOrCreateDungeonRoot()
    {
        GameObject root = GameObject.Find("Dungeon");
        if (root == null)
        {
            root = new GameObject("Dungeon");
            Undo.RegisterCreatedObjectUndo(root, "Create Dungeon Root");
        }
        return root;
    }

    // ── Saving, Loading & Export ─────────────────────────────────────────────

    /// <summary>
    /// Scans the entire scene for placed rooms, custom/edited walls, surfaces, blast doors,
    /// wall levers, monsters, player spawns, props, and extraction points.
    /// Serializes everything into the active DungeonLayoutData asset and binds it
    /// to the scene's DungeonBuilder so it loads immediately when clicking Play.
    /// </summary>
    public void SaveSceneToLayoutAsset()
    {
        EnsureLayoutAssetTarget();

        if (targetLayoutAsset == null)
        {
            Debug.LogError("[MapBuilder] No valid target layout asset selected to save into.");
            return;
        }

        SaveSceneToLayoutAsset(targetLayoutAsset, wallHeight, silent: false);
    }

    public static void SaveSceneToLayoutAsset(DungeonLayoutData targetAsset, float fallbackWallHeight, bool silent)
    {
        if (targetAsset == null)
        {
            return;
        }

        targetAsset.rooms.Clear();

        DungeonRoom[] sceneRooms = FindObjectsByType<DungeonRoom>(FindObjectsInactive.Exclude);
        Dictionary<DungeonRoom, RoomLayoutData> roomDataMap = new Dictionary<DungeonRoom, RoomLayoutData>();

        for (int r = 0; r < sceneRooms.Length; r++)
        {
            DungeonRoom sr = sceneRooms[r];
            Vector3 dims = sr.Dimensions;
            if (dims.y <= 0f)
            {
                dims.y = fallbackWallHeight;
            }

            RoomLayoutData data = targetAsset.AddRoom(
                sr.RoomId,
                sr.RoomLabel,
                sr.transform.position,
                sr.transform.eulerAngles,
                dims
            );
            data.localScale = sr.transform.localScale;
            data.roomWallMaterial = sr.RoomWallMaterial;
            data.hasCustomLights = true;
            data.useCustomWalls = true;
            data.useCustomFloorCeiling = true;

            if (sr.Doorways != null)
            {
                for (int i = 0; i < sr.Doorways.Count; i++)
                {
                    data.doorways.Add(sr.Doorways[i]);
                }
            }

            roomDataMap[sr] = data;
        }

        // Fallback root room if user placed objects without creating a DungeonRoom
        RoomLayoutData fallbackRoom = null;
        if (sceneRooms.Length == 0)
        {
            fallbackRoom = targetAsset.AddRoom("MainArea", "Main Facility Area", Vector3.zero, Vector3.zero, new Vector3(40f, fallbackWallHeight, 40f));
            fallbackRoom.hasCustomLights = true;
            fallbackRoom.useCustomWalls = true;
            fallbackRoom.useCustomFloorCeiling = true;
        }

        // 1. Scan and save all Blast Doors in the scene
        DungeonDoor[] doors = FindObjectsByType<DungeonDoor>(FindObjectsInactive.Exclude);
        for (int d = 0; d < doors.Length; d++)
        {
            DungeonDoor door = doors[d];
            DungeonRoom hostRoom = door.GetComponentInParent<DungeonRoom>() ?? FindClosestRoom(door.transform.position, sceneRooms);
            RoomLayoutData rData = hostRoom != null ? roomDataMap[hostRoom] : fallbackRoom;

            Vector3 localPos = hostRoom != null ? hostRoom.transform.InverseTransformPoint(door.transform.position) : door.transform.position;
            Vector3 localEuler = hostRoom != null ? (Quaternion.Inverse(hostRoom.transform.rotation) * door.transform.rotation).eulerAngles : door.transform.eulerAngles;
            Vector3 relScale = ComputeRelativeScale(door.transform, hostRoom);

            rData.doors.Add(new DoorPlacementData(
                door.DoorName,
                localPos,
                localEuler,
                door.MechanismChannel,
                door.StartsOpen,
                door.LatchOnceTriggered,
                relScale,
                door.RequiredLevers
            ));
        }

        // 2. Scan and save all Levers in the scene
        DungeonLever[] levers = FindObjectsByType<DungeonLever>(FindObjectsInactive.Exclude);
        for (int l = 0; l < levers.Length; l++)
        {
            DungeonLever lever = levers[l];
            DungeonRoom hostRoom = lever.GetComponentInParent<DungeonRoom>() ?? FindClosestRoom(lever.transform.position, sceneRooms);
            RoomLayoutData rData = hostRoom != null ? roomDataMap[hostRoom] : fallbackRoom;

            Vector3 localPos = hostRoom != null ? hostRoom.transform.InverseTransformPoint(lever.transform.position) : lever.transform.position;
            Vector3 localEuler = hostRoom != null ? (Quaternion.Inverse(hostRoom.transform.rotation) * lever.transform.rotation).eulerAngles : lever.transform.eulerAngles;
            Vector3 relScale = ComputeRelativeScale(lever.transform, hostRoom);

            rData.levers.Add(new LeverPlacementData(
                lever.LeverName,
                localPos,
                localEuler,
                lever.MechanismChannel,
                lever.ResetDelay,
                relScale,
                lever.Toggleable
            ));
        }

        // 3. Scan and save all Monsters in the scene
        EnemyHealth[] enemies = FindObjectsByType<EnemyHealth>(FindObjectsInactive.Exclude);
        for (int e = 0; e < enemies.Length; e++)
        {
            EnemyHealth enemy = enemies[e];
            DungeonRoom hostRoom = enemy.GetComponentInParent<DungeonRoom>() ?? FindClosestRoom(enemy.transform.position, sceneRooms);
            RoomLayoutData rData = hostRoom != null ? roomDataMap[hostRoom] : fallbackRoom;

            Vector3 localPos = hostRoom != null ? hostRoom.transform.InverseTransformPoint(enemy.transform.position) : enemy.transform.position;
            string id = DungeonBuilder.ResolveEnemyArchetypeId(enemy.gameObject.name);

            rData.enemySpawns.Add(new EnemyPlacementData(localPos, id));
        }

        // 4. Scan and save all Found Item Spawners (e.g. RPG Rockets)
        WorldItemSpawner[] itemSpawners = FindObjectsByType<WorldItemSpawner>(FindObjectsInactive.Exclude);
        for (int it = 0; it < itemSpawners.Length; it++)
        {
            WorldItemSpawner spawner = itemSpawners[it];
            if (spawner == null || string.IsNullOrEmpty(spawner.ItemId))
            {
                continue;
            }

            DungeonRoom hostRoom = spawner.GetComponentInParent<DungeonRoom>() ?? FindClosestRoom(spawner.transform.position, sceneRooms);
            RoomLayoutData rData = hostRoom != null ? roomDataMap[hostRoom] : fallbackRoom;

            Vector3 localPos = hostRoom != null ? hostRoom.transform.InverseTransformPoint(spawner.transform.position) : spawner.transform.position;
            Vector3 localEuler = hostRoom != null ? (Quaternion.Inverse(hostRoom.transform.rotation) * spawner.transform.rotation).eulerAngles : spawner.transform.eulerAngles;

            rData.itemSpawns.Add(new ItemSpawnPlacementData(spawner.ItemId, localPos, localEuler, spawner.Count));
        }

        // 5. Scan and save Extraction Point
        ExtractionPoint[] pads = FindObjectsByType<ExtractionPoint>(FindObjectsInactive.Exclude);
        if (pads.Length > 0)
        {
            ExtractionPoint ep = pads[0];
            DungeonRoom hostRoom = ep.GetComponentInParent<DungeonRoom>() ?? FindClosestRoom(ep.transform.position, sceneRooms);
            RoomLayoutData rData = hostRoom != null ? roomDataMap[hostRoom] : fallbackRoom;

            rData.hasExtractionPoint = true;
            rData.extractionLocalPosition = hostRoom != null ? hostRoom.transform.InverseTransformPoint(ep.transform.position) : ep.transform.position;
        }

        // 6. Scan and save Player Spawns
        GameObject[] sceneObjects = FindObjectsByType<GameObject>(FindObjectsInactive.Exclude);
        for (int i = 0; i < sceneObjects.Length; i++)
        {
            if (sceneObjects[i].name.StartsWith("PlayerSpawn"))
            {
                DungeonRoom hostRoom = sceneObjects[i].GetComponentInParent<DungeonRoom>() ?? FindClosestRoom(sceneObjects[i].transform.position, sceneRooms);
                RoomLayoutData rData = hostRoom != null ? roomDataMap[hostRoom] : fallbackRoom;
                Vector3 localPos = hostRoom != null ? hostRoom.transform.InverseTransformPoint(sceneObjects[i].transform.position) : sceneObjects[i].transform.position;
                rData.playerSpawns.Add(localPos);
            }
        }

        // 7. Scan and save room walls, floor/ceiling surfaces, pillars, and custom props
        for (int r = 0; r < sceneRooms.Length; r++)
        {
            DungeonRoom sr = sceneRooms[r];
            RoomLayoutData rData = roomDataMap[sr];
            bool capturedWallColor = false;

            for (int i = 0; i < sr.transform.childCount; i++)
            {
                Transform child = sr.transform.GetChild(i);
                if (!child.gameObject.activeInHierarchy)
                {
                    continue;
                }

                ClassifyAndSaveGeometryChild(child, sr, rData, ref capturedWallColor);
            }
        }

        // Also capture any loose walls/props placed directly under Dungeon root outside a DungeonRoom
        GameObject dungeonRoot = GameObject.Find("Dungeon");
        if (dungeonRoot != null)
        {
            for (int i = 0; i < dungeonRoot.transform.childCount; i++)
            {
                Transform child = dungeonRoot.transform.GetChild(i);
                if (!child.gameObject.activeInHierarchy || child.GetComponent<DungeonRoom>() != null)
                {
                    continue;
                }

                DungeonRoom hostRoom = FindClosestRoom(child.position, sceneRooms);
                RoomLayoutData rData = hostRoom != null ? roomDataMap[hostRoom] : fallbackRoom;
                bool ignored = false;
                ClassifyAndSaveGeometryChild(child, hostRoom, rData, ref ignored);
            }
        }

        // 8. Scan and save all Facility Light Fixtures in the scene
        FacilityLightFixture[] lightFixtures = FindObjectsByType<FacilityLightFixture>(FindObjectsInactive.Exclude);
        for (int lf = 0; lf < lightFixtures.Length; lf++)
        {
            FacilityLightFixture fixture = lightFixtures[lf];
            DungeonRoom hostRoom = fixture.GetComponentInParent<DungeonRoom>() ?? FindClosestRoom(fixture.transform.position, sceneRooms);
            RoomLayoutData rData = hostRoom != null ? roomDataMap[hostRoom] : fallbackRoom;

            Vector3 localPos = hostRoom != null ? hostRoom.transform.InverseTransformPoint(fixture.transform.position) : fixture.transform.position;
            Vector3 localEuler = hostRoom != null ? (Quaternion.Inverse(hostRoom.transform.rotation) * fixture.transform.rotation).eulerAngles : fixture.transform.eulerAngles;

            rData.lights.Add(new LightFixturePlacementData(
                fixture.name,
                localPos,
                localEuler,
                fixture.FixtureType,
                fixture.FlickerMode
            ));
        }

        // Bind asset directly into scene's DungeonBuilder so it plays immediately!
        DungeonBuilder builder = FindAnyObjectByType<DungeonBuilder>();
        if (builder != null)
        {
            builder.ActiveLayout = targetAsset;
            builder.MapSource = DungeonMapSource.DesignedAsset;
            EditorUtility.SetDirty(builder);
        }

        EditorUtility.SetDirty(targetAsset);
        AssetDatabase.SaveAssets();

        // Sync both ScriptableObjects and Resources copies of DefaultDungeonLayout cleanly
        SyncDefaultLayoutCopies(targetAsset);

        if (!silent)
        {
            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            EditorSceneManager.SaveOpenScenes();

            if (SceneView.lastActiveSceneView != null)
            {
                SceneView.lastActiveSceneView.ShowNotification(new GUIContent($"💾 Saved Map: '{targetAsset.layoutName}'"));
            }
            EditorApplication.Beep();
        }

        Debug.Log($"[MapBuilder] {(silent ? "Auto-synced" : "Saved")} map '{targetAsset.layoutName}' ({targetAsset.rooms.Count} rooms, {doors.Length} doors, {levers.Length} levers, {enemies.Length} monsters)!");
    }

    private static void ClassifyAndSaveGeometryChild(Transform child, DungeonRoom hostRoom, RoomLayoutData rData, ref bool capturedWallColor)
    {
        if (child == null || rData == null)
        {
            return;
        }

        string cName = child.name;

        if (cName.StartsWith("Socket_") || cName.StartsWith("BlastDoor") ||
            cName.StartsWith("Lever") ||
            cName.StartsWith("Enemy") || cName.StartsWith("PlayerSpawn") ||
            cName.StartsWith("ItemSpawn_") ||
            cName == "ExtractionPoint" ||
            cName.StartsWith("CeilingLight") || cName.StartsWith("EmergencyBulkhead") ||
            cName.StartsWith("WarningStrobe") || cName == "Housing" || cName == "Bulb" || cName == "LightSource")
        {
            return;
        }

        if (child.GetComponent<DungeonDoor>() != null || child.GetComponent<DungeonLever>() != null ||
            child.GetComponent<EnemyHealth>() != null ||
            child.GetComponent<WorldItemSpawner>() != null ||
            child.GetComponentInParent<WorldItemSpawner>() != null ||
            child.GetComponent<ExtractionPoint>() != null ||
            child.GetComponentInParent<ExtractionPoint>() != null ||
            child.GetComponent<FacilityLightFixture>() != null ||
            child.GetComponentInParent<FacilityLightFixture>() != null)
        {
            return;
        }

        bool isChildOfHost = hostRoom != null && child.parent == hostRoom.transform;
        Vector3 localPos = isChildOfHost
            ? child.localPosition
            : (hostRoom != null ? hostRoom.transform.InverseTransformPoint(child.position) : child.position);
        Vector3 localEuler = isChildOfHost
            ? child.localEulerAngles
            : (hostRoom != null ? (Quaternion.Inverse(hostRoom.transform.rotation) * child.rotation).eulerAngles : child.eulerAngles);
        Vector3 localScale = isChildOfHost ? child.localScale : ComputeRelativeScale(child, hostRoom);

        Color fallbackCol = rData.wallColor;
        Color col = ReadRendererColor(child, fallbackCol);

        if (cName.StartsWith("Floor", System.StringComparison.OrdinalIgnoreCase))
        {
            rData.floorColor = ReadRendererColor(child, rData.floorColor);
            rData.structuralSurfaces.Add(new PropPlacementData(cName, localPos, localEuler, localScale, rData.floorColor));
            return;
        }

        if (cName.StartsWith("Ceiling", System.StringComparison.OrdinalIgnoreCase))
        {
            rData.ceilingColor = ReadRendererColor(child, rData.ceilingColor);
            rData.structuralSurfaces.Add(new PropPlacementData(cName, localPos, localEuler, localScale, rData.ceilingColor));
            return;
        }

        if (cName.StartsWith("Wall", System.StringComparison.OrdinalIgnoreCase))
        {
            if (!capturedWallColor)
            {
                rData.wallColor = col;
                capturedWallColor = true;
            }
            rData.walls.Add(new PropPlacementData(cName, localPos, localEuler, localScale, col));
            return;
        }

        rData.props.Add(new PropPlacementData(cName, localPos, localEuler, localScale, col));
    }

    private static Color ReadRendererColor(Transform tr, Color fallback)
    {
        Renderer rend = tr.GetComponent<Renderer>();
        if (rend != null && rend.sharedMaterial != null)
        {
            return rend.sharedMaterial.color;
        }
        return fallback;
    }

    private static Vector3 ComputeRelativeScale(Transform child, DungeonRoom hostRoom)
    {
        if (hostRoom == null)
        {
            return child.localScale;
        }

        if (child.parent == hostRoom.transform)
        {
            return child.localScale;
        }

        Vector3 parentLossy = hostRoom.transform.lossyScale;
        Vector3 childLossy = child.lossyScale;
        return new Vector3(
            Mathf.Abs(parentLossy.x) > 0.0001f ? childLossy.x / parentLossy.x : childLossy.x,
            Mathf.Abs(parentLossy.y) > 0.0001f ? childLossy.y / parentLossy.y : childLossy.y,
            Mathf.Abs(parentLossy.z) > 0.0001f ? childLossy.z / parentLossy.z : childLossy.z
        );
    }

    private static void SyncDefaultLayoutCopies(DungeonLayoutData targetAsset)
    {
        string assetPath = AssetDatabase.GetAssetPath(targetAsset).Replace('\\', '/');
        if (string.IsNullOrEmpty(assetPath) || targetAsset.name != "DefaultDungeonLayout")
        {
            return;
        }

        const string soPath = "Assets/_Project/ScriptableObjects/Dungeon/DefaultDungeonLayout.asset";
        const string resPath = "Assets/_Project/Resources/Dungeon/DefaultDungeonLayout.asset";

        if (assetPath != resPath && System.IO.File.Exists(assetPath))
        {
            System.IO.File.Copy(assetPath, resPath, true);
            AssetDatabase.ImportAsset(resPath);
        }
        else if (assetPath != soPath && System.IO.File.Exists(assetPath))
        {
            System.IO.File.Copy(assetPath, soPath, true);
            AssetDatabase.ImportAsset(soPath);
        }
    }

    private static DungeonLayoutData ResolveOrCreateDefaultLayoutAsset()
    {
        string dir = "Assets/_Project/ScriptableObjects/Dungeon";
        if (!AssetDatabase.IsValidFolder("Assets/_Project/ScriptableObjects"))
        {
            AssetDatabase.CreateFolder("Assets/_Project", "ScriptableObjects");
        }
        if (!AssetDatabase.IsValidFolder(dir))
        {
            AssetDatabase.CreateFolder("Assets/_Project/ScriptableObjects", "Dungeon");
        }

        string defaultPath = $"{dir}/DefaultDungeonLayout.asset";
        DungeonLayoutData asset = AssetDatabase.LoadAssetAtPath<DungeonLayoutData>(defaultPath);
        if (asset == null)
        {
            asset = AssetDatabase.LoadAssetAtPath<DungeonLayoutData>("Assets/_Project/Resources/Dungeon/DefaultDungeonLayout.asset");
        }
        if (asset == null)
        {
            asset = DungeonLayoutData.CreateDefaultFacilityLayoutAsset(defaultPath);
        }
        return asset;
    }

    private void LoadLayoutAssetIntoScene()
    {
        EnsureLayoutAssetTarget();

        if (targetLayoutAsset == null)
        {
            Debug.LogWarning("[MapBuilder] No layout asset selected to load.");
            return;
        }

        DungeonBuilder builder = FindAnyObjectByType<DungeonBuilder>();
        if (builder == null)
        {
            GameObject gm = GameObject.Find("GameManager");
            if (gm != null)
            {
                builder = gm.GetComponent<DungeonBuilder>() ?? gm.AddComponent<DungeonBuilder>();
            }
            else
            {
                GameObject newGM = new GameObject("DungeonBuilder_Root");
                builder = newGM.AddComponent<DungeonBuilder>();
            }
        }

        builder.ActiveLayout = targetLayoutAsset;
        builder.MapSource = DungeonMapSource.DesignedAsset;
        builder.BuildDungeonInEditor();

        if (SceneView.lastActiveSceneView != null)
        {
            SceneView.lastActiveSceneView.ShowNotification(new GUIContent($"📁 Loaded '{targetLayoutAsset.layoutName}'"));
        }
        Debug.Log($"[MapBuilder] Successfully loaded layout '{targetLayoutAsset.layoutName}' into the Scene!");
    }

    private void CreateNewMapAsset()
    {
        string dir = "Assets/_Project/ScriptableObjects/Dungeon";
        if (!AssetDatabase.IsValidFolder("Assets/_Project/ScriptableObjects"))
        {
            AssetDatabase.CreateFolder("Assets/_Project", "ScriptableObjects");
        }
        if (!AssetDatabase.IsValidFolder(dir))
        {
            AssetDatabase.CreateFolder("Assets/_Project/ScriptableObjects", "Dungeon");
        }

        string path = EditorUtility.SaveFilePanelInProject(
            "Create New Dungeon Map",
            "CustomDungeonMap",
            "asset",
            "Choose location for new map asset",
            dir
        );

        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        DungeonLayoutData newLayout = ScriptableObject.CreateInstance<DungeonLayoutData>();
        newLayout.layoutName = System.IO.Path.GetFileNameWithoutExtension(path);

        AssetDatabase.CreateAsset(newLayout, path);
        AssetDatabase.SaveAssets();

        targetLayoutAsset = newLayout;

        // Clear scene and bind new map
        DungeonBuilder builder = FindAnyObjectByType<DungeonBuilder>();
        if (builder != null)
        {
            builder.ClearDungeonInEditor();
            builder.ActiveLayout = targetLayoutAsset;
            builder.MapSource = DungeonMapSource.DesignedAsset;
            EditorUtility.SetDirty(builder);
        }

        if (SceneView.lastActiveSceneView != null)
        {
            SceneView.lastActiveSceneView.ShowNotification(new GUIContent($"➕ Created '{newLayout.layoutName}'"));
        }
    }

    private void EnsureLayoutAssetTarget()
    {
        if (targetLayoutAsset == null)
        {
            targetLayoutAsset = ResolveOrCreateDefaultLayoutAsset();
        }
    }

    private static DungeonRoom FindClosestRoom(Vector3 position, DungeonRoom[] rooms)
    {
        if (rooms == null || rooms.Length == 0)
        {
            return null;
        }

        DungeonRoom bestRoom = null;
        float bestDistSq = float.MaxValue;

        // 1. Check if position is strictly inside any room's exact bounds
        for (int i = 0; i < rooms.Length; i++)
        {
            DungeonRoom r = rooms[i];
            if (r == null)
            {
                continue;
            }

            Vector3 localPt = r.transform.InverseTransformPoint(position);
            Bounds exactBounds = new Bounds(new Vector3(0f, r.Dimensions.y * 0.5f, 0f), r.Dimensions);
            if (exactBounds.Contains(localPt))
            {
                float distSq = (r.transform.position - position).sqrMagnitude;
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    bestRoom = r;
                }
            }
        }

        if (bestRoom != null)
        {
            return bestRoom;
        }

        // 2. If sitting on a doorway or slightly outside, choose the room whose center is closest
        for (int i = 0; i < rooms.Length; i++)
        {
            DungeonRoom r = rooms[i];
            if (r == null)
            {
                continue;
            }

            float distSq = (r.transform.position - position).sqrMagnitude;
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                bestRoom = r;
            }
        }

        return bestRoom;
    }

    private void BakeSceneNavMesh()
    {
        GameObject root = GameObject.Find("Dungeon");
        if (root == null)
        {
            Debug.LogWarning("[MapBuilder] No 'Dungeon' root found to bake NavMesh.");
            return;
        }

        // Ensure any existing ceilings in the scene are excluded from NavMesh baking
        Transform[] children = root.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < children.Length; i++)
        {
            Transform t = children[i];
            if (t != null && t.name.IndexOf("Ceiling", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Unity.AI.Navigation.NavMeshModifier mod = t.GetComponent<Unity.AI.Navigation.NavMeshModifier>();
                if (mod == null)
                {
                    mod = t.gameObject.AddComponent<Unity.AI.Navigation.NavMeshModifier>();
                }
                mod.ignoreFromBuild = true;
            }
        }

        Unity.AI.Navigation.NavMeshSurface surface = root.GetComponent<Unity.AI.Navigation.NavMeshSurface>();
        if (surface == null)
        {
            surface = root.AddComponent<Unity.AI.Navigation.NavMeshSurface>();
        }

        surface.collectObjects = Unity.AI.Navigation.CollectObjects.Children;
        surface.BuildNavMesh();

        if (SceneView.lastActiveSceneView != null)
        {
            SceneView.lastActiveSceneView.ShowNotification(new GUIContent("🧭 NavMesh Baked Successfully!"));
        }
        Debug.Log("[MapBuilder] NavMesh baked successfully!");
    }

    [MenuItem("Tools/Dungeon Crawler/Auto-Wire Selected Co-op Room", false, 20)]
    public static void AutoWireCoopRoomMenu()
    {
        DungeonMapBuilderTool existing = HasOpenInstances<DungeonMapBuilderTool>()
            ? GetWindow<DungeonMapBuilderTool>("Scene Map Builder", false)
            : null;
        WireCoopPuzzleRoom(existing);
    }

    [MenuItem("Tools/Dungeon Crawler/Spawn RPG Rocket Pickup", false, 21)]
    public static void SpawnRpgRocketMenu()
    {
        Vector3 targetPos = Vector3.zero;
        if (Selection.activeTransform != null)
        {
            targetPos = Selection.activeTransform.position;
        }
        else if (SceneView.lastActiveSceneView != null)
        {
            targetPos = SceneView.lastActiveSceneView.pivot;
        }

        DungeonRoom[] rooms = FindObjectsByType<DungeonRoom>(FindObjectsInactive.Exclude);
        DungeonRoom closest = null;
        float bestDistSq = float.MaxValue;
        for (int i = 0; i < rooms.Length; i++)
        {
            if (rooms[i] == null)
            {
                continue;
            }
            float dSq = (rooms[i].transform.position - targetPos).sqrMagnitude;
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                closest = rooms[i];
            }
        }

        GameObject parent = closest != null ? closest.gameObject : GetOrCreateDungeonRoot();
        if (Physics.Raycast(targetPos + Vector3.up * 2.0f, Vector3.down, out RaycastHit hit, 8f))
        {
            targetPos = hit.point;
        }

        GameObject marker = SpawnFoundItemMarkerInScene(parent, targetPos, Quaternion.identity, "rpg_rocket");
        Undo.RegisterCreatedObjectUndo(marker, "Spawn RPG Rocket Pickup");
        Selection.activeGameObject = marker;
    }

    private void AutoWireCoopRoomFromWindow()
    {
        WireCoopPuzzleRoom(this);
    }

    private static void WireCoopPuzzleRoom(DungeonMapBuilderTool toolWindow)
    {
        DungeonLever[] allLevers = FindObjectsByType<DungeonLever>(FindObjectsInactive.Exclude);
        DungeonDoor[] allDoors = FindObjectsByType<DungeonDoor>(FindObjectsInactive.Exclude);

        if (allLevers == null || allLevers.Length < 2 || allDoors == null || allDoors.Length < 3)
        {
            EditorUtility.DisplayDialog(
                "Auto-Wire Co-op Room",
                "Could not find at least 2 levers and 3 doors in the active scene.",
                "OK"
            );
            return;
        }

        // Gather explicit multi-selection first if the user selected 2 levers and/or 3 doors
        List<DungeonLever> selectedLevers = new List<DungeonLever>();
        List<DungeonDoor> selectedDoors = new List<DungeonDoor>();
        GameObject[] selObjs = Selection.gameObjects;
        if (selObjs != null)
        {
            for (int i = 0; i < selObjs.Length; i++)
            {
                if (selObjs[i] == null)
                {
                    continue;
                }

                DungeonLever l = selObjs[i].GetComponentInParent<DungeonLever>();
                if (l != null && !selectedLevers.Contains(l))
                {
                    selectedLevers.Add(l);
                }

                DungeonDoor d = selObjs[i].GetComponentInParent<DungeonDoor>();
                if (d != null && !selectedDoors.Contains(d))
                {
                    selectedDoors.Add(d);
                }
            }
        }

        DungeonLever lever1 = null;
        DungeonLever lever2 = null;

        if (selectedLevers.Count == 2)
        {
            lever1 = selectedLevers[0];
            lever2 = selectedLevers[1];
        }
        else
        {
            DungeonLever anchorLever = selectedLevers.Count > 0 ? selectedLevers[0] : null;
            DungeonDoor anchorDoor = selectedDoors.Count > 0 ? selectedDoors[0] : null;

            if (anchorLever != null)
            {
                lever1 = anchorLever;
                lever2 = FindPartnerLever(lever1, allLevers, 26f);
            }
            else if (anchorDoor != null)
            {
                FindTwoClosestLevers(anchorDoor.transform.position, anchorDoor.MechanismChannel, allLevers, out lever1, out lever2);
            }
            else
            {
                // Fallback: find any pair of levers sharing a channel
                for (int i = 0; i < allLevers.Length && lever1 == null; i++)
                {
                    DungeonLever candidate = allLevers[i];
                    if (candidate == null || string.IsNullOrEmpty(candidate.MechanismChannel))
                    {
                        continue;
                    }
                    DungeonLever partner = FindPartnerLever(candidate, allLevers, 26f);
                    if (partner != null && DungeonLever.ChannelsOverlap(candidate.MechanismChannel, partner.MechanismChannel))
                    {
                        lever1 = candidate;
                        lever2 = partner;
                    }
                }
            }
        }

        if (lever1 == null || lever2 == null)
        {
            EditorUtility.DisplayDialog(
                "Auto-Wire Co-op Room",
                "Select any lever or door inside your co-op puzzle room first so I know which 2 levers belong to the room.",
                "OK"
            );
            return;
        }

        Vector3 midpoint = (lever1.transform.position + lever2.transform.position) * 0.5f;

        // Pick Big Door from selectedDoors if 3 doors were selected, otherwise detect around midpoint
        DungeonDoor[] poolDoors = selectedDoors.Count >= 3 ? selectedDoors.ToArray() : allDoors;
        DungeonDoor bigDoor = FindBigDoor(lever1, lever2, midpoint, poolDoors);

        if (bigDoor == null)
        {
            EditorUtility.DisplayDialog(
                "Auto-Wire Co-op Room",
                "Could not identify the shared Big Door near the two levers.",
                "OK"
            );
            return;
        }

        // Find the 2 closest remaining doors for the two room entrances
        List<DungeonDoor> candidateEntrances = new List<DungeonDoor>();
        for (int i = 0; i < poolDoors.Length; i++)
        {
            DungeonDoor d = poolDoors[i];
            if (d == null || d == bigDoor)
            {
                continue;
            }
            if (Vector3.Distance(d.transform.position, midpoint) <= 26f)
            {
                candidateEntrances.Add(d);
            }
        }

        if (candidateEntrances.Count < 2)
        {
            EditorUtility.DisplayDialog(
                "Auto-Wire Co-op Room",
                "Could not find 2 entrance doors within 26m of the two levers.",
                "OK"
            );
            return;
        }

        // Prioritize doors already flagged StartsOpen, then sort by closest distance to either lever
        candidateEntrances.Sort((a, b) =>
        {
            int openCmp = b.StartsOpen.CompareTo(a.StartsOpen);
            if (openCmp != 0)
            {
                return openCmp;
            }
            float distA = Mathf.Min(
                Vector3.Distance(a.transform.position, lever1.transform.position),
                Vector3.Distance(a.transform.position, lever2.transform.position)
            );
            float distB = Mathf.Min(
                Vector3.Distance(b.transform.position, lever1.transform.position),
                Vector3.Distance(b.transform.position, lever2.transform.position)
            );
            return distA.CompareTo(distB);
        });

        DungeonDoor doorA = candidateEntrances[0];
        DungeonDoor doorB = candidateEntrances[1];

        ApplyCoopRoomWiring(lever1, lever2, bigDoor, doorA, doorB, out string summary);

        Debug.Log($"[MapBuilder] {summary}");

        if (toolWindow != null)
        {
            if (EditorUtility.DisplayDialog("Co-op Room Wired!", summary + "\n\nSave scene changes to your active map asset now?", "Save Map Now", "Keep Unsaved"))
            {
                toolWindow.SaveSceneToLayoutAsset();
            }
        }
        else
        {
            EditorUtility.DisplayDialog("Co-op Room Wired!", summary + "\n\nRemember to click SAVE MAP in Scene Map Builder (or Ctrl+S) before playing.", "OK");
        }
    }

    private static void ApplyCoopRoomWiring(
        DungeonLever lever1,
        DungeonLever lever2,
        DungeonDoor bigDoor,
        DungeonDoor doorA,
        DungeonDoor doorB,
        out string summary)
    {
        // Pair each lever to its closer side entrance door
        float directCost = Vector3.Distance(doorA.transform.position, lever1.transform.position)
                         + Vector3.Distance(doorB.transform.position, lever2.transform.position);
        float swappedCost = Vector3.Distance(doorB.transform.position, lever1.transform.position)
                          + Vector3.Distance(doorA.transform.position, lever2.transform.position);

        DungeonDoor entrance1 = directCost <= swappedCost ? doorA : doorB;
        DungeonDoor entrance2 = directCost <= swappedCost ? doorB : doorA;

        string[] tokens = DungeonLever.SplitChannels(bigDoor.MechanismChannel);
        string baseChannel = tokens.Length > 0 ? tokens[0] : $"CoopVault_{Random.Range(10, 99)}";
        string booth1Channel = $"{baseChannel}_Booth1";
        string booth2Channel = $"{baseChannel}_Booth2";

        Undo.RecordObject(entrance1, "Auto-Wire Co-op Entrance 1");
        Undo.RecordObject(entrance2, "Auto-Wire Co-op Entrance 2");
        Undo.RecordObject(lever1, "Auto-Wire Co-op Lever 1");
        Undo.RecordObject(lever2, "Auto-Wire Co-op Lever 2");
        Undo.RecordObject(bigDoor, "Auto-Wire Co-op Big Door");

        entrance1.SetMechanismChannel(booth1Channel);
        entrance1.SetLatchOnceTriggered(false);
        entrance1.SetStartsOpen(true);

        entrance2.SetMechanismChannel(booth2Channel);
        entrance2.SetLatchOnceTriggered(false);
        entrance2.SetStartsOpen(true);

        lever1.SetMechanismChannel($"{booth1Channel}, {baseChannel}");
        lever2.SetMechanismChannel($"{booth2Channel}, {baseChannel}");

        bigDoor.SetMechanismChannel(baseChannel);
        bigDoor.SetRequiredLevers(0);
        bigDoor.SetLatchOnceTriggered(true);
        bigDoor.SetStartsOpen(false);

        EditorUtility.SetDirty(entrance1);
        EditorUtility.SetDirty(entrance2);
        EditorUtility.SetDirty(lever1);
        EditorUtility.SetDirty(lever2);
        EditorUtility.SetDirty(bigDoor);
        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        SceneView.RepaintAll();

        summary =
            $"Linked Co-op Room ({baseChannel}):\n" +
            $"• {lever1.name} -> {entrance1.name} (Closes) + {bigDoor.name}\n" +
            $"• {lever2.name} -> {entrance2.name} (Closes) + {bigDoor.name}\n" +
            $"• {bigDoor.name}: Opens on 2/2 levers & stays open once unlocked.";
    }

    private static DungeonLever FindPartnerLever(DungeonLever anchor, DungeonLever[] allLevers, float maxRange)
    {
        DungeonLever sharedBest = null;
        float sharedBestDist = float.MaxValue;
        DungeonLever nearest = null;
        float nearestDist = float.MaxValue;

        for (int i = 0; i < allLevers.Length; i++)
        {
            DungeonLever other = allLevers[i];
            if (other == null || other == anchor)
            {
                continue;
            }

            float dist = Vector3.Distance(anchor.transform.position, other.transform.position);
            if (dist > maxRange)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(anchor.MechanismChannel) &&
                DungeonLever.ChannelsOverlap(anchor.MechanismChannel, other.MechanismChannel))
            {
                if (dist < sharedBestDist)
                {
                    sharedBestDist = dist;
                    sharedBest = other;
                }
            }

            if (dist < nearestDist)
            {
                nearestDist = dist;
                nearest = other;
            }
        }

        return sharedBest != null ? sharedBest : nearest;
    }

    private static void FindTwoClosestLevers(Vector3 anchorPos, string channelHint, DungeonLever[] allLevers, out DungeonLever first, out DungeonLever second)
    {
        List<DungeonLever> candidates = new List<DungeonLever>();
        for (int i = 0; i < allLevers.Length; i++)
        {
            if (allLevers[i] != null && Vector3.Distance(allLevers[i].transform.position, anchorPos) <= 26f)
            {
                candidates.Add(allLevers[i]);
            }
        }

        candidates.Sort((a, b) =>
        {
            bool aMatch = !string.IsNullOrEmpty(channelHint) && DungeonLever.ChannelsOverlap(channelHint, a.MechanismChannel);
            bool bMatch = !string.IsNullOrEmpty(channelHint) && DungeonLever.ChannelsOverlap(channelHint, b.MechanismChannel);
            int matchCmp = bMatch.CompareTo(aMatch);
            if (matchCmp != 0)
            {
                return matchCmp;
            }
            return Vector3.Distance(anchorPos, a.transform.position).CompareTo(Vector3.Distance(anchorPos, b.transform.position));
        });

        first = candidates.Count > 0 ? candidates[0] : null;
        second = candidates.Count > 1 ? candidates[1] : null;
    }

    private static DungeonDoor FindBigDoor(DungeonLever lever1, DungeonLever lever2, Vector3 midpoint, DungeonDoor[] allDoors)
    {
        DungeonDoor bestLinkedClosed = null;
        float bestLinkedDist = float.MaxValue;
        DungeonDoor bestClosedFallback = null;
        float bestClosedDist = float.MaxValue;

        for (int i = 0; i < allDoors.Length; i++)
        {
            DungeonDoor door = allDoors[i];
            if (door == null)
            {
                continue;
            }

            float dist = Vector3.Distance(door.transform.position, midpoint);
            if (dist > 30f)
            {
                continue;
            }

            bool linkedToBoth =
                DungeonLever.ChannelsOverlap(lever1.MechanismChannel, door.MechanismChannel) &&
                DungeonLever.ChannelsOverlap(lever2.MechanismChannel, door.MechanismChannel);

            if (linkedToBoth && !door.StartsOpen && dist < bestLinkedDist)
            {
                bestLinkedDist = dist;
                bestLinkedClosed = door;
            }

            if (!door.StartsOpen && dist < bestClosedDist)
            {
                bestClosedDist = dist;
                bestClosedFallback = door;
            }
        }

        return bestLinkedClosed != null ? bestLinkedClosed : bestClosedFallback;
    }
}
#endif
