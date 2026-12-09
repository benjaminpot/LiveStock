using System;
using System.Collections.Generic;
using Unity.RenderStreaming;
using UnityEngine;

namespace LiveStock.Streaming
{
    /// <summary>
    /// Render Streaming signaling settings that exchange WebRTC offer/answer/ICE
    /// through a Photon Realtime room instead of a self-hosted WebSocket server.
    /// The browser client (WebApp/client/src/photonsignaling.js) must use the
    /// same App Id, region and app version.
    /// </summary>
    [Serializable, SignalingType("photon")]
    public class PhotonSignalingSettings : SignalingSettings
    {
        public const string DefaultRoomName = "LIVESTOCK-DEV";

        /// <summary>
        /// Set by game code (ServerOnly) to the Fusion session name before signaling
        /// starts. Used only when the Inspector room name is empty, so viewers join
        /// the signaling room that matches the running game session.
        /// </summary>
        public static string SessionRoomName { get; set; }

        [SerializeField, Tooltip("Photon Realtime App Id (a Realtime app, not the Fusion app). Must match the web client's photon-config.")]
        protected string m_appId;

        [SerializeField, Tooltip("Photon region, e.g. asia, jp, eu, us. Must match the web client.")]
        protected string m_region = "asia";

        [SerializeField, Tooltip("Photon app version. Clients only meet when this matches the web client.")]
        protected string m_appVersion = "livestock-signaling-1";

        [SerializeField, Tooltip("Signaling room name. Leave empty to follow the Fusion session name.")]
        protected string m_roomName;

        [SerializeField, Tooltip("Optional public URL of the viewer page, e.g. https://USER.github.io/REPO/receiver/live.html. Logged with ?room= for the QR code.")]
        protected string m_viewerUrl;

        [SerializeField, Tooltip("Set a list of STUN/TURN servers.")]
        protected IceServer[] m_iceServers;

        public override Type signalingClass => typeof(PhotonSignaling);
        public override IReadOnlyCollection<IceServer> iceServers => m_iceServers;

        public string appId => m_appId;
        public string region => m_region;
        public string appVersion => m_appVersion;
        public string viewerUrl => m_viewerUrl;

        /// <summary>Signaling room actually used: Inspector value, else Fusion session, else default.</summary>
        public string ResolveRoomName()
        {
            if (!string.IsNullOrWhiteSpace(m_roomName))
                return m_roomName.Trim();
            if (!string.IsNullOrWhiteSpace(SessionRoomName))
                return SessionRoomName.Trim();
            return DefaultRoomName;
        }

        public PhotonSignalingSettings()
        {
            m_iceServers = new[]
            {
                new IceServer(urls: new[] { "stun:stun.l.google.com:19302" })
            };
        }

        /// <summary>Supports -signalingRoom, -photonAppId, -photonRegion and -viewerUrl command line overrides.</summary>
        public override bool ParseArguments(string[] arguments)
        {
            if (arguments == null)
                throw new ArgumentNullException(nameof(arguments));

            m_roomName = ReadArgument(arguments, "-signalingRoom") ?? m_roomName;
            m_appId = ReadArgument(arguments, "-photonAppId") ?? m_appId;
            m_region = ReadArgument(arguments, "-photonRegion") ?? m_region;
            m_viewerUrl = ReadArgument(arguments, "-viewerUrl") ?? m_viewerUrl;
            return true;
        }

        private static string ReadArgument(IList<string> arguments, string name)
        {
            for (int i = 0; i < arguments.Count - 1; i++)
            {
                if (string.Equals(arguments[i], name, StringComparison.OrdinalIgnoreCase))
                    return arguments[i + 1];
            }
            return null;
        }
    }
}
