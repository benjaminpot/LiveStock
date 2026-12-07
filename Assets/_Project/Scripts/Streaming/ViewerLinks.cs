using System;
using System.Security.Cryptography;
using System.Text;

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

        /// <summary>Audience link for the QR code.</summary>
        public static string AudienceUrl(string baseUrl, string room) =>
            $"{baseUrl.Trim()}?room={Uri.EscapeDataString(room)}";

        /// <summary>Private link for hunters, or null when no hunter key is set.</summary>
        public static string HunterUrl(string baseUrl, string room) =>
            string.IsNullOrEmpty(HunterKey) ? null
                : $"{AudienceUrl(baseUrl, room)}&key={Uri.EscapeDataString(HunterKey)}";
    }
}
