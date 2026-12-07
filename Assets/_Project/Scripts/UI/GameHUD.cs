using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// All-in-one game HUD using OnGUI (no Canvas setup needed).
/// Displays: lobby staging status & mutual ready system, countdown timer, health,
/// run earnings vs persistent bank savings, crosshair, extraction status, and all-player scoreboards.
/// </summary>
public class GameHUD : MonoBehaviour
{
    private struct ExtractedRecord
    {
        public int bankedAmount;
        public int totalBank;
        public int carriedScrapValue;
        public int carriedItemCount;
    }

    private int roundOverPadLootCount = 0;
    private int roundOverPadLootValue = 0;

    private GUIStyle timerStyle;
    private GUIStyle healthStyle;
    private GUIStyle moneyStyle;
    private GUIStyle stateStyle;
    private GUIStyle subStateStyle;
    private GUIStyle infoStyle;
    private GUIStyle crosshairStyle;
    private GUIStyle scoreBoardStyle;
    private GUIStyle extractedBannerStyle;
    private GUIStyle healthBarTextStyle;
    private GUIStyle enemyBarTextStyle;
    private bool stylesInitialized;
    private Texture2D solidTexture;
    private bool isRoundOverSummaryActive = false;

    /// <summary>
    /// Measures the exact wrapped pixel height needed for a string rendered inside maxWidth,
    /// preventing 2-line strings from getting sliced vertically inside fixed-height IMGUI Rects.
    /// </summary>
    public static float MeasureWrappedHeight(string text, GUIStyle style, float maxWidth, float minHeight = 18f, float paddingY = 4f)
    {
        if (style == null)
        {
            return minHeight;
        }

        float measured = style.CalcHeight(new GUIContent(text ?? string.Empty), Mathf.Max(24f, maxWidth)) + paddingY;
        return Mathf.Max(minHeight, measured);
    }

    /// <summary>
    /// Computes an exact centered Rect for an IMGUI prompt/banner that scales horizontally up to maxWidth
    /// and expands vertically if the text wraps onto multiple lines.
    /// </summary>
    public static Rect ComputeCenteredBoxRect(string text, GUIStyle style, float minWidth, float topY, float paddingX = 28f, float paddingY = 12f, float minHeight = 34f)
    {
        float maxAvailableW = Mathf.Max(minWidth, Screen.width - 40f);
        bool prevWrap = style.wordWrap;
        style.wordWrap = false;
        float singleLineW = style.CalcSize(new GUIContent(text ?? string.Empty)).x + paddingX;
        style.wordWrap = true;

        float boxW = Mathf.Clamp(singleLineW, minWidth, maxAvailableW);
        float textH = style.CalcHeight(new GUIContent(text ?? string.Empty), Mathf.Max(24f, boxW - paddingX * 0.5f));
        float boxH = Mathf.Max(minHeight, textH + paddingY);
        style.wordWrap = prevWrap;

        return new Rect((Screen.width - boxW) * 0.5f, topY, boxW, boxH);
    }

    // Quota celebration banner state
    private static float quotaCelebrationTimer = 0f;
    private static ulong quotaCelebrationClientId;
    private static int quotaCelebrationPointsAdded;
    private static int quotaCelebrationTotalPoints;
    private static int quotaCelebrationNextTarget;
    private static int quotaCelebrationDays = 3;
    private static bool isQuotaAlert = false;
    private static string quotaBannerTitle = "";
    private static string quotaBannerSubtitle = "";

    public static void TriggerCrewQuotaCelebration(int pointsAdded, int totalPoints, int nextTarget, int days)
    {
        isQuotaAlert = false;
        quotaCelebrationPointsAdded = pointsAdded;
        quotaCelebrationTotalPoints = totalPoints;
        quotaCelebrationNextTarget = nextTarget;
        quotaCelebrationDays = days;
        quotaBannerTitle = "★ CREW PROFIT QUOTA MET! ★";
        quotaBannerSubtitle = $"+{pointsAdded} PRESTIGE POINT! (Total: {totalPoints} PTS)  |  Next Target: ${nextTarget} ({days} Dives Left)";
        quotaCelebrationTimer = 5.0f;
    }

    public static void TriggerQuotaDeadlineFailed(int penaltyDeducted, int remainingCredits, int nextTarget)
    {
        isQuotaAlert = true;
        quotaCelebrationPointsAdded = 0;
        quotaCelebrationTotalPoints = 0;
        quotaCelebrationNextTarget = nextTarget;
        quotaCelebrationDays = 3;
        quotaBannerTitle = "⚠ QUOTA DEADLINE EXPIRED! ⚠";
        quotaBannerSubtitle = $"Disciplinary Fine: -${penaltyDeducted} Crew Funds (Balance: ${remainingCredits}) | Reset to Tier 1: ${nextTarget} (3 Days)";
        quotaCelebrationTimer = 5.0f;
    }

    public static void TriggerQuotaCelebration(ulong clientId, int pointsAdded, int totalPoints, int nextTarget)
    {
        TriggerCrewQuotaCelebration(pointsAdded, totalPoints, nextTarget, 3);
    }

    // Tracks which players escaped and their banked money (populated via RPC from GameManager)
    private readonly Dictionary<ulong, ExtractedRecord> extractedThisRound = new();
    private float fpsTimer = 0f;
    private int fpsFrameCount = 0;
    private int currentFps = 60;

    private void InitStyles()
    {
        if (stylesInitialized)
        {
            return;
        }

        timerStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 36,
            alignment = TextAnchor.UpperCenter,
            fontStyle = FontStyle.Bold,
            wordWrap = false
        };
        timerStyle.normal.textColor = Color.white;

        healthStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 24,
            alignment = TextAnchor.LowerLeft,
            fontStyle = FontStyle.Bold,
            wordWrap = false
        };
        healthStyle.normal.textColor = Color.green;

        moneyStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 18,
            alignment = TextAnchor.MiddleLeft,
            fontStyle = FontStyle.Bold,
            wordWrap = false
        };
        moneyStyle.normal.textColor = new Color(1f, 0.85f, 0f); // Gold

        stateStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 48,
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            wordWrap = true
        };

        subStateStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 26,
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            wordWrap = true
        };
        subStateStyle.normal.textColor = new Color(1f, 0.85f, 0f);

        infoStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 14,
            alignment = TextAnchor.LowerRight,
            wordWrap = false
        };
        infoStyle.normal.textColor = Color.gray;

        crosshairStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 24,
            alignment = TextAnchor.MiddleCenter,
            wordWrap = false
        };
        crosshairStyle.normal.textColor = Color.white;

        scoreBoardStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 17,
            alignment = TextAnchor.MiddleLeft,
            fontStyle = FontStyle.Bold,
            wordWrap = false
        };
        scoreBoardStyle.normal.textColor = Color.white;

        extractedBannerStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 32,
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            wordWrap = true
        };
        extractedBannerStyle.normal.textColor = new Color(0.2f, 1f, 0.2f);

        healthBarTextStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            wordWrap = false
        };
        healthBarTextStyle.normal.textColor = Color.white;

        enemyBarTextStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 10,
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            wordWrap = false
        };
        enemyBarTextStyle.normal.textColor = Color.white;

        stylesInitialized = true;
    }

    /// <summary>
    /// Shows the round over summary screen and frees cursor.
    /// </summary>
    public void ShowRoundOver()
    {
        isRoundOverSummaryActive = true;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    /// <summary>
    /// Called across network via GameManager ClientRpc when round starts, restarts, or returns to lobby.
    /// Wipes all stale round-over states, extraction statuses, and locks cursor for gameplay.
    /// </summary>
    public void ClearRoundState()
    {
        isRoundOverSummaryActive = false;
        extractedThisRound.Clear();
        roundOverPadLootCount = 0;
        roundOverPadLootValue = 0;
        if (InGameMenuUI.Instance == null || !InGameMenuUI.Instance.IsOpen)
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }
    }

    /// <summary>
    /// Stores the count and scrap value of floor items placed inside the extraction zone returned to the bunker.
    /// </summary>
    public void SetRoundOverPadLoot(int itemCount, int scrapValue)
    {
        roundOverPadLootCount = Mathf.Max(0, itemCount);
        roundOverPadLootValue = Mathf.Max(0, scrapValue);
    }

    /// <summary>
    /// Called by GameManager RPC when a player successfully extracts.
    /// </summary>
    public void RegisterExtraction(ulong clientId, int bankedAmount, int totalBank, int carriedScrapValue = 0, int carriedItemCount = 0)
    {
        extractedThisRound[clientId] = new ExtractedRecord
        {
            bankedAmount = bankedAmount,
            totalBank = totalBank,
            carriedScrapValue = carriedScrapValue,
            carriedItemCount = carriedItemCount
        };
    }

    private void OnGUI()
    {
        InitStyles();

        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening)
        {
            return;
        }
        if (!NetworkManager.Singleton.IsClient && !NetworkManager.Singleton.IsServer)
        {
            return;
        }

        // When the InGameMenuUI (Pause / Leave menu) or Armory Shop is open, suppress HUD to prevent any visual overlap
        if (InGameMenuUI.Instance != null && InGameMenuUI.Instance.IsOpen)
        {
            return;
        }

        if (ArmoryShopUI.Instance != null && ArmoryShopUI.Instance.IsOpen)
        {
            return;
        }

        DrawCrosshair();
        DrawEnemyHealthBars();
        DrawLobbyHUD();
        DrawTimer();
        DrawHealth();
        DrawMoney();
        DrawQuotaHUD();
        DrawHotbar();
        DrawControlsHint();
        DrawConnectionInfo();
        DrawRoundState();
        DrawExtractionBanner();
        DrawScoreboard();
        DrawQuotaCelebration();
    }

    private void DrawLobbyHUD()
    {
        if (GameManager.Instance == null)
        {
            return;
        }

        if (GameManager.Instance.CurrentState.Value != GameManager.GameState.Lobby)
        {
            return;
        }

        GUIStyle lobbyTitleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 26,
            alignment = TextAnchor.UpperCenter,
            fontStyle = FontStyle.Bold,
            wordWrap = false
        };
        lobbyTitleStyle.normal.textColor = new Color(0.15f, 0.85f, 1f);

        Rect titleRect = new Rect(0f, 18f, Screen.width, 38f);
        GUI.Label(titleRect, "STAGING BUNKER // CONTRACTOR BASECAMP", lobbyTitleStyle);

        int ready = 0;
        int total = 1;
        float countdown = -1f;

        if (LobbyArea.Instance != null)
        {
            ready = LobbyArea.Instance.ReadyCount.Value;
            total = LobbyArea.Instance.TotalPlayers.Value;
            countdown = LobbyArea.Instance.DiveCountdown.Value;
        }
        else if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening && NetworkManager.Singleton.ConnectedClientsList != null)
        {
            total = NetworkManager.Singleton.ConnectedClientsList.Count;
        }

        PlayerController localPc = FindLocalPlayerController();
        bool isLocalReady = localPc != null && localPc.IsReadyToDive.Value;

        if (countdown > 0f)
        {
            GUIStyle countdownStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 26,
                alignment = TextAnchor.UpperCenter,
                fontStyle = FontStyle.Bold,
                wordWrap = false
            };
            countdownStyle.normal.textColor = new Color(0.2f, 1f, 0.3f);

            int sec = Mathf.CeilToInt(countdown);
            Rect countRect = new Rect(0f, 55f, Screen.width, 38f);
            GUI.Label(countRect, $"ALL SQUAD MEMBERS READY! DIVING IN {sec}s...", countdownStyle);
        }
        else
        {
            GUIStyle subStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 18,
                alignment = TextAnchor.UpperCenter,
                fontStyle = FontStyle.Bold,
                wordWrap = false
            };
            subStyle.normal.textColor = (ready >= total && total > 0) ? Color.green : new Color(1f, 0.85f, 0.2f);

            Rect statusRect = new Rect(0f, 55f, Screen.width, 30f);
            GUI.Label(statusRect, $"EXPEDITION READY: {ready} / {total} CONTRACTORS AGREED", subStyle);

            GUIStyle hintStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                alignment = TextAnchor.UpperCenter,
                wordWrap = true
            };
            hintStyle.normal.textColor = new Color(0.85f, 0.85f, 0.85f, 0.8f);

            float hintW = Mathf.Max(280f, Screen.width - 80f);
            string hintText = "Both contractors must step on the ELEVATOR PLATFORM or press [F] to agree";
            float hintH = MeasureWrappedHeight(hintText, hintStyle, hintW, 24f, 4f);
            Rect hintRect = new Rect((Screen.width - hintW) * 0.5f, 84f, hintW, hintH);
            GUI.Label(hintRect, hintText, hintStyle);
        }

        // Ready toggle button
        if (localPc != null)
        {
            string btnText = isLocalReady ? "YOU ARE READY ✓  (Press F to Cancel)" : "AGREE TO DIVE  (Press F or Step on Pad)";
            Color originalBg = GUI.backgroundColor;
            GUI.backgroundColor = isLocalReady ? new Color(0.2f, 0.8f, 0.3f) : new Color(0.9f, 0.7f, 0.1f);

            if (GUI.Button(new Rect(Screen.width / 2f - 180f, 115f, 360f, 38f), btnText))
            {
                localPc.SetReadyServerRpc(!isLocalReady);
            }

            // If Host, also offer a direct one-click "START EXPEDITION NOW" button
            if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer)
            {
                GUI.backgroundColor = new Color(0.15f, 0.85f, 1f);
                if (GUI.Button(new Rect(Screen.width / 2f - 180f, 160f, 360f, 32f), "START EXPEDITION NOW (HOST)"))
                {
                    if (GameManager.Instance != null)
                    {
                        GameManager.Instance.StartRound();
                    }
                }
            }

            GUI.backgroundColor = originalBg;
        }

        // Display shareable Relay Join Code in top-right corner while in the staging bunker
        if (RelayManager.IsRelayActive && !string.IsNullOrEmpty(RelayManager.CurrentJoinCode))
        {
            GUIStyle codeStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                alignment = TextAnchor.MiddleRight,
                fontStyle = FontStyle.Bold,
                wordWrap = false
            };
            codeStyle.normal.textColor = new Color(0.2f, 0.85f, 1f);
            GUI.Label(new Rect(Screen.width - 300f, 15f, 280f, 24f), $"RELAY CODE: {RelayManager.CurrentJoinCode}", codeStyle);

            if (GUI.Button(new Rect(Screen.width - 150f, 40f, 130f, 22f), "COPY JOIN CODE"))
            {
                GUIUtility.systemCopyBuffer = RelayManager.CurrentJoinCode;
            }
        }
    }

    private float GetControlsHintHeight()
    {
        GUIStyle hintStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            alignment = TextAnchor.MiddleCenter,
            wordWrap = true
        };
        float hintW = Mathf.Max(220f, Screen.width - 80f);
        string text = GetControlsHintText();
        return MeasureWrappedHeight(text, hintStyle, hintW, 22f, 4f);
    }

    private static string GetControlsHintText()
    {
        if (GameManager.Instance != null && GameManager.Instance.CurrentState.Value == GameManager.GameState.Lobby)
        {
            return "[WASD] Move  |  [Space] Jump  |  [TAB] Swap Hands  |  [1/2] Select  [Q] Drop  |  [L-Click] Use Right  |  [E] Interact  |  [F] Ready";
        }
        return "[WASD] Move  |  [Space] Jump  |  [TAB] Swap Hands  |  [1/2] Select  [Q] Drop  |  [L-Click] Use Right  |  [R] Reload RPG  |  [E] Grab  |  [R-Click] Throw";
    }

    private void DrawAboveHotbarStatus(string text, Color textColor, int fontSize, float bottomAnchorY)
    {
        GUIStyle statusStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = fontSize,
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            wordWrap = true
        };
        statusStyle.normal.textColor = textColor;

        float maxW = Mathf.Clamp(Screen.width - 40f, 260f, 820f);
        float labelH = MeasureWrappedHeight(text, statusStyle, maxW, 20f, 4f);
        float labelX = (Screen.width - maxW) * 0.5f;
        float labelY = bottomAnchorY - labelH;
        GUI.Label(new Rect(labelX, labelY, maxW, labelH), text, statusStyle);
    }

    private void DrawHotbar()
    {
        PlayerInventory inventory = FindLocalPlayerInventory();
        if (inventory == null)
        {
            return;
        }

        float slotW = 88f;
        float slotH = 62f;
        float centerGap = 52f;
        float totalWidth = slotW * 2f + centerGap;

        float startX = (Screen.width - totalWidth) * 0.5f;
        float hintH = GetControlsHintHeight();
        float startY = Mathf.Min(Screen.height - 96f, Screen.height - hintH - slotH - 12f);

        int selectedDropSlot = inventory.SelectedSlotIndex.Value;

        // Draw Right Hand (usable) item status & reload bar centered above the hand slots
        ItemData activeItem = inventory.GetRightHandItem();
        ItemData leftItem = inventory.GetLeftHandItem();
        string activeName = activeItem != null ? activeItem.DisplayName.ToUpper() : "RIGHT HAND EMPTY";
        Color activeColor = activeItem != null ? activeItem.SlotColor : new Color(0.75f, 0.75f, 0.75f);

        PlayerRangedCombat rangedCombat = FindLocalPlayerRangedCombat();
        bool canDualHandReload = rangedCombat != null && rangedCombat.CanReloadRpgWithHeldRocket();

        if (rangedCombat != null && rangedCombat.IsReloading)
        {
            float barW = 160f;
            float barH = 5f;
            float barX = (Screen.width - barW) * 0.5f;
            float barY = startY - 12f;
            float fillPct = rangedCombat.ReloadProgress;

            DrawSolidRect(new Rect(barX - 1f, barY - 1f, barW + 2f, barH + 2f), new Color(0.05f, 0.05f, 0.05f, 0.85f));
            DrawSolidRect(new Rect(barX, barY, barW, barH), new Color(0.2f, 0.2f, 0.2f, 0.65f));
            DrawSolidRect(new Rect(barX, barY, barW * fillPct, barH), new Color(1f, 0.85f, 0.2f));

            DrawAboveHotbarStatus($"[ LOADING ROCKET INTO RPG... {Mathf.RoundToInt(fillPct * 100f)}% ]", new Color(1f, 0.85f, 0.2f), 11, barY - 2f);
        }
        else if (activeItem != null && activeItem.Type == ItemType.RangedWeapon && rangedCombat != null)
        {
            if (rangedCombat.CurrentAmmo == 0)
            {
                string emptyPrompt = canDualHandReload
                    ? $"[ {activeName}  -  EXPENDED  |  PRESS [R] TO LOAD ROCKET ]"
                    : $"[ {activeName}  -  EXPENDED (NEED ROCKET IN OTHER HAND) ]";
                Color promptColor = canDualHandReload ? new Color(1f, 0.82f, 0.25f) : new Color(1f, 0.25f, 0.25f);
                DrawAboveHotbarStatus(emptyPrompt, promptColor, 12, startY - 4f);
            }
            else
            {
                string ammoLabel;
                if (activeItem.ItemId == "rpg")
                {
                    ammoLabel = rangedCombat.IsInLobby
                        ? $"[ {activeName}  |  AMMO: INFINITE (LOBBY)  •  1 Shot in Dungeon ]"
                        : $"[ {activeName}  |  AMMO: {rangedCombat.CurrentAmmo}/{rangedCombat.MaxAmmo} ]";
                }
                else
                {
                    ammoLabel = $"[ {activeName}  |  AMMO: {rangedCombat.CurrentAmmo}/{rangedCombat.MaxAmmo} ]";
                }
                DrawAboveHotbarStatus(ammoLabel, activeColor, 12, startY - 4f);
            }
        }
        else if (activeItem != null && activeItem.ItemId == "rpg_rocket")
        {
            string rocketPrompt = canDualHandReload
                ? $"[ {activeName}  |  PRESS [R] OR [L-CLICK] TO LOAD RPG ]"
                : $"[ {activeName}  |  HOLD EXPENDED RPG IN OTHER HAND TO RELOAD ]";
            Color rocketColor = canDualHandReload ? new Color(0.35f, 1f, 0.55f) : activeColor;
            DrawAboveHotbarStatus(rocketPrompt, rocketColor, 12, startY - 4f);
        }
        else if (activeItem != null && activeItem.Type == ItemType.Consumable)
        {
            DrawAboveHotbarStatus($"[ {activeName}  |  [L-Click] Heal +50 HP ]", activeColor, 12, startY - 4f);
        }
        else if (activeItem != null && activeItem.ItemId == "flashlight")
        {
            string state = inventory.IsFlashlightShining ? "ON" : "OFF";
            DrawAboveHotbarStatus($"[ {activeName} ({state})  |  [L-Click] Toggle Beam ]", activeColor, 12, startY - 4f);
        }
        else if (activeItem != null && activeItem.ItemId == PlacedLandmine.LandmineItemId)
        {
            DrawAboveHotbarStatus($"[ {activeName}  |  [L-Click] Arm & Plant on Floor ]", activeColor, 12, startY - 4f);
        }
        else if (activeItem != null && activeItem.Type == ItemType.Scrap)
        {
            InventorySlot rightSlot = inventory.GetRightHandSlot();
            int totalVal = activeItem.BuyPrice * Mathf.Max(1, rightSlot.count);
            DrawAboveHotbarStatus($"[ {activeName}  |  SALVAGE VALUE: ${totalVal}  (Sell at Shop) ]", activeColor, 12, startY - 4f);
        }
        else if (leftItem != null)
        {
            DrawAboveHotbarStatus($"[ RIGHT HAND EMPTY  —  Press TAB to swap {leftItem.DisplayName} ]", new Color(0.82f, 0.90f, 1f), 12, startY - 4f);
        }
        else
        {
            DrawAboveHotbarStatus("[ BOTH HANDS EMPTY ]", activeColor, 13, startY - 4f);
        }

        GUIStyle handHeaderStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 10,
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            wordWrap = false
        };

        GUIStyle itemNameStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 10,
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            wordWrap = false
        };

        GUIStyle countStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 10,
            alignment = TextAnchor.LowerRight,
            fontStyle = FontStyle.Bold,
            wordWrap = false
        };
        countStyle.normal.textColor = Color.yellow;

        int[] handOrder = { PlayerInventory.LeftHandSlotIndex, PlayerInventory.RightHandSlotIndex };
        for (int idx = 0; idx < handOrder.Length; idx++)
        {
            int slotIndex = handOrder[idx];
            bool isRightHand = (slotIndex == PlayerInventory.RightHandSlotIndex);
            bool isDropSelected = (slotIndex == selectedDropSlot);

            float x = isRightHand ? (startX + slotW + centerGap) : startX;
            float y = startY;
            Rect slotRect = new Rect(x, y, slotW, slotH);

            if (isDropSelected)
            {
                DrawSolidRect(new Rect(x - 3f, y - 3f, slotW + 6f, slotH + 6f), new Color(1f, 0.85f, 0.2f, 0.95f));
                DrawSolidRect(slotRect, new Color(0.20f, 0.20f, 0.22f, 0.92f));
            }
            else if (isRightHand)
            {
                DrawSolidRect(new Rect(x - 2f, y - 2f, slotW + 4f, slotH + 4f), new Color(0.35f, 0.72f, 0.45f, 0.85f));
                DrawSolidRect(slotRect, new Color(0.15f, 0.16f, 0.16f, 0.85f));
            }
            else
            {
                DrawSolidRect(new Rect(x - 1f, y - 1f, slotW + 2f, slotH + 2f), new Color(0.10f, 0.12f, 0.16f, 0.85f));
                DrawSolidRect(slotRect, new Color(0.13f, 0.14f, 0.17f, 0.80f));
            }

            // Top role strip distinguishing Hold-only Left Hand vs Usable Right Hand
            Color headerBg = isRightHand ? new Color(0.18f, 0.42f, 0.25f, 0.9f) : new Color(0.18f, 0.22f, 0.30f, 0.85f);
            DrawSolidRect(new Rect(x, y, slotW, 16f), headerBg);
            handHeaderStyle.normal.textColor = isRightHand ? new Color(0.75f, 1f, 0.78f) : new Color(0.78f, 0.86f, 0.98f);
            string headerLabel = isRightHand ? "[2] RIGHT • USE" : "[1] LEFT • HOLD";
            GUI.Label(new Rect(x, y, slotW, 16f), headerLabel, handHeaderStyle);

            InventorySlot slot = inventory.GetSlot(slotIndex);
            if (!slot.IsEmpty)
            {
                ItemData item = ItemRegistry.GetItem(slot.itemId.ToString());
                if (item != null)
                {
                    float iconSize = 18f;
                    Rect iconRect = new Rect(x + (slotW - iconSize) * 0.5f, y + 21f, iconSize, iconSize);
                    DrawSolidRect(iconRect, item.SlotColor);

                    string shortName = item.DisplayName.Length > 11 ? item.DisplayName.Substring(0, 10) + "." : item.DisplayName;
                    itemNameStyle.normal.textColor = Color.white;
                    GUI.Label(new Rect(x + 2f, y + 41f, slotW - 4f, 18f), shortName, itemNameStyle);

                    if (item.Type == ItemType.RangedWeapon)
                    {
                        int maxSlotAmmo = ItemRegistry.GetDefaultWeaponAmmo(item.ItemId);
                        bool inLobby = GameManager.Instance == null || GameManager.Instance.CurrentState.Value == GameManager.GameState.Lobby;
                        int shownAmmo = (item.ItemId == "rpg" && inLobby) ? maxSlotAmmo : slot.ammo;
                        countStyle.normal.textColor = shownAmmo <= 0 ? new Color(1f, 0.3f, 0.3f) : new Color(0.95f, 0.95f, 0.85f);
                        GUI.Label(new Rect(x, y, slotW - 4f, slotH - 2f), $"{shownAmmo}/{maxSlotAmmo}", countStyle);
                    }
                    else if (slot.count > 1)
                    {
                        countStyle.normal.textColor = Color.white;
                        GUI.Label(new Rect(x, y, slotW - 4f, slotH - 2f), $"x{slot.count}", countStyle);
                    }
                }
            }
            else
            {
                itemNameStyle.normal.textColor = new Color(0.75f, 0.75f, 0.75f, 0.55f);
                GUI.Label(new Rect(x, y + 27f, slotW, 20f), "Empty", itemNameStyle);
            }
        }

        // Center [TAB] Swap Hands badge
        Rect swapPill = new Rect(startX + slotW + 5f, startY + 14f, centerGap - 10f, 34f);
        DrawSolidRect(new Rect(swapPill.x - 1f, swapPill.y - 1f, swapPill.width + 2f, swapPill.height + 2f), new Color(0.28f, 0.32f, 0.38f, 0.85f));
        DrawSolidRect(swapPill, new Color(0.11f, 0.13f, 0.16f, 0.9f));
        handHeaderStyle.normal.textColor = new Color(0.92f, 0.95f, 1f);
        GUI.Label(swapPill, "⇄\nTAB", handHeaderStyle);
    }

    private void DrawControlsHint()
    {
        GUIStyle hintStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            alignment = TextAnchor.MiddleCenter,
            wordWrap = true
        };
        hintStyle.normal.textColor = new Color(0.9f, 0.9f, 0.9f, 0.75f);

        float hintW = Mathf.Max(220f, Screen.width - 80f);
        string hintText = GetControlsHintText();
        float hintH = MeasureWrappedHeight(hintText, hintStyle, hintW, 22f, 4f);
        Rect rect = new Rect((Screen.width - hintW) * 0.5f, Screen.height - hintH - 4f, hintW, hintH);
        GUI.Label(rect, hintText, hintStyle);
    }

    private void DrawCrosshair()
    {
        PlayerRangedCombat ranged = FindLocalPlayerRangedCombat();
        Color crossColor = Color.white;
        string crossChar = "+";

        if (ranged != null && ranged.IsReloading)
        {
            crossColor = new Color(1f, 0.85f, 0.2f, 0.9f);
            crossChar = "⟳";
        }
        else if (ranged != null && ranged.IsHoldingRangedWeapon)
        {
            if (ranged.CurrentAmmo == 0)
            {
                crossColor = new Color(1f, 0.25f, 0.2f, 0.9f);
                crossChar = "!";
            }
            else
            {
                crossColor = new Color(0.2f, 1f, 0.45f, 0.95f);
                crossChar = "+";
            }
        }

        crosshairStyle.normal.textColor = crossColor;
        Rect rect = new Rect(Screen.width / 2f - 15f, Screen.height / 2f - 15f, 30f, 30f);
        GUI.Label(rect, crossChar, crosshairStyle);

        // Under crosshair: Draw slim reload indicator when loading a warhead into RPG
        if (ranged != null && ranged.IsReloading)
        {
            float fillPct = ranged.ReloadProgress;
            float barW = 28f;
            float barH = 3f;
            float barX = Screen.width / 2f - barW * 0.5f;
            float barY = Screen.height / 2f + 16f;

            DrawSolidRect(new Rect(barX - 1f, barY - 1f, barW + 2f, barH + 2f), new Color(0.05f, 0.05f, 0.05f, 0.8f));
            DrawSolidRect(new Rect(barX, barY, barW, barH), new Color(0.2f, 0.2f, 0.2f, 0.6f));
            DrawSolidRect(new Rect(barX, barY, barW * fillPct, barH), new Color(1f, 0.85f, 0.2f));
        }
    }

    private void DrawTimer()
    {
        if (GameManager.Instance == null)
        {
            return;
        }

        float timer = GameManager.Instance.RoundTimer.Value;
        GameManager.GameState state = GameManager.Instance.CurrentState.Value;

        if (state != GameManager.GameState.Playing)
        {
            return;
        }

        int minutes = Mathf.FloorToInt(timer / 60f);
        int seconds = Mathf.FloorToInt(timer % 60f);

        timerStyle.normal.textColor = timer <= 30f ? Color.red : Color.white;

        Rect rect = new Rect(Screen.width / 2f - 100f, 15f, 200f, 50f);
        GUI.Label(rect, $"{minutes:00}:{seconds:00}", timerStyle);
    }

    private void DrawHealth()
    {
        PlayerHealth localHealth = FindLocalPlayerHealth();
        if (localHealth == null)
        {
            return;
        }

        int hp = Mathf.Max(0, localHealth.CurrentHealth.Value);
        int maxHp = localHealth.MaxHealth > 0 ? localHealth.MaxHealth : 100;
        float pct = Mathf.Clamp01((float)hp / maxHp);

        float barX = 20f;
        float barY = Screen.height - 54f;
        float barW = 220f;
        float barH = 20f;

        // Outer dark border
        DrawSolidRect(new Rect(barX - 2f, barY - 2f, barW + 4f, barH + 4f), new Color(0.08f, 0.08f, 0.08f, 0.9f));

        // Background track
        DrawSolidRect(new Rect(barX, barY, barW, barH), new Color(0.2f, 0.2f, 0.2f, 0.75f));

        // Health fill lerp (Green when high, Yellow when mid, Red when low)
        Color fillColor;
        if (pct > 0.5f)
        {
            fillColor = Color.Lerp(new Color(1f, 0.85f, 0.1f), new Color(0.2f, 0.85f, 0.25f), (pct - 0.5f) * 2f);
        }
        else
        {
            fillColor = Color.Lerp(new Color(0.9f, 0.15f, 0.15f), new Color(1f, 0.85f, 0.1f), pct * 2f);
        }

        if (pct > 0f)
        {
            DrawSolidRect(new Rect(barX, barY, barW * pct, barH), fillColor);
        }

        // Text overlay
        if (localHealth.IsDead.Value)
        {
            healthBarTextStyle.normal.textColor = new Color(1f, 0.4f, 0.4f);
            GUI.Label(new Rect(barX, barY - 1f, barW, barH), "DEAD - RESPAWNING...", healthBarTextStyle);
        }
        else
        {
            healthBarTextStyle.normal.textColor = Color.white;
            GUI.Label(new Rect(barX, barY - 1f, barW, barH), $"HP  {hp} / {maxHp}", healthBarTextStyle);
        }
    }

    private void DrawEnemyHealthBars()
    {
        if (GameManager.Instance == null || GameManager.Instance.CurrentState.Value != GameManager.GameState.Playing)
        {
            return;
        }

        Camera cam = GetActivePlayerCamera();
        if (cam == null)
        {
            return;
        }

        float maxDistance = 14f;
        float fadeStartDist = 10f;

        for (int i = EnemyHealth.ActiveEnemies.Count - 1; i >= 0; i--)
        {
            EnemyHealth enemy = EnemyHealth.ActiveEnemies[i];
            if (enemy == null)
            {
                EnemyHealth.ActiveEnemies.RemoveAt(i);
                continue;
            }

            if (enemy.IsDead.Value)
            {
                continue;
            }

            // Determine world position above enemy head from combined fitted collider bounds
            Vector3 headWorldPos = enemy.transform.position + Vector3.up * 2.35f;
            CharacterMeshCollider enemyCmc = enemy.GetComponent<CharacterMeshCollider>();
            if (enemyCmc != null && enemyCmc.TryGetCombinedWorldBounds(out Bounds combinedBounds))
            {
                headWorldPos = new Vector3(combinedBounds.center.x, combinedBounds.max.y + 0.35f, combinedBounds.center.z);
            }
            else
            {
                Collider enemyCol = enemy.GetComponent<Collider>() ?? enemy.GetComponentInChildren<Collider>();
                if (enemyCol != null)
                {
                    headWorldPos = enemyCol.bounds.center + Vector3.up * (enemyCol.bounds.extents.y + 0.35f);
                }
            }

            Vector3 camPos = cam.transform.position;
            Vector3 toEnemy = headWorldPos - camPos;
            float dist = toEnemy.magnitude;

            if (dist > maxDistance || dist < 0.1f)
            {
                continue;
            }

            // Camera frustum check (in front of camera)
            Vector3 screenPos = cam.WorldToScreenPoint(headWorldPos);
            if (screenPos.z <= 0.2f)
            {
                continue;
            }

            // Line-of-sight raycast to ensure bars aren't visible through dungeon walls
            float rayTestDist = dist - 0.4f;
            if (rayTestDist > 0.2f)
            {
                Vector3 rayOrigin = camPos + toEnemy.normalized * 0.3f;
                RaycastHit[] hits = Physics.RaycastAll(rayOrigin, toEnemy.normalized, rayTestDist, ~0, QueryTriggerInteraction.Ignore);
                System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

                bool blocked = false;
                PlayerController localPc = FindLocalPlayerController();
                for (int h = 0; h < hits.Length; h++)
                {
                    RaycastHit hit = hits[h];
                    if (hit.transform == enemy.transform || hit.transform.IsChildOf(enemy.transform))
                    {
                        break;
                    }

                    if (localPc != null && (hit.transform == localPc.transform || hit.transform.IsChildOf(localPc.transform)))
                    {
                        continue;
                    }

                    blocked = true;
                    break;
                }

                if (blocked)
                {
                    continue;
                }
            }

            // Fade alpha based on distance (solid up to fadeStartDist, fading out to maxDistance)
            float alpha = 1f;
            if (dist > fadeStartDist)
            {
                alpha = Mathf.Clamp01((maxDistance - dist) / (maxDistance - fadeStartDist));
            }

            if (alpha <= 0.02f)
            {
                continue;
            }

            // Convert screen position to GUI coordinates
            float guiX = screenPos.x;
            float guiY = Screen.height - screenPos.y;

            if (guiX < -80f || guiX > Screen.width + 80f || guiY < -50f || guiY > Screen.height + 50f)
            {
                continue;
            }

            int enemyHp = Mathf.Max(0, enemy.CurrentHealth.Value);
            int enemyMaxHp = enemy.MaxHealth > 0 ? enemy.MaxHealth : 50;
            float pct = Mathf.Clamp01((float)enemyHp / enemyMaxHp);

            float barW = 68f;
            float barH = 7f;
            float barX = guiX - barW * 0.5f;
            float barY = guiY - barH * 0.5f;

            // Border & background track
            DrawSolidRect(new Rect(barX - 1f, barY - 1f, barW + 2f, barH + 2f), new Color(0.05f, 0.05f, 0.05f, 0.85f * alpha));
            DrawSolidRect(new Rect(barX, barY, barW, barH), new Color(0.2f, 0.2f, 0.2f, 0.7f * alpha));

            // Fill color (red to yellow to green)
            Color fillColor;
            if (pct > 0.5f)
            {
                fillColor = Color.Lerp(Color.yellow, new Color(0.25f, 0.85f, 0.25f), (pct - 0.5f) * 2f);
            }
            else
            {
                fillColor = Color.Lerp(new Color(0.9f, 0.15f, 0.15f), Color.yellow, pct * 2f);
            }
            fillColor.a *= alpha;

            if (pct > 0f)
            {
                DrawSolidRect(new Rect(barX, barY, barW * pct, barH), fillColor);
            }

            // Enemy name above the floating bar
            string enemyName = enemy.DisplayName;
            GUIStyle enemyNameStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                alignment = TextAnchor.LowerCenter,
                fontStyle = FontStyle.Bold,
                wordWrap = false
            };
            enemyNameStyle.normal.textColor = new Color(1f, 1f, 1f, 0.95f * alpha);
            GUI.Label(new Rect(guiX - 130f, barY - 19f, 260f, 18f), enemyName, enemyNameStyle);

            // HP numbers below the floating bar
            enemyBarTextStyle.normal.textColor = new Color(0.9f, 0.9f, 0.9f, 0.85f * alpha);
            GUI.Label(new Rect(barX - 30f, barY + barH + 1f, barW + 60f, 15f), $"{enemyHp} / {enemyMaxHp}", enemyBarTextStyle);
        }
    }

    private Camera GetActivePlayerCamera()
    {
        PlayerController pc = FindLocalPlayerController();
        if (pc != null)
        {
            Camera playerCam = pc.GetComponentInChildren<Camera>();
            if (playerCam != null && playerCam.isActiveAndEnabled)
            {
                return playerCam;
            }
        }

        Camera main = Camera.main;
        if (main != null && main.isActiveAndEnabled)
        {
            return main;
        }

        return Camera.allCamerasCount > 0 ? Camera.allCameras[0] : null;
    }

    private void DrawSolidRect(Rect rect, Color color)
    {
        if (solidTexture == null)
        {
            solidTexture = new Texture2D(1, 1);
            solidTexture.SetPixel(0, 0, Color.white);
            solidTexture.Apply();
        }

        Color prevColor = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(rect, solidTexture);
        GUI.color = prevColor;
    }

    private void OnDestroy()
    {
        if (solidTexture != null)
        {
            Destroy(solidTexture);
        }
    }

    private void DrawMoney()
    {
        int crewCredits = (GameManager.Instance != null && GameManager.Instance.IsSpawned)
            ? GameManager.Instance.GroupCredits.Value
            : 150;

        PlayerInventory localInventory = FindLocalPlayerInventory();
        int carriedScrapValue = localInventory != null ? localInventory.GetCarriedScrapValue() : 0;

        bool inLobby = GameManager.Instance != null &&
                       GameManager.Instance.CurrentState.Value == GameManager.GameState.Lobby;

        string moneyLabel = inLobby
            ? $"COMPANY FUNDS: ${crewCredits}"
            : (carriedScrapValue > 0 ? $"FUNDS: ${crewCredits}  |  CARRIED: +${carriedScrapValue}" : $"FUNDS: ${crewCredits}");

        Rect rect = new Rect(20f, Screen.height - 86f, 560f, 28f);
        GUI.Label(rect, moneyLabel, moneyStyle);
    }

    private void DrawQuotaHUD()
    {
        float boxX = 20f;
        float boxY = Screen.height - 130f;
        float boxW = 336f;
        float boxH = 40f;

        int progress = (GameManager.Instance != null && GameManager.Instance.IsSpawned)
            ? GameManager.Instance.QuotaProgress.Value
            : 0;
        int target = (GameManager.Instance != null && GameManager.Instance.IsSpawned && GameManager.Instance.QuotaTarget.Value > 0)
            ? GameManager.Instance.QuotaTarget.Value
            : 250;
        int points = (GameManager.Instance != null && GameManager.Instance.IsSpawned)
            ? GameManager.Instance.QuotaPoints.Value
            : 0;
        int days = (GameManager.Instance != null && GameManager.Instance.IsSpawned)
            ? GameManager.Instance.DaysRemaining.Value
            : 3;

        PlayerInventory localInventory = FindLocalPlayerInventory();
        int carriedScrap = localInventory != null ? localInventory.GetCarriedScrapValue() : 0;

        bool inLobby = GameManager.Instance != null &&
                       GameManager.Instance.CurrentState.Value == GameManager.GameState.Lobby;

        // Dark card background & subtle border
        DrawSolidRect(new Rect(boxX - 2f, boxY - 2f, boxW + 4f, boxH + 4f), new Color(0.04f, 0.06f, 0.10f, 0.88f));
        DrawSolidRect(new Rect(boxX, boxY, boxW, boxH), new Color(0.10f, 0.14f, 0.20f, 0.88f));

        GUIStyle quotaLabelStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.UpperLeft,
            wordWrap = false
        };

        GUIStyle pointsBadgeStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.UpperRight,
            wordWrap = false
        };
        pointsBadgeStyle.normal.textColor = new Color(1f, 0.85f, 0.2f); // Golden Star

        int projectedTotal = inLobby ? progress : progress + carriedScrap;
        bool willMeetQuota = projectedTotal >= target;
        string daysTag = inLobby ? $"{days}D REMAIN" : $"{days}D";

        if (willMeetQuota && !inLobby)
        {
            quotaLabelStyle.normal.textColor = new Color(0.25f, 1f, 0.35f);
            GUI.Label(new Rect(boxX + 8f, boxY + 3f, 224f, 20f), $"QUOTA: ${progress} (+${carriedScrap}) / ${target}", quotaLabelStyle);
        }
        else
        {
            quotaLabelStyle.normal.textColor = new Color(0.75f, 0.88f, 1f);
            string extraText = (!inLobby && carriedScrap > 0) ? $" (+${carriedScrap})" : "";
            GUI.Label(new Rect(boxX + 8f, boxY + 3f, 224f, 20f), $"QUOTA: ${progress}{extraText} / ${target}", quotaLabelStyle);
        }

        GUI.Label(new Rect(boxX + boxW - 102f, boxY + 3f, 94f, 20f), $"★{points} | {daysTag}", pointsBadgeStyle);

        // Progress bar track & fill
        float barX = boxX + 6f;
        float barY = boxY + 22f;
        float barW = boxW - 12f;
        float barH = 8f;

        DrawSolidRect(new Rect(barX, barY, barW, barH), new Color(0.18f, 0.22f, 0.30f, 0.9f));

        float basePct = Mathf.Clamp01((float)progress / target);
        float projectedPct = Mathf.Clamp01((float)projectedTotal / target);

        // Projected progress fill (cyan/green)
        if (projectedPct > basePct)
        {
            Color projColor = willMeetQuota ? new Color(0.2f, 0.85f, 0.3f, 0.55f) : new Color(0.2f, 0.6f, 0.9f, 0.45f);
            DrawSolidRect(new Rect(barX, barY, barW * projectedPct, barH), projColor);
        }

        // Secured progress fill (gold)
        if (basePct > 0f)
        {
            Color fillColor = new Color(1f, 0.82f, 0.15f);
            DrawSolidRect(new Rect(barX, barY, barW * basePct, barH), fillColor);
        }
    }

    private void DrawQuotaCelebration()
    {
        if (quotaCelebrationTimer <= 0f)
        {
            return;
        }

        quotaCelebrationTimer -= Time.deltaTime;

        Color headerColor = isQuotaAlert ? new Color(1f, 0.25f, 0.25f) : new Color(1f, 0.88f, 0.15f);
        Color borderColor = isQuotaAlert ? new Color(1f, 0.3f, 0.3f, 0.95f) : new Color(1f, 0.85f, 0.1f, 0.95f);

        GUIStyle titleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 22,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter,
            wordWrap = true
        };
        titleStyle.normal.textColor = headerColor;

        GUIStyle subStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 14,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter,
            wordWrap = true
        };
        subStyle.normal.textColor = Color.white;

        float bannerW = Mathf.Clamp(Screen.width - 40f, 300f, 820f);
        float textW = bannerW - 32f;
        float titleH = MeasureWrappedHeight(quotaBannerTitle, titleStyle, textW, 28f, 4f);
        float subH = MeasureWrappedHeight(quotaBannerSubtitle, subStyle, textW, 24f, 6f);
        float bannerH = titleH + subH + 20f;
        float bannerX = (Screen.width - bannerW) * 0.5f;
        float bannerY = 95f;

        // Dark banner backdrop with accent
        DrawSolidRect(new Rect(bannerX, bannerY, bannerW, bannerH), new Color(0.04f, 0.07f, 0.12f, 0.94f));
        DrawSolidRect(new Rect(bannerX, bannerY, bannerW, 3f), borderColor);
        DrawSolidRect(new Rect(bannerX, bannerY + bannerH - 2f, bannerW, 2f), borderColor);

        GUI.Label(new Rect(bannerX + 16f, bannerY + 8f, textW, titleH), quotaBannerTitle, titleStyle);
        GUI.Label(new Rect(bannerX + 16f, bannerY + 10f + titleH, textW, subH), quotaBannerSubtitle, subStyle);
    }

    private void DrawConnectionInfo()
    {
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening)
        {
            return;
        }

        string role = NetworkManager.Singleton.IsHost ? "Host" : "Client";
        int playerCount = (NetworkManager.Singleton.ConnectedClientsList != null) ? NetworkManager.Singleton.ConnectedClientsList.Count : 1;
        string relayTag = RelayManager.IsRelayActive ? $" | Code: {RelayManager.CurrentJoinCode}" : "";

        Rect rect = new Rect(Screen.width - 470f, Screen.height - 36f, 460f, 28f);
        GUI.Label(rect, $"{currentFps} FPS | {role} | Players: {playerCount}{relayTag}", infoStyle);
    }

    private void Update()
    {
        fpsFrameCount++;
        fpsTimer += Time.unscaledDeltaTime;
        if (fpsTimer >= 0.5f)
        {
            currentFps = Mathf.RoundToInt(fpsFrameCount / fpsTimer);
            fpsFrameCount = 0;
            fpsTimer = 0f;
        }

        if (GameManager.Instance == null)
        {
            return;
        }

        // In Lobby: Any player can press F to toggle their ready agreement
        if (GameManager.Instance.CurrentState.Value == GameManager.GameState.Lobby)
        {
            if (Keyboard.current != null && Keyboard.current.fKey.wasPressedThisFrame)
            {
                PlayerController pc = FindLocalPlayerController();
                if (pc != null)
                {
                    pc.SetReadyServerRpc(!pc.IsReadyToDive.Value);
                }
            }
        }
    }

    private void DrawRoundState()
    {
        if (GameManager.Instance == null)
        {
            return;
        }

        GameManager.GameState state = GameManager.Instance.CurrentState.Value;

        if (state == GameManager.GameState.RoundOver)
        {
            if (!isRoundOverSummaryActive)
            {
                return;
            }

            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;

            bool anyoneEscaped = extractedThisRound.Count > 0;

            // Column layout & dynamic row measurement so multi-line text never gets cut off
            float cardWidth = Mathf.Clamp(Screen.width - 32f, 520f, 880f);
            float padX = 20f;
            float innerW = cardWidth - padX * 2f;
            float col1W = Mathf.Round(innerW * 0.28f);
            float col2W = Mathf.Round(innerW * 0.34f);
            float col3W = innerW - col1W - col2W;

            GUIStyle colHeadStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                wordWrap = false
            };
            colHeadStyle.normal.textColor = new Color(0.6f, 0.7f, 0.85f, 0.8f);

            GUIStyle leftStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 16,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                wordWrap = true
            };

            GUIStyle centerStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 16,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = true
            };

            GUIStyle rightStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 16,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleRight,
                wordWrap = true
            };

            List<string> rowNames = new List<string>();
            List<string> rowResults = new List<string>();
            List<string> rowBanks = new List<string>();
            List<bool> rowEscaped = new List<bool>();
            List<bool> rowIsLocal = new List<bool>();
            List<float> rowHeights = new List<float>();
            float totalRowsHeight = 0f;

            if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening && NetworkManager.Singleton.ConnectedClientsList != null)
            {
                foreach (NetworkClient client in NetworkManager.Singleton.ConnectedClientsList)
                {
                    if (client == null || client.PlayerObject == null)
                    {
                        continue;
                    }

                    ulong cid = client.ClientId;
                    bool escaped = extractedThisRound.ContainsKey(cid);
                    bool isLocal = cid == NetworkManager.Singleton.LocalClientId;

                    PlayerWallet wallet = client.PlayerObject.GetComponent<PlayerWallet>();
                    int bank = (GameManager.Instance != null && GameManager.Instance.IsSpawned) ? GameManager.Instance.GroupCredits.Value : (wallet != null ? wallet.BankedMoney.Value : 150);
                    int qProg = (GameManager.Instance != null && GameManager.Instance.IsSpawned) ? GameManager.Instance.QuotaProgress.Value : 0;
                    int qTarg = (GameManager.Instance != null && GameManager.Instance.IsSpawned && GameManager.Instance.QuotaTarget.Value > 0) ? GameManager.Instance.QuotaTarget.Value : 250;
                    int points = (GameManager.Instance != null && GameManager.Instance.IsSpawned) ? GameManager.Instance.QuotaPoints.Value : 0;

                    string playerName = isLocal ? $"Player {cid + 1} (You) [★{points}]" : $"Player {cid + 1} [★{points}]";
                    string resultText;
                    if (!escaped)
                    {
                        resultText = "CAPTURED ($0)";
                    }
                    else
                    {
                        ExtractedRecord rec = extractedThisRound[cid];
                        if (rec.bankedAmount > 0 && rec.carriedScrapValue > 0)
                        {
                            resultText = $"ESCAPED (+${rec.bankedAmount} | ${rec.carriedScrapValue} SCRAP)";
                        }
                        else if (rec.carriedScrapValue > 0)
                        {
                            resultText = $"ESCAPED (${rec.carriedScrapValue} SCRAP TO SELL)";
                        }
                        else if (rec.carriedItemCount > 0 && rec.bankedAmount == 0)
                        {
                            string itemUnit = rec.carriedItemCount == 1 ? "ITEM" : "ITEMS";
                            resultText = $"ESCAPED ({rec.carriedItemCount} {itemUnit} KEPT)";
                        }
                        else
                        {
                            resultText = $"ESCAPED (+${rec.bankedAmount})";
                        }
                    }

                    string bankText = $"CREW: ${bank} (Q: {qProg}/{qTarg})";

                    float h1 = MeasureWrappedHeight(playerName, leftStyle, col1W - 8f, 24f, 8f);
                    float h2 = MeasureWrappedHeight(resultText, centerStyle, col2W - 8f, 24f, 8f);
                    float h3 = MeasureWrappedHeight(bankText, rightStyle, col3W - 8f, 24f, 8f);
                    float measuredRowH = Mathf.Max(38f, Mathf.Max(h1, Mathf.Max(h2, h3)));

                    rowNames.Add(playerName);
                    rowResults.Add(resultText);
                    rowBanks.Add(bankText);
                    rowEscaped.Add(escaped);
                    rowIsLocal.Add(isLocal);
                    rowHeights.Add(measuredRowH);
                    totalRowsHeight += measuredRowH;
                }
            }

            GUIStyle padCargoStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = true
            };
            padCargoStyle.normal.textColor = new Color(0.35f, 1f, 0.65f);

            string padCargoMsg = string.Empty;
            float padCargoH = 0f;
            if (anyoneEscaped && roundOverPadLootCount > 0)
            {
                string unit = roundOverPadLootCount == 1 ? "ITEM" : "ITEMS";
                padCargoMsg = roundOverPadLootValue > 0
                    ? $"EXTRACTION PAD CARGO RETURNED TO BUNKER: {roundOverPadLootCount} {unit} (${roundOverPadLootValue} SCRAP TO SELL)"
                    : $"EXTRACTION PAD CARGO RETURNED TO BUNKER: {roundOverPadLootCount} {unit} (READY IN BUNKER)";
                padCargoH = MeasureWrappedHeight(padCargoMsg, padCargoStyle, innerW, 24f, 10f);
            }

            float headerSpace = 38f;
            float cardHeight = Mathf.Max(92f, headerSpace + totalRowsHeight + (padCargoH > 0f ? padCargoH + 10f : 0f) + 16f);
            float cardX = (Screen.width - cardWidth) * 0.5f;
            float cardY = Mathf.Max(82f, (Screen.height - cardHeight) * 0.5f - 10f);

            // Header
            stateStyle.normal.textColor = anyoneEscaped ? new Color(0.2f, 1f, 0.3f) : new Color(1f, 0.25f, 0.25f);
            Rect headerRect = new Rect(16f, Mathf.Max(8f, cardY - 70f), Screen.width - 32f, 64f);
            GUI.Label(headerRect, anyoneEscaped ? "EXPEDITION COMPLETE!" : "TIME'S UP!", stateStyle);

            // Card background & borders
            DrawSolidRect(new Rect(cardX, cardY, cardWidth, cardHeight), new Color(0.04f, 0.06f, 0.10f, 0.92f));

            Color accentColor = anyoneEscaped ? new Color(0.2f, 1f, 0.3f, 0.9f) : new Color(1f, 0.25f, 0.25f, 0.9f);
            DrawSolidRect(new Rect(cardX, cardY, cardWidth, 3f), accentColor);
            DrawSolidRect(new Rect(cardX, cardY + cardHeight - 1f, cardWidth, 1f), new Color(0.25f, 0.35f, 0.5f, 0.5f));
            DrawSolidRect(new Rect(cardX, cardY, 1f, cardHeight), new Color(0.25f, 0.35f, 0.5f, 0.5f));
            DrawSolidRect(new Rect(cardX + cardWidth - 1f, cardY, 1f, cardHeight), new Color(0.25f, 0.35f, 0.5f, 0.5f));

            // Column Header labels
            float col1X = cardX + padX;
            float col2X = col1X + col1W;
            float col3X = col2X + col2W;

            colHeadStyle.alignment = TextAnchor.MiddleLeft;
            GUI.Label(new Rect(col1X, cardY + 8f, col1W, 24f), "CONTRACTOR", colHeadStyle);

            colHeadStyle.alignment = TextAnchor.MiddleCenter;
            GUI.Label(new Rect(col2X, cardY + 8f, col2W, 24f), "EXPEDITION RESULT", colHeadStyle);

            colHeadStyle.alignment = TextAnchor.MiddleRight;
            GUI.Label(new Rect(col3X, cardY + 8f, col3W, 24f), "CREW FUNDS & QUOTA", colHeadStyle);

            DrawSolidRect(new Rect(cardX + 16f, cardY + 34f, cardWidth - 32f, 1f), new Color(0.2f, 0.28f, 0.4f, 0.5f));

            // Per-player results
            float curY = cardY + headerSpace + 6f;
            for (int row = 0; row < rowNames.Count; row++)
            {
                float rowH = rowHeights[row];

                if (rowIsLocal[row])
                {
                    DrawSolidRect(new Rect(cardX + 8f, curY, cardWidth - 16f, rowH - 4f), new Color(0.2f, 0.5f, 1f, 0.12f));
                }
                else if (row % 2 == 1)
                {
                    DrawSolidRect(new Rect(cardX + 8f, curY, cardWidth - 16f, rowH - 4f), new Color(1f, 1f, 1f, 0.03f));
                }

                leftStyle.normal.textColor = rowIsLocal[row] ? new Color(0.4f, 0.85f, 1f) : Color.white;
                GUI.Label(new Rect(col1X, curY, col1W - 4f, rowH - 4f), rowNames[row], leftStyle);

                centerStyle.normal.textColor = rowEscaped[row] ? new Color(0.2f, 1f, 0.3f) : new Color(1f, 0.3f, 0.3f);
                GUI.Label(new Rect(col2X, curY, col2W - 4f, rowH - 4f), rowResults[row], centerStyle);

                rightStyle.normal.textColor = new Color(1f, 0.85f, 0.2f);
                GUI.Label(new Rect(col3X, curY, col3W, rowH - 4f), rowBanks[row], rightStyle);

                curY += rowH;
            }

            if (padCargoH > 0f)
            {
                float barY = curY + 4f;
                DrawSolidRect(new Rect(cardX + 12f, barY, cardWidth - 24f, padCargoH), new Color(0.10f, 0.28f, 0.18f, 0.85f));
                DrawSolidRect(new Rect(cardX + 12f, barY, 3f, padCargoH), new Color(0.3f, 1f, 0.55f));
                GUI.Label(new Rect(cardX + 20f, barY, cardWidth - 40f, padCargoH), padCargoMsg, padCargoStyle);
            }

            // Automatic countdown to respawn squad in bunker
            float returnSecs = Mathf.Max(0f, GameManager.Instance.AutoReturnTimer.Value);
            string autoReturnMsg = $"RETURNING TO BUNKER IN {returnSecs:F1}s...";
            GUIStyle returnStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 20,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = false
            };
            returnStyle.normal.textColor = new Color(1f, 0.85f, 0.2f);
            GUI.Label(new Rect(0f, cardY + cardHeight + 18f, Screen.width, 35f), autoReturnMsg, returnStyle);
        }
        else
        {
            isRoundOverSummaryActive = false;
        }
    }

    /// <summary>
    /// Shows a small banner in the center when the local player has extracted.
    /// </summary>
    private void DrawExtractionBanner()
    {
        if (!IsLocalPlayerExtracted())
        {
            return;
        }

        if (GameManager.Instance == null)
        {
            return;
        }

        if (GameManager.Instance.CurrentState.Value != GameManager.GameState.Playing)
        {
            return;
        }

        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening)
        {
            return;
        }

        ulong localId = NetworkManager.Singleton.LocalClientId;
        int bankedAmount = extractedThisRound.ContainsKey(localId) ? extractedThisRound[localId].bankedAmount : 0;

        PlayerInventory localInv = FindLocalPlayerInventory();
        int heldScrap = localInv != null ? localInv.GetCarriedScrapValue() : 0;

        float bannerTextW = Mathf.Max(260f, Screen.width - 40f);
        string mainText = heldScrap > 0
            ? $"ESCAPED! LOOT SECURED (+${heldScrap} SCRAP TO SELL)"
            : "ESCAPED! EXTRACTION SECURED";
        float mainH = MeasureWrappedHeight(mainText, extractedBannerStyle, bannerTextW, 46f, 6f);
        Rect rect = new Rect((Screen.width - bannerTextW) * 0.5f, Screen.height / 2f - 50f, bannerTextW, mainH);
        GUI.Label(rect, mainText, extractedBannerStyle);

        GUIStyle subStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 18,
            alignment = TextAnchor.MiddleCenter,
            wordWrap = true
        };
        subStyle.normal.textColor = Color.white;
        string subText = bankedAmount > 0
            ? $"Instant Banked: +${bankedAmount}  |  Held & Extraction Pad items return with you to the Bunker!"
            : "STATUS: SAFE  |  Held & Extraction Pad items return with you to the Bunker to sell!";
        float subH = MeasureWrappedHeight(subText, subStyle, bannerTextW, 28f, 6f);
        GUI.Label(new Rect((Screen.width - bannerTextW) * 0.5f, rect.y + mainH + 4f, bannerTextW, subH),
            subText, subStyle);
    }

    /// <summary>
    /// Shows a compact scoreboard in the top-right during a live round.
    /// </summary>
    private void DrawScoreboard()
    {
        if (GameManager.Instance == null)
        {
            return;
        }

        if (GameManager.Instance.CurrentState.Value != GameManager.GameState.Playing)
        {
            return;
        }

        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening || NetworkManager.Singleton.ConnectedClientsList == null)
        {
            return;
        }

        float y = 15f;
        int i = 0;

        GUIStyle sbStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 16,
            alignment = TextAnchor.UpperRight,
            fontStyle = FontStyle.Bold,
            wordWrap = false
        };

        foreach (NetworkClient client in NetworkManager.Singleton.ConnectedClientsList)
        {
            if (client == null || client.PlayerObject == null)
            {
                continue;
            }

            PlayerInventory inv = client.PlayerObject.GetComponent<PlayerInventory>();
            int carriedScrap = inv != null ? inv.GetCarriedScrapValue() : 0;
            string valueDisplay = carriedScrap > 0 ? $"+${carriedScrap} scrap" : "$0";

            bool escaped = extractedThisRound.ContainsKey(client.ClientId);
            string escapedTag = escaped ? " ✓" : "";
            bool isLocal = client.ClientId == NetworkManager.Singleton.LocalClientId;

            sbStyle.normal.textColor = escaped
                ? new Color(0.2f, 1f, 0.2f)
                : (isLocal ? new Color(1f, 0.85f, 0f) : Color.white);

            GUI.Label(new Rect(Screen.width - 300f, y + i * 24f, 285f, 24f),
                $"P{client.ClientId + 1}: {valueDisplay}{escapedTag}", sbStyle);
            i++;
        }
    }

    private bool IsLocalPlayerExtracted()
    {
        if (NetworkManager.Singleton == null)
        {
            return false;
        }

        return extractedThisRound.ContainsKey(NetworkManager.Singleton.LocalClientId);
    }

    private PlayerController FindLocalPlayerController()
    {
        if (NetworkManager.Singleton == null || NetworkManager.Singleton.LocalClient == null)
        {
            return null;
        }

        NetworkObject playerObj = NetworkManager.Singleton.LocalClient.PlayerObject;
        if (playerObj == null)
        {
            return null;
        }

        return playerObj.GetComponent<PlayerController>();
    }

    private PlayerHealth FindLocalPlayerHealth()
    {
        if (NetworkManager.Singleton == null || NetworkManager.Singleton.LocalClient == null)
        {
            return null;
        }

        NetworkObject playerObj = NetworkManager.Singleton.LocalClient.PlayerObject;
        if (playerObj == null)
        {
            return null;
        }

        return playerObj.GetComponent<PlayerHealth>();
    }

    private PlayerWallet FindLocalPlayerWallet()
    {
        if (NetworkManager.Singleton == null || NetworkManager.Singleton.LocalClient == null)
        {
            return null;
        }

        NetworkObject playerObj = NetworkManager.Singleton.LocalClient.PlayerObject;
        if (playerObj == null)
        {
            return null;
        }

        return playerObj.GetComponent<PlayerWallet>();
    }

    private PlayerInventory FindLocalPlayerInventory()
    {
        if (NetworkManager.Singleton == null || NetworkManager.Singleton.LocalClient == null)
        {
            return null;
        }

        NetworkObject playerObj = NetworkManager.Singleton.LocalClient.PlayerObject;
        if (playerObj == null)
        {
            return null;
        }

        return playerObj.GetComponent<PlayerInventory>();
    }

    private PlayerRangedCombat FindLocalPlayerRangedCombat()
    {
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.LocalClient != null)
        {
            NetworkObject playerObj = NetworkManager.Singleton.LocalClient.PlayerObject;
            if (playerObj != null)
            {
                return playerObj.GetComponent<PlayerRangedCombat>();
            }
        }

        PlayerController[] pcs = FindObjectsByType<PlayerController>(FindObjectsInactive.Exclude);
        for (int i = 0; i < pcs.Length; i++)
        {
            if (pcs[i] != null && pcs[i].IsOwner)
            {
                return pcs[i].GetComponent<PlayerRangedCombat>();
            }
        }

        if (pcs.Length > 0 && pcs[0] != null)
        {
            return pcs[0].GetComponent<PlayerRangedCombat>();
        }

        return null;
    }
}
