// Deployment settings for the viewer page. Edit before publishing to GitHub Pages.
//
// signaling:
//   'photon'    - WebRTC signaling through Photon Realtime (works on static hosting such as GitHub Pages).
//   'server'    - use the bundled Node signaling server (npm start) and its /config endpoint.
//
// photon.appId / region / appVersion must match PhotonSignalingSettings in Unity.
// A Photon App Id is a public identifier that every client ships with; it is not a secret.
export const siteConfig = {
  signaling: 'photon',
  photon: {
    appId: '1804d6b4-6daa-4669-ab55-55aa0aed89b6',
    region: 'asia',
    appVersion: 'livestock-signaling-1',
  },
  // Signaling room used when the page URL has no ?room=... parameter.
  defaultRoom: 'LIVESTOCK-DEV',
};

/**
 * Hunter key from ?key=... (only in the private hunter link; the audience QR code has none).
 * Unity checks it before admitting a web player as a hunter.
 */
export function getHunterKey() {
  const key = new URLSearchParams(location.search).get('key');
  return key ? key.trim() : '';
}

/** Room from ?room=CODE (the QR code URL), else the default room. */
export function getSignalingRoom() {
  const room = new URLSearchParams(location.search).get('room');
  return room && room.trim() ? room.trim() : siteConfig.defaultRoom;
}
