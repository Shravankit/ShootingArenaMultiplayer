"use strict";

const CONFIG = require("../config");
const { rooms } = require("../Store");
const { now, isPlainObject, cleanStr } = require("../Utils");

const MAX_ELAPSED = 2; // seconds; was 0.5, which locked players out after any hiccup
const MAX_REJECTED_CHECKPOINTS = 15; // safety valve: accept after ~1.5s of rejects

function isFiniteNumber(value) {
  return typeof value === "number" && Number.isFinite(value);
}

function normalizeYaw(yaw) {
  return ((yaw % 360) + 360) % 360;
}

function validateInput(session, message, room) {
  if (!Number.isInteger(message.seq)) return false;

  if (message.seq <= (session.inputSeq ?? -1)) {
    return false;
  }

  const moveX = message.moveX;
  const moveY = message.moveY;
  const yaw = message.yaw;
  const pitch = message.pitch;

  if (
    !isFiniteNumber(moveX) ||
    !isFiniteNumber(moveY) ||
    !isFiniteNumber(yaw) ||
    !isFiniteNumber(pitch)
  ) {
    return false;
  }

  if (
    Math.abs(moveX) > 1.1 ||
    Math.abs(moveY) > 1.1 ||
    pitch < -90 ||
    pitch > 90
  ) {
    return false;
  }

  session.inputSeq = message.seq;

  const magnitude = Math.sqrt(moveX * moveX + moveY * moveY);
  const scale = magnitude > 1 ? 1 / magnitude : 1;

  session.input = {
    seq: message.seq,
    moveX: moveX * scale,
    moveY: moveY * scale,
    yaw: normalizeYaw(yaw),
    pitch,
    sprint: message.sprint === true,
    aim: message.aim === true,
    jumpSeq: Number.isInteger(message.jumpSeq)
      ? Math.max(session.input?.jumpSeq ?? 0, message.jumpSeq)
      : (session.input?.jumpSeq ?? 0),
  };

  room.dirty.add(session.id);

  return true;
}

module.exports = {
  ping(s, m) {
    s.send({ t: "pong", ct: m.ct, st: now() });
  },

  // Client sends its whole state blob (position, rotation, anim params, ...).
  // Server stores it and ships it out in the next tick's snapshot.
  state(session, message) {
    const room = rooms.get(session.roomId);

    if (!room || !isPlainObject(message.data)) return;

    const seq = Number.isInteger(message.seq)
      ? message.seq
      : (session.stateSeq ?? 0) + 1;

    if (seq <= (session.stateSeq ?? 0)) return;

    const data = message.data;

    // Preserve existing lobby-ready state messages.
    const hasPosition = ["x", "y", "z", "yaw"].every((key) =>
      isFiniteNumber(data[key]),
    );

    if (hasPosition) {
      const previous = session.state;

      if (previous && isFiniteNumber(previous.x)) {
        const elapsed = Math.min(
          MAX_ELAPSED,
          Math.max(0.05, (now() - (session.lastCheckpointAt ?? now())) / 1000),
        );

        const dx = data.x - previous.x;
        const dz = data.z - previous.z;
        const dy = data.y - previous.y;

        const horizontalDistance = Math.sqrt(dx * dx + dz * dz);

        const maxHorizontalDistance =
          CONFIG.maxMoveSpeed * elapsed + CONFIG.checkpointTolerance;

        const maxVerticalDistance =
          CONFIG.maxVerticalSpeed * elapsed + CONFIG.checkpointTolerance;

        const tooFar =
          horizontalDistance > maxHorizontalDistance ||
          Math.abs(dy) > maxVerticalDistance;

        // Respawn (or other server-approved teleport) opens a short window.
        const teleportAllowed = now() < (session.teleportUntil ?? 0);

        if (tooFar && !teleportAllowed) {
          session.rejectedCheckpoints = (session.rejectedCheckpoints ?? 0) + 1;

          // Without this, one rejected jump freezes the baseline forever.
          if (session.rejectedCheckpoints < MAX_REJECTED_CHECKPOINTS) return;
        }

        session.rejectedCheckpoints = 0;
      }

      session.lastCheckpointAt = now();
    }

    session.stateSeq = seq;
    session.state = data;

    room.dirty.add(session.id);
    room.tryAutoStart();
  },

  // Reliable relay for one-off things: shoot, hit, pickup, chat...
  event(s, m) {
    const room = rooms.get(s.roomId);
    if (!room) return;
    const msg = {
      t: "event",
      from: s.id,
      name: cleanStr(m.name, 48),
      data: m.data ?? null,
      time: now(),
    };
    if (!msg.name) return;
    if (m.to) {
      const target = room.members.get(String(m.to));
      if (target) target.send(msg);
    } else {
      room.broadcast(msg, m.echo ? null : s.id);
    }
  },

  // Host-owned shared state (match phase, scores, map choice...). null value deletes a key.
  set_room_state(s, m) {
    const room = rooms.get(s.roomId);
    if (!room) return;
    if (room.hostId !== s.id)
      return s.send({
        t: "error",
        code: "NOT_HOST",
        message: "Only the host can do that",
      });
    if (!isPlainObject(m.patch)) return;

    const next = { ...room.roomState };
    for (const [k, v] of Object.entries(m.patch)) {
      if (v === null) delete next[k];
      else next[k] = v;
    }
    if (JSON.stringify(next).length > CONFIG.maxRoomStateBytes) {
      return s.send({
        t: "error",
        code: "ROOM_STATE_TOO_LARGE",
        message: "roomState too large",
      });
    }
    room.roomState = next;
    room.version++;
    room.broadcast({ t: "room_state", version: room.version, patch: m.patch });
  },

  // Client noticed a gap / desync: give it everything again.
  request_snapshot(s) {
    const room = rooms.get(s.roomId);
    if (room) s.send(room.snapshot(true));
  },

  input(session, message) {
    const room = rooms.get(session.roomId);

    if (!room || room.roomState?.phase !== "playing") {
      return;
    }

    validateInput(session, message, room);
  },
};
