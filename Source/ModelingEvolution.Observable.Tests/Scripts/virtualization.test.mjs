// The virtualized list's browser script under node's own test runner (`node --test`, no package): bUnit cannot run the script.
// It tests the COMPILED script, the library's own build output (Scripts/virtualization.ts -> wwwroot/virtualization.js by the project's
// TypeScript build step; wwwroot/*.js is not in git): build the Blazor project first, then run this file.
// The browser holds the rows' heights: they travel as a runs array
// (a negative number -c: the next height repeated c times; a non-negative number: one row of that height); the browser keeps the runs, computes
// the window and the spacers itself, and asks the server for a RANGE of rows, one request in flight, the newest replacing a pending one.
import { test } from 'node:test';
import assert from 'node:assert/strict';

// The browser objects the script touches, faked: the scroll container (its scrollTop and height), the two spacers, the observers.
globalThis.document = { body: {}, documentElement: { style: {} }, scrollingElement: null };
globalThis.window = { innerHeight: 500 };
globalThis.HTMLTableElement = class {};
globalThis.HTMLTableSectionElement = class {};
globalThis.MutationObserver = class { observe() {} disconnect() {} };
let notify;
globalThis.IntersectionObserver = class {
  constructor(callback) { notify = callback; }
  observe() {} unobserve() {} disconnect() {}
};

const lib = await import('../../ModelingEvolution.Observable.Blazor/wwwroot/virtualization.js');

// The scroll container: the before-spacer's own parent box, 500 px high; the list's top is the container's top.
function page() {
  const container = { scrollTop: 0, clientHeight: 500, style: {}, getBoundingClientRect: () => ({ top: 0 }) };
  globalThis.getComputedStyle = el => ({ overflowY: el === container ? 'auto' : 'visible' });
  const spacer = () => ({ isConnected: true, parentElement: container, style: {}, offsetHeight: 0,
    getBoundingClientRect() { return { top: -container.scrollTop } } });
  return { container, before: spacer(), after: spacer() };
}

// A .NET helper whose RenderRange answers are held until the test releases them, in the order asked.
let nextId = 0;
function helper() {
  const asked = [];
  const answers = [];
  return {
    _id: ++nextId,
    asked,
    invokeMethodAsync(method, first, count) {
      asked.push({ method, first, count });
      return new Promise((resolve, reject) => answers.push({ resolve, reject, first, count }));
    },
    dispose() {},
    // The server answers the range it rendered (by default the one asked).
    answer: async (rendered) => { const a = answers.shift(); a.resolve(rendered ?? { first: a.first, count: a.count }); await tick(); },
    fail: async () => { answers.shift().reject(new Error('the circuit dropped')); await tick(); },
  };
}
const tick = () => new Promise(r => setTimeout(r, 0));
const px = s => Number.parseFloat(s.style.height);

// ---- the runs array ----
test("the vector [-1000,40,41,-1000,40] is 2001 rows: 0-999 are 40 px, row 1000 is 41 px, 1001-2000 are 40 px", () => {
  const runs = lib.decodeRuns([-1000, 40, 41, -1000, 40]);
  assert.equal(lib.rowCount(runs), 2001);
  assert.equal(lib.offsetOf(runs, 1000), 40000, 'row 1000 starts after 1000 rows of 40');
  assert.equal(lib.offsetOf(runs, 1001), 40041, 'row 1001 starts after the 41 px row');
  assert.equal(lib.offsetOf(runs, 2001), 80041, 'the list is 80041 px');
});

test('row index and offset over the runs, at a run\'s first and last row', () => {
  const runs = lib.decodeRuns([-1000, 40, 41, -1000, 40]);
  assert.equal(lib.indexAt(runs, 0), 0);
  assert.equal(lib.indexAt(runs, 39999), 999, 'the last pixel of row 999');
  assert.equal(lib.indexAt(runs, 40000), 1000, 'the first pixel of the 41 px row');
  assert.equal(lib.indexAt(runs, 40040), 1000, 'its last pixel');
  assert.equal(lib.indexAt(runs, 40041), 1001);
});

// ---- the splice, pinned by its RESULT: the array after it equals the new heights ----
const rowsOf = runs => { const out = []; for (const r of runs) for (let i = 0; i < r.count; i++) out.push(r.height); return out; };
function expectSplice(before, at, remove, inserted) {
  const want = rowsOf(lib.decodeRuns(before));
  want.splice(at, remove, ...rowsOf(lib.decodeRuns(inserted)));
  const got = lib.spliceRuns(lib.decodeRuns(before), at, remove, lib.decodeRuns(inserted));
  assert.deepEqual(rowsOf(got), want, 'the array after the diff equals the new heights');
  for (let i = 1; i < got.length; i++) assert.notEqual(got[i].height, got[i - 1].height, 'equal neighbours are merged');
}
test('a splice inside a run (a fold turning a 48 into a 56)', () => expectSplice([-1001, 48], 500, 1, [56]));
test('a remove across two runs', () => expectSplice([-10, 48, -10, 56, -10, 48], 5, 10, []));
test('an insert merged with equal neighbours at both seams', () => expectSplice([-5, 48, 56, -5, 48], 5, 1, [48]));
test('a splice at 0 removing all (the first render, a replaced list)', () => expectSplice([-400, 48], 0, 400, [-1001, 48]));

// ---- the window ----
test('the window from a scroll position and the overscan', () => {
  const runs = lib.decodeRuns([-1001, 48]);
  assert.deepEqual(lib.windowOf(runs, 0, 500, 15), { first: 0, count: 11 + 15 }, 'rows 0-10 in view, 15 beyond');
  assert.deepEqual(lib.windowOf(runs, 48 * 500, 500, 15), { first: 485, count: 15 + 11 + 15 });
  assert.deepEqual(lib.windowOf(runs, 48 * 1001 - 500, 500, 15), { first: 1001 - 11 - 15, count: 11 + 15 }, 'clamped at the end');
});

// ---- the list: init, requests, answers, diffs, scroll, dispose ----
function list(heights = [-1001, 48], rendered = { first: 0, count: 130 }, scrolledTo = 0, viewport = 500) {
  const dom = page();
  dom.container.clientHeight = viewport;
  dom.container.scrollTop = scrolledTo;
  const dotNet = helper();
  // Blazor deserializes a fresh wrapper for the same .NET object on each call.
  lib.init({ ...dotNet }, dom.before, dom.after, heights, 15, rendered);
  return { dom, dotNet };
}
const scrollTo = (dom, top) => { dom.container.scrollTop = top; notify([{ isIntersecting: true, target: dom.after }]); };

test('the first paint asks nothing; the spacers are the first paint\'s', () => {
  const { dom, dotNet } = list();
  assert.equal(dotNet.asked.length, 0, 'the server drew the first range already');
  assert.equal(px(dom.before), 0);
  assert.equal(px(dom.after), 48 * (1001 - 130));
  assert.equal(dom.before.style.flexShrink, '0', 'as today: flex-shrink 0 on the spacers');
});

test('a list created in a scroller that is already past the first paint asks for the rows in view', () => {
  const { dom, dotNet } = list([-1001, 48], { first: 0, count: 130 }, 20000);
  notify([{ isIntersecting: true, target: dom.after }]);   // the observer's first notice: the after-spacer is in view
  assert.deepEqual(dotNet.asked, [{ method: 'RenderRange', ...lib.windowOf(lib.decodeRuns([-1001, 48]), 20000, 500, 15) }]);
});

test('one request in flight: ten notices in a burst ask once, then the LATEST on the answer', async () => {
  const { dom, dotNet } = list();
  for (let i = 1; i <= 10; i++) scrollTo(dom, i * 2000);
  assert.equal(dotNet.asked.length, 1, 'one request in flight; the others wait in ONE pending slot');
  await dotNet.answer();
  assert.equal(dotNet.asked.length, 2);
  assert.deepEqual(dotNet.asked[1], { method: 'RenderRange', ...lib.windowOf(lib.decodeRuns([-1001, 48]), 20000, 500, 15) },
    'on the answer: the window of the LAST scroll position');
  await dotNet.answer();
  assert.equal(dotNet.asked.length, 2, 'nothing pending: nothing more is asked');
});

test('the last ask is never dropped: a failed answer sends the pending one too', async () => {
  const { dom, dotNet } = list();
  scrollTo(dom, 2000);
  scrollTo(dom, 30000);
  await dotNet.fail();
  assert.equal(dotNet.asked.length, 2, 'the window ends where the scroll ended');
});

test('the spacers are set from the range an ANSWER says it rendered, never ahead of the rows in the page', async () => {
  const { dom, dotNet } = list();
  scrollTo(dom, 24000);
  assert.equal(px(dom.before), 0, 'asked, not yet answered: the spacers stay as the rows in the page');
  await dotNet.answer({ first: 485, count: 41 });
  assert.equal(px(dom.before), 485 * 48);
  assert.equal(px(dom.after), (1001 - 526) * 48);
});

test('a diff that touches the window by index: the window re-asked, the spacers from the browser\'s own sums', async () => {
  const { dom, dotNet } = list();
  lib.diff({ ...dotNet }, [{ at: 5, remove: 0, insert: [48] }]);   // a card added at row 5, inside the drawn range
  assert.equal(dotNet.asked.length, 1, 're-asked');
  assert.equal(px(dom.after), 48 * (1002 - 130), 'the after-spacer from the new sums at once');
});

test('a diff that touches the window by a HEIGHT at unchanged indices (a fold: 48 -> 56): re-asked', () => {
  const { dotNet } = list();
  lib.diff({ ...dotNet }, [{ at: 7, remove: 1, insert: [56] }]);
  assert.equal(dotNet.asked.length, 1);
});

test('a diff outside the window: the spacers from the new sums, nothing asked', () => {
  const { dom, dotNet } = list();
  lib.diff({ ...dotNet }, [{ at: 900, remove: 1, insert: [] }]);
  assert.equal(dotNet.asked.length, 0);
  assert.equal(px(dom.after), 48 * (1000 - 130));
});

test('the splices of one change are applied in order and ask once', () => {
  const { dom, dotNet } = list();
  lib.diff({ ...dotNet }, [{ at: 3, remove: 1, insert: [] }, { at: 4, remove: 0, insert: [48] }, { at: 0, remove: 1, insert: [56] }]);
  assert.equal(dotNet.asked.length, 1);
  assert.equal(px(dom.after), 48 * (1001 - 130), 'a move and a taller first row: as many rows as before, below the page all of 48');
});

test('an empty first render accepts a full source on the next interop call', async () => {
  const { dom, dotNet } = list([], { first: 0, count: 0 });
  assert.equal(px(dom.after), 0);
  lib.diff({ ...dotNet }, [{ at: 0, remove: 2147483647, insert: [-1000, 40] }]);
  assert.equal(px(dom.after), 40000);
  assert.deepEqual(dotNet.asked, [{ method: 'RenderRange', first: 0, count: 28 }]);
  await dotNet.answer();
  assert.equal(px(dom.after), 40 * (1000 - 28));
});

test('another list: every row goes, the new ones come', () => {
  const { dom, dotNet } = list();
  lib.diff({ ...dotNet }, [{ at: 0, remove: 2147483647, insert: [-400, 48] }]);
  assert.equal(px(dom.after), 48 * (400 - 130));
  assert.equal(dotNet.asked.length, 1);
});

test('scroll to index: at once, then that window asked; resolved when it is answered', async () => {
  const { dom, dotNet } = list();
  let done = false;
  const scrolled = lib.scrollToIndex({ ...dotNet }, 600, 'center').then(() => { done = true; });
  assert.equal(dom.container.scrollTop, 600 * 48 - (500 - 48) / 2, 'centred, at once');
  assert.equal(dotNet.asked.length, 1);
  await tick();
  assert.equal(done, false, 'not before its range is answered');
  await dotNet.answer();
  await scrolled;
  assert.equal(done, true);
});

test('scroll to index, nearest: a row in view does not move; one below lands at the bottom edge', () => {
  const { dom, dotNet } = list();
  lib.scrollToIndex({ ...dotNet }, 3, 'nearest');
  assert.equal(dom.container.scrollTop, 0, 'in view: no scroll');
  lib.scrollToIndex({ ...dotNet }, 20, 'nearest');
  assert.equal(dom.container.scrollTop, 21 * 48 - 500, 'brought just inside the bottom edge');
});

test('one nearest scroll survives a temporary clamp and a spacer notice before the range answer', async () => {
  const { dom, dotNet } = list([-1003, 48], { first: 0, count: 130 }, 0, 352);
  lib.diff({ ...dotNet }, [{ at: 1003, remove: 0, insert: [48] }]);
  const done = lib.scrollToIndex({ ...dotNet }, 1003, 'nearest');
  assert.equal(dom.container.scrollTop, 47840);
  // The new 23 rows have replaced 130 while the old after-spacer is still present.
  dom.container.scrollHeight = px(dom.after) + 23 * 48;
  scrollTo(dom, dom.container.scrollHeight - 352);
  assert.equal(dom.container.scrollTop, 42704);
  await dotNet.answer();
  assert.equal(dom.container.scrollTop, 47840);
  assert.deepEqual(dotNet.asked, [{ method: 'RenderRange', first: 981, count: 23 }]);
  await done;
});

test('a reader who moved away from the temporary limit keeps their position', async () => {
  const { dom, dotNet } = list();
  const done = lib.scrollToIndex({ ...dotNet }, 1000, 'nearest');
  dom.container.scrollHeight = 43000;
  dom.container.scrollTop = 20000;
  await dotNet.answer();
  await done;
  assert.equal(dom.container.scrollTop, 20000);
});

// A 500 px viewport over 100 rows of 40 px, with the last rows already rendered.
function nearEnd(top = 3500) {
  return list([-100, 40], { first: 70, count: 30 }, top);
}

test('follow end scrolls to the new last row and asks for its window once', () => {
  const { dom, dotNet } = nearEnd();
  lib.diff({ ...dotNet }, [{ at: 100, remove: 0, insert: [64], followEnd: true }]);
  assert.equal(dom.container.scrollTop, 3564);
  assert.deepEqual(dotNet.asked, [{ method: 'RenderRange', first: 74, count: 27 }]);
});

test('one visible pixel of the last row follows a batch of appends', () => {
  const { dom, dotNet } = nearEnd(3461);
  lib.diff({ ...dotNet }, [
    { at: 100, remove: 0, insert: [64], followEnd: true },
    { at: 101, remove: 0, insert: [32], followEnd: true },
  ]);
  assert.equal(dom.container.scrollTop, 3596);
  assert.equal(dotNet.asked.length, 1);
});

test('a shorter rendered window can clamp the scroll before the spacers catch up', async () => {
  for (const movedAway of [false, true]) {
    const { dom, dotNet } = nearEnd();
    lib.diff({ ...dotNet }, [{ at: 100, remove: 0, insert: [36], followEnd: true }]);
    assert.equal(dom.container.scrollTop, 3536);
    // The incoming 36 px row replaced a 40 px row while the old spacers were still in place.
    dom.container.scrollHeight = 4032;
    dom.container.scrollTop = movedAway ? 2000 : 3532;
    await dotNet.answer();
    assert.equal(dom.container.scrollTop, movedAway ? 2000 : 3536);
    assert.equal(dotNet.asked.length, 1);
  }
});

test('follow end leaves the middle and an overscan-only last row alone', () => {
  for (const top of [1800, 3460]) {
    const { dom, dotNet } = nearEnd(top);
    lib.diff({ ...dotNet }, [{ at: 100, remove: 0, insert: [64], followEnd: true }]);
    assert.equal(dom.container.scrollTop, top);
  }
});

test('default append, insertion elsewhere, removal and move to end do not follow', () => {
  for (const changes of [
    [{ at: 100, remove: 0, insert: [64] }],
    [{ at: 10, remove: 0, insert: [64], followEnd: true }],
    [{ at: 10, remove: 1, insert: [] }],
    [{ at: 0, remove: 1, insert: [] }, { at: 99, remove: 0, insert: [40] }],
  ]) {
    const { dom, dotNet } = nearEnd(3480);
    lib.diff({ ...dotNet }, changes);
    assert.equal(dom.container.scrollTop, 3480);
  }
});

test('nothing after dispose: a pending ask is dropped and an answer sends nothing', async () => {
  const { dom, dotNet } = list();
  scrollTo(dom, 2000);
  scrollTo(dom, 30000);
  lib.dispose({ ...dotNet });
  await dotNet.answer();
  assert.equal(dotNet.asked.length, 1, 'the list is gone: no request for it');
});
