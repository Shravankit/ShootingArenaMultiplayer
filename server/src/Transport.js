"use strict";

const dgram = require("dgram");
const CONFIG = require("./config");
const { now, isPlainObject } = require("./Utils");

const K_UNREL = 1;
const K_REL = 2;
const K_ACK = 3;
const K_KEEP = 4;
const K_BYE = 5;
// LAN discovery probe, echoed back unchanged. Must match NetworkManager.cs.
const DISCOVERY = Buffer.from("\x06SAM1");
const F_MORE = 1;

const REL_HEADER = 6;
const REL_CHUNK = CONFIG.mtu - REL_HEADER;

// Everything not listed here is sent reliably.
const UNRELIABLE_TYPES = new Set([
  "snapshot",
  "state",
  "ping",
  "pong",
  "input",
]);

class Channel {
  constructor(transport, rinfo) {
    this.transport = transport;
    this.address = rinfo.address;
    this.port = rinfo.port;
    this.key = `${rinfo.address}:${rinfo.port}`;
    this.session = null;
    this.closed = false;

    this.txSeq = 0;
    this.pending = new Map(); // seq -> { buf, sentAt, tries }

    this.rxExpected = 0;
    this.rxBuf = new Map(); // seq -> { flags, payload } (out-of-order holding area)
    this.frag = [];
    this.fragBytes = 0;

    const t = now();
    this.lastRecv = t;
    this.lastSent = t;
    this.winStart = t;
    this.winCount = 0;
  }

  // ---------- sending ----------

  raw(buf) {
    this.lastSent = now();
    this.transport.socket.send(buf, this.port, this.address, () => {});
  }

  send(msg) {
    if (this.closed) return;
    const json = Buffer.from(JSON.stringify(msg));
    if (UNRELIABLE_TYPES.has(msg.t)) this.sendUnreliable(msg, json);
    else this.sendReliable(json);
  }

  sendUnreliable(msg, json) {
    if (json.length + 1 <= CONFIG.mtu) {
      return this.raw(Buffer.concat([Buffer.from([K_UNREL]), json]));
    }

    if (msg.t === "snapshot" && msg.full) return this.sendReliable(json);
    // Too big for one datagram: split a snapshot by players. Each half is sent as a
    // delta (full:false) so a partial "full" snapshot is never mistaken for the whole world.
    if (Array.isArray(msg.players) && msg.players.length > 1) {
      const mid = msg.players.length >> 1;
      this.send({ ...msg, full: false, players: msg.players.slice(0, mid) });
      this.send({ ...msg, full: false, players: msg.players.slice(mid) });
      return;
    }
    this.sendReliable(json); // can't split: fall back to reliable fragmentation
  }

  sendReliable(json) {
    for (let off = 0; off < json.length || off === 0; off += REL_CHUNK) {
      const chunk = json.subarray(off, off + REL_CHUNK);
      const more = off + REL_CHUNK < json.length;
      const head = Buffer.alloc(REL_HEADER);
      head[0] = K_REL;
      head.writeUInt32BE(this.txSeq >>> 0, 1);
      head[5] = more ? F_MORE : 0;
      const buf = Buffer.concat([head, chunk]);

      this.pending.set(this.txSeq, { buf, sentAt: now(), tries: 1 });
      this.txSeq++;
      this.raw(buf);

      if (this.pending.size > CONFIG.maxPending) {
        return this.transport.closeChannel(this, "send_overflow");
      }
    }
  }

  // ---------- receiving ----------

  onPacket(buf) {
    this.lastRecv = now();

    switch (buf[0]) {
      case K_KEEP:
        return;

      case K_BYE:
        return this.transport.closeChannel(this, "bye");

      case K_ACK:
        if (buf.length >= 5) this.pending.delete(buf.readUInt32BE(1));
        return;

      case K_UNREL:
        return this.deliver(buf.subarray(1));

      case K_REL: {
        if (buf.length < REL_HEADER) return;
        const seq = buf.readUInt32BE(1);
        const flags = buf[5];

        if (seq >= this.rxExpected && seq - this.rxExpected > CONFIG.maxReorder)
          return; // don't ack; sender will resend

        const ack = Buffer.alloc(5);
        ack[0] = K_ACK;
        ack.writeUInt32BE(seq, 1);
        this.raw(ack);

        if (seq < this.rxExpected) return; // duplicate
        if (seq - this.rxExpected > CONFIG.maxReorder) return; // too far ahead; sender will resend
        if (!this.rxBuf.has(seq)) {
          this.rxBuf.set(seq, { flags, payload: buf.subarray(REL_HEADER) });
        }

        while (this.rxBuf.has(this.rxExpected)) {
          const p = this.rxBuf.get(this.rxExpected);
          this.rxBuf.delete(this.rxExpected);
          this.rxExpected++;

          this.fragBytes += p.payload.length;
          if (this.fragBytes > CONFIG.maxPayloadBytes) {
            return this.transport.closeChannel(this, "payload_too_large");
          }
          this.frag.push(p.payload);
          if (!(p.flags & F_MORE)) {
            const whole = Buffer.concat(this.frag);
            this.frag = [];
            this.fragBytes = 0;
            this.deliver(whole);
            if (this.closed) return;
          }
        }
        return;
      }
    }
  }

  deliver(buf) {
    // rate limit (counts delivered messages, not acks/keepalives)
    const t = now();
    if (t - this.winStart >= 1000) {
      this.winStart = t;
      this.winCount = 0;
    }
    if (++this.winCount > CONFIG.maxMsgPerSec) {
      if (this.winCount > CONFIG.maxMsgPerSec * 3) {
        this.transport.closeChannel(this, "rate_limit");
      }
      return;
    }

    let m;
    try {
      m = JSON.parse(buf.toString("utf8"));
    } catch {
      return;
    }
    if (!isPlainObject(m) || typeof m.t !== "string") return;
    this.transport.onMessage?.(this, m);
  }

  // ---------- periodic upkeep ----------

  // Returns a reason string if this peer should be dropped.
  maintain(t) {
    if (t - this.lastRecv > CONFIG.idleTimeoutMs) return "timeout";

    for (const p of this.pending.values()) {
      const rto = Math.min(CONFIG.rtoMs * 2 ** (p.tries - 1), 1000);
      if (t - p.sentAt < rto) continue;
      if (p.tries > CONFIG.maxRetries) return "unreachable";
      p.tries++;
      p.sentAt = t;
      this.raw(p.buf);
    }

    if (t - this.lastSent >= CONFIG.keepaliveMs)
      this.raw(Buffer.from([K_KEEP]));
    return null;
  }
}

class UdpTransport {
  constructor() {
    this.socket = dgram.createSocket("udp4");
    this.channels = new Map(); // "ip:port" -> Channel
    this.onMessage = null; // (channel, msg)
    this.onClose = null; // (channel, reason)

    this.socket.on("message", (buf, rinfo) => this.handle(buf, rinfo));
    this.socket.on("error", (e) =>
      console.warn("udp socket error:", e.message),
    );
  }

  listen(port, cb) {
    this.socket.bind(port, cb);
  }

  handle(buf, rinfo) {
    if (buf.length < 1 || buf.length > CONFIG.mtu + 100) return;
    if (buf.equals(DISCOVERY)) {
      this.socket.send(DISCOVERY, rinfo.port, rinfo.address, () => {});
      return;
    }
    const key = `${rinfo.address}:${rinfo.port}`;
    let ch = this.channels.get(key);

    if (!ch) {
      // Only a reliable packet (the client's hello) may open a channel.
      if (
        buf[0] !== K_REL ||
        buf.length < REL_HEADER ||
        buf.readUInt32BE(1) !== 0
      )
        return;
      if (this.channels.size >= CONFIG.maxChannels) return;
      ch = new Channel(this, rinfo);
      this.channels.set(key, ch);
    }
    ch.onPacket(buf);
  }

  closeChannel(ch, reason) {
    if (ch.closed) return;
    ch.closed = true;
    ch.pending.clear();
    ch.rxBuf.clear();
    this.channels.delete(ch.key);
    this.onClose?.(ch, reason);
  }

  maintain() {
    const t = now();
    for (const ch of [...this.channels.values()]) {
      const reason = ch.maintain(t);
      if (reason) this.closeChannel(ch, reason);
    }
  }

  close() {
    for (const ch of [...this.channels.values()])
      this.closeChannel(ch, "server_shutdown");
    try {
      this.socket.close();
    } catch {}
  }
}

module.exports = { UdpTransport, Channel };
