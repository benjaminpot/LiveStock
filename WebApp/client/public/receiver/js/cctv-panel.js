import { sfx } from './sfx.js';

function formatCountdown(seconds) {
  return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
}

export function formatMissionStatus(state) {
  if (!Number.isInteger(state?.collected) || !Number.isInteger(state?.required) ||
      state.required < 1 || state.collected < 0 || state.collected > state.required ||
      (state.completed !== undefined && typeof state.completed !== 'boolean') ||
      (state.running !== undefined && typeof state.running !== 'boolean') ||
      (state.remainingSeconds !== undefined && (!Number.isInteger(state.remainingSeconds) || state.remainingSeconds < 0 || state.remainingSeconds > 3600)) ||
      (state.winner !== undefined && !['', 'hunters', 'vr'].includes(state.winner)) ||
      (state.completed === true && state.collected !== state.required)) return null;
  const mission = state.completed && state.collected === state.required ? '蘋果已收集完成！'
    : state.running ? `羊方已收集 ${state.collected}/${state.required} 顆蘋果` : '等待羊方開始收集';
  const alive = Number.isInteger(state.alivePlayers) && state.alivePlayers >= 0
    ? `　·　VR 存活 ${state.alivePlayers} 人` : '';
  const clock = state.running && Number.isInteger(state.remainingSeconds)
    ? `　·　剩餘 ${formatCountdown(state.remainingSeconds)}` : '';
  return `${mission}${alive}${clock}`;
}

// Layout is kept separate from VideoPlayer so the page can be redesigned later.
export class CCTVPanel {
  constructor(root, blackout) {
    this.root = root;
    this.blackout = blackout;
    this.channel = null;
    this.state = null;
    this.rows = [];
    this.connection = document.querySelector('[data-connection]');
    this.mission = document.querySelector('[data-mission-status]');
    const hud = document.querySelector('[data-match-hud]');
    if (hud) this.hud = {
      clock: hud.querySelector('[data-match-clock]'),
      urgent: hud.querySelector('[data-match-urgent]'),
      apples: hud.querySelector('[data-match-apples]'),
      progress: hud.querySelector('[data-match-progress]')
    };
    this.current = document.querySelector('[data-current]');
    this.overheatBadge = document.querySelector('[data-overheat-badge]');
    this.recoveryNumbers = document.querySelectorAll('[data-recovery-seconds]');
    this.overheatTitles = document.querySelectorAll('[data-overheat-title]');
    this.mapHeatScale = root.querySelector('[data-map-heat-scale]');
    this.mapOverheat = root.querySelector('[data-map-overheat]');
    this.cooldown = root.querySelector('[data-cooldown]');
    this.cooldownCard = root.querySelector('[data-cooldown-card]');
    this.cooldownProgress = root.querySelector('[data-cooldown-progress]');
    this.cooldownHint = root.querySelector('[data-cooldown-hint]');
    this.monitors = root.querySelector('[data-monitors]');
    this.next = root.querySelector('[data-next]');
    this.slot = root.querySelector('[data-slot]');
    this.slotControl = root.querySelector('[data-slot-control]');
    this.secondaryCurrent = root.querySelector('[data-secondary-current]');
    this.secondaryScreen = document.getElementById('secondaryScreen');
    this.secondaryBlackout = document.getElementById('secondaryBlackout');
    this.switching = document.getElementById('switchingOverlay');
    this.switchingCamera = this.switching?.querySelector('[data-switching-camera]');
    this.pendingIndex = -1;
    this.pendingSlot = 0;
    this.switchTimeout = null;
    // Spectators pick monitors freely (no cooldown, no heat); hunters use cctv-select.
    this.spectator = false;
    this.lastMonitorStatuses = null;
    this.slot.value = '0';
    this.slot.addEventListener('change', () => this.render());
    this.next.addEventListener('click', () => {
      this.onViewChange?.();
      this.send({ type: 'cctv-next', slot: Number(this.slot.value) });
    });
    this.createRows(8);
    this.renderRows([]);
    this.setConnection('OFFLINE');
  }

  attach(channel, roomCode, displayName, hunterKey = '') {
    this.reset();
    this.channel = channel;
    this.setConnection('WAITING FOR FEED');
    let readySent = false;
    channel.addEventListener('message', event => {
      if (this.channel !== channel) return;
      let state;
      try { state = JSON.parse(event.data); } catch { return; }
      if (state?.type === 'room-state') {
        this.onRoomState?.(state);
        return;
      }
      if (state?.type === 'chat-state' || state?.type === 'chat-message' ||
          state?.type === 'chat-system' || state?.type === 'chat-result') {
        this.onChat?.(state);
        return;
      }
      if (state?.type === 'mission-status') {
        const text = formatMissionStatus(state);
        if (text !== null) {
          if (this.mission) this.mission.textContent = text;
          this.updateMatchHud(state);
          this.onMissionStatus?.(state);
        }
        return;
      }
      if (state?.type === 'money-state') {
        this.onMoneyState?.(state);
        return;
      }
      if (state?.type === 'shop-state') {
        this.onShopState?.(state);
        return;
      }
      if (state?.type === 'shop-result') {
        this.onShopResult?.(state);
        return;
      }
      if (state?.type === 'item-state') {
        this.onItemState?.(state);
        return;
      }
      if (state?.type === 'item-result') {
        this.onItemResult?.(state);
        return;
      }
      if (state?.type === 'cctv-fire-result') {
        this.onFireResult?.(state);
        return;
      }
      if (state?.type !== 'cctv-state' || !Array.isArray(state.monitors)) return;
      if (!readySent) {
        // A server snapshot proves its channel callbacks are installed.
        // Send the existing handshake once, not before Unity can receive it.
        readySent = true;
        const ready = { type: 'cctv-ready', roomCode, displayName };
        if (hunterKey) ready.hunterKey = hunterKey;
        this.send(ready);
      }
      this.state = state;
      this.render();
      this.onState?.(state);
    });
    channel.addEventListener('close', () => {
      if (this.channel === channel) this.reset();
    });
  }

  send(command) {
    if (this.channel?.readyState !== 'open') return false;
    try {
      this.channel.send(JSON.stringify(command));
      return true;
    } catch {
      return false;
    }
  }

  updateMatchHud(state) {
    if (!this.hud) return;
    const { clock, urgent, apples, progress } = this.hud;
    const time = state?.running ? state.remainingSeconds : undefined;
    clock.textContent = time === undefined ? '—:—' : formatCountdown(time);
    urgent.hidden = time === undefined || time > 30;
    const remaining = state ? `${state.required - state.collected} 顆` : '—';
    if (apples.textContent !== remaining) apples.textContent = remaining;
    const alive = Number.isInteger(state?.alivePlayers) && state.alivePlayers >= 0
      ? ` · VR 存活 ${state.alivePlayers}` : '';
    progress.textContent = state ? `已收集 ${state.collected}／${state.required}${alive}` : '等待任務資料';
  }

  setConnection(text) {
    this.connection.textContent = text;
    this.next.disabled = true;
  }

  reset() {
    this.channel = null;
    this.state = null;
    this.setConnection('OFFLINE');
    if (this.mission) this.mission.textContent = '等待任務資料';
    this.updateMatchHud(null);
    this.current.textContent = 'Waiting for signal';
    this.cooldown.textContent = '—';
    this.cooldownCard?.classList.remove('is-cooling');
    if (this.cooldownProgress) this.cooldownProgress.value = 0;
    if (this.cooldownHint) this.cooldownHint.textContent = 'Switch available';
    if (this.rows.length !== 8) this.createRows(8);
    this.renderRows([]);
    this.renderOverheat(null);
    this.secondaryScreen.hidden = true;
    this.secondaryBlackout.hidden = true;
    this.secondaryCurrent.hidden = true;
    this.slotControl.hidden = true;
    this.slot.value = '0';
    this.finishSwitch();
    this.lastMonitorStatuses = null;
    this.onReset?.();
  }

  render() {
    const state = this.state;
    if (!state) return;
    const indices = state.selectedIndices ?? [state.selectedIndex, -1];
    this.slot.value = '0';
    const selectedIndex = indices[Number(this.slot.value)];
    const selected = state.monitors[indices[0]];
    const secondary = state.monitors[indices[1]];
    const cooldown = Math.max(0, state.cooldownRemaining);
    const cooldownDuration = Math.max(0.1, state.cooldownDuration ?? 3);
    if (this.lastMonitorStatuses) {
      const becameHot = state.monitors.some((monitor, index) =>
        monitor.status === 'overheated' && this.lastMonitorStatuses[index] !== 'overheated');
      const recovered = state.monitors.some((monitor, index) =>
        monitor.status !== 'overheated' && this.lastMonitorStatuses[index] === 'overheated');
      if (becameHot) sfx.play('overheated');
      else if (recovered) sfx.play('recovered');
    }
    this.lastMonitorStatuses = state.monitors.map(monitor => monitor.status);
    this.connection.textContent = 'CONNECTED';
    this.current.textContent = selected?.name ?? 'No signal';
    this.cooldown.textContent = cooldown > 0 ? `${cooldown.toFixed(1)}s` : 'READY';
    this.cooldownCard?.classList.toggle('is-cooling', cooldown > 0);
    if (this.cooldownProgress) {
      this.cooldownProgress.max = cooldownDuration;
      this.cooldownProgress.value = cooldown;
      this.cooldownProgress.setAttribute('aria-label', cooldown > 0
        ? `Camera switch available in ${cooldown.toFixed(1)} seconds` : 'Camera switch available');
    }
    if (this.cooldownHint) this.cooldownHint.textContent = cooldown > 0
      ? `Next switch in ${cooldown.toFixed(1)} seconds` : 'Switch available';
    this.slotControl.hidden = true;
    this.secondaryScreen.hidden = true;
    this.secondaryCurrent.hidden = true;
    this.secondaryCurrent.textContent = `Secondary: ${secondary?.name ?? '—'}`;
    this.next.disabled = cooldown > 0 || !state.monitors.some((monitor, index) =>
      index !== selectedIndex && monitor.status !== 'overheated');
    this.renderOverheat(selected);
    this.secondaryBlackout.hidden = true;
    this.secondaryBlackout.textContent = secondary?.status === 'overheated'
      ? `監視器過熱，${Math.ceil(secondary.recoveryRemaining)} 秒後恢復` : '';
    if (this.pendingIndex >= 0 && indices[this.pendingSlot] === this.pendingIndex) this.finishSwitch();
    if (this.rows.length !== 8) this.createRows(8);
    this.renderRows(state.monitors, state, selectedIndex, cooldown);
  }

  renderOverheat(monitor) {
    const hot = monitor?.status === 'overheated';
    this.blackout.hidden = !hot;
    if (!this.overheatBadge) {
      this.blackout.textContent = hot ? `CAMERA OVERHEATED · RECOVERING IN ${Math.ceil(monitor.recoveryRemaining)}s` : '';
      return;
    }
    this.overheatBadge.hidden = this.mapOverheat.hidden = !hot;
    if (!hot) return;
    const seconds = String(Math.ceil(monitor.recoveryRemaining));
    for (const number of this.recoveryNumbers) {
      if (number.textContent !== seconds) number.textContent = seconds;
    }
    const name = `${monitor.name} 過熱`;
    for (const title of this.overheatTitles) {
      if (title.textContent !== name) title.textContent = name;
    }
  }

  renderRows(monitors, state = null, selectedIndex = -1, cooldown = 0) {
    if (this.mapHeatScale) {
      const label = state ? `即時熱度 0–${state.heatLimit}` : '即時熱度';
      if (this.mapHeatScale.textContent !== label) this.mapHeatScale.textContent = label;
    }
    this.rows.forEach(({ row, button, heat, status, title, mapHeat }, index) => {
      const monitor = monitors[index];
      row.classList.toggle('is-null', !monitor);
      const hot = monitor?.status === 'overheated';
      const near = !!monitor && !hot && monitor.heat >= state.heatLimit * 0.85;
      row.classList.toggle('is-overheated', hot);
      row.classList.toggle('is-near-overheat', near);
      title.textContent = monitor?.name ?? `CAM ${String(index + 1).padStart(2, '0')} · NULL`;
      if (mapHeat) {
        const value = monitor ? String(Math.round(monitor.heat)) : '—';
        if (mapHeat.textContent !== value) mapHeat.textContent = value;
        const label = monitor ? `${monitor.name}，熱度 ${value}/${state.heatLimit}${hot
          ? `，過熱，${Math.ceil(monitor.recoveryRemaining)} 秒後恢復` : near ? '，接近過熱' : ''}`
          : `監視器 ${button.dataset.cameraNumber}，尚無訊號`;
        if (button.getAttribute('aria-label') !== label) button.setAttribute('aria-label', label);
      } else {
        button.textContent = monitor?.name ?? `Camera ${index + 1} unavailable`;
      }
      button.setAttribute('aria-pressed', String(Boolean(monitor) && index === selectedIndex));
      const blocked = Boolean(monitor) && (index === selectedIndex || cooldown > 0 || hot);
      // Keep unavailable cards clickable so the UI can explain the refusal
      // with sound instead of feeling unresponsive.
      button.disabled = false;
      button.setAttribute('aria-disabled', String(!monitor || blocked));
      heat.hidden = !monitor;
      if (!monitor) {
        status.textContent = 'NO DATA';
        button.title = '';
        return;
      }
      heat.max = state.heatLimit;
      heat.value = monitor.heat;
      heat.setAttribute('aria-label', `${monitor.name} heat level`);
      const label = hot
        ? `OVERHEATED · ${Math.ceil(monitor.recoveryRemaining)}s`
        : monitor.status === 'watching' ? `LIVE · ${monitor.viewers} VIEWERS` : 'STANDBY';
      status.textContent = `${label} · HEAT ${Math.round(monitor.heat)}/${state.heatLimit}`;
      button.title = `${monitor.name} · ${status.textContent}`;
    });
  }

  requestSwitch(index) {
    const monitor = this.state?.monitors[index];
    if (!monitor) {
      sfx.play('unavailable');
      this.showDeniedSwitch();
      return;
    }
    const selectedIndex = this.state.selectedIndices?.[0] ?? this.state.selectedIndex;
    // A spectator following a hunter may pick the monitor already on screen to keep it as a free view.
    const sameView = index === selectedIndex && (!this.spectator || this.state.spectatorFreeView);
    if (sameView || (!this.spectator && this.state.cooldownRemaining > 0) || monitor.status === 'overheated') {
      sfx.play('unavailable');
      this.showDeniedSwitch();
      return;
    }
    this.onViewChange?.();
    this.pendingIndex = index;
    this.pendingSlot = Number(this.slot.value);
    if (this.switching) this.switching.hidden = false;
    if (this.switchingCamera) this.switchingCamera.textContent = `Routing ${monitor.name} to primary feed…`;
    clearTimeout(this.switchTimeout);
    this.switchTimeout = setTimeout(() => this.finishSwitch(), 10000);
    sfx.play('switch');
    this.send(this.spectator ? { type: 'spectator-view', index }
      : { type: 'cctv-select', index, slot: this.pendingSlot });
  }

  showDeniedSwitch() {
    this.cooldownCard?.classList.remove('denied');
    void this.cooldownCard?.offsetWidth;
    this.cooldownCard?.classList.add('denied');
  }

  finishSwitch() {
    this.pendingIndex = -1;
    clearTimeout(this.switchTimeout);
    this.switchTimeout = null;
    if (this.switching) this.switching.hidden = true;
  }

  createRows(count) {
    this.rows = [];
    this.monitors.replaceChildren();
    for (let index = 0; index < count; index++) {
      const row = document.createElement('div');
      row.className = 'cctv-monitor';
      const thumb = document.createElement('div');
      thumb.className = 'cctv-thumb';
      const copy = document.createElement('div');
      copy.className = 'camera-copy';
      const heading = document.createElement('div');
      heading.className = 'camera-title';
      const title = document.createElement('b');
      const indicator = document.createElement('i');
      const button = document.createElement('button');
      button.type = 'button';
      button.dataset.cameraNumber = String(index + 1).padStart(2, '0');
      let mapHeat;
      if (this.mapHeatScale) {
        const number = document.createElement('span');
        number.textContent = button.dataset.cameraNumber;
        mapHeat = document.createElement('span');
        mapHeat.className = 'map-camera-heat';
        number.setAttribute('aria-hidden', 'true');
        mapHeat.setAttribute('aria-hidden', 'true');
        button.append(number, mapHeat);
      }
      button.addEventListener('click', () => this.requestSwitch(index));
      const heat = document.createElement('progress');
      const status = document.createElement('span');
      status.className = 'camera-status';
      heading.append(title, indicator);
      copy.append(heading, status);
      row.append(thumb, copy, heat, button);
      this.monitors.append(row);
      this.rows.push({ row, button, heat, status, title, mapHeat });
    }
  }
}
