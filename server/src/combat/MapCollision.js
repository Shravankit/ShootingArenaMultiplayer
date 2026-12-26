"use strict";

// Exported from Game.unity by Tools > Export Map Collision. 9 numbers per triangle.
const map = require("./map.json");

// Distance along the ray to the nearest wall, or Infinity. `d` must be normalized.
// Moller-Trumbore ray/triangle test; hits both sides of a wall.
// shortcut: tests every triangle, add a grid if the map passes ~20k triangles
function wallDistance(o, d, tris = map) {
  let best = Infinity;

  for (let i = 0; i < tris.length; i += 9) {
    const ax = tris[i],
      ay = tris[i + 1],
      az = tris[i + 2];
    const e1x = tris[i + 3] - ax,
      e1y = tris[i + 4] - ay,
      e1z = tris[i + 5] - az;
    const e2x = tris[i + 6] - ax,
      e2y = tris[i + 7] - ay,
      e2z = tris[i + 8] - az;

    const px = d[1] * e2z - d[2] * e2y;
    const py = d[2] * e2x - d[0] * e2z;
    const pz = d[0] * e2y - d[1] * e2x;
    const det = e1x * px + e1y * py + e1z * pz;
    if (Math.abs(det) < 1e-9) continue; // parallel to the triangle

    const tx = o[0] - ax,
      ty = o[1] - ay,
      tz = o[2] - az;
    const u = (tx * px + ty * py + tz * pz) / det;
    if (u < 0 || u > 1) continue;

    const qx = ty * e1z - tz * e1y;
    const qy = tz * e1x - tx * e1z;
    const qz = tx * e1y - ty * e1x;
    const v = (d[0] * qx + d[1] * qy + d[2] * qz) / det;
    if (v < 0 || u + v > 1) continue;

    const t = (e2x * qx + e2y * qy + e2z * qz) / det;
    if (t > 0 && t < best) best = t;
  }

  return best;
}

module.exports = { wallDistance };
