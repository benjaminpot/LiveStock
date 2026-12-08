"use strict";
Object.defineProperty(exports, "__esModule", { value: true });
const websocket = require("ws");
const handler = require("./class/websockethandler");
class WSSignaling {
    constructor(server, mode) {
        this.server = server;
        this.wss = new websocket.Server({ server });
        handler.reset(mode);
        this.wss.on('connection', (ws) => {
            handler.add(ws);
            ws.onclose = () => {
                handler.remove(ws);
            };
            ws.onmessage = (event) => {
                // type: connect, disconnect JSON Schema
                // connectionId: connect or disconnect connectionId
                // type: offer, answer, candidate JSON Schema
                // from: from connection id
                // to: to connection id
                // data: any message data structure
                const msg = JSON.parse(event.data);
                if (!msg || !this) {
                    return;
                }
                console.log(msg);
                switch (msg.type) {
                    case "connect":
                        handler.onConnect(ws, msg.connectionId);
                        break;
                    case "disconnect":
                        handler.onDisconnect(ws, msg.connectionId);
                        break;
                    case "offer":
                        handler.onOffer(ws, msg.data);
                        break;
                    case "answer":
                        handler.onAnswer(ws, msg.data);
                        break;
                    case "candidate":
                        handler.onCandidate(ws, msg.data);
                        break;
                    default:
                        break;
                }
            };
        });
    }
}
exports.default = WSSignaling;
//# sourceMappingURL=websocket.js.map