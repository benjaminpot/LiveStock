import * as Logger from "./logger.js";

// Must match LiveStock.Streaming.PhotonSignaling in Unity.
const EVENT_CODE = 120;
const HOST_PROPERTY = 'lsHost';
const JOIN_TIMEOUT_MS = 15000;
const ERROR_GAME_DOES_NOT_EXIST = 32758;
const ERROR_MAX_CCU_REACHED = 32757;

let photonLoad = null;

/** Error whose message is safe to show to the viewer. */
function signalingError(message) {
  const error = new Error(message);
  error.name = 'SignalingError';
  return error;
}

/** Loads the vendored Photon SDK (a classic script that defines window.Photon) once. */
function loadPhoton() {
  if (window.Photon) return Promise.resolve(window.Photon);
  if (!photonLoad) {
    photonLoad = new Promise((resolve, reject) => {
      const script = document.createElement('script');
      script.src = new URL('./vendor/photon-realtime.js', import.meta.url).href;
      script.onload = () => window.Photon ? resolve(window.Photon) : reject(signalingError('Photon SDK 載入失敗。'));
      script.onerror = () => { photonLoad = null; reject(signalingError('Photon SDK 載入失敗。')); };
      document.head.appendChild(script);
    });
  }
  return photonLoad;
}

/**
 * Render Streaming signaling over a Photon Realtime room, API-compatible with
 * WebSocketSignaling. Unity creates the room and publishes its actor number in the
 * room property "lsHost"; this client joins (never creates) and only talks to it.
 */
export class PhotonSignaling extends EventTarget {
  /**
   * @param {{appId: string, region: string, appVersion: string}} options
   * @param {string} roomName
   */
  constructor(options, roomName) {
    super();
    this.options = options;
    this.roomName = roomName;
    this.client = null;
    this.hostActor = null;
    this.connectionIds = new Set();
  }

  async start() {
    if (!this.options || !this.options.appId) {
      throw signalingError('尚未設定 Photon App Id（js/site-config.js）。');
    }
    const Photon = await loadPhoton();
    const LBC = Photon.LoadBalancing.LoadBalancingClient;
    const client = new LBC(Photon.ConnectionProtocol.Wss, this.options.appId, this.options.appVersion);
    client.autoJoinLobby = false;
    client.setLogLevel(Photon.LogLevel.WARN);
    this.client = client;

    await new Promise((resolve, reject) => {
      let settled = false;
      const finish = (error) => {
        if (settled) return;
        settled = true;
        clearTimeout(timer);
        if (error) {
          this._shutdown();
          reject(error);
        } else {
          resolve();
        }
      };
      const timer = setTimeout(() => finish(signalingError('連線逾時，請確認主機已啟動。')), JOIN_TIMEOUT_MS);
      const tryResolveHost = () => {
        const host = client.myRoom().getCustomProperty(HOST_PROPERTY);
        if (typeof host === 'number') {
          this.hostActor = host;
          finish();
        }
      };

      client.onStateChange = (state) => {
        Logger.log(`Photon state: ${LBC.StateToName(state)}`);
        if (state === LBC.State.ConnectedToMaster) {
          client.joinRoom(this.roomName);
        } else if (state === LBC.State.Disconnected || state === LBC.State.Error) {
          if (!settled) finish(signalingError('無法連到 Photon 伺服器。'));
          else this._onHostLost();
        }
      };
      client.onOperationResponse = (errCode, errMsg, code) => {
        if (errCode && code === Photon.LoadBalancing.Constants.OperationCode.JoinGame) {
          if (errCode === ERROR_GAME_DOES_NOT_EXIST) finish(signalingError(`找不到房間「${this.roomName}」，請確認主機已啟動。`));
          else if (errCode === ERROR_MAX_CCU_REACHED) finish(signalingError('目前連線人數已滿，請稍後再試。'));
          else finish(signalingError(`加入房間失敗（${errCode}）：${errMsg}`));
        }
      };
      client.onError = (errCode, errMsg) => {
        Logger.warn(`Photon error ${errCode}: ${errMsg}`);
        if (!settled) finish(signalingError(`Photon 錯誤（${errCode}）：${errMsg}`));
      };
      client.onJoinRoom = () => tryResolveHost();
      client.onMyRoomPropertiesChange = () => {
        if (!settled) {
          tryResolveHost();
          return;
        }
        // Unity reconnected and took a new actor number.
        const host = client.myRoom().getCustomProperty(HOST_PROPERTY);
        if (typeof host === 'number' && host !== this.hostActor) {
          this._onHostLost();
        }
      };
      client.onActorLeave = (actor) => {
        if (actor && actor.actorNr === this.hostActor) this._onHostLost();
      };
      client.onEvent = (code, content, actorNr) => this._onEvent(code, content, actorNr);

      client.connectToRegionMaster(this.options.region);
    });
  }

  async stop() {
    this._shutdown();
  }

  _shutdown() {
    const client = this.client;
    this.client = null;
    if (!client) return;
    client.onStateChange = () => {};
    client.onActorLeave = () => {};
    client.onMyRoomPropertiesChange = () => {};
    client.onEvent = () => {};
    try {
      client.disconnect();
    } catch (error) {
      Logger.warn(`Photon disconnect failed: ${error}`);
    }
  }

  _onHostLost() {
    for (const connectionId of [...this.connectionIds]) {
      this.connectionIds.delete(connectionId);
      this.dispatchEvent(new CustomEvent('disconnect', { detail: { connectionId } }));
    }
  }

  _onEvent(code, content, actorNr) {
    if (code !== EVENT_CODE || actorNr !== this.hostActor || typeof content !== 'string') return;
    let msg;
    try {
      msg = JSON.parse(content);
    } catch {
      return;
    }
    if (!msg || !this.connectionIds.has(msg.connectionId)) return;
    Logger.log(msg);

    switch (msg.type) {
      case 'disconnect':
        this.connectionIds.delete(msg.connectionId);
        this.dispatchEvent(new CustomEvent('disconnect', { detail: { connectionId: msg.connectionId } }));
        break;
      case 'offer':
        this.dispatchEvent(new CustomEvent('offer', { detail: { connectionId: msg.connectionId, sdp: msg.sdp, polite: true } }));
        break;
      case 'answer':
        this.dispatchEvent(new CustomEvent('answer', { detail: { connectionId: msg.connectionId, sdp: msg.sdp } }));
        break;
      case 'candidate':
        this.dispatchEvent(new CustomEvent('candidate', {
          detail: { connectionId: msg.connectionId, candidate: msg.candidate, sdpMLineIndex: msg.sdpMLineIndex, sdpMid: msg.sdpMid }
        }));
        break;
      default:
        break;
    }
  }

  _send(message) {
    if (!this.client || !this.client.isJoinedToRoom() || this.hostActor === null) {
      Logger.warn(`Photon signaling not joined; dropped ${message.type}.`);
      return;
    }
    this.client.raiseEvent(EVENT_CODE, JSON.stringify(message), { targetActors: [this.hostActor] });
  }

  createConnection(connectionId) {
    this.connectionIds.add(connectionId);
    this._send({ type: 'connect', connectionId });
    // The WebSocket server answered "connect" with polite=true in public mode; do the same locally.
    this.dispatchEvent(new CustomEvent('connect', { detail: { connectionId, polite: true } }));
  }

  deleteConnection(connectionId) {
    this._send({ type: 'disconnect', connectionId });
    this.connectionIds.delete(connectionId);
    this.dispatchEvent(new CustomEvent('disconnect', { detail: { connectionId } }));
  }

  sendOffer(connectionId, sdp) {
    this._send({ type: 'offer', connectionId, sdp });
  }

  sendAnswer(connectionId, sdp) {
    this._send({ type: 'answer', connectionId, sdp });
  }

  // RenderStreaming calls (connectionId, candidate, sdpMid, sdpMLineIndex).
  sendCandidate(connectionId, candidate, sdpMid, sdpMLineIndex) {
    this._send({ type: 'candidate', connectionId, candidate, sdpMid, sdpMLineIndex: sdpMLineIndex ?? 0 });
  }
}
