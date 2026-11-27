using UnityEngine;

/// <summary>
/// Общие визуальные токены интерфейса «Бункера».
/// Класс содержит только оформление и не зависит от состояния партии.
/// </summary>
public static class BunkerUiTokens
{
    public static readonly Color BrandPink = Hex("#F73785");
    public static readonly Color ActionBlue = Hex("#44A1D7");
    public static readonly Color ActionBlueHover = Hex("#66B9E5");
    public static readonly Color Lavender = Hex("#A096D2");
    public static readonly Color MutedPurple = Hex("#A775AE");
    public static readonly Color SurfaceRaised = Hex("#37355D");
    public static readonly Color SurfaceBase = Hex("#1C1839");
    public static readonly Color InteractiveSurface = Hex("#26213F");
    public static readonly Color BackgroundDeep = Hex("#020206");
    public static readonly Color TextPrimary = Hex("#F0EDF8");
    public static readonly Color TextSecondary = Hex("#D5D0E5");
    public static readonly Color TextSubtle = Hex("#C2BAD9");
    public static readonly Color TextOnAction = Hex("#020206");

    public const float R1 = 4f;
    public const float R2 = 8f;
    public const float R3 = 12f;
    public const float R4 = 16f;
    public const float R5 = 24f;

    public const float T1 = 14f;
    public const float T2 = 16f;
    public const float T3 = 18f;
    public const float T4 = 20f;
    public const float T5 = 23f;
    public const float T6 = 27f;

    public const float FeedMaxWidth = 1280f;
    public const float FeedHorizontalPadding = 16f;

    public static Color WithAlpha(Color color, float alpha)
    {
        color.a = Mathf.Clamp01(alpha);
        return color;
    }

    public static Color CardAccent(string cardType)
    {
        switch (cardType)
        {
            case "profession": return Hex("#5A5650");
            case "age": return Hex("#9A6236");
            case "health": return Hex("#4D9635");
            case "phobia": return Hex("#C13C3A");
            case "fact": return Hex("#9B9995");
            case "hobby": return Hex("#A13D83");
            case "baggage": return Hex("#4F6FC2");
            default: return Lavender;
        }
    }

    public static Color StatusAccent(bool isAlive, bool isExiled)
    {
        if (isExiled)
            return MutedPurple;

        return isAlive ? Hex("#176B39") : Hex("#8A252A");
    }

    private static Color Hex(string value)
    {
        return ColorUtility.TryParseHtmlString(value, out Color color)
            ? color
            : Color.white;
    }
}
