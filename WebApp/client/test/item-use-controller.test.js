import { jest } from '@jest/globals';
import { readFileSync } from 'node:fs';
import { CCTVPanel } from '../public/receiver/js/cctv-panel.js';
import { CCTVAim } from '../public/receiver/js/cctv-aim.js';
import { AudienceVotePanel } from '../public/receiver/js/audience-vote-panel.js';
import { InventoryPanel } from '../public/receiver/js/inventory-panel.js';
import { ShopPanel } from '../public/receiver/js/shop-panel.js';
import { ItemUseController } from '../public/receiver/js/item-use-controller.js';
import { MoneyPanel } from '../public/receiver/js/money-panel.js';
import { sfx } from '../public/receiver/js/sfx.js';

const ids = ['capture-ball', 'bow', 'sniper', 'bomb'];
const snapshot = (lastRequestId = 0, quantities = [1, 1, 1, 1]) => ({
  type: 'shop-state', lastRequestId,
  items: ids.map((id, i) => ({ id, name: id, price: 10000, quantity: quantities[i] }))
});
const itemState = (lastRequestId, mode = 'normal', fireInterval = 0.2) => ({
  type: 'item-state', lastRequestId, mode, gunItemId: 'crazy-gun', shotCost: 100, fireInterval
});
const cameraState = {
  type: 'cctv-state', selectedIndex: 0, selectedIndices: [0, -1],
  cooldownRemaining: 0, heatLimit: 100,
  monitors: [{ name: 'Farm', status: 'watching', heat: 0, viewers: 1 }]
};
const result = (shot, status, overrides = {}) => ({
  type: 'item-result', requestId: shot.requestId, itemId: shot.itemId,
  slot: shot.slot, index: shot.index, status, objectName: 'NPC_sheep', kills: 1, ...overrides
});

class Channel extends EventTarget {
  readyState = 'open';
  sent = [];
  send(data) { this.sent.push(JSON.parse(data)); }
  receive(state) {
    this.dispatchEvent(new MessageEvent('message', { data: JSON.stringify(state) }));
  }
  close() {
    this.readyState = 'closed';
    this.dispatchEvent(new Event('close'));
  }
}

describe.each(['live.html', 'index.html'])('item use consumer on %s', pageName => {
  let cctv;
  let aim;
  let inventory;
  let shop;
  let money;
  let controller;
  let channel;
  let video;
  let now;
  let sound;
  const feedback = () => document.getElementById('fireResult').textContent;
  const select = (id = ids[0]) => document.querySelector(`[data-inventory-item="${id}"]`).click();
  const quantity = (id = ids[0]) => document.querySelector(
    `[data-shop-item="${id}"] [data-shop-quantity], [data-inventory-item="${id}"] [data-inventory-quantity]`).textContent;
  const shots = () => channel.sent.filter(command => ['cctv-fire', 'item-use'].includes(command.type));
  const click = () => {
    now += 250;
    video.dispatchEvent(new MouseEvent('click', { bubbles: true, clientX: 400, clientY: 225 }));
  };
  const pointer = (type, overrides = {}) => {
    const { pointerId = 1, isPrimary = true, ...mouse } = overrides;
    const event = new MouseEvent(type, { bubbles: true, cancelable: true, button: 0,
      buttons: type === 'pointerup' ? 0 : 1, clientX: 400, clientY: 225, ...mouse });
    Object.defineProperties(event, { pointerId: { value: pointerId }, isPrimary: { value: isPrimary } });
    video.dispatchEvent(event);
  };
  const advance = milliseconds => {
    now += milliseconds;
    jest.advanceTimersByTime(milliseconds);
  };
  const crazy = (balance = 1000, interval = 0.2) => {
    channel.receive(snapshot(0, [3, 2, 1, 0]));
    select('bow');
    channel.receive({ type: 'money-state', balance });
    channel.receive(itemState(0, 'crazy', interval));
  };
  const ready = (lastRequestId = 0) => {
    channel.receive(snapshot());
    channel.receive(itemState(lastRequestId));
    select();
  };

  beforeEach(() => {
    jest.useFakeTimers();
    const html = readFileSync(new URL(`../public/receiver/${pageName}`, import.meta.url), 'utf8');
    const page = new DOMParser().parseFromString(html, 'text/html');
    document.body.replaceChildren(...page.body.childNodes);
    sound = jest.spyOn(sfx, 'play').mockImplementation(() => {});
    now = 0;
    jest.spyOn(performance, 'now').mockImplementation(() => now);
    cctv = new CCTVPanel(document.getElementById('cctvPanel'), document.getElementById('cctvBlackout'));
    inventory = new InventoryPanel(document.querySelector('[data-inventory-panel]'));
    shop = new ShopPanel(document.querySelector('[data-shop-panel]'), command => cctv.send(command));
    money = new MoneyPanel(document.querySelector('[data-money-panel]'));
    aim = new CCTVAim([...document.querySelectorAll('.cctv-screen')],
      document.getElementById('fireResult'), command => controller.fire(command));
    controller = new ItemUseController({
      send: command => cctv.send(command), getSelectedItemId: () => inventory.selectedItemId,
      onResult: state => aim.showResult(state), onFeedback: text => aim.showFeedback(text),
      onStopFiring: () => aim.stopFiring(),
      onModeChange: (active, state) => {
        aim.setItemState(state);
        inventory.setMode(state);
        shop.setMode(state);
      }
    });
    cctv.onState = state => aim.setState(state);
    cctv.onItemState = state => controller.setState(state);
    cctv.onItemResult = state => controller.showResult(state);
    cctv.onMoneyState = state => { money.setState(state); shop.setMoneyState(state); controller.setMoneyState(state); };
    cctv.onViewChange = () => aim.stopFiring();
    cctv.onFireResult = state => { if (!controller.active) aim.showResult(state); };
    cctv.onShopState = state => { inventory.setState(state); shop.setState(state); };
    cctv.onReset = () => { controller.reset(); inventory.reset(); shop.reset(); money.reset(); aim.reset(); };
    channel = new Channel();
    cctv.attach(channel);
    channel.receive(cameraState);
    video = document.createElement('video');
    document.getElementById('player').append(video);
    Object.defineProperties(video, { videoWidth: { value: 800 }, videoHeight: { value: 450 } });
    video.getBoundingClientRect = () => ({ left: 0, top: 0, width: 800, height: 450 });
  });

  afterEach(() => { aim.dispose(); jest.restoreAllMocks(); jest.useRealTimers(); });

  test('spectators vote yes or no and hunters keep shooting even after switching obstructed feeds', () => {
    const panel = document.querySelector('[data-audience-vote]');
    const notice = document.querySelector('[data-cctv-disruption]');
    const vote = new AudienceVotePanel(panel, notice, command => cctv.send(command));
    let spectator = true;
    cctv.onState = state => { vote.setState(state, spectator); aim.setState(state); };
    const ballot = {
      ...cameraState, audienceVotingEnabled: true,
      monitors: [...cameraState.monitors, { name: 'Barn', status: 'ready', heat: 0, viewers: 0 }],
      audienceVote: { kind: 'camera-obstruction', roundId: 4, secondsLeft: 15, secondsToNext: 0, votedChoice: 0 }
    };
    channel.receive(ballot);
    expect(panel.querySelector('[data-vote-status]').textContent).toContain('遮擋所有監視器畫面');
    expect(notice.hidden).toBe(true);
    const [yes, no] = panel.querySelectorAll('[data-vote-options] button');
    expect([yes.textContent, no.textContent]).toEqual(['要', '不要']);
    no.click();
    channel.receive({ ...ballot, audienceVote: { ...ballot.audienceVote, votedChoice: 2 } });
    yes.click();
    expect(channel.sent.filter(command => command.type === 'audience-vote')).toEqual([
      { type: 'audience-vote', voteRoundId: 4, voteChoice: 2 }
    ]);
    expect(no.getAttribute('aria-pressed')).toBe('true');

    spectator = false;
    channel.receive({ ...ballot, allCamerasDisrupted: true });
    expect(panel.querySelector('[data-vote-options] button')).toBeNull();
    expect(notice.hidden).toBe(false);
    channel.receive({ ...ballot, selectedIndex: 1, selectedIndices: [1, -1], allCamerasDisrupted: true });
    expect(notice.hidden).toBe(false);
    ready();
    click();
    expect(shots()).toEqual([{ type: 'item-use', requestId: 1, itemId: 'capture-ball',
      slot: 0, index: 1, x: 0.5, y: 0.5 }]);
    channel.receive({ ...ballot, selectedIndex: 1, selectedIndices: [1, -1], allCamerasDisrupted: true,
      monitors: [ballot.monitors[0], { ...ballot.monitors[1], status: 'overheated' }] });
    expect(notice.hidden).toBe(true);
    channel.receive({ ...ballot, selectedIndex: 1, selectedIndices: [1, -1], allCamerasDisrupted: true });
    expect(notice.hidden).toBe(false);
    channel.receive({ ...ballot, selectedIndex: 1, selectedIndices: [1, -1], allCamerasDisrupted: false });
    expect(notice.hidden).toBe(true);
  });

  test('apple ballot names its event without obstructing the feed', () => {
    const panel = document.querySelector('[data-audience-vote]');
    const notice = document.querySelector('[data-cctv-disruption]');
    const vote = new AudienceVotePanel(panel, notice, command => cctv.send(command));
    cctv.onState = state => vote.setState(state, true);
    channel.receive({ ...cameraState, audienceVotingEnabled: true,
      audienceVote: { kind: 'extra-apple', roundId: 2, secondsLeft: 8, votedChoice: 0 } });
    expect(panel.querySelector('[data-vote-status]').textContent).toContain('追加一顆蘋果');
    expect(notice.hidden).toBe(true);
    panel.querySelector('[data-vote-options] button').click();
    expect(channel.sent.filter(x => x.type === 'audience-vote')).toEqual([
      { type: 'audience-vote', voteRoundId: 2, voteChoice: 1 }
    ]);
  });

  test('legacy scenes fire unchanged until a valid item-state opts in', () => {
    for (const state of [itemState(-1), itemState(0.5), itemState('0'), itemState(2147483648), {}]) {
      channel.receive(state);
    }
    channel.receive(snapshot(99));
    click();
    expect(shots()).toEqual([{ type: 'cctv-fire', slot: 0, index: 0, x: 0.5, y: 0.5 }]);
    expect(sound).toHaveBeenCalledWith('shoot');
    channel.receive({ type: 'cctv-fire-result', slot: 0, index: 0, status: 'kill',
      objectName: 'NPC_sheep', kills: 3 });
    expect(feedback()).toBe('已擊倒：NPC_sheep · 分數 3');
    channel.receive({ type: 'cctv-fire-result', slot: 0, index: 0, status: 'item-required' });
    expect(feedback()).toContain('選取持有的道具');
  });

  test('requires owned selection and never decrements stock optimistically', () => {
    channel.receive(snapshot(0, [0, 2, 0, 0]));
    channel.receive(itemState(0));
    select();
    click();
    expect(shots()).toEqual([]);
    expect(sound).not.toHaveBeenCalledWith('shoot');
    expect(feedback()).toContain('選取');
    select('bow');
    click();
    expect(shots()).toEqual([{ type: 'item-use', requestId: 1, itemId: 'bow',
      slot: 0, index: 0, x: 0.5, y: 0.5 }]);
    expect(quantity('bow')).toBe('2');
    click();
    expect(shots()).toHaveLength(1);
    expect(sound).not.toHaveBeenCalledWith('shoot');
    channel.receive(result(shots()[0], 'launched'));
    expect(sound).toHaveBeenCalledWith('shoot');
    expect(sound.mock.calls.filter(([name]) => name === 'shoot')).toHaveLength(1);
  });

  test('the sniper makes its own sound once only after a confirmed launch', () => {
    ready();
    select('sniper');
    click();
    const rejected = shots()[0];
    expect(sound).not.toHaveBeenCalledWith('sniper');
    channel.receive(result(rejected, 'no-stock'));
    expect(sound).not.toHaveBeenCalledWith('sniper');
    now += 201;
    click();
    const accepted = shots()[1];
    channel.receive(result(accepted, 'launched'));
    channel.receive(result(accepted, 'launched'));
    channel.receive(result(accepted, 'hit'));
    expect(sound.mock.calls.filter(([cue]) => cue === 'sniper')).toHaveLength(1);
    expect(sound).not.toHaveBeenCalledWith('shoot');
  });

  test('last-stock snapshot clears selection before launch and impact feedback still arrives', () => {
    ready();
    click();
    const shot = shots()[0];
    channel.receive(snapshot(0, [0, 1, 1, 1]));
    expect(inventory.selectedItemId).toBeNull();
    expect(quantity()).toBe('0');
    channel.receive(result(shot, 'launched'));
    expect(feedback()).toBe('已發射');
    channel.receive(result(shot, 'kill'));
    expect(feedback()).toBe('已擊倒：NPC_sheep · 分數 1');
    channel.receive(result(shot, 'launched'));
    expect(feedback()).toBe('已擊倒：NPC_sheep · 分數 1');
    expect(quantity()).toBe('0');
  });

  test('late requests and mismatched item or camera results cannot replace the current shot', () => {
    ready();
    click();
    const first = shots()[0];
    channel.receive(result(first, 'launched'));
    select('bow');
    click();
    const second = shots()[1];
    expect(second.requestId).toBe(2);
    const pending = feedback();
    for (const message of [result(first, 'kill'), result(second, 'hit', { itemId: 'bomb' }),
      result(second, 'hit', { slot: 1 }), result(second, 'hit', { index: 1 }),
      result(second, 'invented-status')]) channel.receive(message);
    expect(feedback()).toBe(pending);
    click();
    expect(shots()).toHaveLength(2);
    channel.receive(result(second, 'miss'));
    expect(feedback()).toBe('未命中，彈丸已回收');
    channel.receive(result(second, 'launched'));
    channel.receive(result(second, 'kill'));
    expect(feedback()).toBe('未命中，彈丸已回收');
    click();
    expect(shots()[2].requestId).toBe(3);
  });

  test('repeat ready syncs the item counter without dropping pending selection or mixing shop requests', () => {
    ready(7);
    channel.receive({ type: 'money-state', balance: 20000 });
    channel.receive(snapshot(70));
    document.querySelector('[data-shop-item="bow"] [data-shop-buy]').click();
    expect(channel.sent.find(command => command.type === 'shop-buy').requestId).toBe(71);
    click();
    const first = shots()[0];
    expect(first.requestId).toBe(8);
    channel.receive(itemState(50));
    channel.receive(itemState(2));
    channel.receive(itemState(null));
    channel.receive(snapshot(70));
    expect(inventory.selectedItemId).toBe(ids[0]);
    click();
    expect(shots()).toHaveLength(1);
    channel.receive(result(first, 'launched'));
    expect(feedback()).toBe('已發射');
    click();
    expect(shots()[1].requestId).toBe(51);
  });

  test.each(['no-stock', 'invalid-item', 'invalid-request', 'unknown-player', 'cooldown',
    'stale-request', 'unavailable'])('%s rejects without changing inventory and releases pending', status => {
    ready();
    click();
    channel.receive(result(shots()[0], status));
    expect(feedback()).not.toContain('firing');
    expect(quantity()).toBe('1');
    click();
    expect(shots()[1].requestId).toBe(2);
  });

  test('offline send rejection causes no shot feedback or sound and does not leave pending stuck', () => {
    ready();
    channel.readyState = 'closed';
    click();
    expect(shots()).toEqual([]);
    expect(sound).not.toHaveBeenCalledWith('shoot');
    expect(feedback()).toContain('連線');
    channel.readyState = 'open';
    click();
    expect(shots()).toHaveLength(1);
    expect(sound).not.toHaveBeenCalledWith('shoot');
    channel.receive(result(shots()[0], 'launched'));
    expect(sound).toHaveBeenCalledWith('shoot');
  });

  test('exhausted item request ids require reconnect rather than overflow or reuse', () => {
    ready(2147483646);
    click();
    const shot = shots()[0];
    expect(shot.requestId).toBe(2147483647);
    channel.receive(result(shot, 'launched'));
    click();
    expect(shots()).toHaveLength(1);
    expect(feedback()).toContain('重新連線');
    expect(feedback()).toContain('編號已用完');
  });

  test('disconnect clears stock pending mode and counters while old-channel results stay isolated', () => {
    ready(99);
    click();
    const old = channel;
    const oldShot = shots()[0];
    old.close();
    expect(inventory.selectedItemId).toBeNull();
    expect(document.querySelector('[data-inventory-panel]').hidden).toBe(true);
    channel = new Channel();
    cctv.attach(channel);
    channel.receive(cameraState);
    click();
    expect(shots()[0].type).toBe('cctv-fire');
    ready();
    click();
    const current = shots()[1];
    expect(current.requestId).toBe(1);
    old.receive(result(oldShot, 'kill'));
    old.receive(itemState(2147483647));
    old.close();
    channel.receive(result(current, 'launched'));
    expect(feedback()).toBe('已發射');
    expect(inventory.selectedItemId).toBe(ids[0]);
    click();
    expect(shots()[2].requestId).toBe(2);
  });

  test('undefined legacy callbacks remain successful while explicit false rejects before firing UI', () => {
    aim.send = () => false;
    click();
    expect(feedback()).toBe('點擊影片即可發射');
    expect(document.querySelector('[data-crosshair]').hidden).toBe(true);
    expect(sound).not.toHaveBeenCalledWith('shoot');
    aim.send = () => undefined;
    video.dispatchEvent(new MouseEvent('click', { bubbles: true, clientX: 400, clientY: 225 }));
    expect(feedback()).toBe('已瞄準，發射中…');
    expect(document.querySelector('[data-crosshair]').hidden).toBe(false);
    expect(sound).toHaveBeenCalledWith('shoot');
  });
  test.each(['normal', 'crazy'])('switch warmup blocks %s shots until the host clears it', mode => {
    const shoot = mode === 'crazy' ? () => pointer('pointerdown') : click;
    if (mode === 'crazy') crazy();
    else ready();
    shoot();
    channel.receive(result(shots()[0], 'launched'));
    const switched = { ...cameraState, selectedIndex: 1, selectedIndices: [1, -1],
      monitors: [...cameraState.monitors, { ...cameraState.monitors[0], name: 'Barn' }],
      cooldownRemaining: 3, warmupDuration: 4, warmupRemaining: 4 };
    channel.receive(switched);
    expect(document.querySelector('[data-cctv-warmup]').hidden).toBe(false);
    expect(document.querySelector('[data-crosshair]').hidden).toBe(true);
    const screen = video.closest('.cctv-screen');
    expect(Number(screen.style.getPropertyValue('--cctv-brightness'))).toBeCloseTo(.2);
    expect(screen.style.getPropertyValue('--cctv-blur')).toBe('8px');
    advance(300);
    shoot();
    expect(shots()).toHaveLength(1);
    advance(2200);
    channel.receive({ ...switched, warmupRemaining: 1 });
    expect(Number(screen.style.getPropertyValue('--cctv-brightness'))).toBeCloseTo(.8);
    expect(screen.style.getPropertyValue('--cctv-blur')).toBe('2px');
    shoot();
    expect(shots()).toHaveLength(1);
    channel.receive({ ...switched, warmupRemaining: 0 });
    expect(document.querySelector('[data-cctv-warmup]').hidden).toBe(true);
    expect(screen.style.getPropertyValue('--cctv-brightness')).toBe('');
    expect(screen.style.getPropertyValue('--cctv-blur')).toBe('');
    shoot();
    expect(shots()[1]).toMatchObject({ index: 1 });
  });

  test('mouse sway resets on leave and shots use the displayed video position', () => {
    const screen = video.closest('.cctv-screen');
    const rect = { left: 0, top: 0, width: 800, height: 450 };
    screen.getBoundingClientRect = () => rect;
    video.getBoundingClientRect = () => ({
      ...rect, left: Number.parseFloat(screen.style.getPropertyValue('--cctv-sway-x')) || 0
    });
    const move = pointerType => {
      const event = new MouseEvent('pointermove', { bubbles: true, clientX: 710, clientY: 225 });
      Object.defineProperty(event, 'pointerType', { value: pointerType });
      video.dispatchEvent(event);
    };
    move('touch');
    expect(screen.style.getPropertyValue('--cctv-sway-x')).toBe('');
    move('mouse');
    expect(Number.parseFloat(screen.style.getPropertyValue('--cctv-sway-x'))).toBeCloseTo(-3.1);
    click();
    expect(shots()[0].x).toBeCloseTo((400 + 3.1) / 800, 5);
    screen.dispatchEvent(new MouseEvent('pointerleave'));
    expect(screen.style.getPropertyValue('--cctv-sway-x')).toBe('');
  });

  test('crazy equips the paid gun, preserves stock and blocks ordinary purchases and selection', () => {
    crazy();
    expect(inventory.selectedItemId).toBe('crazy-gun');
    expect(document.querySelector('[data-inventory-panel]').hidden).toBe(true);
    expect(quantity('bow')).toBe('2');
    select();
    inventory.clearSelection();
    expect(inventory.selectedItemId).toBe('crazy-gun');
    document.querySelector('[data-shop-item="bow"] [data-shop-buy]').click();
    shop.buy('bow');
    expect(channel.sent.filter(command => command.type === 'shop-buy')).toEqual([]);
    expect([...document.querySelectorAll('[data-shop-buy]')].every(button => button.disabled)).toBe(true);
    pointer('pointerdown');
    expect(shots()[0]).toMatchObject({ type: 'item-use', requestId: 1, itemId: 'crazy-gun' });
    expect(quantity('bow')).toBe('2');
    expect(document.querySelector('[data-money-balance]').textContent).toBe(new Intl.NumberFormat().format(1000));
  });

  test('hold follows server interval and moving aim, and release click cannot add a shot', () => {
    crazy(1000, 0.35);
    pointer('pointerdown');
    const first = shots()[0];
    advance(350);
    expect(shots()).toHaveLength(1);
    channel.receive(result(first, 'launched'));
    pointer('pointermove', { clientX: 600, clientY: 90 });
    advance(349);
    expect(shots()).toHaveLength(1);
    advance(1);
    expect(shots()[1]).toMatchObject({ requestId: 2, x: 0.75, y: 0.8 });
    channel.receive(result(shots()[1], 'launched'));
    pointer('pointerup');
    click();
    advance(1000);
    expect(shots()).toHaveLength(2);
  });

  test.each(['pointercancel', 'pointerleave', 'lostpointercapture', 'blur', 'hidden'])(
    '%s stops held fire until another press', interruption => {
      crazy();
      pointer('pointerdown');
      channel.receive(result(shots()[0], 'launched'));
      if (interruption === 'blur') window.dispatchEvent(new Event('blur'));
      else if (interruption === 'hidden') {
        jest.spyOn(document, 'hidden', 'get').mockReturnValue(true);
        document.dispatchEvent(new Event('visibilitychange'));
      } else pointer(interruption);
      advance(600);
      expect(shots()).toHaveLength(1);
    });

  test('non-primary buttons and letterbox presses cannot start fire; moving outside stops it', () => {
    crazy();
    video.getBoundingClientRect = () => ({ left: 0, top: 0, width: 800, height: 800 });
    pointer('pointerdown', { button: 2 });
    pointer('pointerdown', { isPrimary: false });
    pointer('pointerdown', { clientY: 10 });
    advance(400);
    expect(shots()).toEqual([]);
    pointer('pointerdown', { clientY: 400 });
    channel.receive(result(shots()[0], 'launched'));
    pointer('pointermove', { clientY: 10 });
    advance(400);
    expect(shots()).toHaveLength(1);
  });

  test.each(['overheat', 'view', 'request-switch', 'ended', 'disconnect'])(
    '%s stops automatic fire and does not resume on later snapshots', interruption => {
      crazy();
      pointer('pointerdown');
      channel.receive(result(shots()[0], 'launched'));
      if (interruption === 'overheat') channel.receive({ ...cameraState,
        monitors: [{ ...cameraState.monitors[0], status: 'overheated' }] });
      else if (interruption === 'view') channel.receive({ ...cameraState, selectedIndices: [1, -1],
        monitors: [...cameraState.monitors, { name: 'Barn', status: 'watching', heat: 0, viewers: 1 }] });
      else if (interruption === 'request-switch') {
        channel.receive({ ...cameraState,
          monitors: [...cameraState.monitors, { name: 'Barn', status: 'ready', heat: 0, viewers: 0 }] });
        cctv.requestSwitch(1);
      } else if (interruption === 'ended') channel.receive(itemState(1, 'ended'));
      else channel.close();
      channel.receive(cameraState);
      advance(600);
      expect(shots()).toHaveLength(1);
      if (interruption === 'ended') {
        channel.receive(itemState(1, 'crazy'));
        pointer('pointerdown');
        click();
        expect(shots()).toHaveLength(1);
        expect(inventory.selectedItemId).toBeNull();
        expect(feedback()).toContain('本局已結束');
        expect([...document.querySelectorAll('[data-shop-buy]')].every(button => button.disabled)).toBe(true);
      }
    });

  test('exactly 100 can launch without optimistic deduction; 99 or a rejection stops held fire', () => {
    crazy(99);
    pointer('pointerdown');
    advance(400);
    expect(shots()).toEqual([]);
    channel.receive({ type: 'money-state', balance: 100 });
    advance(400);
    expect(shots()).toEqual([]);
    pointer('pointerdown');
    expect(shots()).toHaveLength(1);
    expect(document.querySelector('[data-money-balance]').textContent).toBe('100');
    channel.receive(result(shots()[0], 'insufficient-funds'));
    advance(400);
    expect(shots()).toHaveLength(1);
    expect(feedback()).toContain('餘額不足');
    pointer('pointerdown');
    channel.receive(result(shots()[1], 'launched'));
    channel.receive({ type: 'money-state', balance: 99 });
    advance(400);
    expect(shots()).toHaveLength(2);
    expect(document.querySelector('[data-money-balance]').textContent).toBe('99');
    expect(quantity('bow')).toBe('2');
  });

  test('malformed mode snapshots cannot activate or change a valid round mode', () => {
    for (const state of [{ type: 'item-state', lastRequestId: 0 }, itemState(0, 'unknown'),
      itemState(0, 'crazy', 0), itemState(0, 'crazy', Infinity),
      { ...itemState(0, 'crazy'), shotCost: -1 }, { ...itemState(0, 'crazy'), shotCost: 1.5 },
      { ...itemState(0, 'crazy'), gunItemId: 'bow' }]) {
      channel.receive(state);
    }
    click();
    expect(shots()[0].type).toBe('cctv-fire');
    crazy();
    channel.receive(itemState(0, 'normal'));
    advance(200);
    pointer('pointerdown');
    expect(shots()[1].itemId).toBe('crazy-gun');
    channel.receive(snapshot(0, [4, 3, 2, 1]));
    expect(inventory.selectedItemId).toBe('crazy-gun');
    expect(document.querySelector('[data-inventory-panel]').hidden).toBe(true);
    expect(quantity('bow')).toBe('3');
    expect([...document.querySelectorAll('[data-shop-buy]')].every(button => button.disabled)).toBe(true);
  });
  test('crazy gun remains usable with an empty inventory and rejects clicks after a terminal snapshot', () => {
    channel.receive(snapshot(0, [0, 0, 0, 0]));
    channel.receive({ type: 'money-state', balance: 100 });
    channel.receive(itemState(4, 'crazy'));
    pointer('pointerdown');
    expect(shots()[0]).toMatchObject({ itemId: 'crazy-gun', requestId: 5 });
    channel.receive(result(shots()[0], 'launched'));
    channel.receive(itemState(5, 'ended'));
    pointer('pointerup');
    pointer('pointerdown');
    click();
    advance(600);
    channel.receive(result(shots()[0], 'kill'));
    expect(shots()).toHaveLength(1);
    expect(feedback()).toBe('本局已結束，無法發射');
    expect(inventory.selectedItemId).toBeNull();
    expect(quantity()).toBe('0');
    expect([...document.querySelectorAll('[data-shop-buy]')].every(button => button.disabled)).toBe(true);
  });
});
