using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace LiveStock.Streaming
{
    /// <summary>
    /// Shared state for the viewer page links. The audience link (QR code) carries only
    /// the room; the hunter link also carries <see cref="HunterKey"/>, which Unity checks
    /// before admitting a web player as a hunter.
    /// </summary>
    public static class ViewerLinks
    {
        // No 0/O/1/I/L so the key can be read aloud or typed by hand.
        private const string KeyAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
        public const string LinksFileName = "viewer-links.txt";
        private const string MissingBaseUrl = "<Viewer Url>";

        /// <summary>Key the hunter link must carry. Set by the CCTV host before signaling starts.</summary>
        public static string HunterKey { get; set; }

        public static string CreateKey(int length = 8)
        {
            var bytes = new byte[length];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(bytes);
            var key = new StringBuilder(length);
            foreach (byte b in bytes)
                key.Append(KeyAlphabet[b % KeyAlphabet.Length]);
            return key.ToString();
        }

        /// <summary>Value after a command line switch such as <c>-hunterKey ABC</c>, or null.</summary>
        public static string ReadCommandLine(string name)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(args[i + 1]))
                    return args[i + 1].Trim();
            }
            return null;
        }

        /// <summary>Audience link for the QR code. Without a base URL a placeholder is used.</summary>
        public static string AudienceUrl(string baseUrl, string room) =>
            $"{BaseOrPlaceholder(baseUrl)}?room={Uri.EscapeDataString(room)}";

        /// <summary>Private link for hunters, or null when no hunter key is set.</summary>
        public static string HunterUrl(string baseUrl, string room) =>
            string.IsNullOrEmpty(HunterKey) ? null
                : $"{AudienceUrl(baseUrl, room)}&key={Uri.EscapeDataString(HunterKey)}";

        /// <summary>
        /// Prints both links to the log and, in a built player, writes them to
        /// <see cref="LinksFileName"/> next to the .exe. Safe to call without a Viewer Url:
        /// the links then start with a placeholder, but the room and key are still shown.
        /// </summary>
        public static void Announce(string baseUrl, string room)
        {
            string audience = AudienceUrl(baseUrl, room);
            string hunter = HunterUrl(baseUrl, room);

            var text = new StringBuilder();
            text.AppendLine($"[ViewerLinks] 觀眾網址（做成 QR code）: {audience}");
            if (hunter != null)
                text.AppendLine($"[ViewerLinks] 獵殺方專屬連結（只傳給獵人）: {hunter}");
            if (string.IsNullOrWhiteSpace(baseUrl))
                text.AppendLine("[ViewerLinks] 尚未設定 Viewer Url：請把 <Viewer Url> 換成你的 GitHub Pages 網址（結尾要有 /），或在 bat 設定 VIEWERURL。");

            Debug.Log(text.ToString().TrimEnd());

            if (Application.isEditor)
                return;
            try
            {
                string dir = Path.GetDirectoryName(Application.dataPath);
                File.WriteAllText(Path.Combine(dir, LinksFileName), text.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ViewerLinks] Could not write {LinksFileName}: {ex.Message}");
            }
        }

        private static string BaseOrPlaceholder(string baseUrl) =>
            string.IsNullOrWhiteSpace(baseUrl) ? MissingBaseUrl : baseUrl.Trim();
    }
}
