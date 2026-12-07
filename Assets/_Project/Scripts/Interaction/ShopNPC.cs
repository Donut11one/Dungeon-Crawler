using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// NPC vendor standing at the Facility Armory shop counter in the staging lobby.
/// Requires direct crosshair line-of-sight look to display the [E] prompt or open the shop UI,
/// and draws the overhead nameplate for the Quartermaster.
/// </summary>
public class ShopNPC : MonoBehaviour
{
    [Header("Interaction Settings")]
    [SerializeField] private float interactionDistance = 3.5f;
    [SerializeField] private float autoCloseDistance = 5.5f;
    [SerializeField] private string npcName = "Quartermaster Knox";
    [SerializeField] private string npcTitle = "< Weapons & Salvage Buyback >";

    /// <summary>The shopkeeper currently targeted directly under the local player's crosshair.</summary>
    public static ShopNPC FocusedShopNPC { get; private set; }

    private static readonly List<ShopNPC> activeShops = new List<ShopNPC>();
    private static int lastEvaluatedFrame = -1;

    private Texture2D promptTexture;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        FocusedShopNPC = null;
        activeShops.Clear();
        lastEvaluatedFrame = -1;
    }

    private void OnEnable()
    {
        if (!activeShops.Contains(this))
        {
            activeShops.Add(this);
        }
    }

    private void OnDisable()
    {
        activeShops.Remove(this);
        if (FocusedShopNPC == this)
        {
            FocusedShopNPC = null;
        }
    }

    private void OnDestroy()
    {
        activeShops.Remove(this);
        if (FocusedShopNPC == this)
        {
            FocusedShopNPC = null;
        }

        if (promptTexture != null)
        {
            Destroy(promptTexture);
        }
    }

    private void Update()
    {
        if (GameManager.Instance != null && GameManager.Instance.IsSpawned && GameManager.Instance.CurrentState.Value != GameManager.GameState.Lobby)
        {
            if (FocusedShopNPC == this)
            {
                FocusedShopNPC = null;
            }
            return;
        }

        Transform localPlayer = GetLocalPlayerTransform();
        if (localPlayer == null)
        {
            if (FocusedShopNPC == this)
            {
                FocusedShopNPC = null;
            }
            return;
        }

        // Auto-close if player walked away while shop was open
        if (ArmoryShopUI.Instance != null && ArmoryShopUI.Instance.IsOpen)
        {
            if (FocusedShopNPC == this)
            {
                FocusedShopNPC = null;
            }

            float dist = Vector3.Distance(transform.position, localPlayer.position);
            if (dist > autoCloseDistance)
            {
                ArmoryShopUI.Instance.CloseShop();
            }
            return;
        }

        if (InGameMenuUI.Instance != null && InGameMenuUI.Instance.IsOpen)
        {
            if (FocusedShopNPC == this)
            {
                FocusedShopNPC = null;
            }
            return;
        }

        Camera cam = GetActiveCamera();
        RefreshFocus(cam, localPlayer);

        // Only open shop on [E] when directly looking at this NPC (and not aiming at a pickup/lever)
        if (FocusedShopNPC == this && WorldPickup.FocusedPickup == null && DungeonLever.FocusedLever == null)
        {
            if (Keyboard.current != null && Keyboard.current.eKey.wasPressedThisFrame)
            {
                ArmoryShopUI.Instance.OpenShop();
                FocusedShopNPC = null;
            }
        }
    }

    /// <summary>
    /// Updates FocusedShopNPC once per frame by raycasting along the center of the active camera.
    /// </summary>
    public static void RefreshFocus(Camera cam, Transform localPlayer)
    {
        if (lastEvaluatedFrame == Time.frameCount)
        {
            return;
        }

        lastEvaluatedFrame = Time.frameCount;

        if (GameManager.Instance != null && GameManager.Instance.IsSpawned && GameManager.Instance.CurrentState.Value != GameManager.GameState.Lobby)
        {
            FocusedShopNPC = null;
            return;
        }

        if ((ArmoryShopUI.Instance != null && ArmoryShopUI.Instance.IsOpen) ||
            (InGameMenuUI.Instance != null && InGameMenuUI.Instance.IsOpen))
        {
            FocusedShopNPC = null;
            return;
        }

        if (cam == null || localPlayer == null || activeShops.Count == 0)
        {
            FocusedShopNPC = null;
            return;
        }

        RagdollController ragdoll = localPlayer.GetComponent<RagdollController>();
        if (ragdoll != null && ragdoll.IsRagdolled.Value)
        {
            FocusedShopNPC = null;
            return;
        }

        PlayerHealth health = localPlayer.GetComponent<PlayerHealth>();
        if (health != null && health.IsDead.Value)
        {
            FocusedShopNPC = null;
            return;
        }

        float maxRange = 0f;
        for (int i = 0; i < activeShops.Count; i++)
        {
            ShopNPC s = activeShops[i];
            if (s != null && s.isActiveAndEnabled && s.interactionDistance > maxRange)
            {
                maxRange = s.interactionDistance;
            }
        }

        if (maxRange <= 0f)
        {
            FocusedShopNPC = null;
            return;
        }

        Ray aimRay = new Ray(cam.transform.position, cam.transform.forward);
        RaycastHit[] rayHits = Physics.RaycastAll(aimRay, maxRange, ~0, QueryTriggerInteraction.Collide);
        System.Array.Sort(rayHits, (a, b) => a.distance.CompareTo(b.distance));

        ShopNPC targeted = null;
        for (int i = 0; i < rayHits.Length; i++)
        {
            RaycastHit hit = rayHits[i];
            if (hit.collider == null || hit.transform.IsChildOf(localPlayer))
            {
                continue;
            }

            // Pickups or levers in front of the crosshair take priority over the shopkeeper
            WorldPickup hitPickup = hit.collider.GetComponentInParent<WorldPickup>();
            if (hitPickup != null && !hitPickup.IsCollected.Value)
            {
                break;
            }

            if (hit.collider.GetComponentInParent<DungeonLever>() != null)
            {
                break;
            }

            ShopNPC hitShop = hit.collider.GetComponentInParent<ShopNPC>();
            if (hitShop != null)
            {
                if (hit.distance <= hitShop.interactionDistance)
                {
                    targeted = hitShop;
                }
                break;
            }
            else if (!hit.collider.isTrigger)
            {
                // Solid geometry (counter top, walls, shelves) blocks talking through obstacles or floor looking
                break;
            }
        }

        FocusedShopNPC = targeted;
    }

    private void OnGUI()
    {
        if (GameManager.Instance != null && GameManager.Instance.IsSpawned && GameManager.Instance.CurrentState.Value != GameManager.GameState.Lobby)
        {
            return;
        }

        // If the Armory Shop or Pause Menu is open, don't draw prompt or overhead tags
        if ((ArmoryShopUI.Instance != null && ArmoryShopUI.Instance.IsOpen) ||
            (InGameMenuUI.Instance != null && InGameMenuUI.Instance.IsOpen))
        {
            return;
        }

        Camera cam = GetActiveCamera();
        if (cam == null)
        {
            return;
        }

        // 1. Draw overhead world nameplate when within 14 units
        Vector3 headPos = transform.position + Vector3.up * 2.2f;
        Vector3 camPos = cam.transform.position;
        Vector3 toNpc = headPos - camPos;
        float camDist = toNpc.magnitude;

        if (camDist < 14f && camDist > 0.5f)
        {
            Vector3 screenPos = cam.WorldToScreenPoint(headPos);
            if (screenPos.z > 0.2f)
            {
                float guiX = screenPos.x;
                float guiY = Screen.height - screenPos.y;

                float alpha = Mathf.Clamp01((14f - camDist) / 4f);

                GUIStyle nameStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 12,
                    alignment = TextAnchor.MiddleCenter,
                    fontStyle = FontStyle.Bold,
                    wordWrap = false
                };
                nameStyle.normal.textColor = new Color(1f, 0.85f, 0.2f, alpha);

                GUIStyle titleStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 10,
                    alignment = TextAnchor.MiddleCenter,
                    wordWrap = false
                };
                titleStyle.normal.textColor = new Color(0.2f, 0.85f, 1f, alpha);

                GUI.Label(new Rect(guiX - 150f, guiY - 18f, 300f, 18f), npcName, nameStyle);
                GUI.Label(new Rect(guiX - 150f, guiY - 2f, 300f, 16f), npcTitle, titleStyle);
            }
        }

        // 2. Interaction prompt only shown when crosshair directly looks at this NPC (and no pickup/lever is focused)
        if (FocusedShopNPC == this && WorldPickup.FocusedPickup == null && DungeonLever.FocusedLever == null)
        {
            string shopPrompt = "[E] TALK TO QUARTERMASTER (ARMORY SHOP)";
            GUIStyle promptStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                alignment = TextAnchor.MiddleCenter,
                fontStyle = FontStyle.Bold,
                wordWrap = true
            };
            promptStyle.normal.textColor = new Color(1f, 0.92f, 0.4f);

            Rect promptRect = GameHUD.ComputeCenteredBoxRect(shopPrompt, promptStyle, 360f, Screen.height * 0.5f + 45f, 32f, 12f, 36f);
            DrawPromptRect(promptRect, new Color(0.08f, 0.10f, 0.14f, 0.92f));
            DrawPromptRect(new Rect(promptRect.x - 1f, promptRect.y - 1f, promptRect.width + 2f, 1.5f), new Color(0.15f, 0.85f, 1f, 0.9f));

            // Clickable button or keyboard [E]
            if (GUI.Button(promptRect, shopPrompt, promptStyle))
            {
                ArmoryShopUI.Instance.OpenShop();
                FocusedShopNPC = null;
            }
        }
    }

    private void DrawPromptRect(Rect rect, Color color)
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

    private Camera GetActiveCamera()
    {
        PlayerController[] pcs = FindObjectsByType<PlayerController>(FindObjectsInactive.Exclude);
        for (int i = 0; i < pcs.Length; i++)
        {
            if (pcs[i] != null && pcs[i].IsOwner)
            {
                Camera playerCam = pcs[i].GetComponentInChildren<Camera>();
                if (playerCam != null && playerCam.isActiveAndEnabled)
                {
                    return playerCam;
                }
            }
        }

        Camera main = Camera.main;
        if (main != null && main.isActiveAndEnabled)
        {
            return main;
        }

        return Camera.allCamerasCount > 0 ? Camera.allCameras[0] : null;
    }

    private Transform GetLocalPlayerTransform()
    {
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.LocalClient != null)
        {
            NetworkObject playerObj = NetworkManager.Singleton.LocalClient.PlayerObject;
            if (playerObj != null)
            {
                return playerObj.transform;
            }
        }

        PlayerController[] pcs = FindObjectsByType<PlayerController>(FindObjectsInactive.Exclude);
        for (int i = 0; i < pcs.Length; i++)
        {
            if (pcs[i] != null && pcs[i].IsOwner)
            {
                return pcs[i].transform;
            }
        }

        if (pcs.Length > 0 && pcs[0] != null)
        {
            return pcs[0].transform;
        }

        return null;
    }
}
