"use strict";

// const { rid, rawSend } = require("./Utils");
const { rid } = require("./Utils");

class Session {
  constructor(name) {
    this.id = rid(4); // public player id
    this.token = rid(24); // private resume token
    this.name = name;
    this.ws = null;
    this.connected = false;
    this.roomId = null;
    this.team = 0;
    this.state = null; // latest player state blob (client-defined)
    this.stateSeq = 0;
    this.graceTimer = null;
  }

  send(msg) {
    if (this.connected && this.ws) this.ws.send(msg); // ws is now a Channel
  }

  pub() {
    return {
      id: this.id,
      name: this.name,
      connected: this.connected,
      team: this.team,
    };
  }
}

module.exports = Session;
