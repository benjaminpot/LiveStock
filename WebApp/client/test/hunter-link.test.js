import { readFileSync } from 'node:fs';
import { CCTVPanel } from '../public/receiver/js/cctv-panel.js';
import { getHunterKey, getSignalingRoom } from '../public/js/site-config.js';

function setup() {
  document.body.innerHTML = readFileSync(new URL('../public/receiver/live.html', import.meta.url), 'utf8');
  const panel = new CCTVPanel(document.getElementById('cctvPanel'), document.getElementById('cctvBlackout'));
  const channel = new EventTarget();
  channel.readyState = 'open';
  channel.sent = [];
  channel.send = data => channel.sent.push(JSON.parse(data));
  return { panel, channel };
}

const firstSnapshot = channel =>
  channel.dispatchEvent(new MessageEvent('message', { data: JSON.stringify({ type: 'cctv-state', monitors: [] }) }));

test('hunter link sends its key with the player handshake', () => {
  const { panel, channel } = setup();
  panel.attach(channel, 'FARM-PLAY', 'hunter', 'AB12CD34');
  firstSnapshot(channel);
  expect(channel.sent.find(m => m.type === 'cctv-ready'))
    .toEqual({ type: 'cctv-ready', roomCode: 'FARM-PLAY', displayName: 'hunter', hunterKey: 'AB12CD34' });
});

test('audience handshake carries no key', () => {
  const { panel, channel } = setup();
  panel.attach(channel, 'FARM-WATCH', 'viewer');
  firstSnapshot(channel);
  expect(channel.sent.find(m => m.type === 'cctv-ready'))
    .toEqual({ type: 'cctv-ready', roomCode: 'FARM-WATCH', displayName: 'viewer' });
});

test('room and key come from the page URL', () => {
  window.history.replaceState({}, '', '/?room=LS-ROOM&key=%20AB12CD34%20');
  expect(getSignalingRoom()).toBe('LS-ROOM');
  expect(getHunterKey()).toBe('AB12CD34');
  window.history.replaceState({}, '', '/');
  expect(getHunterKey()).toBe('');
  expect(getSignalingRoom()).toBe('LIVESTOCK-DEV');
});
