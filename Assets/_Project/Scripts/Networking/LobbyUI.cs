using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Main Menu and Multiplayer Lobby connection UI shown prior to connecting.
/// Provides Solo launch, Online Unity Relay / Local LAN hosting & joining,
/// Controls & Mission Briefing, persisted Settings, and clean Exit Game handling.
/// </summary>
public class LobbyUI : MonoBehaviour
{
    private enum MenuPage
    {
        Home = 0,
        Multiplayer = 1,
        Controls = 2,
        Settings = 3
    }

    private enum ConnectionMode
    {
        RelayOnline = 0,
        LocalLan = 1
    }

    public static string DisconnectNotice = string.Empty;

    private MenuPage currentPage = MenuPage.Home;
    private ConnectionMode currentMode = ConnectionMode.LocalLan;
    private string relayJoinCode = string.Empty;
    private string lanAddress = "127.0.0.1";
    private Texture2D boxTexture;
    private bool confirmExitRequested;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        DisconnectNotice = string.Empty;
    }

    private void Awake()
    {
        // Enforce VSync and frame cap as soon as the main menu loads to protect GPU/CPU
        QualitySettings.vSyncCount = 1;
        Application.targetFrameRate = 60;
        GameSettings.EnsureInitialized();

        // Ensure InGameMenuUI exists so the pause/leave menu and disconnect callbacks are active
        if (FindAnyObjectByType<InGameMenuUI>() == null)
        {
            gameObject.AddComponent<InGameMenuUI>();
        }
    }

    private void Start()
    {
        NetworkPrefabBootstrapper.EnsureAllPrefabsRegistered();
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        ConfigureMenuCameraBackdrop();
    }

    private void Update()
    {
        bool isConnected = IsNetworkActive();
        if (isConnected)
        {
            confirmExitRequested = false;
            return;
        }

        if (Cursor.lockState != CursorLockMode.None)
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        ConfigureMenuCameraBackdrop();

        if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
        {
            if (confirmExitRequested)
            {
                confirmExitRequested = false;
            }
            else if (currentPage != MenuPage.Home)
            {
                currentPage = MenuPage.Home;
            }
        }
    }

    private void OnDestroy()
    {
        if (boxTexture != null)
        {
            Destroy(boxTexture);
        }
    }

    private void OnGUI()
    {
        if (IsNetworkActive())
        {
            return;
        }

        InitTexture();
        DrawMenuBackdrop();

        if (NetworkManager.Singleton == null)
        {
            GUIStyle waitStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 18,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
            };
            waitStyle.normal.textColor = new Color(0.25f, 0.88f, 1f);
            GUI.Label(new Rect(0f, Screen.height * 0.45f, Screen.width, 32f), "INITIALIZING CONTAINMENT NETWORK...", waitStyle);
            return;
        }

        DrawMainMenu();
    }

    private static bool IsNetworkActive()
    {
        return NetworkManager.Singleton != null &&
               (NetworkManager.Singleton.IsClient || NetworkManager.Singleton.IsServer);
    }

    private static void ConfigureMenuCameraBackdrop()
    {
        Camera cam = Camera.main;
        if (cam == null)
        {
            Camera[] cams = FindObjectsByType<Camera>(FindObjectsInactive.Exclude);
            if (cams != null && cams.Length > 0)
            {
                cam = cams[0];
            }
        }

        if (cam != null)
        {
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.03f, 0.045f, 0.068f);
        }
    }

    private void DrawMenuBackdrop()
    {
        float w = Screen.width;
        float h = Screen.height;

        // Deep industrial slate base + subtle tactical grid lines
        DrawRect(new Rect(0f, 0f, w, h), new Color(0.03f, 0.045f, 0.068f, 1f));

        Color gridColor = new Color(0.18f, 0.65f, 0.9f, 0.045f);
        for (float gx = 64f; gx < w; gx += 64f)
        {
            DrawRect(new Rect(gx, 0f, 1f, h), gridColor);
        }
        for (float gy = 64f; gy < h; gy += 64f)
        {
            DrawRect(new Rect(0f, gy, w, 1f), gridColor);
        }

        // Top and bottom framing trim
        DrawRect(new Rect(0f, 0f, w, 4f), new Color(0.18f, 0.82f, 1f, 0.75f));
        DrawRect(new Rect(0f, h - 4f, w, 4f), new Color(1f, 0.72f, 0.18f, 0.75f));
    }

    private void DrawMainMenu()
    {
        float shellW = Mathf.Min(Screen.width - 36f, 920f);
        float shellH = Mathf.Min(Screen.height - 44f, 548f);
        float shellX = (Screen.width - shellW) * 0.5f;
        float shellY = (Screen.height - shellH) * 0.5f;

        // Disconnect banner if returned from a closed or lost session
        if (!string.IsNullOrEmpty(DisconnectNotice))
        {
            GUIStyle noticeStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                wordWrap = true
            };
            noticeStyle.normal.textColor = new Color(1f, 0.84f, 0.84f);

            string alertText = $"ALERT // {DisconnectNotice}";
            float bannerW = Mathf.Min(Screen.width - 36f, shellW);
            float bannerH = GameHUD.MeasureWrappedHeight(alertText, noticeStyle, bannerW - 122f, 40f, 14f);
            float bx = (Screen.width - bannerW) * 0.5f;
            float by = Mathf.Max(10f, shellY - bannerH - 10f);

            DrawPanel(new Rect(bx, by, bannerW, bannerH), new Color(0.16f, 0.05f, 0.06f, 0.98f), new Color(1f, 0.35f, 0.25f, 0.95f));
            GUI.Label(new Rect(bx + 14f, by, bannerW - 116f, bannerH), alertText, noticeStyle);

            GUI.backgroundColor = new Color(0.85f, 0.28f, 0.28f);
            if (GUI.Button(new Rect(bx + bannerW - 92f, by + (bannerH - 26f) * 0.5f, 80f, 26f), "DISMISS"))
            {
                DisconnectNotice = string.Empty;
            }
            GUI.backgroundColor = Color.white;
        }

        // Main shell frame
        DrawPanel(new Rect(shellX, shellY, shellW, shellH), new Color(0.065f, 0.082f, 0.112f, 0.97f), new Color(0.18f, 0.78f, 0.98f, 0.88f));
        DrawRect(new Rect(shellX, shellY, shellW, 4f), new Color(0.22f, 0.88f, 1f));

        // --- HEADER ---
        float headerPadX = 24f;
        GUIStyle eyebrowStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleLeft
        };
        eyebrowStyle.normal.textColor = new Color(1f, 0.78f, 0.22f);
        GUI.Label(new Rect(shellX + headerPadX, shellY + 14f, shellW - 220f, 18f), "ABNORMALITY CONTAINMENT DIVISION // PROTOCOL 04", eyebrowStyle);

        GUIStyle heroTitleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 28,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleLeft
        };
        heroTitleStyle.normal.textColor = new Color(0.92f, 0.97f, 1f);
        GUI.Label(new Rect(shellX + headerPadX, shellY + 32f, shellW - 220f, 34f), "DUNGEON CRAWLER", heroTitleStyle);

        GUIStyle subtitleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            alignment = TextAnchor.MiddleLeft
        };
        subtitleStyle.normal.textColor = new Color(0.55f, 0.72f, 0.84f);
        GUI.Label(new Rect(shellX + headerPadX, shellY + 66f, shellW - 220f, 18f), "CO-OP EXTRACTION ROGUELIKE  |  BREACH THE BASEMENT  |  MEET THE QUOTA", subtitleStyle);

        // Top-right status badge
        bool busy = RelayManager.IsConnecting;
        Color badgeAccent = busy ? new Color(1f, 0.78f, 0.2f) : new Color(0.25f, 0.92f, 0.52f);
        string badgeText = busy ? "CONNECTING..." : "TERMINAL ONLINE";
        Rect badgeRect = new Rect(shellX + shellW - 184f, shellY + 24f, 160f, 28f);
        DrawPanel(badgeRect, new Color(0.08f, 0.12f, 0.16f, 0.95f), badgeAccent);
        GUIStyle badgeStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter
        };
        badgeStyle.normal.textColor = badgeAccent;
        GUI.Label(badgeRect, badgeText, badgeStyle);

        DrawRect(new Rect(shellX + headerPadX, shellY + 90f, shellW - headerPadX * 2f, 1f), new Color(0.25f, 0.40f, 0.52f, 0.65f));

        // --- BODY: LEFT NAVIGATION + RIGHT CONTENT ---
        float bodyY = shellY + 104f;
        float footerH = 34f;
        float bodyH = shellH - 104f - footerH - 12f;
        float navW = Mathf.Clamp(shellW * 0.30f, 210f, 260f);
        float navX = shellX + headerPadX;

        DrawNavigationRail(new Rect(navX, bodyY, navW, bodyH), busy);

        float contentX = navX + navW + 18f;
        float contentW = (shellX + shellW - headerPadX) - contentX;
        Rect contentRect = new Rect(contentX, bodyY, contentW, bodyH);
        DrawPanel(contentRect, new Color(0.085f, 0.108f, 0.145f, 0.92f), new Color(0.22f, 0.42f, 0.56f, 0.7f));

        switch (currentPage)
        {
            case MenuPage.Home:
                DrawHomePanel(contentRect);
                break;
            case MenuPage.Multiplayer:
                DrawMultiplayerPanel(contentRect);
                break;
            case MenuPage.Controls:
                DrawControlsPanel(contentRect);
                break;
            case MenuPage.Settings:
                DrawSettingsPanel(contentRect);
                break;
        }

        // --- FOOTER ---
        float footerY = shellY + shellH - footerH;
        DrawRect(new Rect(shellX, footerY, shellW, footerH), new Color(0.045f, 0.058f, 0.082f, 0.98f));
        DrawRect(new Rect(shellX, footerY, shellW, 1f), new Color(0.20f, 0.35f, 0.46f, 0.7f));

        DrawStatusMessage(shellX + headerPadX, footerY + 5f, shellW - headerPadX * 2f);
    }

    private void DrawNavigationRail(Rect rail, bool busy)
    {
        float btnH = 42f;
        float gap = 10f;
        float y = rail.y;

        GUI.enabled = !busy;
        GUI.backgroundColor = new Color(0.16f, 0.76f, 0.95f);
        if (GUI.Button(new Rect(rail.x, y, rail.width, 46f), "PLAY SOLO"))
        {
            confirmExitRequested = false;
            StartSoloOrLanHost();
        }
        GUI.enabled = true;
        y += 56f;

        if (DrawNavButton(new Rect(rail.x, y, rail.width, btnH), "BRIEFING", currentPage == MenuPage.Home))
        {
            confirmExitRequested = false;
            currentPage = MenuPage.Home;
        }
        y += btnH + gap;

        if (DrawNavButton(new Rect(rail.x, y, rail.width, btnH), "MULTIPLAYER", currentPage == MenuPage.Multiplayer))
        {
            confirmExitRequested = false;
            currentPage = MenuPage.Multiplayer;
        }
        y += btnH + gap;

        if (DrawNavButton(new Rect(rail.x, y, rail.width, btnH), "CONTROLS", currentPage == MenuPage.Controls))
        {
            confirmExitRequested = false;
            currentPage = MenuPage.Controls;
        }
        y += btnH + gap;

        if (DrawNavButton(new Rect(rail.x, y, rail.width, btnH), "SETTINGS", currentPage == MenuPage.Settings))
        {
            confirmExitRequested = false;
            currentPage = MenuPage.Settings;
        }

        // Exit Game anchored cleanly at bottom of navigation rail
        float exitY = rail.y + rail.height - 44f;
        if (!confirmExitRequested)
        {
            GUI.backgroundColor = new Color(0.82f, 0.24f, 0.24f);
            if (GUI.Button(new Rect(rail.x, exitY, rail.width, 42f), "EXIT GAME"))
            {
                confirmExitRequested = true;
            }
        }
        else
        {
            DrawPanel(new Rect(rail.x, exitY - 26f, rail.width, 70f), new Color(0.15f, 0.05f, 0.06f, 0.96f), new Color(0.92f, 0.3f, 0.3f, 0.9f));
            GUIStyle askStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
            };
            askStyle.normal.textColor = new Color(1f, 0.85f, 0.85f);
            GUI.Label(new Rect(rail.x + 6f, exitY - 22f, rail.width - 12f, 20f), "EXIT TO DESKTOP?", askStyle);

            float halfW = (rail.width - 18f) * 0.5f;
            GUI.backgroundColor = new Color(0.88f, 0.22f, 0.22f);
            if (GUI.Button(new Rect(rail.x + 6f, exitY + 4f, halfW, 32f), "CONFIRM"))
            {
                InGameMenuUI.QuitGame();
            }

            GUI.backgroundColor = new Color(0.28f, 0.34f, 0.42f);
            if (GUI.Button(new Rect(rail.x + 12f + halfW, exitY + 4f, halfW, 32f), "CANCEL"))
            {
                confirmExitRequested = false;
            }
        }

        GUI.backgroundColor = Color.white;
    }

    private bool DrawNavButton(Rect rect, string label, bool selected)
    {
        GUI.backgroundColor = selected
            ? new Color(0.22f, 0.68f, 0.88f)
            : new Color(0.20f, 0.25f, 0.32f);

        bool clicked = GUI.Button(rect, label);
        GUI.backgroundColor = Color.white;

        if (selected)
        {
            DrawRect(new Rect(rect.x, rect.y, 4f, rect.height), new Color(1f, 0.8f, 0.22f));
        }

        return clicked;
    }

    private void DrawHomePanel(Rect panel)
    {
        float pad = 22f;
        float x = panel.x + pad;
        float w = panel.width - pad * 2f;
        float y = panel.y + 18f;

        DrawSectionHeader(x, y, w, "EXPEDITION BRIEFING");
        y += 32f;

        y += DrawBriefingStep(
            x,
            y,
            w,
            "01 // STAGING BUNKER",
            "Inspect gear in the bunker and trade at the Armory Shop [E]. All contractors step on the dive pad or press [F] to launch."
        ) + 8f;

        y += DrawBriefingStep(
            x,
            y,
            w,
            "02 // BREACH & SCAVENGE",
            "Fight abnormalities, pull security levers [E], loot fallen enemies, and carry equipment between Left and Right hands [Tab]."
        ) + 8f;

        y += DrawBriefingStep(
            x,
            y,
            w,
            "03 // EXTRACT & MEET QUOTA",
            "Reach the green Extraction Pad [E] before timer expiry to bank run earnings. Unextracted gear and floor drops are lost on reset."
        ) + 10f;

        // Bottom quick-launch strip
        float bottomH = Mathf.Max(58f, panel.y + panel.height - y - 16f);
        DrawPanel(new Rect(x, y, w, bottomH), new Color(0.06f, 0.08f, 0.11f, 0.9f), new Color(0.18f, 0.32f, 0.44f, 0.7f));
        GUIStyle tipTitle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            fontStyle = FontStyle.Bold,
            wordWrap = false
        };
        tipTitle.normal.textColor = new Color(0.28f, 0.88f, 1f);
        GUI.Label(new Rect(x + 12f, y + 6f, w - 24f, 18f), "QUICK CONTROLS", tipTitle);

        GUIStyle tipBody = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            wordWrap = true
        };
        tipBody.normal.textColor = new Color(0.80f, 0.86f, 0.92f);
        GUI.Label(
            new Rect(x + 12f, y + 24f, w - 24f, Mathf.Max(28f, bottomH - 28f)),
            "Move: WASD   |   Sprint: Shift   |   Use / Fire / Flashlight: Left Click   |   Interact / Shop / Lever: E   |   Swap Hands: Tab   |   Drop: Q",
            tipBody
        );
    }

    private float DrawBriefingStep(float x, float y, float width, string heading, string body)
    {
        GUIStyle headStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            fontStyle = FontStyle.Bold,
            wordWrap = false
        };
        headStyle.normal.textColor = new Color(1f, 0.82f, 0.25f);

        GUIStyle bodyStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            wordWrap = true
        };
        bodyStyle.normal.textColor = new Color(0.82f, 0.88f, 0.94f);

        float textW = width - 22f;
        float bodyH = GameHUD.MeasureWrappedHeight(body, bodyStyle, textW, 28f, 4f);
        float cardH = Mathf.Max(58f, 26f + bodyH + 6f);
        Rect rect = new Rect(x, y, width, cardH);

        DrawPanel(rect, new Color(0.06f, 0.08f, 0.11f, 0.86f), new Color(0.18f, 0.32f, 0.44f, 0.6f));
        DrawRect(new Rect(rect.x, rect.y, 4f, rect.height), new Color(0.22f, 0.85f, 1f));

        GUI.Label(new Rect(rect.x + 12f, rect.y + 6f, textW, 18f), heading, headStyle);
        GUI.Label(new Rect(rect.x + 12f, rect.y + 24f, textW, bodyH), body, bodyStyle);
        return cardH;
    }

    private void DrawMultiplayerPanel(Rect panel)
    {
        float pad = 22f;
        float x = panel.x + pad;
        float w = panel.width - pad * 2f;
        float y = panel.y + 18f;

        DrawSectionHeader(x, y, w, "MULTIPLAYER CONNECTION");
        y += 34f;

        // Mode Selection Tabs
        float tabW = (w - 10f) * 0.5f;
        bool isRelay = currentMode == ConnectionMode.RelayOnline;
        GUI.backgroundColor = isRelay ? new Color(0.18f, 0.72f, 0.92f) : new Color(0.22f, 0.26f, 0.32f);
        if (GUI.Button(new Rect(x, y, tabW, 30f), "ONLINE (UNITY RELAY)"))
        {
            currentMode = ConnectionMode.RelayOnline;
        }

        GUI.backgroundColor = !isRelay ? new Color(0.18f, 0.72f, 0.92f) : new Color(0.22f, 0.26f, 0.32f);
        if (GUI.Button(new Rect(x + tabW + 10f, y, tabW, 30f), "LOCAL (LAN / VPN)"))
        {
            currentMode = ConnectionMode.LocalLan;
        }
        GUI.backgroundColor = Color.white;

        y += 42f;
        if (isRelay)
        {
            DrawRelayMode(x, y, w);
        }
        else
        {
            DrawLanMode(x, y, w);
        }
    }

    private void DrawRelayMode(float x, float y, float width)
    {
        GUIStyle descStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            alignment = TextAnchor.MiddleCenter,
            wordWrap = true
        };
        descStyle.normal.textColor = new Color(0.75f, 0.85f, 0.92f);
        string relayDesc = "Play over the Internet using a 6-letter Join Code (no port forwarding required).";
        float descH = GameHUD.MeasureWrappedHeight(relayDesc, descStyle, width, 24f, 4f);
        GUI.Label(new Rect(x, y, width, descH), relayDesc, descStyle);

        bool busy = RelayManager.IsConnecting;
        GUI.enabled = !busy;
        float topY = y + descH + 6f;

        GUI.backgroundColor = new Color(0.20f, 0.74f, 0.94f);
        if (GUI.Button(new Rect(x + 20f, topY, width - 40f, 38f), busy ? "CONNECTING..." : "HOST ONLINE GAME (GET JOIN CODE)"))
        {
            NetworkPrefabBootstrapper.EnsureAllPrefabsRegistered();
            _ = RelayManager.StartHostWithRelayAsync(4);
        }
        GUI.backgroundColor = Color.white;

        DrawRect(new Rect(x + 12f, topY + 50f, width - 24f, 1f), new Color(0.25f, 0.36f, 0.46f, 0.65f));

        GUIStyle joinLabelStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            wordWrap = false
        };
        joinLabelStyle.normal.textColor = Color.white;
        GUI.Label(new Rect(x, topY + 62f, width, 20f), "Enter 6-Letter Join Code:", joinLabelStyle);

        GUIStyle codeFieldStyle = new GUIStyle(GUI.skin.textField)
        {
            fontSize = 16,
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold
        };

        relayJoinCode = GUI.TextField(new Rect(x + width * 0.2f, topY + 86f, width * 0.6f, 34f), relayJoinCode, 8, codeFieldStyle);
        if (!string.IsNullOrEmpty(relayJoinCode))
        {
            relayJoinCode = relayJoinCode.Trim().ToUpperInvariant();
        }

        GUI.backgroundColor = new Color(0.22f, 0.78f, 0.45f);
        if (GUI.Button(new Rect(x + 20f, topY + 130f, width - 40f, 36f), busy ? "JOINING..." : "JOIN ONLINE GAME"))
        {
            NetworkPrefabBootstrapper.EnsureAllPrefabsRegistered();
            _ = RelayManager.StartClientWithRelayAsync(relayJoinCode);
        }
        GUI.backgroundColor = Color.white;

        GUIStyle toggleStyle = new GUIStyle(GUI.skin.toggle)
        {
            fontSize = 10,
            wordWrap = true
        };
        toggleStyle.normal.textColor = new Color(0.68f, 0.78f, 0.88f);
        RelayManager.UseDtlsEncryption = GUI.Toggle(
            new Rect(x + 20f, topY + 174f, width - 40f, 26f),
            RelayManager.UseDtlsEncryption,
            " Use DTLS Encryption (keep OFF for maximum router compatibility)",
            toggleStyle
        );

        if (RelayManager.HasError)
        {
            GUI.backgroundColor = new Color(0.2f, 0.85f, 0.4f);
            if (GUI.Button(new Rect(x + 20f, topY + 204f, width - 40f, 28f), "SWITCH TO LOCAL (LAN) MODE"))
            {
                currentMode = ConnectionMode.LocalLan;
            }
            GUI.backgroundColor = Color.white;
        }

        GUI.enabled = true;
    }

    private void DrawLanMode(float x, float y, float width)
    {
        GUIStyle descStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            alignment = TextAnchor.MiddleCenter,
            wordWrap = true
        };
        descStyle.normal.textColor = new Color(0.75f, 0.85f, 0.92f);
        string lanDesc = "Direct IP connection for Same Wi-Fi LAN, Localhost, or Radmin VPN (Port 7777).";
        float descH = GameHUD.MeasureWrappedHeight(lanDesc, descStyle, width, 24f, 4f);
        GUI.Label(new Rect(x, y, width, descH), lanDesc, descStyle);

        float topY = y + descH + 6f;

        GUI.backgroundColor = new Color(0.20f, 0.74f, 0.94f);
        if (GUI.Button(new Rect(x + 20f, topY, width - 40f, 38f), "HOST LOCAL GAME"))
        {
            StartSoloOrLanHost();
        }
        GUI.backgroundColor = Color.white;

        DrawRect(new Rect(x + 12f, topY + 50f, width - 24f, 1f), new Color(0.25f, 0.36f, 0.46f, 0.65f));

        GUIStyle joinLabelStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            wordWrap = false
        };
        joinLabelStyle.normal.textColor = Color.white;
        GUI.Label(new Rect(x, topY + 62f, width, 20f), "Host IP Address (e.g. 127.0.0.1 or Radmin IP):", joinLabelStyle);

        GUIStyle ipFieldStyle = new GUIStyle(GUI.skin.textField)
        {
            fontSize = 14,
            alignment = TextAnchor.MiddleCenter
        };
        lanAddress = GUI.TextField(new Rect(x + width * 0.16f, topY + 88f, width * 0.68f, 30f), lanAddress, 64, ipFieldStyle);

        GUI.backgroundColor = new Color(0.22f, 0.78f, 0.45f);
        if (GUI.Button(new Rect(x + 20f, topY + 130f, width - 40f, 36f), "JOIN LOCAL GAME"))
        {
            NetworkPrefabBootstrapper.EnsureAllPrefabsRegistered();
            UnityTransport transport = NetworkManager.Singleton.GetComponent<UnityTransport>();
            if (transport != null)
            {
                string targetIp = string.IsNullOrWhiteSpace(lanAddress) ? "127.0.0.1" : lanAddress.Trim();
                transport.SetConnectionData(targetIp, 7777);
            }

            NetworkManager.Singleton.StartClient();
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }
        GUI.backgroundColor = Color.white;
    }

    private void StartSoloOrLanHost()
    {
        if (NetworkManager.Singleton == null)
        {
            return;
        }

        NetworkPrefabBootstrapper.EnsureAllPrefabsRegistered();
        UnityTransport transport = NetworkManager.Singleton.GetComponent<UnityTransport>();
        if (transport != null)
        {
            transport.SetConnectionData("127.0.0.1", 7777, "0.0.0.0");
        }

        NetworkManager.Singleton.StartHost();
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
    }

    private void DrawControlsPanel(Rect panel)
    {
        float pad = 22f;
        float x = panel.x + pad;
        float w = panel.width - pad * 2f;
        float y = panel.y + 18f;

        DrawSectionHeader(x, y, w, "FIELD CONTROLS");
        y += 34f;

        float colW = (w - 14f) * 0.5f;
        float rowH = 30f;

        DrawKeybindRow(new Rect(x, y, colW, rowH), "WASD", "Move");
        DrawKeybindRow(new Rect(x + colW + 14f, y, colW, rowH), "LEFT CLICK", "Fire / Use Item / Flashlight");
        y += rowH + 6f;

        DrawKeybindRow(new Rect(x, y, colW, rowH), "LEFT SHIFT", "Sprint");
        DrawKeybindRow(new Rect(x + colW + 14f, y, colW, rowH), "R", "Reload Magazine");
        y += rowH + 6f;

        DrawKeybindRow(new Rect(x, y, colW, rowH), "SPACE", "Jump");
        DrawKeybindRow(new Rect(x + colW + 14f, y, colW, rowH), "E", "Interact / Loot / Grab");
        y += rowH + 6f;

        DrawKeybindRow(new Rect(x, y, colW, rowH), "TAB", "Swap Left / Right Hands");
        DrawKeybindRow(new Rect(x + colW + 14f, y, colW, rowH), "RIGHT CLICK", "Throw Grabbed Prop");
        y += rowH + 6f;

        DrawKeybindRow(new Rect(x, y, colW, rowH), "1 / 2", "Target Left / Right Hand");
        DrawKeybindRow(new Rect(x + colW + 14f, y, colW, rowH), "Q", "Drop Targeted Item");
        y += rowH + 6f;

        DrawKeybindRow(new Rect(x, y, colW, rowH), "F", "Ready Up (Bunker)");
        DrawKeybindRow(new Rect(x + colW + 14f, y, colW, rowH), "ESC", "Pause / Leave Menu");
    }

    private void DrawKeybindRow(Rect rect, string keyLabel, string actionText)
    {
        DrawPanel(rect, new Color(0.06f, 0.08f, 0.11f, 0.9f), new Color(0.16f, 0.28f, 0.38f, 0.65f));

        GUIStyle keyStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter
        };
        keyStyle.normal.textColor = new Color(1f, 0.82f, 0.24f);

        float keyW = Mathf.Min(96f, rect.width * 0.42f);
        DrawRect(new Rect(rect.x + 2f, rect.y + 2f, keyW, rect.height - 4f), new Color(0.11f, 0.15f, 0.21f, 0.95f));
        GUI.Label(new Rect(rect.x + 2f, rect.y, keyW, rect.height), keyLabel, keyStyle);

        GUIStyle actStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            alignment = TextAnchor.MiddleLeft
        };
        actStyle.normal.textColor = new Color(0.86f, 0.92f, 0.96f);
        GUI.Label(new Rect(rect.x + keyW + 10f, rect.y, rect.width - keyW - 14f, rect.height), actionText, actStyle);
    }

    private void DrawSettingsPanel(Rect panel)
    {
        float pad = 22f;
        float x = panel.x + pad;
        float w = panel.width - pad * 2f;
        float y = panel.y + 18f;

        DrawSectionHeader(x, y, w, "SYSTEM SETTINGS");
        GameSettings.DrawSettingsControls(new Rect(x, y + 34f, w, panel.height - 56f));
    }

    private void DrawSectionHeader(float x, float y, float w, string title)
    {
        GUIStyle style = new GUIStyle(GUI.skin.label)
        {
            fontSize = 14,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleLeft
        };
        style.normal.textColor = new Color(0.25f, 0.88f, 1f);
        GUI.Label(new Rect(x, y, w, 22f), title, style);
        DrawRect(new Rect(x, y + 24f, w, 1.5f), new Color(0.22f, 0.65f, 0.86f, 0.65f));
    }

    private void DrawStatusMessage(float x, float y, float width)
    {
        string status = RelayManager.StatusMessage;
        bool hasStatus = !string.IsNullOrEmpty(status);

        GUIStyle leftStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            alignment = TextAnchor.MiddleLeft
        };
        leftStyle.normal.textColor = new Color(0.54f, 0.64f, 0.74f);
        GUI.Label(new Rect(x, y, width * 0.45f, 24f), "ABNORMALITY CONTAINMENT CORP.", leftStyle);

        GUIStyle statusStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            alignment = TextAnchor.MiddleRight,
            fontStyle = FontStyle.Bold
        };

        if (hasStatus)
        {
            statusStyle.normal.textColor = RelayManager.HasError
                ? new Color(1f, 0.35f, 0.35f)
                : new Color(0.35f, 0.95f, 0.45f);
            GUI.Label(new Rect(x + width * 0.35f, y, width * 0.65f, 24f), status, statusStyle);
        }
        else
        {
            statusStyle.normal.textColor = new Color(0.60f, 0.72f, 0.82f);
            string hint = currentPage == MenuPage.Home ? "Select PLAY SOLO or MULTIPLAYER to deploy" : "[ESC] Back to Briefing";
            GUI.Label(new Rect(x + width * 0.35f, y, width * 0.65f, 24f), hint, statusStyle);
        }
    }

    private void InitTexture()
    {
        if (boxTexture == null)
        {
            boxTexture = new Texture2D(1, 1);
            boxTexture.SetPixel(0, 0, Color.white);
            boxTexture.Apply();
        }
    }

    private void DrawPanel(Rect rect, Color fillColor, Color borderColor)
    {
        DrawRect(new Rect(rect.x - 1.5f, rect.y - 1.5f, rect.width + 3f, rect.height + 3f), borderColor);
        DrawRect(rect, fillColor);
    }

    private void DrawRect(Rect rect, Color color)
    {
        InitTexture();
        Color prev = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(rect, boxTexture);
        GUI.color = prev;
    }
}
