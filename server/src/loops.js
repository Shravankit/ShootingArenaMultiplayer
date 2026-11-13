"use strict";

const CONFIG = require("./config");
const { rooms } = require("./Store");

function startLoops(transport) {
  // Heartbeat: detect half-open sockets so reconnect grace starts promptly.
  const maintain = setInterval(() => transport.maintain(), CONFIG.maintainMs);

  // Snapshot loop: deltas every tick, full snapshot every few seconds.
  const fullEvery = Math.max(
    1,
    Math.round(CONFIG.tickRate * CONFIG.fullSnapshotEverySec),
  );
  const ticker = setInterval(() => {
    for (const room of rooms.values()) {
      room.tick++;
      const full = room.tick % fullEvery === 0;
      if (full || room.dirty.size > 0) {
        room.broadcast(room.snapshot(full));
        room.dirty.clear();
      }
    }
  }, 1000 / CONFIG.tickRate);

  return () => {
    clearInterval(maintain);
    clearInterval(ticker);
  };
}

module.exports = { startLoops };
