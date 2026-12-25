"use strict";

module.exports = {
  port: Number(process.env.PORT) || 8080,
  tickRate: Number(process.env.TICK_RATE) || 20, // snapshots per second
  fullSnapshotEverySec: 5, // drift correction
  matchSize:
    Number(process.env.MATCH_SIZE) || (process.argv.includes("--solo") ? 1 : 4),
  matchDurationMs: (Number(process.env.MATCH_SECONDS) || 900) * 1000,
  reconnectGraceMs: Number(process.env.RECONNECT_GRACE_MS) || 30000,
  heartbeatMs: 10000,
  maxPlayersPerRoom: 16,
  maxMsgPerSec: 120,
  maxPayloadBytes: 64 * 1024,
  maxRoomStateBytes: 16 * 1024,

  mtu: 1200, // max datagram payload
  maxPending: 256, // unacked reliable packets before dropping the peer
  maxReorder: 256, // how far ahead of rxExpected we buffer
  maxChannels: 1024,
  idleTimeoutMs: 10000, // replaces the ws heartbeat
  keepaliveMs: 2000,
  rtoMs: 100,
  maxRetries: 8,
  maintainMs: 50,
  maxMoveSpeed: 8,
  maxVerticalSpeed: 15,
  checkpointTolerance: 1.0,
};
