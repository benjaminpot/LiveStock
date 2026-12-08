"use strict";
Object.defineProperty(exports, "__esModule", { value: true });
exports.RenderStreaming = void 0;
const commander_1 = require("commander");
const https = require("https");
const fs = require("fs");
const os = require("os");
const server_1 = require("./server");
const websocket_1 = require("./websocket");
class RenderStreaming {
    constructor(options) {
        this.options = options;
        this.app = (0, server_1.createServer)(this.options);
        if (this.options.secure) {
            this.server = https.createServer({
                key: fs.readFileSync(options.keyfile),
                cert: fs.readFileSync(options.certfile),
            }, this.app).listen(this.options.port, () => {
                const { port } = this.server.address();
                const addresses = this.getIPAddress();
                for (const address of addresses) {
                    console.log(`https://${address}:${port}`);
                }
            });
        }
        else {
            this.server = this.app.listen(this.options.port, () => {
                const { port } = this.server.address();
                const addresses = this.getIPAddress();
                for (const address of addresses) {
                    console.log(`http://${address}:${port}`);
                }
            });
        }
        if (this.options.type == 'http') {
            console.log(`Use http polling for signaling server.`);
        }
        else if (this.options.type != 'websocket') {
            console.log(`signaling type should be set "websocket" or "http". ${this.options.type} is not supported.`);
            console.log(`Changing signaling type to websocket.`);
            this.options.type = 'websocket';
        }
        if (this.options.type == 'websocket') {
            console.log(`Use websocket for signaling server ws://${this.getIPAddress()[0]}`);
            //Start Websocket Signaling server
            new websocket_1.default(this.server, this.options.mode);
        }
        console.log(`start as ${this.options.mode} mode`);
    }
    static run(argv) {
        const program = new commander_1.Command();
        const readOptions = () => {
            if (Array.isArray(argv)) {
                program
                    .usage('[options] <apps...>')
                    .option('-p, --port <n>', 'Port to start the server on.', process.env.PORT || `80`)
                    .option('-s, --secure', 'Enable HTTPS (you need server.key and server.cert).', process.env.SECURE || false)
                    .option('-k, --keyfile <path>', 'https key file.', process.env.KEYFILE || 'server.key')
                    .option('-c, --certfile <path>', 'https cert file.', process.env.CERTFILE || 'server.cert')
                    .option('-t, --type <type>', 'Type of signaling protocol, Choose websocket or http.', process.env.TYPE || 'websocket')
                    .option('-m, --mode <type>', 'Choose Communication mode public or private.', process.env.MODE || 'public')
                    .option('-l, --logging <type>', 'Choose http logging type combined, dev, short, tiny or none.', process.env.LOGGING || 'dev')
                    .parse(argv);
                const option = program.opts();
                return {
                    port: option.port,
                    secure: option.secure == undefined ? false : option.secure,
                    keyfile: option.keyfile,
                    certfile: option.certfile,
                    type: option.type == undefined ? 'websocket' : option.type,
                    mode: option.mode,
                    logging: option.logging,
                };
            }
        };
        const options = readOptions();
        return new RenderStreaming(options);
    }
    getIPAddress() {
        const interfaces = os.networkInterfaces();
        const addresses = [];
        for (const k in interfaces) {
            for (const k2 in interfaces[k]) {
                const address = interfaces[k][k2];
                if (address.family === 'IPv4') {
                    addresses.push(address.address);
                }
            }
        }
        return addresses;
    }
}
exports.RenderStreaming = RenderStreaming;
RenderStreaming.run(process.argv);
//# sourceMappingURL=index.js.map