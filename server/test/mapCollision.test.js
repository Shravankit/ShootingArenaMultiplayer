"use strict";

const test = require("node:test");
const assert = require("node:assert");
const { wallDistance } = require("../src/combat/MapCollision");

// One triangle in the plane z = 5.
const wall = [-10, -10, 5, 10, -10, 5, 0, 10, 5];

test("finds the wall from either side and ignores misses", () => {
  assert.strictEqual(wallDistance([0, 0, 0], [0, 0, 1], wall), 5);
  assert.strictEqual(wallDistance([0, 0, 9], [0, 0, -1], wall), 4);
  assert.strictEqual(wallDistance([0, 0, 0], [0, 0, -1], wall), Infinity); // behind us
  assert.strictEqual(wallDistance([50, 0, 0], [0, 0, 1], wall), Infinity); // beside it
});
