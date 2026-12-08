import { jest } from '@jest/globals';
import { PhotonSignaling } from '../src/photonsignaling.js';

const State = { ConnectedToMaster: 4, Joined: 8, Disconnected: 10, Error: -1 };
const JOIN_GAME = 226;
const HOST = 1;

// Minimal stand-in for Photon.LoadBalancing.LoadBalancingClient.
class FakeClient {
  constructor() {
    FakeClient.last = this;
    this.sent = [];
    this.roomProps = {};
    this.joined = false;
    this.joinBehavior = 'ok';
    this.actors = {};
  }
  setLogLevel() {}
  static StateToName(s) { return String(s); }
  connectToRegionMaster(region) {
    this.region = region;
    queueMicrotask(() => this.onStateChange(State.ConnectedToMaster));
  }
  joinRoom(name) {
    this.roomName = name;
    queueMicrotask(() => {
      if (this.joinBehavior === 'missing') {
        this.onOperationResponse(32758, 'Game does not exist', JOIN_GAME);
        return;
      }
      this.joined = true;
      if (this.joinBehavior === 'stale-host') {
        // Browsers kept the room alive after Unity left: the property names an absent actor.
        this.roomProps = { lsHost: 3 };
        this.actors = { 2: { actorNr: 2 } };
      } else {
        this.roomProps = { lsHost: HOST };
        this.actors = { [HOST]: { actorNr: HOST } };
      }
      this.onJoinRoom(false);
    });
  }
  myRoom() { return { getCustomProperty: key => this.roomProps[key] }; }
  myRoomActors() { return this.actors; }
  isJoinedToRoom() { return this.joined; }
  raiseEvent(code, content, options) { this.sent.push({ code, msg: JSON.parse(content), options }); }
  disconnect() { this.disconnected = true; }
}
FakeClient.State = State;

beforeEach(() => {
  window.Photon = {
    ConnectionProtocol: { Wss: 1 },
    LogLevel: { WARN: 2 },
    LoadBalancing: { LoadBalancingClient: FakeClient, Constants: { OperationCode: { JoinGame: JOIN_GAME } } },
  };
});

afterEach(() => {
  delete window.Photon;
  jest.restoreAllMocks();
  jest.useRealTimers();
});

const flushMicrotasks = async () => { for (let i = 0; i < 10; i++) await Promise.resolve(); };

const options = { appId: 'app', region: 'asia', appVersion: 'v1' };

function collect(signaling) {
  const events = [];
  for (const type of ['connect', 'disconnect', 'offer', 'answer', 'candidate']) {
    signaling.addEventListener(type, e => events.push({ type, detail: e.detail }));
  }
  return events;
}

test('joins the room and targets every message at the Unity host', async () => {
  const signaling = new PhotonSignaling(options, 'ROOM-1');
  const events = collect(signaling);
  await signaling.start();

  const client = FakeClient.last;
  expect(client.region).toBe('asia');
  expect(client.roomName).toBe('ROOM-1');
  expect(signaling.hostActor).toBe(HOST);

  signaling.createConnection('c1');
  expect(events).toEqual([{ type: 'connect', detail: { connectionId: 'c1', polite: true } }]);

  signaling.sendOffer('c1', 'offer-sdp');
  signaling.sendCandidate('c1', 'cand', '0', 0);
  expect(client.sent.map(s => s.msg)).toEqual([
    { type: 'connect', connectionId: 'c1' },
    { type: 'offer', connectionId: 'c1', sdp: 'offer-sdp' },
    { type: 'candidate', connectionId: 'c1', candidate: 'cand', sdpMid: '0', sdpMLineIndex: 0 },
  ]);
  for (const s of client.sent) {
    expect(s.code).toBe(120);
    expect(s.options).toEqual({ targetActors: [HOST] });
  }
});

test('dispatches host answer and candidates, ignores other actors and other connections', async () => {
  const signaling = new PhotonSignaling(options, 'ROOM-1');
  const events = collect(signaling);
  await signaling.start();
  signaling.createConnection('c1');
  events.length = 0;
  const client = FakeClient.last;

  client.onEvent(120, JSON.stringify({ type: 'answer', connectionId: 'c1', sdp: 'answer-sdp' }), HOST);
  client.onEvent(120, JSON.stringify({ type: 'candidate', connectionId: 'c1', candidate: 'x', sdpMid: '1', sdpMLineIndex: 1 }), HOST);
  client.onEvent(120, JSON.stringify({ type: 'answer', connectionId: 'c1', sdp: 'spoof' }), 7);
  client.onEvent(120, JSON.stringify({ type: 'answer', connectionId: 'other', sdp: 'x' }), HOST);
  client.onEvent(99, JSON.stringify({ type: 'answer', connectionId: 'c1', sdp: 'x' }), HOST);
  client.onEvent(120, 'not json', HOST);

  expect(events).toEqual([
    { type: 'answer', detail: { connectionId: 'c1', sdp: 'answer-sdp' } },
    { type: 'candidate', detail: { connectionId: 'c1', candidate: 'x', sdpMLineIndex: 1, sdpMid: '1' } },
  ]);
});

test('host leaving the room disconnects open connections', async () => {
  const signaling = new PhotonSignaling(options, 'ROOM-1');
  const events = collect(signaling);
  await signaling.start();
  signaling.createConnection('c1');
  events.length = 0;

  FakeClient.last.onActorLeave({ actorNr: 5 });
  expect(events).toEqual([]);
  FakeClient.last.onActorLeave({ actorNr: HOST });
  expect(events).toEqual([{ type: 'disconnect', detail: { connectionId: 'c1' } }]);
});

test('missing room rejects with a viewer-facing message', async () => {
  const signaling = new PhotonSignaling(options, 'NOPE');
  const realJoin = FakeClient.prototype.joinRoom;
  jest.spyOn(FakeClient.prototype, 'joinRoom').mockImplementation(function (name) {
    this.joinBehavior = 'missing';
    return realJoin.call(this, name);
  });
  await expect(signaling.start()).rejects.toMatchObject({ name: 'SignalingError', message: expect.stringContaining('NOPE') });
  expect(FakeClient.last.disconnected).toBe(true);
  jest.restoreAllMocks();
});

test('empty App Id fails before connecting', async () => {
  const signaling = new PhotonSignaling({ ...options, appId: '' }, 'ROOM-1');
  await expect(signaling.start()).rejects.toMatchObject({ name: 'SignalingError' });
});

test('wait mode retries a missing room until Unity creates it', async () => {
  jest.useFakeTimers({ doNotFake: ['queueMicrotask', 'nextTick'] });
  const waiting = [];
  const signaling = new PhotonSignaling(options, 'LOBBY', { waitForHost: true, onWaiting: r => waiting.push(r) });
  let joins = 0;
  const realJoin = FakeClient.prototype.joinRoom;
  jest.spyOn(FakeClient.prototype, 'joinRoom').mockImplementation(function (name) {
    this.joinBehavior = ++joins < 3 ? 'missing' : 'ok';
    return realJoin.call(this, name);
  });
  let started = false;
  const start = signaling.start().then(() => { started = true; });
  // 7 x 3 s goes past JOIN_TIMEOUT_MS: the timeout stops once Photon is reached.
  for (let i = 0; i < 7; i++) {
    await flushMicrotasks();
    jest.advanceTimersByTime(3000);
  }
  await flushMicrotasks();
  await start;
  expect(started).toBe(true);
  expect(joins).toBe(3);
  expect(waiting).toEqual(['room', 'room']);
  expect(signaling.hostActor).toBe(HOST);
  jest.restoreAllMocks();
  jest.useRealTimers();
});

test('wait mode ignores a stale host property until the host joins', async () => {
  const waiting = [];
  const signaling = new PhotonSignaling(options, 'ROOM-1', { waitForHost: true, onWaiting: r => waiting.push(r) });
  const realJoin = FakeClient.prototype.joinRoom;
  jest.spyOn(FakeClient.prototype, 'joinRoom').mockImplementation(function (name) {
    this.joinBehavior = 'stale-host';
    return realJoin.call(this, name);
  });
  let started = false;
  const start = signaling.start().then(() => { started = true; });
  await new Promise(r => setTimeout(r, 0));
  expect(started).toBe(false);
  expect(waiting).toEqual(['host']);

  const client = FakeClient.last;
  client.actors[4] = { actorNr: 4 };
  client.onActorJoin({ actorNr: 4 });
  client.roomProps = { lsHost: 4 };
  client.onMyRoomPropertiesChange();
  await start;
  expect(signaling.hostActor).toBe(4);
  jest.restoreAllMocks();
});

test('stop() while waiting rejects start()', async () => {
  const signaling = new PhotonSignaling(options, 'ROOM-1', { waitForHost: true });
  jest.spyOn(FakeClient.prototype, 'joinRoom').mockImplementation(function () {});
  const start = signaling.start();
  await new Promise(r => setTimeout(r, 0));
  await signaling.stop();
  await expect(start).rejects.toMatchObject({ name: 'SignalingError' });
  jest.restoreAllMocks();
});
