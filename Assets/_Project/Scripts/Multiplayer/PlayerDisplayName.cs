using System.Globalization;
using System.Text;
using UnityEngine;

/// <summary>Player name rules shared by the menu (client) and the Server's validation.</summary>
public static class PlayerDisplayName
{
    /// <summary>Visible characters (text elements), so a CJK name and an emoji count as one each.</summary>
    public const int MaxLength = 12;
    const string PrefsKey = "LiveStock.PlayerName";

    /// <summary>Trims, drops control/format characters, collapses spaces and cuts to <see cref="MaxLength"/>.</summary>
    public static string Sanitize(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        var clean = new StringBuilder(raw.Length);
        bool space = false;
        foreach (char c in raw)
        {
            var category = char.GetUnicodeCategory(c);
            if (char.IsWhiteSpace(c)) { space = clean.Length > 0; continue; }
            // Zero-width marks (TMP's ​, RTL overrides) and control characters never reach other players.
            if (category == UnicodeCategory.Control || category == UnicodeCategory.Format) continue;
            if (space) { clean.Append(' '); space = false; }
            clean.Append(c);
        }
        // TMP rich text would let a name restyle or hide other players' labels.
        string text = clean.ToString().Replace('<', '‹').Replace('>', '›');
        var elements = StringInfo.GetTextElementEnumerator(text);
        var result = new StringBuilder(text.Length);
        int count = 0;
        while (count < MaxLength && elements.MoveNext()) { result.Append(elements.GetTextElement()); count++; }
        return result.ToString();
    }

    public static string RandomDefault() => $"Sheep-{Random.Range(1000, 10000)}";

    public static string LoadSaved() => Sanitize(PlayerPrefs.GetString(PrefsKey, string.Empty));

    public static void Save(string name)
    {
        PlayerPrefs.SetString(PrefsKey, name);
        PlayerPrefs.Save();
    }

    public static byte[] ToToken(string name) => Encoding.UTF8.GetBytes(Sanitize(name));

    /// <summary>Server: reads a client's connection token; an empty or invalid token yields an empty name.</summary>
    public static string FromToken(byte[] token)
    {
        if (token == null || token.Length == 0 || token.Length > 256) return string.Empty;
        try { return Sanitize(new UTF8Encoding(false, true).GetString(token)); }
        catch (System.ArgumentException) { return string.Empty; }
    }
}
