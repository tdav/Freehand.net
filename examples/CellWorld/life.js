(function () {
  'use strict';

  var BIRTH = [3];
  var SURVIVE = [2, 3];
  var MACRO_MIN = 8;
  var SPEEDS = [1, 2, 4];
  var DEFAULT_SPEED = 1;
  var COLS = 60;
  var ROWS = 40;

  function createWorld(w, h) {
    return { w: w, h: h, cells: new Uint8Array(w * h), gen: 0 };
  }

  function rule(alive, n) {
    if (alive) return SURVIVE.indexOf(n) >= 0 ? 1 : 0;
    return BIRTH.indexOf(n) >= 0 ? 1 : 0;
  }

  function countNeighbors(world, x, y) {
    var w = world.w, h = world.h, c = world.cells, n = 0;
    for (var dy = -1; dy <= 1; dy++) {
      var yy = y + dy;
      if (yy < 0 || yy >= h) continue;
      for (var dx = -1; dx <= 1; dx++) {
        if (dx === 0 && dy === 0) continue;
        var xx = x + dx;
        if (xx < 0 || xx >= w) continue;
        if (c[yy * w + xx]) n++;
      }
    }
    return n;
  }

  function step(world) {
    var w = world.w, h = world.h, old = world.cells;
    var next = new Uint8Array(w * h);
    for (var y = 0; y < h; y++) {
      for (var x = 0; x < w; x++) {
        var i = y * w + x;
        next[i] = rule(old[i] ? 1 : 0, countNeighbors(world, x, y));
      }
    }
    world.cells = next;
    world.gen += 1;
    return world;
  }

  function demoOrigin(w, h) {
    return { x: Math.floor((w - 3) / 2), y: Math.floor((h - 3) / 2) };
  }

  function placeDemo(world) {
    world.cells = new Uint8Array(world.w * world.h);
    world.gen = 0;
    var o = demoOrigin(world.w, world.h);
    var rows = ['.OO', 'OO.', '.O.'];
    for (var y = 0; y < 3; y++) {
      for (var x = 0; x < 3; x++) {
        if (rows[y].charAt(x) === 'O') world.cells[(o.y + y) * world.w + o.x + x] = 1;
      }
    }
    return world;
  }

  function classify(world) {
    var w = world.w, h = world.h, c = world.cells;
    var seen = new Uint8Array(w * h);
    var components = [], macros = [];
    for (var s = 0; s < w * h; s++) {
      if (!c[s] || seen[s]) continue;
      var queue = [s], cells = [];
      seen[s] = 1;
      for (var q = 0; q < queue.length; q++) {
        var cur = queue[q];
        cells.push(cur);
        var cx = cur % w, cy = (cur - cx) / w;
        for (var dy = -1; dy <= 1; dy++) {
          var yy = cy + dy;
          if (yy < 0 || yy >= h) continue;
          for (var dx = -1; dx <= 1; dx++) {
            if (dx === 0 && dy === 0) continue;
            var xx = cx + dx;
            if (xx < 0 || xx >= w) continue;
            var j = yy * w + xx;
            if (c[j] && !seen[j]) { seen[j] = 1; queue.push(j); }
          }
        }
      }
      var comp = { size: cells.length, cells: cells };
      components.push(comp);
      if (comp.size >= MACRO_MIN) macros.push(comp);
    }
    return { components: components, macros: macros, count: macros.length };
  }

  function toggleCell(world, x, y) {
    if (x < 0 || y < 0 || x >= world.w || y >= world.h) return false;
    var i = y * world.w + x;
    world.cells[i] = world.cells[i] ? 0 : 1;
    return true;
  }

  function clear(world) {
    world.cells = new Uint8Array(world.w * world.h);
    world.gen = 0;
    return world;
  }

  function countAlive(world) {
    var n = 0, c = world.cells;
    for (var i = 0; i < c.length; i++) if (c[i]) n++;
    return n;
  }

  function intervalMs(s) {
    return 1000 / s;
  }

  var API = {
    BIRTH: BIRTH, SURVIVE: SURVIVE, MACRO_MIN: MACRO_MIN, SPEEDS: SPEEDS,
    DEFAULT_SPEED: DEFAULT_SPEED, COLS: COLS, ROWS: ROWS,
    createWorld: createWorld, rule: rule, countNeighbors: countNeighbors,
    step: step, demoOrigin: demoOrigin, placeDemo: placeDemo,
    classify: classify, toggleCell: toggleCell, clear: clear,
    countAlive: countAlive, intervalMs: intervalMs
  };

  if (typeof module !== 'undefined' && module && module.exports) {
    module.exports = API;
  } else {
    globalThis.Life = API;
  }
})();
