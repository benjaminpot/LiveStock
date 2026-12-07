import {getServers} from "./icesettings.js";
import {siteConfig} from "./site-config.js";

export async function getServerConfig() {
  if (siteConfig.signaling === 'photon') {
    // Static hosting (GitHub Pages) has no /config endpoint.
    return { useWebSocket: false, startupMode: 'public', logging: 'dev', signaling: 'photon' };
  }
  const protocolEndPoint = location.origin + '/config';
  const createResponse = await fetch(protocolEndPoint);
  return await createResponse.json();
}

export function getRTCConfiguration() {
  let config = {};
  config.sdpSemantics = 'unified-plan';
  config.iceServers = getServers();
  return config;
}
