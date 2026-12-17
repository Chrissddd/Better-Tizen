using System;
using Tizen.NUI;
using Tizen.NUI.BaseComponents;

// Google Material 3 Expressive Dynamic Color & Motion Physics engine for Tizen 10 NUI.
// Generates tonal dark-theme color roles from the focused app or HDMI device brand color,
// and creates native hardware spring physics (AlphaFunctionSpringData) with safe fallbacks.
internal sealed class MaterialPalette
{
    public Color Seed { get; init; }
    public Color Primary { get; init; }
    public Color OnPrimary { get; init; }
    public Color PrimaryContainer { get; init; }
    public Color OnPrimaryContainer { get; init; }
    public Color HeroSurface { get; init; }
    public Color HeroBorder { get; init; }
    public Color GlassSurface { get; init; }
    public Color GlassSurfaceFocused { get; init; }
    public Color GlassRefract { get; init; }
    public Color AuraStrong { get; init; }
    public Color AuraSoft { get; init; }
    public Color FocusGlow { get; init; }
}

internal static class MaterialExpressive
{
    static bool springApiFailed;
    static bool blurApiFailed;

    // Default Material 3 Sapphire seed when a source/app has a near-achromatic dark card.
    static readonly Color DefaultSeed = new Color(0.24f, 0.48f, 0.96f, 1f);
    static readonly Color InkDark = new Color(0.043f, 0.075f, 0.169f, 1f);

    public static MaterialPalette FromBrand(string action, string appId, string hexBackground)
    {
        Color seed = BrandSeed(action, appId, hexBackground);
        RgbToHsl(seed.R, seed.G, seed.B, out float h, out float s, out _);
        // Keep dynamic color expressive yet calm in a dark living room.
        float sat = Math.Clamp(s < 0.18f ? 0.58f : s, 0.42f, 0.92f);
        if (s < 0.12f)
            h = 222f / 360f; // Google Sapphire fallback for pure black/gray brands

        var primary = HslToColor(h, Math.Min(1f, sat * 0.95f), 0.78f, 1f);
        var primaryContainer = HslToColor(h, Math.Min(0.85f, sat * 0.78f), 0.22f, 0.78f);
        var onPrimaryContainer = HslToColor(h, Math.Min(0.95f, sat * 0.85f), 0.90f, 1f);
        var heroSurface = HslToColor(h, Math.Min(0.65f, sat * 0.62f), 0.12f, 0.78f);
        var heroBorder = HslToColor(h, Math.Min(0.95f, sat * 0.90f), 0.80f, 0.34f);
        var glassSurface = HslToColor(h, Math.Min(0.58f, sat * 0.56f), 0.14f, 0.45f);
        var glassSurfaceFocused = HslToColor(h, Math.Min(0.68f, sat * 0.66f), 0.19f, 0.64f);
        var glassRefract = HslToColor(h, Math.Min(0.95f, sat * 0.90f), 0.62f, 0.28f);
        var auraStrong = HslToColor(h, Math.Min(0.95f, sat * 0.90f), 0.46f, 0.36f);
        var auraSoft = HslToColor(h, Math.Min(0.85f, sat * 0.82f), 0.40f, 0.10f);
        var focusGlow = HslToColor(h, Math.Min(0.95f, sat * 0.95f), 0.56f, 0.52f);

        return new MaterialPalette
        {
            Seed = seed,
            Primary = primary,
            OnPrimary = InkDark,
            PrimaryContainer = primaryContainer,
            OnPrimaryContainer = onPrimaryContainer,
            HeroSurface = heroSurface,
            HeroBorder = heroBorder,
            GlassSurface = glassSurface,
            GlassSurfaceFocused = glassSurfaceFocused,
            GlassRefract = glassRefract,
            AuraStrong = auraStrong,
            AuraSoft = auraSoft,
            FocusGlow = focusGlow
        };
    }

    static Color BrandSeed(string action, string appId, string hexBackground)
    {
        string id = (appId ?? action ?? "").ToLowerInvariant();
        if (id.Contains("playstation") || id.Contains("ps5"))
            return new Color(0.22f, 0.44f, 0.98f, 1f);
        if (id.Contains("nintendo") || id.Contains("switch"))
            return new Color(0.90f, 0.18f, 0.28f, 1f);
        if (id.Contains("nuvio"))
            return new Color(0.55f, 0.34f, 0.98f, 1f);
        if (id.Contains("netflix"))
            return new Color(0.90f, 0.16f, 0.22f, 1f);
        if (id.Contains("viaplay"))
            return new Color(0.96f, 0.22f, 0.48f, 1f);
        if (id.Contains("skyshowtime"))
            return new Color(0.28f, 0.54f, 0.98f, 1f);
        if (id.Contains("apple"))
            return new Color(0.56f, 0.68f, 0.92f, 1f);
        if (!string.IsNullOrWhiteSpace(hexBackground))
        {
            var parsed = ParseHex(hexBackground);
            float luma = 0.2126f * parsed.R + 0.7152f * parsed.G + 0.0722f * parsed.B;
            if (luma >= 0.10f && luma <= 0.88f)
                return parsed;
        }
        return DefaultSeed;
    }

    public static Color ParseHex(string hex)
    {
        try
        {
            string h = (hex ?? "").TrimStart('#');
            if (h.Length == 6)
                return new Color(
                    Convert.ToInt32(h.Substring(0, 2), 16) / 255f,
                    Convert.ToInt32(h.Substring(2, 2), 16) / 255f,
                    Convert.ToInt32(h.Substring(4, 2), 16) / 255f,
                    1f);
        }
        catch { }
        return DefaultSeed;
    }

    // Material 3 Expressive Fast Spatial Spring (stiffness ~460, damping ~28, mass 1 -> lively slight overshoot)
    public static AlphaFunction ExpressiveSpring()
    {
        if (!springApiFailed)
        {
            try
            {
                var spring = new AlphaFunctionSpringData(460f, 28f, 1.0f);
                return new AlphaFunction(spring);
            }
            catch
            {
                springApiFailed = true;
            }
        }
        // Fallback: Material 3 Expressive overshoot cubic-bezier
        return new AlphaFunction(new Vector2(0.34f, 1.24f), new Vector2(0.22f, 1.0f));
    }

    // Material 3 Standard Emphasized Decelerate (for subtle color/aura/opacity shifts)
    public static AlphaFunction EmphasizedDecelerate() =>
        new AlphaFunction(new Vector2(0.05f, 0.70f), new Vector2(0.10f, 1.0f));

    // Hardware frosted glass background blur with fail-safe graceful degradation.
    public static void TryApplyGlassBlur(View view, float radius = 26f)
    {
        if (view == null || blurApiFailed)
            return;
        try
        {
            var effect = RenderEffect.CreateBackgroundBlurEffect(radius);
            if (effect != null)
            {
                view.SetRenderEffect(effect);
                effect.Activate();
            }
        }
        catch
        {
            blurApiFailed = true;
        }
    }

    static void RgbToHsl(float r, float g, float b, out float h, out float s, out float l)
    {
        float max = Math.Max(r, Math.Max(g, b));
        float min = Math.Min(r, Math.Min(g, b));
        l = (max + min) * 0.5f;
        float d = max - min;
        if (d < 0.0001f)
        {
            h = 0f;
            s = 0f;
            return;
        }
        s = l > 0.5f ? d / (2f - max - min) : d / (max + min);
        if (max == r)
            h = (g - b) / d + (g < b ? 6f : 0f);
        else if (max == g)
            h = (b - r) / d + 2f;
        else
            h = (r - g) / d + 4f;
        h /= 6f;
    }

    static Color HslToColor(float h, float s, float l, float a)
    {
        if (s < 0.0001f)
            return new Color(l, l, l, a);
        float q = l < 0.5f ? l * (1f + s) : l + s - l * s;
        float p = 2f * l - q;
        return new Color(HueToRgb(p, q, h + 1f / 3f), HueToRgb(p, q, h), HueToRgb(p, q, h - 1f / 3f), a);
    }

    static float HueToRgb(float p, float q, float t)
    {
        if (t < 0f) t += 1f;
        if (t > 1f) t -= 1f;
        if (t < 1f / 6f) return p + (q - p) * 6f * t;
        if (t < 0.5f) return q;
        if (t < 2f / 3f) return p + (q - p) * (2f / 3f - t) * 6f;
        return p;
    }
}
