using UnityEngine;

/// <summary>
/// Procedural audio synthesizer for explosive weapons, clicks, heals, and pickups.
/// Generates crisp audio clips dynamically without requiring external .wav assets.
/// </summary>
public static class ProceduralWeaponAudio
{
    private static AudioClip emptyClickClip;
    private static AudioClip reloadClip;
    private static AudioClip healClip;
    private static AudioClip coinClinkClip;
    private static AudioClip rpgLaunchClip;
    private static AudioClip rpgExplosionClip;
    private static AudioClip landmineArmBeepClip;
    private static AudioClip landmineTriggerClickClip;

    public static AudioClip GetReloadClip()
    {
        if (reloadClip == null)
        {
            reloadClip = CreateReloadSound();
        }
        return reloadClip;
    }

    public static AudioClip GetRpgLaunchClip()
    {
        if (rpgLaunchClip == null)
        {
            rpgLaunchClip = CreateRpgLaunchSound();
        }
        return rpgLaunchClip;
    }

    public static AudioClip GetRpgExplosionClip()
    {
        if (rpgExplosionClip == null)
        {
            rpgExplosionClip = CreateRpgExplosionSound();
        }
        return rpgExplosionClip;
    }

    public static AudioClip GetLandmineArmBeepClip()
    {
        if (landmineArmBeepClip == null)
        {
            landmineArmBeepClip = CreateLandmineArmBeepSound();
        }
        return landmineArmBeepClip;
    }

    public static AudioClip GetLandmineTriggerClickClip()
    {
        if (landmineTriggerClickClip == null)
        {
            landmineTriggerClickClip = CreateLandmineTriggerClickSound();
        }
        return landmineTriggerClickClip;
    }

    public static AudioClip GetCoinClinkClip()
    {
        if (coinClinkClip == null)
        {
            coinClinkClip = CreateCoinClinkSound();
        }
        return coinClinkClip;
    }

    public static AudioClip GetEmptyClickClip()
    {
        if (emptyClickClip == null)
        {
            emptyClickClip = CreateEmptyClickSound();
        }
        return emptyClickClip;
    }

    public static AudioClip GetHealClip()
    {
        if (healClip == null)
        {
            healClip = CreateHealSound();
        }
        return healClip;
    }

    private static AudioClip CreateEmptyClickSound()
    {
        int sampleRate = 44100;
        int samples = (int)(sampleRate * 0.06f); // 60ms click
        float[] data = new float[samples];

        for (int i = 0; i < samples; i++)
        {
            float t = (float)i / sampleRate;
            float envelope = Mathf.Exp(-t * 85f);
            float tone = Mathf.Sin(2f * Mathf.PI * 2400f * t);
            data[i] = tone * envelope * 0.7f;
        }

        AudioClip clip = AudioClip.Create("EmptyClick", samples, 1, sampleRate, false);
        clip.SetData(data, 0);
        return clip;
    }

    private static AudioClip CreateReloadSound()
    {
        int sampleRate = 44100;
        int samples = (int)(sampleRate * 0.34f); // Heavy warhead slide + lock click
        float[] data = new float[samples];

        for (int i = 0; i < samples; i++)
        {
            float t = (float)i / sampleRate;
            float envSlide = Mathf.Exp(-Mathf.Abs(t - 0.06f) * 38f);
            float envLock = Mathf.Exp(-Mathf.Abs(t - 0.21f) * 75f);
            float clack = Mathf.Sin(2f * Mathf.PI * 720f * t) * envSlide
                        + Mathf.Sin(2f * Mathf.PI * 1550f * t) * envLock;
            float noise = (Random.value * 2f - 1f) * (envSlide + envLock) * 0.25f;

            data[i] = Mathf.Clamp(clack * 0.65f + noise * 0.3f, -0.9f, 0.9f);
        }

        AudioClip clip = AudioClip.Create("RpgReloadClack", samples, 1, sampleRate, false);
        clip.SetData(data, 0);
        return clip;
    }

    private static AudioClip CreateHealSound()
    {
        int sampleRate = 44100;
        int samples = (int)(sampleRate * 0.40f); // 400ms medical chime
        float[] data = new float[samples];

        for (int i = 0; i < samples; i++)
        {
            float t = (float)i / sampleRate;
            float envelope = Mathf.Exp(-t * 6f);
            float tone1 = Mathf.Sin(2f * Mathf.PI * 523.25f * t); // C5
            float tone2 = Mathf.Sin(2f * Mathf.PI * 659.25f * t); // E5
            float tone3 = Mathf.Sin(2f * Mathf.PI * 783.99f * t); // G5
            data[i] = ((tone1 + tone2 + tone3) / 3f) * envelope * 0.65f;
        }

        AudioClip clip = AudioClip.Create("HealChime", samples, 1, sampleRate, false);
        clip.SetData(data, 0);
        return clip;
    }

    private static AudioClip CreateCoinClinkSound()
    {
        int sampleRate = 44100;
        int samples = (int)(sampleRate * 0.28f); // 280ms coin jingling clink
        float[] data = new float[samples];

        for (int i = 0; i < samples; i++)
        {
            float t = (float)i / sampleRate;
            float envelope = Mathf.Exp(-t * 16f);
            float tone1 = Mathf.Sin(2f * Mathf.PI * 1850f * t);
            float tone2 = Mathf.Sin(2f * Mathf.PI * 2480f * t);
            float tone3 = Mathf.Sin(2f * Mathf.PI * 3200f * t);
            data[i] = (tone1 * 0.4f + tone2 * 0.35f + tone3 * 0.25f) * envelope * 0.75f;
        }

        AudioClip clip = AudioClip.Create("CoinClink", samples, 1, sampleRate, false);
        clip.SetData(data, 0);
        return clip;
    }

    private static AudioClip CreateRpgLaunchSound()
    {
        int sampleRate = 44100;
        int samples = (int)(sampleRate * 0.42f);
        float[] data = new float[samples];

        for (int i = 0; i < samples; i++)
        {
            float t = (float)i / sampleRate;
            float thumpEnv = Mathf.Exp(-t * 28f);
            float thumpFreq = Mathf.Lerp(190f, 65f, Mathf.Clamp01(t / 0.12f));
            float thump = Mathf.Sin(2f * Mathf.PI * thumpFreq * t) * thumpEnv;

            float whooshEnv = Mathf.Clamp01(t / 0.04f) * Mathf.Exp(-t * 5.2f);
            float white = Random.value * 2f - 1f;
            float hissTone = Mathf.Sin(2f * Mathf.PI * Mathf.Lerp(550f, 180f, t / 0.42f) * t);
            float whoosh = (white * 0.78f + hissTone * 0.22f) * whooshEnv;

            data[i] = Mathf.Clamp((thump * 0.65f + whoosh * 0.55f), -0.95f, 0.95f);
        }

        AudioClip clip = AudioClip.Create("RpgLaunch", samples, 1, sampleRate, false);
        clip.SetData(data, 0);
        return clip;
    }

    private static AudioClip CreateRpgExplosionSound()
    {
        int sampleRate = 44100;
        int samples = (int)(sampleRate * 0.95f);
        float[] data = new float[samples];

        float prevNoise = 0f;
        for (int i = 0; i < samples; i++)
        {
            float t = (float)i / sampleRate;

            // Deep initial shockwave thump
            float bassEnv = Mathf.Exp(-t * 6.5f);
            float bassFreq = Mathf.Lerp(145f, 34f, Mathf.Clamp01(t / 0.22f));
            float subBass = Mathf.Sin(2f * Mathf.PI * bassFreq * t) * bassEnv;

            // Low-passed roar + crisp shrapnel crackle
            float rawNoise = Random.value * 2f - 1f;
            prevNoise = Mathf.Lerp(prevNoise, rawNoise, t < 0.08f ? 0.55f : 0.18f);
            float crackEnv = Mathf.Exp(-t * 16f);
            float roarEnv = Mathf.Exp(-t * 3.4f);

            float mixed = subBass * 0.72f + rawNoise * crackEnv * 0.42f + prevNoise * roarEnv * 0.58f;
            data[i] = Mathf.Clamp(mixed * 0.92f, -0.95f, 0.95f);
        }

        AudioClip clip = AudioClip.Create("RpgExplosion", samples, 1, sampleRate, false);
        clip.SetData(data, 0);
        return clip;
    }

    private static AudioClip CreateLandmineArmBeepSound()
    {
        int sampleRate = 44100;
        int samples = (int)(sampleRate * 0.24f); // Metallic plant thud + short electronic arm chirp
        float[] data = new float[samples];

        for (int i = 0; i < samples; i++)
        {
            float t = (float)i / sampleRate;
            float thudEnv = Mathf.Exp(-t * 42f);
            float thud = Mathf.Sin(2f * Mathf.PI * 135f * t) * thudEnv;

            float chirpEnv = Mathf.Exp(-Mathf.Abs(t - 0.12f) * 32f);
            float chirp = Mathf.Sin(2f * Mathf.PI * Mathf.Lerp(980f, 1560f, Mathf.Clamp01((t - 0.06f) / 0.14f)) * t) * chirpEnv;

            data[i] = Mathf.Clamp(thud * 0.55f + chirp * 0.55f, -0.9f, 0.9f);
        }

        AudioClip clip = AudioClip.Create("LandmineArmBeep", samples, 1, sampleRate, false);
        clip.SetData(data, 0);
        return clip;
    }

    private static AudioClip CreateLandmineTriggerClickSound()
    {
        int sampleRate = 44100;
        int samples = (int)(sampleRate * 0.16f); // Sharp mechanical pressure snap + urgent high double chirp
        float[] data = new float[samples];

        for (int i = 0; i < samples; i++)
        {
            float t = (float)i / sampleRate;
            float snapEnv = Mathf.Exp(-t * 95f);
            float noise = (Random.value * 2f - 1f) * snapEnv * 0.6f;
            float clickTone = Mathf.Sin(2f * Mathf.PI * 2200f * t) * snapEnv;

            float beep1 = Mathf.Sin(2f * Mathf.PI * 1950f * t) * Mathf.Exp(-Mathf.Abs(t - 0.045f) * 80f);
            float beep2 = Mathf.Sin(2f * Mathf.PI * 2450f * t) * Mathf.Exp(-Mathf.Abs(t - 0.105f) * 80f);

            data[i] = Mathf.Clamp(clickTone * 0.6f + noise + (beep1 + beep2) * 0.55f, -0.95f, 0.95f);
        }

        AudioClip clip = AudioClip.Create("LandmineTriggerClick", samples, 1, sampleRate, false);
        clip.SetData(data, 0);
        return clip;
    }
}
