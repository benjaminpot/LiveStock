using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Unity.RenderStreaming;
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

        /// <summary>Key the hunter link must carry. Set when the Lobby opens (or by the CCTV host in test scenes).</summary>
        public static string HunterKey { get; set; }

        /// <summary>Last links passed to <see cref="Announce"/>, for the server UI. Null before the first announce.</summary>
        public static string LastAudienceUrl { get; private set; }
        public static string LastHunterUrl { get; private set; }

        /// <summary>
        /// Makes sure a hunter key exists. A key lives for the whole run: once a hunter link
        /// is handed out, scene loads and new rounds must not invalidate it.
        /// Priority: -hunterKey command line, then a key already in use, then
        /// <paramref name="preferredKey"/> (an Inspector value), then a generated key.
        /// </summary>
        public static void EnsureHunterKey(string preferredKey = null)
        {
            string commandLineKey = ReadCommandLine("-hunterKey");
            if (!string.IsNullOrEmpty(commandLineKey))
                HunterKey = commandLineKey;
            else if (!string.IsNullOrEmpty(HunterKey))
                return;
            else if (!string.IsNullOrWhiteSpace(preferredKey))
                HunterKey = preferredKey.Trim();
            else
                HunterKey = CreateKey();
        }

        /// <summary>
        /// Announces the links as soon as the Fusion session (Lobby) exists, before MainGame
        /// and its CCTV host are loaded. The viewer page waits in the Photon room until the
        /// CCTV host joins, so hunters can open the link early. Room and viewer URL resolve
        /// the same way <see cref="PhotonSignaling"/> will: command line, settings asset, session name.
        /// </summary>
        public static void AnnounceForSession(string sessionName)
        {
            EnsureHunterKey();
            if (!string.IsNullOrWhiteSpace(sessionName))
                PhotonSignalingSettings.SessionRoomName = sessionName;
            var settings = RenderStreaming.GetSignalingSettings<PhotonSignalingSettings>();
            string room = ReadCommandLine("-signalingRoom")
                ?? settings?.ResolveRoomName()
                ?? (string.IsNullOrWhiteSpace(sessionName) ? PhotonSignalingSettings.DefaultRoomName : sessionName.Trim());
            string baseUrl = ReadCommandLine("-viewerUrl") ?? settings?.viewerUrl;
            Announce(baseUrl, room);
        }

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
            if (audience == LastAudienceUrl && hunter == LastHunterUrl)
                return; // Already announced at Lobby time; MainGame's signaling join repeats it.
            LastAudienceUrl = audience;
            LastHunterUrl = hunter;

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
