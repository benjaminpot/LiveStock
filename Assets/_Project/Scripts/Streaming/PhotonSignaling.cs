using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Photon.Client;
using Photon.Realtime;
using Unity.RenderStreaming;
using Unity.RenderStreaming.Signaling;
using Unity.WebRTC;
using UnityEngine;

namespace LiveStock.Streaming
{
    /// <summary>
    /// Render Streaming <see cref="ISignaling"/> that relays signaling messages through
    /// a Photon Realtime room. Unity creates the room and is the "host"; browsers join
    /// it and talk only to the host actor. Messages are the same JSON shapes the
    /// WebSocket signaling server used, sent as Photon event <see cref="EventCode"/>.
    /// Once WebRTC is connected, video and data channels flow peer-to-peer.
    /// </summary>
    public sealed class PhotonSignaling : ISignaling, IConnectionCallbacks, IMatchmakingCallbacks, IInRoomCallbacks, IOnEventCallback
    {
        /// <summary>Photon event code carrying one JSON signaling message.</summary>
        public const byte EventCode = 120;
        /// <summary>Room property holding the Unity host's actor number.</summary>
        public const string HostPropertyKey = "lsHost";
        private const float ReconnectDelaySeconds = 5f;

        private readonly PhotonSignalingSettings m_settings;
        private readonly SynchronizationContext m_mainThreadContext;
        private readonly string m_roomName;
        private readonly RealtimeClient m_client = new RealtimeClient(ConnectionProtocol.Udp);

        // connectionId -> browser actor number that owns it.
        private readonly Dictionary<string, int> m_connectionOwners = new Dictionary<string, int>();

        private PhotonSignalingPump m_pump;
        private bool m_running;
        private float m_reconnectAt = -1f;

        public PhotonSignaling(SignalingSettings signalingSettings, SynchronizationContext mainThreadContext)
        {
            if (signalingSettings == null)
                throw new ArgumentNullException(nameof(signalingSettings));
            if (!(signalingSettings is PhotonSignalingSettings settings))
                throw new ArgumentException("signalingSettings is not PhotonSignalingSettings");

            m_settings = settings;
            m_mainThreadContext = mainThreadContext;
            m_roomName = settings.ResolveRoomName();
        }

        public string Url => $"photon://{m_settings.region}/{m_roomName}";

        public event OnStartHandler OnStart;
        public event OnConnectHandler OnCreateConnection;
        public event OnDisconnectHandler OnDestroyConnection;
        public event OnOfferHandler OnOffer;
        public event OnAnswerHandler OnAnswer;
        public event OnIceCandidateHandler OnIceCandidate;

        public void Start()
        {
            if (m_running)
                throw new InvalidOperationException("This object is already started.");
            if (string.IsNullOrWhiteSpace(m_settings.appId))
            {
                RenderStreaming.Logger.Log(LogType.Error,
                    "Signaling: Photon App Id is empty. Set it on the PhotonSignalingSettings (Render Streaming settings asset).");
                return;
            }

            m_running = true;
            m_client.AddCallbackTarget(this);
            m_pump = PhotonSignalingPump.Create(this);
            Connect();
        }

        public void Stop()
        {
            if (!m_running)
                return;
            m_running = false;
            m_reconnectAt = -1f;
            m_connectionOwners.Clear();
            m_client.RemoveCallbackTarget(this);
            if (m_client.IsConnected)
                m_client.Disconnect();
            if (m_pump != null)
                UnityEngine.Object.Destroy(m_pump.gameObject);
            m_pump = null;
        }

        // Called every frame by the pump on the main thread.
        internal void Tick()
        {
            m_client.Service();
            if (m_running && m_reconnectAt > 0f && Time.realtimeSinceStartup >= m_reconnectAt)
            {
                m_reconnectAt = -1f;
                Connect();
            }
        }

        private void Connect()
        {
            var appSettings = new AppSettings
            {
                AppIdRealtime = m_settings.appId.Trim(),
                AppVersion = m_settings.appVersion,
                FixedRegion = string.IsNullOrWhiteSpace(m_settings.region) ? null : m_settings.region.Trim(),
                Protocol = ConnectionProtocol.Udp,
            };
            m_client.ClientType = ClientAppType.Realtime;
            RenderStreaming.Logger.Log($"Signaling: Connecting to Photon region '{appSettings.FixedRegion}', room '{m_roomName}'.");
            if (!m_client.ConnectUsingSettings(appSettings))
                ScheduleReconnect();
        }

        private void ScheduleReconnect()
        {
            if (m_running)
                m_reconnectAt = Time.realtimeSinceStartup + ReconnectDelaySeconds;
        }

        #region ISignaling outgoing

        public void OpenConnection(string connectionId)
        {
            // Same as the WebSocket server in public mode: acknowledge locally.
            Post(() => OnCreateConnection?.Invoke(this, connectionId, true));
        }

        public void CloseConnection(string connectionId)
        {
            Send(new PhotonSignalingMessage { type = "disconnect", connectionId = connectionId }, connectionId);
            m_connectionOwners.Remove(connectionId);
            Post(() => OnDestroyConnection?.Invoke(this, connectionId));
        }

        public void SendOffer(string connectionId, RTCSessionDescription offer) =>
            Send(new PhotonSignalingMessage { type = "offer", connectionId = connectionId, sdp = offer.sdp }, connectionId);

        public void SendAnswer(string connectionId, RTCSessionDescription answer) =>
            Send(new PhotonSignalingMessage { type = "answer", connectionId = connectionId, sdp = answer.sdp }, connectionId);

        public void SendCandidate(string connectionId, RTCIceCandidate candidate) =>
            Send(new PhotonSignalingMessage
            {
                type = "candidate",
                connectionId = connectionId,
                candidate = candidate.Candidate,
                sdpMid = candidate.SdpMid,
                sdpMLineIndex = candidate.SdpMLineIndex.GetValueOrDefault(0),
            }, connectionId);

        private void Send(PhotonSignalingMessage message, string connectionId)
        {
            if (!m_client.InRoom)
            {
                RenderStreaming.Logger.Log(LogType.Error, $"Signaling: Not in Photon room. Unable to send {message.type}.");
                return;
            }

            var args = new RaiseEventArgs();
            if (connectionId != null && m_connectionOwners.TryGetValue(connectionId, out int actor))
                args.TargetActors = new[] { actor };
            else
                args.Receivers = ReceiverGroup.Others;

            string json = JsonUtility.ToJson(message);
            m_client.OpRaiseEvent(EventCode, json, args, SendOptions.SendReliable);
        }

        #endregion

        #region Photon callbacks

        public void OnConnectedToMaster()
        {
            var options = new RoomOptions
            {
                IsVisible = false,
                MaxPlayers = 0,
                PlayerTtl = 0,
                EmptyRoomTtl = 0,
                PublishUserId = false,
            };
            m_client.OpJoinOrCreateRoom(new EnterRoomArgs { RoomName = m_roomName, RoomOptions = options });
        }

        public void OnJoinedRoom()
        {
            int self = m_client.LocalPlayer.ActorNumber;
            // Browsers wait in the room between rounds (and before the first MainGame), so other
            // players are normal. Only a host property naming another actor still present means
            // a second Unity host shares this room.
            var room = m_client.CurrentRoom;
            if (room.CustomProperties.TryGetValue(HostPropertyKey, out object previous) && previous is int previousHost &&
                previousHost != self && room.Players.ContainsKey(previousHost))
                RenderStreaming.Logger.Log(LogType.Warning,
                    $"Signaling: Photon room '{m_roomName}' already has a Unity host (actor {previousHost}). Viewers may connect to the wrong one.");
            m_client.OpSetCustomPropertiesOfRoom(new PhotonHashtable { { HostPropertyKey, self } });

            RenderStreaming.Logger.Log($"Signaling: Joined Photon room '{m_roomName}' as host actor {self}.");
            ViewerLinks.Announce(m_settings.viewerUrl, m_roomName);

            Post(() => OnStart?.Invoke(this));
        }

        public void OnJoinRoomFailed(short returnCode, string message)
        {
            RenderStreaming.Logger.Log(LogType.Error, $"Signaling: Join Photon room failed ({returnCode}): {message}");
            m_client.Disconnect();
        }

        public void OnCreateRoomFailed(short returnCode, string message) => OnJoinRoomFailed(returnCode, message);

        public void OnDisconnected(DisconnectCause cause)
        {
            if (!m_running)
                return;
            RenderStreaming.Logger.Log(LogType.Warning, $"Signaling: Photon disconnected ({cause}). Reconnecting in {ReconnectDelaySeconds}s.");
            DropAllConnections();
            ScheduleReconnect();
        }

        public void OnPlayerLeftRoom(Player otherPlayer)
        {
            var owned = m_connectionOwners.Where(p => p.Value == otherPlayer.ActorNumber).Select(p => p.Key).ToList();
            foreach (var connectionId in owned)
            {
                m_connectionOwners.Remove(connectionId);
                Post(() => OnDestroyConnection?.Invoke(this, connectionId));
            }
        }

        public void OnEvent(EventData photonEvent)
        {
            if (photonEvent.Code != EventCode || !(photonEvent.CustomData is string json))
                return;

            PhotonSignalingMessage msg;
            try
            {
                msg = JsonUtility.FromJson<PhotonSignalingMessage>(json);
            }
            catch (Exception ex)
            {
                RenderStreaming.Logger.Log(LogType.Error, "Signaling: Failed to parse Photon message: " + ex.Message);
                return;
            }
            if (msg == null || string.IsNullOrEmpty(msg.connectionId))
                return;

            int sender = photonEvent.Sender;
            if (m_connectionOwners.TryGetValue(msg.connectionId, out int owner) && owner != sender)
            {
                RenderStreaming.Logger.Log(LogType.Warning, $"Signaling: Actor {sender} used connection {msg.connectionId} owned by {owner}. Ignored.");
                return;
            }

            switch (msg.type)
            {
                case "connect":
                    m_connectionOwners[msg.connectionId] = sender;
                    break;
                case "disconnect":
                    if (m_connectionOwners.Remove(msg.connectionId))
                        Post(() => OnDestroyConnection?.Invoke(this, msg.connectionId));
                    break;
                case "offer":
                    m_connectionOwners[msg.connectionId] = sender;
                    var offer = new DescData { connectionId = msg.connectionId, sdp = msg.sdp, type = "offer", polite = false };
                    Post(() => OnOffer?.Invoke(this, offer));
                    break;
                case "answer":
                    var answer = new DescData { connectionId = msg.connectionId, sdp = msg.sdp, type = "answer" };
                    Post(() => OnAnswer?.Invoke(this, answer));
                    break;
                case "candidate":
                    var candidate = new CandidateData
                    {
                        connectionId = msg.connectionId,
                        candidate = msg.candidate,
                        sdpMid = msg.sdpMid,
                        sdpMLineIndex = msg.sdpMLineIndex,
                    };
                    Post(() => OnIceCandidate?.Invoke(this, candidate));
                    break;
            }
        }

        private void DropAllConnections()
        {
            var ids = m_connectionOwners.Keys.ToList();
            m_connectionOwners.Clear();
            foreach (var connectionId in ids)
                Post(() => OnDestroyConnection?.Invoke(this, connectionId));
        }

        private void Post(Action action)
        {
            if (m_mainThreadContext != null)
                m_mainThreadContext.Post(_ => action(), null);
            else
                action();
        }

        // Unused callbacks.
        public void OnConnected() { }
        public void OnRegionListReceived(RegionHandler regionHandler) { }
        public void OnCustomAuthenticationResponse(Dictionary<string, object> data) { }
        public void OnCustomAuthenticationFailed(string debugMessage) { }
        public void OnFriendListUpdate(List<FriendInfo> friendList) { }
        public void OnCreatedRoom() { }
        public void OnJoinRandomFailed(short returnCode, string message) { }
        public void OnLeftRoom() { }
        public void OnPlayerEnteredRoom(Player newPlayer) { }
        public void OnRoomPropertiesUpdate(PhotonHashtable propertiesThatChanged) { }
        public void OnPlayerPropertiesUpdate(Player targetPlayer, PhotonHashtable changedProps) { }
        public void OnMasterClientSwitched(Player newMasterClient) { }

        #endregion
    }

    [Serializable]
    internal class PhotonSignalingMessage
    {
        public string type;
        public string connectionId;
        public string sdp;
        public string candidate;
        public string sdpMid;
        public int sdpMLineIndex;
    }

    /// <summary>Hidden object that services the Photon client every frame.</summary>
    internal sealed class PhotonSignalingPump : MonoBehaviour
    {
        private PhotonSignaling m_owner;

        public static PhotonSignalingPump Create(PhotonSignaling owner)
        {
            var go = new GameObject("[PhotonSignaling]") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            var pump = go.AddComponent<PhotonSignalingPump>();
            pump.m_owner = owner;
            return pump;
        }

        private void Update() => m_owner?.Tick();
    }
}
