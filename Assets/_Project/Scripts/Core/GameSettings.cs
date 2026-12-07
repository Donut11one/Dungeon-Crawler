using System;
using UnityEngine;

/// <summary>
/// Persists client-side audio, camera, and mouse preferences via PlayerPrefs
/// and provides shared IMGUI controls for both Main Menu and Pause Menu settings screens.
/// </summary>
public static class GameSettings
{
    private const string PrefSensitivity = "DC_SensitivityMultiplier";
    private const string PrefVolume = "DC_MasterVolume";
    private const string PrefFov = "DC_FieldOfView";
    private const string PrefInvertY = "DC_InvertY";

    public const float DefaultSensitivityMultiplier = 1.0f;
    public const float MinSensitivityMultiplier = 0.25f;
    public const float MaxSensitivityMultiplier = 3.0f;

    public const float DefaultMasterVolume = 1.0f;
    public const float DefaultFieldOfView = 75f;
    public const float MinFieldOfView = 60f;
    public const float MaxFieldOfView = 105f;

    public static event Action OnSettingsChanged;

    private static bool initialized;
    private static float sensitivityMultiplier = DefaultSensitivityMultiplier;
    private static float masterVolume = DefaultMasterVolume;
    private static float fieldOfView = DefaultFieldOfView;
    private static bool invertY;

    public static float SensitivityMultiplier
    {
        get
        {
            EnsureInitialized();
            return sensitivityMultiplier;
        }
        set
        {
            EnsureInitialized();
            float clamped = Mathf.Clamp(value, MinSensitivityMultiplier, MaxSensitivityMultiplier);
            if (!Mathf.Approximately(sensitivityMultiplier, clamped))
            {
                sensitivityMultiplier = clamped;
                PlayerPrefs.SetFloat(PrefSensitivity, sensitivityMultiplier);
                PlayerPrefs.Save();
                OnSettingsChanged?.Invoke();
            }
        }
    }

    public static float MasterVolume
    {
        get
        {
            EnsureInitialized();
            return masterVolume;
        }
        set
        {
            EnsureInitialized();
            float clamped = Mathf.Clamp01(value);
            if (!Mathf.Approximately(masterVolume, clamped))
            {
                masterVolume = clamped;
                AudioListener.volume = masterVolume;
                PlayerPrefs.SetFloat(PrefVolume, masterVolume);
                PlayerPrefs.Save();
                OnSettingsChanged?.Invoke();
            }
        }
    }

    public static float FieldOfView
    {
        get
        {
            EnsureInitialized();
            return fieldOfView;
        }
        set
        {
            EnsureInitialized();
            float clamped = Mathf.Clamp(Mathf.Round(value), MinFieldOfView, MaxFieldOfView);
            if (!Mathf.Approximately(fieldOfView, clamped))
            {
                fieldOfView = clamped;
                PlayerPrefs.SetFloat(PrefFov, fieldOfView);
                PlayerPrefs.Save();
                OnSettingsChanged?.Invoke();
            }
        }
    }

    public static bool InvertY
    {
        get
        {
            EnsureInitialized();
            return invertY;
        }
        set
        {
            EnsureInitialized();
            if (invertY != value)
            {
                invertY = value;
                PlayerPrefs.SetInt(PrefInvertY, invertY ? 1 : 0);
                PlayerPrefs.Save();
                OnSettingsChanged?.Invoke();
            }
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        initialized = false;
        OnSettingsChanged = null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    public static void EnsureInitialized()
    {
        if (initialized)
        {
            return;
        }

        initialized = true;
        sensitivityMultiplier = Mathf.Clamp(
            PlayerPrefs.GetFloat(PrefSensitivity, DefaultSensitivityMultiplier),
            MinSensitivityMultiplier,
            MaxSensitivityMultiplier
        );
        masterVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(PrefVolume, DefaultMasterVolume));
        fieldOfView = Mathf.Clamp(
            PlayerPrefs.GetFloat(PrefFov, DefaultFieldOfView),
            MinFieldOfView,
            MaxFieldOfView
        );
        invertY = PlayerPrefs.GetInt(PrefInvertY, 0) == 1;

        AudioListener.volume = masterVolume;
    }

    public static void ResetToDefaults()
    {
        EnsureInitialized();
        sensitivityMultiplier = DefaultSensitivityMultiplier;
        masterVolume = DefaultMasterVolume;
        fieldOfView = DefaultFieldOfView;
        invertY = false;

        AudioListener.volume = masterVolume;
        PlayerPrefs.SetFloat(PrefSensitivity, sensitivityMultiplier);
        PlayerPrefs.SetFloat(PrefVolume, masterVolume);
        PlayerPrefs.SetFloat(PrefFov, fieldOfView);
        PlayerPrefs.SetInt(PrefInvertY, 0);
        PlayerPrefs.Save();

        OnSettingsChanged?.Invoke();
    }

    /// <summary>
    /// Renders standardized settings sliders and toggles inside the given content rectangle.
    /// Shared by both LobbyUI (Main Menu) and InGameMenuUI (Pause Menu).
    /// </summary>
    public static void DrawSettingsControls(Rect area)
    {
        EnsureInitialized();

        GUIStyle labelStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleLeft
        };
        labelStyle.normal.textColor = new Color(0.86f, 0.92f, 0.98f);

        GUIStyle valueStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleRight
        };
        valueStyle.normal.textColor = new Color(0.28f, 0.88f, 1f);

        float rowY = area.y;
        float rowStep = 50f;
        float labelW = area.width * 0.65f;
        float valW = area.width * 0.35f;

        // 1. Mouse Sensitivity
        GUI.Label(new Rect(area.x, rowY, labelW, 20f), "MOUSE SENSITIVITY", labelStyle);
        GUI.Label(new Rect(area.x + labelW, rowY, valW, 20f), $"{SensitivityMultiplier:F2}x", valueStyle);
        float newSens = GUI.HorizontalSlider(
            new Rect(area.x, rowY + 22f, area.width, 16f),
            SensitivityMultiplier,
            MinSensitivityMultiplier,
            MaxSensitivityMultiplier
        );
        SensitivityMultiplier = newSens;
        rowY += rowStep;

        // 2. Master Volume
        GUI.Label(new Rect(area.x, rowY, labelW, 20f), "MASTER VOLUME", labelStyle);
        GUI.Label(new Rect(area.x + labelW, rowY, valW, 20f), $"{Mathf.RoundToInt(MasterVolume * 100f)}%", valueStyle);
        float newVol = GUI.HorizontalSlider(
            new Rect(area.x, rowY + 22f, area.width, 16f),
            MasterVolume,
            0f,
            1f
        );
        MasterVolume = newVol;
        rowY += rowStep;

        // 3. Field of View
        GUI.Label(new Rect(area.x, rowY, labelW, 20f), "CAMERA FIELD OF VIEW", labelStyle);
        GUI.Label(new Rect(area.x + labelW, rowY, valW, 20f), $"{Mathf.RoundToInt(FieldOfView)} DEG", valueStyle);
        float newFov = GUI.HorizontalSlider(
            new Rect(area.x, rowY + 22f, area.width, 16f),
            FieldOfView,
            MinFieldOfView,
            MaxFieldOfView
        );
        FieldOfView = newFov;
        rowY += rowStep;

        // 4. Invert Look Y
        GUIStyle toggleStyle = new GUIStyle(GUI.skin.toggle)
        {
            fontSize = 12,
            fontStyle = FontStyle.Bold
        };
        toggleStyle.normal.textColor = new Color(0.86f, 0.92f, 0.98f);
        InvertY = GUI.Toggle(new Rect(area.x, rowY + 2f, area.width, 24f), InvertY, "  INVERT VERTICAL LOOK (Y-AXIS)", toggleStyle);
        rowY += 36f;

        // 5. Reset Defaults Button
        GUI.backgroundColor = new Color(0.28f, 0.34f, 0.42f);
        if (GUI.Button(new Rect(area.x, rowY, area.width, 30f), "RESET DEFAULTS"))
        {
            ResetToDefaults();
        }
        GUI.backgroundColor = Color.white;
    }
}
