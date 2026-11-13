"use strict";

const crypto = require("crypto");

const now = () => Date.now();

const rid = (bytes) => crypto.randomBytes(bytes).toString("hex");

const isPlainObject = (v) =>
  v !== null && typeof v === "object" && !Array.isArray(v);

const cleanStr = (v, max, fallback = "") =>
  typeof v === "string" && v.trim() ? v.trim().slice(0, max) : fallback;

module.exports = { now, rid, isPlainObject, cleanStr };
