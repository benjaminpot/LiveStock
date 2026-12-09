"use strict";
Object.defineProperty(exports, "__esModule", { value: true });
exports.createServer = void 0;
const express = require("express");
const path = require("path");
const fs = require("fs");
const morgan = require("morgan");
const signaling_1 = require("./signaling");
const log_1 = require("./log");
const httphandler_1 = require("./class/httphandler");
const cors = require('cors');
const createServer = (config) => {
    const app = express();
    (0, httphandler_1.reset)(config.mode);
    // logging http access
    if (config.logging != "none") {
        app.use(morgan(config.logging));
    }
    // const signal = require('./signaling');
    app.use(cors({ origin: '*' }));
    app.use(express.urlencoded({ extended: true }));
    app.use(express.json());
    app.get('/config', (req, res) => res.json({ useWebSocket: config.type == 'websocket', startupMode: config.mode, logging: config.logging }));
    app.use('/signaling', signaling_1.default);
    app.use(express.static(path.join(__dirname, '../client/public')));
    app.use('/module', express.static(path.join(__dirname, '../client/src')));
    app.get('/', (req, res) => {
        const indexPagePath = path.join(__dirname, '../client/public/index.html');
        fs.access(indexPagePath, (err) => {
            if (err) {
                (0, log_1.log)(log_1.LogLevel.warn, `Can't find file ' ${indexPagePath}`);
                res.status(404).send(`Can't find file ${indexPagePath}`);
            }
            else {
                res.sendFile(indexPagePath);
            }
        });
    });
    return app;
};
exports.createServer = createServer;
//# sourceMappingURL=server.js.map