"use strict";

const CONFIG = require("./config");
const Session = require("./Session");
const { sessions, rooms } = require("./Store");
const { destroySession } = require("./Roomops");
const { dispatch } = require("./handlers");
const CombatService = require("./combat/CombatService");
const { now, rid, isPlainObject, cleanStr, rawSend } = require("./Utils");

function onHello(ch, m) {
  if (ch.session) return;

  let s = typeof m.token === "string" ? sessions.get(m.token) : null;
  const resumed = !!s;

  if (s) {
    if (s.ws && s.ws !== ch) {
      const old = s.ws;
      old.session = null; // its close becomes a no-op
      ch.transport.closeChannel(old, "replaced");
    }
    clearTimeout(s.graceTimer);
    s.graceTimer = null;
  } else {
    s = new Session(cleanStr(m.name, 24, `Player-${rid(2)}`));
    sessions.set(s.token, s);
  }

  if (resumed && m.name) s.name = cleanStr(m.name, 24, s.name);

  s.ws = ch;
  ch.session = s;
  s.connected = true;

  s.send({
    t: "welcome",
    id: s.id,
    token: s.token,
    resumed,
    serverTime: now(),
    tickRate: CONFIG.tickRate,
    graceMs: CONFIG.reconnectGraceMs,
  });

  if (resumed && s.roomId) {
    const room = rooms.get(s.roomId);
    if (room) {
      s.send(room.joinedPayload(s, true));
      for (const p of room.members.values()) {
        s.send({ t: "combat_stage", data: CombatService.publicState(p) });
      }
      room.broadcast({ t: "player_reconnected", id: s.id }, s.id);
    } else s.roomId = null;
  }
}

function onClose(ch) {
  const s = ch.session;
  if (!s || s.ws !== ch) return; // replaced by a newer socket
  s.connected = false;
  s.ws = null;

  const room = rooms.get(s.roomId);
  if (room) {
    room.dirty.add(s.id);
    room.broadcast(
      { t: "player_disconnected", id: s.id, graceMs: CONFIG.reconnectGraceMs },
      s.id,
    );
  }
  s.graceTimer = setTimeout(
    () => destroySession(s, "timeout"),
    CONFIG.reconnectGraceMs,
  );
}

function onMessage(ch, m) {
  if (m.t === "hello") return onHello(ch, m);
  const s = ch.session;
  if (!s)
    return ch.send({
      t: "error",
      code: "NO_HELLO",
      message: "Send hello first",
    });
  dispatch(s, m);
}

function attachConnectionHandlers(transport) {
  transport.onMessage = onMessage;
  transport.onClose = onClose;
}

module.exports = { attachConnectionHandlers };
