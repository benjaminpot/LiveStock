// Audience vote effects on the CCTV feed: a 144p picture and an upside-down picture.
// The server keeps the timers and sends `cctvLowRes` / `cctvFlipped` in every cctv-state message.
// A flipped feed is rotated 180° with CSS; the server turns the aim point back, so clicks need no change here.

const LOW_RES_HEIGHT = 144;

export class CCTVEffects {
  constructor(screensRoot) {
    this.root = screensRoot;
    this.lowRes = false;
    this.flipped = false;
    this.overlays = new Map();
    this.frame = 0;
    this.draw = this.draw.bind(this);
  }

  setState(state) {
    const lowRes = Boolean(state?.cctvLowRes);
    const flipped = Boolean(state?.cctvFlipped);
    if (flipped !== this.flipped) {
      this.flipped = flipped;
      this.root?.toggleAttribute('data-cctv-flipped', flipped);
    }
    if (lowRes === this.lowRes) return;
    this.lowRes = lowRes;
    this.root?.toggleAttribute('data-cctv-lowres', lowRes);
    if (lowRes) this.frame = requestAnimationFrame(this.draw);
    else this.stop();
  }

  reset() {
    this.setState(null);
  }

  stop() {
    cancelAnimationFrame(this.frame);
    this.frame = 0;
    for (const canvas of this.overlays.values()) canvas.remove();
    this.overlays.clear();
  }

  overlayFor(video) {
    let canvas = this.overlays.get(video);
    if (!canvas) {
      canvas = document.createElement('canvas');
      canvas.className = 'cctv-lowres-overlay';
      canvas.setAttribute('aria-hidden', 'true');
      this.overlays.set(video, canvas);
    }
    // Right after the video (or its #player wrapper): above the picture, below the HUD and blackout overlays.
    const screen = video.closest('.cctv-screen');
    const anchor = screen ? [...screen.children].find(child => child.contains(video)) : null;
    if (anchor && canvas.previousElementSibling !== anchor) anchor.after(canvas);
    return canvas;
  }

  draw() {
    if (!this.lowRes) return;
    for (const video of this.root?.querySelectorAll('.cctv-screen video') ?? []) {
      const screen = video.closest('.cctv-screen');
      const canvas = this.overlayFor(video);
      const { videoWidth: vw, videoHeight: vh } = video;
      if (!screen || screen.hidden || !vw || !vh || video.readyState < 2) { canvas.hidden = true; continue; }
      // Cover exactly the picture area of the (object-fit: contain) video, including its sway offset.
      const box = video.getBoundingClientRect();
      const parent = screen.getBoundingClientRect();
      const scale = Math.min(box.width / vw, box.height / vh);
      const width = vw * scale;
      const height = vh * scale;
      canvas.hidden = false;
      canvas.style.left = `${box.left - parent.left + (box.width - width) / 2}px`;
      canvas.style.top = `${box.top - parent.top + (box.height - height) / 2}px`;
      canvas.style.width = `${width}px`;
      canvas.style.height = `${height}px`;
      const h = LOW_RES_HEIGHT;
      const w = Math.max(1, Math.round(h * vw / vh));
      if (canvas.width !== w || canvas.height !== h) { canvas.width = w; canvas.height = h; }
      const context = canvas.getContext('2d');
      context.imageSmoothingEnabled = true;
      context.drawImage(video, 0, 0, w, h);
    }
    this.frame = requestAnimationFrame(this.draw);
  }
}
