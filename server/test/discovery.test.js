"use strict";

const test = require("node:test");
const assert = require("node:assert");
const dgram = require("node:dgram");
const { once } = require("node:events");
const { UdpTransport } = require("../src/Transport");

test("echoes a discovery probe without opening a channel", { timeout: 3000 }, async (t) => {
  const server = new UdpTransport();
  const client = dgram.createSocket("udp4");
  t.after(() => {
    client.close();
    server.close();
  });
  await new Promise((resolve) => server.listen(0, resolve));

  const probe = Buffer.from([6, 0x53, 0x41, 0x4d, 0x31]); // bytes sent by NetworkManager.cs
  client.send(probe, server.socket.address().port, "127.0.0.1");
  const [reply] = await once(client, "message");

  assert.deepStrictEqual(reply, probe);
  assert.strictEqual(server.channels.size, 0);
});