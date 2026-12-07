const storageKey = 'livestock.backgroundMusicVolume';
const track = new URL('../audio/farm-ambient.mp3', import.meta.url);
const controls = document.querySelector('[data-background-music]');
const toggle = controls.querySelector('[data-music-toggle]');
const volume = controls.querySelector('input');
const status = controls.querySelector('[data-music-status]');

let context;
let gain;
let bufferPromise;
let source;
let playback;
let offset = 0;
let startedAt;

try {
  const saved = localStorage.getItem(storageKey);
  if (saved !== null && /^(?:100|[1-9]?[0-9])$/.test(saved)) volume.value = saved;
} catch {
  // The current volume remains usable with storage disabled.
}

volume.addEventListener('input', () => {
  if (gain) gain.gain.setTargetAtTime(volume.valueAsNumber / 100, context.currentTime, 0.02);
  try {
    localStorage.setItem(storageKey, volume.value);
  } catch {
    // The current volume remains usable with storage disabled.
  }
});

async function loadTrack() {
  const response = await fetch(track);
  if (!response.ok) throw new Error('Failed to load background music');
  return context.decodeAudioData(await response.arrayBuffer());
}

function pauseMusic() {
  playback = undefined;
  if (source) {
    offset = (offset + context.currentTime - startedAt) % source.buffer.duration;
    source.stop();
    source.disconnect();
    source = undefined;
  }
  if (context?.state === 'running') void context.suspend().catch(() => {});
  toggle.textContent = '播放背景音樂';
  status.textContent = '';
}

function stopMusic() {
  pauseMusic();
  offset = 0;
}

async function startMusic() {
  const request = playback = Symbol();
  toggle.textContent = '暫停背景音樂';
  status.textContent = '';
  try {
    if (!context) {
      // Use the music gain instead of media-element volume, which iOS can ignore.
      context = new AudioContext();
      gain = context.createGain();
      gain.gain.value = volume.valueAsNumber / 100;
      gain.connect(context.destination);
      context.addEventListener('statechange', () => {
        if (source && context.state !== 'running') pauseMusic();
      });
    }
    // Resume before any await to stay within the play button's user gesture.
    const resumed = context.resume();
    bufferPromise ??= loadTrack().catch(error => {
      bufferPromise = undefined;
      throw error;
    });
    const [, buffer] = await Promise.all([resumed, bufferPromise]);
    if (playback !== request) return;
    const loop = context.createBufferSource();
    loop.buffer = buffer;
    loop.loop = true;
    loop.connect(gain);
    startedAt = context.currentTime;
    loop.start(startedAt, offset);
    source = loop;
  } catch {
    if (playback !== request) return;
    pauseMusic();
    status.textContent = '無法播放背景音樂，請再試一次。';
  }
}

toggle.addEventListener('click', () => {
  if (playback) pauseMusic();
  else void startMusic();
});
document.addEventListener('livestock:room-closed', stopMusic);
window.addEventListener('pagehide', stopMusic);
