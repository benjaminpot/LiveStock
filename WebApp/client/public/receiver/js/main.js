import { getServerConfig, getRTCConfiguration } from "../../js/config.js";
import { createDisplayStringArray } from "../../js/stats.js";
import { VideoPlayer } from "../../js/videoplayer.js";
import { RenderStreaming } from "../../module/renderstreaming.js";
import { Signaling, WebSocketSignaling } from "../../module/signaling.js";
import { PhotonSignaling } from "../../module/photonsignaling.js";
import { siteConfig, getSignalingRoom, getHunterKey } from "../../js/site-config.js";
import { CCTVPanel } from "./cctv-panel.js";
import { CCTVVideo } from "./cctv-video.js";
import { CCTVAim } from "./cctv-aim.js";
import { MoneyPanel } from "./money-panel.js";
import { ShopPanel } from "./shop-panel.js";
import { InventoryPanel } from "./inventory-panel.js";
import { ItemUseController } from "./item-use-controller.js";
import { ChatPanel } from "./chat-panel.js";
import { AudienceVotePanel } from "./audience-vote-panel.js";
import { CCTVEffects } from "./cctv-effects.js";
import { sfx } from "./sfx.js";

/** @type {RenderStreaming} */
let renderstreaming;
/** @type {boolean} */
let useWebSocket;
/** @type {string | undefined} */
let signalingType;
let roomRole = null;
/** Viewer's choice while they want to stay in the room; survives host restarts between rounds. */
let pendingJoin = null;
let roundLocked = false;
let feedAlertTimer;

const roomForm = document.querySelector('[data-room-form]');
const roomFields = roomForm.querySelector('fieldset');
const roomName = roomForm.elements.displayName;
const roomStatus = document.querySelector('[data-room-status]');
const leaveRoom = document.querySelector('[data-room-leave]');
const roundResult = document.querySelector('[data-round-result]');
const roundResultTitle = roundResult.querySelector('[data-round-result-title]');
roundResult.querySelector('[data-round-result-leave]').addEventListener('click', () => closeRoom('已離開房間。'));
const fullDialog = document.querySelector('[data-room-full]');
const liveControls = document.querySelectorAll('[data-room-live]');
const playerControls = document.querySelectorAll('[data-player-only]');
const spectatorViews = document.querySelector('[data-spectator-views]');
const roundLocks = [...document.querySelectorAll('[data-round-lock]')];
const hunterButtons = [...spectatorViews.querySelectorAll('[data-hunter-choice]')];
const hunterStatus = spectatorViews.querySelector('[data-hunter-status]');
const mapPins = document.querySelector('.map-pins');
const crazyTransition = document.querySelector('[data-crazy-transition]');
const gearPaused = document.querySelector('[data-gear-paused]');
const feedAlert = document.querySelector('[data-feed-alert]');
roomForm.addEventListener('submit', joinRoom);

// The audience QR code link has no key and only offers "watch"; the private hunter
// link (?key=...) only offers "join as player". Unity verifies the key either way.
const hunterKey = getHunterKey();
roomForm.querySelector('button[value="FARM-PLAY"]').hidden = !hunterKey;
roomForm.querySelector('button[value="FARM-WATCH"]').hidden = !!hunterKey;
roomStatus.textContent = hunterKey
  ? '獵殺方專屬連結：填暱稱後按「加入玩家」。'
  : '填暱稱後按「當觀眾」開始觀看。';
roomName.addEventListener('input', () => roomName.setCustomValidity(''));
leaveRoom.addEventListener('click', () => closeRoom('已離開房間。'));

const codecPreferences = document.getElementById('codecPreferences');
const supportsSetCodecPreferences = window.RTCRtpTransceiver &&
  'setCodecPreferences' in window.RTCRtpTransceiver.prototype;
const messageDiv = document.getElementById('message');
messageDiv.style.display = 'none';

const playerDiv = document.getElementById('player');
const lockMouseCheck = document.getElementById('lockMouseCheck');
const videoPlayer = new VideoPlayer();
const cctvPanel = new CCTVPanel(document.getElementById('cctvPanel'), document.getElementById('cctvBlackout'));
const chatPanel = new ChatPanel(document.querySelector('[data-chat-panel]'), command => cctvPanel.send(command));
const cctvEffects = new CCTVEffects(document.querySelector('.cctv-screens'));
const audienceVote = new AudienceVotePanel(document.querySelector('[data-audience-vote]'),
  document.querySelector('[data-cctv-disruption]'), command => cctvPanel.send(command));
for (const button of hunterButtons) {
  button.addEventListener('click', () => {
    const hunterId = Number(button.value);
    if (roomRole === 'spectator' && hunterId > 0 && button.getAttribute('aria-pressed') !== 'true')
      cctvPanel.send({ type: 'spectator-follow', hunterId });
  });
}
const cctvVideo = new CCTVVideo(videoPlayer, document.getElementById('secondaryVideo'));
const moneyPanel = new MoneyPanel(document.querySelector('[data-money-panel]'));
const shopPanel = new ShopPanel(document.querySelector('[data-shop-panel]'),
  command => cctvPanel.send(command));
const inventoryPanel = new InventoryPanel(document.querySelector('[data-inventory-panel]'));
const cctvAim = new CCTVAim(
  [...document.querySelectorAll('.cctv-screen')],
  document.getElementById('fireResult'),
  command => itemUseController.fire(command));
const itemUseHints = [...document.querySelectorAll('[data-item-use-hint]')]
  .map(element => ({ element, legacyText: element.textContent }));
const itemUseController = new ItemUseController({
  send: command => cctvPanel.send(command),
  getSelectedItemId: () => inventoryPanel.selectedItemId,
  onResult: result => cctvAim.showResult(result),
  onFeedback: text => cctvAim.showFeedback(text),
  onStopFiring: () => cctvAim.stopFiring(),
  onModeChange: (active, state) => {
    cctvAim.setItemState(state);
    shopPanel.setMode(state);
    inventoryPanel.setMode(state);
    const modePanel = document.querySelector('[data-round-mode]');
    modePanel.hidden = !active || state.mode === 'normal';
    modePanel.querySelector('[data-mode-name]').textContent = state?.mode === 'ended' ? '本局已結束' : '瘋狂模式';
    modePanel.querySelector('[data-gun-details]').hidden = state?.mode !== 'crazy';
    modePanel.querySelector('[data-shot-cost]').textContent = state ? `${state.shotCost} 元／發` : '';
    crazyTransition?.classList.toggle('is-active', state?.mode === 'crazy');
    if (gearPaused) {
      gearPaused.hidden = !active || state.mode === 'normal';
      gearPaused.textContent = state?.mode === 'crazy'
        ? '一般道具暫停購買與選取，已持有的道具保留。'
        : '本局已結束。';
    }
    const fireAction = document.querySelector('[data-fire-action]');
    if (fireAction) fireAction.textContent = state?.mode === 'crazy' ? '按住連發'
      : state?.mode === 'ended' ? '本局已結束' : '點擊發射';
    for (const { element, legacyText } of itemUseHints) {
      element.textContent = state?.mode === 'crazy'
        ? '按住影片畫面即可使用連發槍；放開、移出畫面或切換監視器即停止。每發收費，未命中也會扣款。'
        : state?.mode === 'ended' ? '本局已結束，無法發射或購買道具。'
        : active ? '選取持有的道具後，點擊監視器影片使用。' : legacyText;
    }
  }
});
cctvPanel.onFireResult = result => {
  if (!itemUseController.active) cctvAim.showResult(result);
};
cctvPanel.onItemState = state => itemUseController.setState(state);
cctvPanel.onItemResult = result => itemUseController.showResult(result);
cctvPanel.onMoneyState = state => {
  moneyPanel.setState(state);
  shopPanel.setMoneyState(state);
  itemUseController.setMoneyState(state);
};
cctvPanel.onShopState = state => {
  shopPanel.setState(state);
  inventoryPanel.setState(state);
};
cctvPanel.onShopResult = result => shopPanel.showResult(result);
cctvPanel.onChat = message => {
  chatPanel.receive(message);
  if (!feedAlert || message.type !== 'chat-system' || typeof message.text !== 'string' ||
      !/^.+ 被抓了！$/.test(message.text)) return;
  clearTimeout(feedAlertTimer);
  feedAlert.textContent = message.text;
  feedAlert.hidden = false;
  feedAlertTimer = setTimeout(() => { feedAlert.hidden = true; }, 3500);
};
cctvPanel.onMissionStatus = state => {
  // Hunters may connect while the map waits for Start Game: show the feed but lock the CCTV.
  setRoundLock(state.running === false && !state.winner);
  if (!state.winner) return;
  cctvAim.stopFiring();
  roundResultTitle.textContent = state.winner === 'vr'
    ? '獵殺方落敗'
    : (roomRole === 'spectator' ? '本局結束：獵殺方獲勝' : '獵殺方獲勝');
  roundResult.hidden = false;
};
cctvPanel.onRoomState = ({ status, displayName }) => {
  if (roomRole || !renderstreaming) return;
  if (status !== 'player' && status !== 'spectator') {
    if (status === 'full') fullDialog.showModal();
    closeRoom(status === 'full' ? '玩家房已滿（2 人）。請稍後再試。'
      : status === 'invalid-name' ? '請輸入有效的暱稱（最多 24 字）。'
        : status === 'bad-key' ? '獵殺方連結無效或已過期，請向主辦方索取新連結。'
          : '房號無效，請重新加入。');
    return;
  }
  roomRole = status;
  const isPlayer = status === 'player';
  roomForm.hidden = true;
  for (const control of liveControls) control.hidden = false;
  for (const control of playerControls) control.hidden = !isPlayer;
  // Spectators use the same map pins to watch any monitor (they never add heat).
  cctvPanel.spectator = !isPlayer;
  mapPins?.toggleAttribute('inert', roundLocked);
  if (isPlayer) videoPlayer.setupInput(renderstreaming.createDataChannel('input'));
  spectatorViews.hidden = isPlayer;
  if (!isPlayer) renderSpectatorViews(null);
  roomStatus.textContent = isPlayer ? `${displayName} · 農場・玩家`
    : `${displayName} · 農場・觀眾`;
};
cctvPanel.onViewChange = () => cctvAim.stopFiring();
cctvPanel.onReset = () => {
  setRoundLock(false);
  clearTimeout(feedAlertTimer);
  if (feedAlert) feedAlert.hidden = true;
  cctvAim.reset();
  itemUseController.reset();
  moneyPanel.reset();
  shopPanel.reset();
  inventoryPanel.reset();
  chatPanel.reset();
  audienceVote.setState(null);
  cctvEffects.reset();
};
cctvPanel.onState = state => {
  cctvVideo.setState(state);
  videoPlayer.resizeVideo();
  if (roomRole) audienceVote.setState(state, roomRole === 'spectator');
  cctvEffects.setState(roomRole ? state : null);
  if (roomRole === 'player') cctvAim.setState(state);
  if (roomRole === 'spectator') renderSpectatorViews(state);
};

function setRoundLock(locked) {
  roundLocked = locked;
  mapPins?.toggleAttribute('inert', locked || !roomRole);
  for (const overlay of roundLocks) overlay.hidden = !locked;
  if (locked) cctvAim.stopFiring();
}

function renderSpectatorViews(state) {
  let following = '';
  hunterButtons.forEach((button, index) => {
    const hunter = state?.hunters?.[index];
    const available = Number.isSafeInteger(hunter?.id) && hunter.id > 0;
    const selected = available && hunter.id === state.spectatedHunterId;
    const label = `獵人 ${index + 1} · ${available ? hunter.displayName : '未加入'}`;
    if (button.textContent !== label) button.textContent = label;
    button.disabled = !available;
    button.value = available ? String(hunter.id) : '';
    button.setAttribute('aria-pressed', String(selected));
    if (selected) following = label;
  });
  const freeMonitor = state?.spectatorFreeView ? state.monitors?.[state.selectedIndex] : null;
  const status = freeMonitor ? `自由觀看：${freeMonitor.name}（點地圖切換，或選獵人跟拍）`
    : following ? `目前跟拍：${following}（點地圖監視器可自由觀看）`
      : state ? '目前沒有獵人，播放主鏡頭。點地圖監視器可自由觀看。' : '正在等候獵人名單…';
  if (hunterStatus.textContent !== status) hunterStatus.textContent = status;
}

setup();

window.document.oncontextmenu = function () {
  return false;     // cancel default menu
};

window.addEventListener('resize', function () {
  videoPlayer.resizeVideo();
}, true);

window.addEventListener('beforeunload', async () => {
  if(!renderstreaming)
    return;
  await renderstreaming.stop();
}, true);

async function setup() {
  const res = await getServerConfig();
  useWebSocket = res.useWebSocket;
  signalingType = res.signaling;
  showWarningIfNeeded(res.startupMode);
  showCodecSelect();
  roomFields.disabled = false;
}

function showWarningIfNeeded(startupMode) {
  const warningDiv = document.getElementById("warning");
  if (startupMode == "private") {
    warningDiv.innerHTML = "<h4>Warning</h4> This sample is not working on Private Mode.";
    warningDiv.hidden = false;
  }
}

async function joinRoom(event) {
  event.preventDefault();
  if (renderstreaming || roomFields.disabled || !event.submitter) return;
  const displayName = roomName.value.trim();
  if (!displayName) {
    roomName.setCustomValidity('請輸入暱稱。');
    roomName.reportValidity();
    return;
  }
  sfx.unlock();
  pendingJoin = { roomCode: event.submitter.value, displayName };
  await connectRoom();
}

/**
 * Connects with the viewer's pending choice. The page may be opened while the server is
 * still in the Lobby: signaling then waits in Photon until MainGame's CCTV host joins.
 */
async function connectRoom() {
  const join = pendingJoin;
  if (!join || renderstreaming) return;
  roomFields.disabled = true;
  leaveRoom.hidden = false;
  roomStatus.textContent = '正在連接 Unity 主機…';
  cctvPanel.setConnection('CONNECTING');
  videoPlayer.createPlayer(playerDiv, lockMouseCheck);
  const connection = createRenderStreaming(join.roomCode, join.displayName);
  try {
    await connection.start();
    if (renderstreaming === connection) await connection.createConnection();
  } catch (error) {
    if (renderstreaming === connection)
      await closeRoom(error?.name === 'SignalingError' ? error.message : '連線失敗，請確認主機已啟動。');
  }
}

function showWaiting(connection, reason) {
  if (renderstreaming !== connection || roomRole) return;
  cctvPanel.setConnection('STANDBY');
  roomStatus.textContent = reason === 'room'
    ? '已就位！等待主持人載入地圖，監視器開啟後會自動連線（不用關閉此頁）。'
    : '地圖載入中，等待監視器主機上線…';
}

/** The CCTV host left (round over, back to Lobby): keep the viewer and reconnect next round. */
async function waitForNextRound() {
  const join = pendingJoin;
  await closeRoom('監視器已關閉，等待下一局自動重新連線…', { keepJoin: true });
  if (join && pendingJoin === join) await connectRoom();
}

function createRenderStreaming(roomCode, displayName) {
  codecPreferences.disabled = true;

  let connection = null;
  const signaling = createSignaling(reason => showWaiting(connection, reason));
  const config = getRTCConfiguration();
  connection = new RenderStreaming(signaling, config);
  renderstreaming = connection;
  connection.onConnect = () => {
    if (renderstreaming !== connection) return;
    cctvPanel.attach(connection.createDataChannel('cctv'), roomCode, displayName,
      roomCode === 'FARM-PLAY' ? hunterKey : '');
    showStatsMessage();
  };
  connection.onDisconnect = () => {
    if (renderstreaming !== connection) return;
    if (pendingJoin && signalingType === 'photon') waitForNextRound();
    else closeRoom('已與主機斷線，可以重新加入。');
  };
  connection.onTrackEvent = data => cctvVideo.addTrack(data);
  connection.onGotOffer = setCodecPreferences;
  return connection;
}

function createSignaling(onWaiting) {
  if (signalingType === 'photon')
    return new PhotonSignaling(siteConfig.photon, getSignalingRoom(), { waitForHost: true, onWaiting });
  return useWebSocket ? new WebSocketSignaling() : new Signaling();
}

/** keepJoin: the viewer stays queued for the next round (no form, music keeps playing). */
async function closeRoom(status, { keepJoin = false } = {}) {
  if (!keepJoin) {
    pendingJoin = null;
    document.dispatchEvent(new Event('livestock:room-closed'));
  }
  const connection = renderstreaming;
  if (!connection) return;
  renderstreaming = null;
  roomRole = null;
  cctvPanel.spectator = false;
  roundResult.hidden = true;
  roomStatus.textContent = status;
  leaveRoom.hidden = !keepJoin;
  setRoundLock(false);
  for (const control of liveControls) control.hidden = true;
  for (const control of playerControls) control.hidden = true;
  spectatorViews.hidden = true;
  cctvPanel.reset();
  cctvVideo.reset();
  clearStatsMessage();
  await connection.stop();
  videoPlayer.deletePlayer();
  if (supportsSetCodecPreferences) {
    codecPreferences.disabled = false;
  }
  roomForm.hidden = false;
  roomFields.disabled = keepJoin;
}

function setCodecPreferences() {
  /** @type {RTCRtpCodecCapability[] | null} */
  let selectedCodecs = null;
  if (supportsSetCodecPreferences) {
    const preferredCodec = codecPreferences.options[codecPreferences.selectedIndex];
    if (preferredCodec.value !== '') {
      const [mimeType, sdpFmtpLine] = preferredCodec.value.split(' ');
      const { codecs } = RTCRtpSender.getCapabilities('video');
      const selectedCodecIndex = codecs.findIndex(c => c.mimeType === mimeType && c.sdpFmtpLine === sdpFmtpLine);
      const selectCodec = codecs[selectedCodecIndex];
      selectedCodecs = [selectCodec];
    }
  }

  if (selectedCodecs == null) {
    return;
  }
  const transceivers = renderstreaming.getTransceivers().filter(t => t.receiver.track.kind == "video");
  if (transceivers && transceivers.length > 0) {
    transceivers.forEach(t => t.setCodecPreferences(selectedCodecs));
  }
}

function showCodecSelect() {
  if (!supportsSetCodecPreferences) {
    messageDiv.style.display = 'block';
    messageDiv.innerHTML = `Current Browser does not support <a href="https://developer.mozilla.org/en-US/docs/Web/API/RTCRtpTransceiver/setCodecPreferences">RTCRtpTransceiver.setCodecPreferences</a>.`;
    return;
  }

  const codecs = RTCRtpSender.getCapabilities('video').codecs;
  codecs.forEach(codec => {
    if (['video/red', 'video/ulpfec', 'video/rtx'].includes(codec.mimeType)) {
      return;
    }
    const option = document.createElement('option');
    option.value = (codec.mimeType + ' ' + (codec.sdpFmtpLine || '')).trim();
    option.innerText = option.value;
    codecPreferences.appendChild(option);
  });
  codecPreferences.disabled = false;
}

/** @type {RTCStatsReport} */
let lastStats;
/** @type {number} */
let intervalId;

function showStatsMessage() {
  intervalId = setInterval(async () => {
    if (renderstreaming == null) {
      return;
    }

    const stats = await renderstreaming.getStats();
    if (stats == null) {
      return;
    }

    const array = createDisplayStringArray(stats, lastStats);
    if (array.length) {
      messageDiv.style.display = 'block';
      messageDiv.innerHTML = array.join('<br>');
    }
    lastStats = stats;
  }, 1000);
}

function clearStatsMessage() {
  if (intervalId) {
    clearInterval(intervalId);
  }
  lastStats = null;
  intervalId = null;
  messageDiv.style.display = 'none';
  messageDiv.innerHTML = '';
}
