"use strict";

const crypto = require("crypto");
const { rooms } = require("./Store");
const { now } = require("./Utils");
const CONFIG = require("./config");

function newRoomId() {
  const chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

  for (;;) {
    const b = crypto.randomBytes(5);
    let id = "";
    for (let i = 0; i < 5; i++) id += chars[b[i] % chars.length];
    if (!rooms.has(id)) return id;
  }
}

class Room {
  constructor(opts, host) {
    this.id = newRoomId();
    this.name = opts.name;
    this.maxPlayers = opts.maxPlayers;
    this.password = opts.password;
    this.isPrivate = opts.isPrivate;
    this.hostId = host.id;
    this.members = new Map(); // playerId -> Session
    this.roomState = opts.roomState; // host-owned shared key/value state
    this.version = 0; // bumps whenever roomState changes
    this.tick = 0;
    this.dirty = new Set(); // playerIds whose state changed since last tick
    this.createdAt = now();
    this.scores = new Map(); // playerId -> {id, kills, deaths}
    this.matchEndsAt = 0;
    this.matchTimer = null;
  }

  info() {
    return {
      id: this.id,
      name: this.name,
      players: this.members.size,
      maxPlayers: this.maxPlayers,
      hasPassword: !!this.password,
      hostId: this.hostId,
    };
  }

  broadcast(msg, exceptId = null) {
    for (const p of this.members.values()) {
      if (p.id !== exceptId) p.send(msg);
    }
  }

  snapshot(full) {
    const list = [];
    const source = full
      ? this.members.values()
      : [...this.dirty].map((id) => this.members.get(id));
    for (const p of source) {
      if (!p || !p.state) continue;
      list.push({
        id: p.id,
        seq: p.stateSeq,
        connected: p.connected,
        data: p.state,
        input: p.input || {
          seq: 0,
          moveX: 0,
          moveY: 0,
          yaw: 0,
          pitch: 0,
          sprint: false,
          aim: false,
          jumpSeq: 0,
        },
      });
    }
    return {
      t: "snapshot",
      full,
      tick: this.tick,
      time: now(),
      timeLeftMs: this.matchEndsAt
        ? Math.max(0, this.matchEndsAt - now())
        : undefined,
      roomVersion: this.version,
      players: list,
    };
  }

  // Everything a client needs to (re)build the world: used on join and on resume.
  joinedPayload(selfSession, resumed) {
    return {
      t: "room_joined",
      resumed,
      selfId: selfSession.id,
      room: this.info(),
      players: [...this.members.values()].map((p) => p.pub()),
      roomState: this.roomState,
      roomVersion: this.version,
      snapshot: this.snapshot(true),
    };
  }

  tryAutoStart() {
    if (["playing", "ended"].includes(this.roomState.phase)) return;
    const needed = CONFIG.matchSize === 1 ? 1 : this.maxPlayers; // 1 = solo test
    if (this.members.size < needed) return;

    const allReady = [...this.members.values()].every(
      (p) => p.connected && p.state && p.state.ready === true,
    );
    if (!allReady) return;

    for (const p of this.members.values()) {
      p.inputSeq = -1;
      p.input = null;
    }

    const patch = { phase: "playing", scene: "Game" };
    this.roomState = { ...this.roomState, ...patch };
    this.version++;
    this.broadcast({ t: "room_state", version: this.version, patch });

    for (const id of this.members.keys())
      this.scores.set(id, { id, kills: 0, deaths: 0 });

    this.matchEndsAt = now() + CONFIG.matchDurationMs;
    this.matchTimer = setTimeout(() => {
      this.endMatch();
    }, CONFIG.matchDurationMs);
  }

  recordKill(killerId, victimId) {
    const killer = this.scores.get(killerId);
    const victim = this.scores.get(victimId);
    if (killer) killer.kills++;
    if (victim) victim.deaths++;
  }

  endMatch() {
    if (this.roomState.phase !== "playing") return;
    const patch = { phase: "ended" };
    this.roomState = { ...this.roomState, ...patch };
    this.version++;
    this.broadcast({ t: "room_state", version: this.version, patch });

    // Most kills wins; fewer deaths breaks a tie.
    const scores = [...this.scores.values()]
      .filter((p) => this.members.has(p.id))
      .sort((a, b) => b.kills - a.kills || a.deaths - b.deaths);
    const mvpId = scores[0]?.kills > 0 ? scores[0].id : null;
    this.broadcast({ t: "match_over", mvpId, scores });
  }
}

module.exports = Room;
