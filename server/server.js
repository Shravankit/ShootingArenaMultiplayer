"use strict";

const http = require("http");

const CONFIG = require("./src/config");
const { rooms, sessions } = require("./src/Store");
const { UdpTransport } = require("./src/Transport");
const { attachConnectionHandlers } = require("./src/Connection");
const { startLoops } = require("./src/loops");

// HTTP stays (TCP) only for /health and /rooms debugging endpoints.
const httpServer = http.createServer((req, res) => {
  if (req.url === "/health") {
    res.writeHead(200, { "Content-Type": "application/json" });
    return res.end(
      JSON.stringify({
        ok: true,
        rooms: rooms.size,
        sessions: sessions.size,
        uptime: process.uptime(),
      }),
    );
  }

  if (req.url === "/rooms") {
    res.writeHead(200, { "Content-Type": "application/json" });
    return res.end(
      JSON.stringify(
        [...rooms.values()].map((r) => ({
          id: r.id,
          phase: r.roomState.phase || "lobby",
          players: [...r.members.values()].map((p) => ({
            id: p.id,
            name: p.name,
            connected: p.connected,
            ready: p.state?.ready === true,
          })),
        })),
        null,
        2,
      ),
    );
  }

  res.writeHead(404);
  res.end();
});

// Game traffic runs over UDP.
const transport = new UdpTransport();
attachConnectionHandlers(transport);
const stopLoops = startLoops(transport);

transport.listen(CONFIG.port, () => {
  console.log(
    `UDP multiplayer server on :${CONFIG.port}  (tick ${CONFIG.tickRate} Hz, grace ${CONFIG.reconnectGraceMs} ms)`,
  );
});

// TCP and UDP can use the same port number. Change to CONFIG.httpPort if you prefer separate ones.
httpServer.listen(CONFIG.port, () => {
  console.log(`HTTP debug endpoints on :${CONFIG.port} (/health, /rooms)`);
});

function shutdown() {
  console.log("Shutting down...");
  stopLoops();
  transport.close(); // closes every channel and the UDP socket
  httpServer.close(() => process.exit(0));
  setTimeout(() => process.exit(0), 2000).unref();
}
process.on("SIGINT", shutdown);
process.on("SIGTERM", shutdown);
