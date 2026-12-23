'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const Life = require('./life.js');

const {
  createWorld, rule, countNeighbors, step, demoOrigin, placeDemo, classify,
  toggleCell, clear, countAlive, intervalMs, SPEEDS, DEFAULT_SPEED, COLS, ROWS,
  BIRTH, SURVIVE, MACRO_MIN
} = Life;

function setOf(world) {
  const out = [];
  for (let y = 0; y < world.h; y++) {
    for (let x = 0; x < world.w; x++) {
      if (world.cells[y * world.w + x]) out.push(x + ',' + y);
    }
  }
  return out.sort();
}
function keys(list) {
  return list.map((p) => p[0] + ',' + p[1]).sort();
}
function fromList(w, h, list) {
  const world = createWorld(w, h);
  for (const p of list) world.cells[p[1] * w + p[0]] = 1;
  return world;
}

// ---------- Т01 ----------
// Независимая явная таблица B3/S23 (не вычисляется через rule).
const TABLE_DEAD = [0, 0, 0, 1, 0, 0, 0, 0, 0];
const TABLE_ALIVE = [0, 0, 1, 1, 0, 0, 0, 0, 0];
const OFFSETS = [[-1, -1], [0, -1], [1, -1], [-1, 0], [1, 0], [-1, 1], [0, 1], [1, 1]];

for (const alive of [1, 0]) {
  for (let n = 0; n <= 8; n++) {
    const expected = alive ? TABLE_ALIVE[n] : TABLE_DEAD[n];
    const name = 'Т01 ' + (alive ? 'жива' : 'мертва') + ', соседей ' + n + ' → ' + expected;
    test(name, () => {
      assert.equal(rule(alive, n), expected);
      const world = createWorld(60, 40);
      const cx = 30, cy = 20;
      if (alive) world.cells[cy * 60 + cx] = 1;
      for (let k = 0; k < n; k++) {
        world.cells[(cy + OFFSETS[k][1]) * 60 + cx + OFFSETS[k][0]] = 1;
      }
      assert.equal(countNeighbors(world, cx, cy), n);
      step(world);
      assert.equal(world.cells[cy * 60 + cx], expected);
    });
  }
}

test('Т01 константы правила', () => {
  assert.deepEqual(BIRTH, [3]);
  assert.deepEqual(SURVIVE, [2, 3]);
  assert.equal(MACRO_MIN, 8);
});

// ---------- Т02 ----------
const SEED_STEP1 = keys([[28, 18], [29, 18], [30, 18], [28, 19], [28, 20], [29, 20]]);

test('Т02 один шаг от демо-семени даёт 6 клеток', () => {
  const w = placeDemo(createWorld(60, 40));
  assert.deepEqual(setOf(w), keys([[29, 18], [30, 18], [28, 19], [29, 19], [29, 20]]));
  const r = step(w);
  assert.equal(r, w);
  assert.deepEqual(setOf(w), SEED_STEP1);
  assert.equal(w.cells.length, 2400);
  assert.equal(countAlive(w), 6);
});

test('Т02 контрольная мутация (обновление на месте) расходится с эталоном', () => {
  const w = placeDemo(createWorld(60, 40));
  for (let y = 0; y < w.h; y++) {
    for (let x = 0; x < w.w; x++) {
      const i = y * w.w + x;
      w.cells[i] = rule(w.cells[i], countNeighbors(w, x, y));
    }
  }
  assert.throws(() => assert.deepEqual(setOf(w), SEED_STEP1));
});

// ---------- Т03 ----------
test('Т03 левая граница без обёртки', () => {
  const w = fromList(5, 5, [[0, 1], [0, 2], [0, 3]]);
  step(w);
  assert.deepEqual(setOf(w), keys([[0, 2], [1, 2]]));
  assert.equal(w.cells.length, 25);
});

test('Т03 правая граница без обёртки', () => {
  const w = fromList(5, 5, [[4, 0], [4, 1], [4, 2]]);
  step(w);
  assert.deepEqual(setOf(w), keys([[3, 1], [4, 1]]));
  assert.equal(w.cells.length, 25);
  for (const k of setOf(w)) {
    const [x, y] = k.split(',').map(Number);
    assert.ok(x >= 0 && x <= 4 && y >= 0 && y <= 4);
  }
});

// ---------- Т04 ----------
const TRACE = [
  '23 32 33 34 42',
  '22 23 24 32 34 42',
  '13 22 24 31 32 34 43',
  '13 21 22 24 31 32 34 42 43',
  '12 13 21 24 34 41 42 43',
  '12 13 22 24 31 34 42 43 52'
].map((s) => s.split(' '));
const LIVE = [5, 6, 7, 9, 8, 9];
const MACRO = [0, 0, 0, 1, 1, 1];

test('Т04 demoOrigin', () => {
  assert.deepEqual(demoOrigin(60, 40), { x: 28, y: 18 });
  assert.deepEqual(demoOrigin(61, 41), { x: 29, y: 19 });
  assert.equal(COLS, 60);
  assert.equal(ROWS, 40);
});

for (const [W, H] of [[60, 40], [61, 41]]) {
  test('Т04 трасса t=0..5 на поле ' + W + '×' + H, () => {
    const o = demoOrigin(W, H);
    const w = placeDemo(createWorld(W, H));
    const rows = [];
    for (let t = 0; t <= 5; t++) {
      const exp = TRACE[t].map((c) => [o.x - 2 + Number(c[0]), o.y - 2 + Number(c[1])]);
      assert.equal(w.gen, t);
      assert.deepEqual(setOf(w), keys(exp));
      assert.equal(countAlive(w), LIVE[t]);
      const cl = classify(w);
      assert.deepEqual(cl.components.map((c) => c.size), [LIVE[t]]);
      assert.equal(cl.count, MACRO[t]);
      rows.push({ t: t, живых: countAlive(w), компонент: cl.components.length,
        размер: cl.components[0].size, макро: cl.count });
      step(w);
    }
    console.log('Трасса демо, поле ' + W + '×' + H);
    console.table(rows);
  });
}

test('Т04 placeDemo сбрасывает состояние', () => {
  const w = createWorld(60, 40);
  w.cells[0] = 1; w.cells[5] = 1;
  w.gen = 7;
  placeDemo(w);
  assert.equal(w.gen, 0);
  assert.equal(countAlive(w), 5);
  assert.equal(classify(w).count, 0);
});

// ---------- Т05 ----------
test('Т05 группы A (8) и B (7)', () => {
  const list = [];
  for (let i = 1; i <= 8; i++) list.push([i, i]);
  for (let i = 1; i <= 7; i++) list.push([20 + i, 20]);
  const w = fromList(60, 40, list);
  const before = Uint8Array.from(w.cells);
  const cl = classify(w);
  assert.equal(cl.count, 1);
  assert.equal(cl.macros.length, 1);
  assert.equal(cl.macros[0].size, 8);
  for (const idx of cl.macros[0].cells) {
    const x = idx % 60, y = (idx - x) / 60;
    assert.equal(x, y);
  }
  assert.equal(cl.components.length, 2);
  assert.deepEqual(Array.from(w.cells), Array.from(before));
});

test('Т05 шаг не зависит от classify', () => {
  const list = [];
  for (let i = 1; i <= 8; i++) list.push([i, i]);
  for (let i = 1; i <= 7; i++) list.push([20 + i, 20]);
  const a = fromList(60, 40, list);
  const b = fromList(60, 40, list);
  classify(a);
  step(a);
  step(b);
  assert.deepEqual(Array.from(a.cells), Array.from(b.cells));
  assert.equal(a.gen, b.gen);
});

test('Т05 порог: 7 → 0, 8 → 1', () => {
  const g7 = [], g8 = [];
  for (let i = 0; i < 7; i++) g7.push([5 + i, 5]);
  for (let i = 0; i < 8; i++) g8.push([5 + i, 5]);
  assert.equal(classify(fromList(60, 40, g7)).count, 0);
  assert.equal(classify(fromList(60, 40, g8)).count, 1);
});

test('Т05 диагональная связность учитывается', () => {
  const list = [];
  for (let i = 0; i < 8; i++) list.push([i, i]);
  assert.equal(classify(fromList(60, 40, list)).count, 1);
});

// ---------- Т06 ----------
test('Т06 скорости', () => {
  assert.deepEqual(SPEEDS, [1, 2, 4]);
  assert.equal(DEFAULT_SPEED, 1);
  assert.equal(intervalMs(1), 1000);
  assert.equal(intervalMs(2), 500);
  assert.equal(intervalMs(4), 250);
});

test('Т06 toggleCell', () => {
  const w = placeDemo(createWorld(60, 40));
  assert.equal(toggleCell(w, 0, 0), true);
  assert.equal(countAlive(w), 6);
  assert.equal(w.gen, 0);
  assert.equal(toggleCell(w, 0, 0), true);
  assert.equal(countAlive(w), 5);
  assert.equal(w.gen, 0);
  for (const p of [[-1, 0], [0, -1], [60, 0], [0, 40]]) {
    assert.equal(toggleCell(w, p[0], p[1]), false);
  }
  assert.equal(countAlive(w), 5);
  assert.equal(w.gen, 0);
});

test('Т06 clear и gen', () => {
  const w = placeDemo(createWorld(60, 40));
  step(w);
  step(w);
  assert.equal(w.gen, 2);
  clear(w);
  assert.equal(w.gen, 0);
  assert.equal(countAlive(w), 0);
  assert.equal(classify(w).count, 0);
  const g = w.gen;
  step(w);
  assert.equal(w.gen, g + 1);
});

// ---------- Т08 ----------
test('Т08 движок экспортирует API без DOM', () => {
  for (const name of ['createWorld', 'rule', 'countNeighbors', 'step', 'demoOrigin',
    'placeDemo', 'classify', 'toggleCell', 'clear', 'countAlive', 'intervalMs']) {
    assert.equal(typeof Life[name], 'function', name);
  }
  assert.equal(typeof document, 'undefined');
  assert.equal(typeof window, 'undefined');
});
