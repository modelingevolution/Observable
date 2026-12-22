// Parts copied from https://github.com/dotnet/aspnetcore, tag v10.0.16, src/Components/Web.JS/src/Virtualize.ts
// (our own virtualized list). The framework's copyright and MIT permission notice: THIRD-PARTY-NOTICES.txt.
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
//
// COPIED (kept in step with the framework): findClosestScrollContainer, the table-row display of the spacers, the overflow-anchor reset, and the
// spacers' re-observe when they are resized. EVERYTHING ELSE IS OURS: the
// browser holds the rows' heights as RUNS, computes the window and the spacers itself, and asks the server for a RANGE
// of rows, one request in flight, the newest replacing a pending one. The framework asked the server on every spacer notice.

// Blazor creates a fresh wrapper per interop call. Its .NET object ID stays the same.
interface DotNetObject {
  readonly _id: number;
  invokeMethodAsync(methodName: string, ...args: unknown[]): Promise<unknown>;
  dispose(): void;
}

/** A run of rows of one height. */
export interface Run { count: number; height: number; }

/** A range of rows: the first row's index and how many. */
export interface Range { first: number; count: number; }

// ---- the runs array: a plain array; a negative number -c: the NEXT number is a height repeated c times;
// ---- a non-negative number: one row of that height.

/** The runs of a runs array. */
export function decodeRuns(numbers: number[]): Run[] {
  const runs: Run[] = [];
  for (let i = 0; i < numbers.length; i++) {
    const n = numbers[i];
    if (n < 0) push(runs, -n, numbers[++i]);
    else push(runs, 1, n);
  }
  return runs;
}

// Appends count rows of height, merged into the last run when its height is the same.
function push(runs: Run[], count: number, height: number): void {
  if (count <= 0) return;
  const last = runs[runs.length - 1];
  if (last && last.height === height) last.count += count;
  else runs.push({ count, height });
}

/** The rows the runs hold. */
export function rowCount(runs: Run[]): number {
  let n = 0;
  for (const run of runs) n += run.count;
  return n;
}

/** The px from the list's top to the top of the row at index (the list's height for index = the row count): a walk over the runs. */
export function offsetOf(runs: Run[], index: number): number {
  let offset = 0;
  let left = index;
  for (const run of runs) {
    if (left <= run.count) return offset + left * run.height;
    offset += run.count * run.height;
    left -= run.count;
  }
  return offset;
}

/** The row that holds the px offset (clamped to the list): a walk over the runs. */
export function indexAt(runs: Run[], offset: number): number {
  let first = 0;
  let top = 0;
  for (const run of runs) {
    const bottom = top + run.count * run.height;
    if (offset < bottom) return first + Math.max(0, Math.floor((offset - top) / run.height));
    first += run.count;
    top = bottom;
  }
  return Math.max(0, first - 1);
}

/** The runs after removing `remove` rows at `at` and inserting `inserted` there; equal neighbours merged. */
export function spliceRuns(runs: Run[], at: number, remove: number, inserted: Run[]): Run[] {
  const out: Run[] = [];
  let index = 0;
  for (const run of runs) {
    const end = index + run.count;
    // The part of this run before the splice.
    push(out, Math.min(end, at) - index, run.height);
    if (end > at && index <= at) for (const r of inserted) push(out, r.count, r.height);
    // The part of this run after the removed rows.
    push(out, end - Math.max(index, at + remove), run.height);
    index = end;
  }
  if (at >= index) for (const r of inserted) push(out, r.count, r.height);
  return out;
}

/** The rows from a viewport (top px, height px), with the overscan on each side, clamped to the list. */
export function windowOf(runs: Run[], top: number, height: number, overscan: number): Range {
  const total = rowCount(runs);
  if (total === 0) return { first: 0, count: 0 };
  const first = Math.max(0, indexAt(runs, top) - overscan);
  const last = Math.min(total, indexAt(runs, top + height - 1) + 1 + overscan);
  return { first, count: last - first };
}

// ---- one list ----

interface ListState {
  runs: Run[];
  overscan: number;
  spacerBefore: HTMLElement;
  spacerAfter: HTMLElement;
  scroller: HTMLElement;
  rendered: Range;            // the range whose rows are in the page (the last answer's; the first paint's at init)
  asked: Range;               // the last range asked (the first paint's at init)
  inFlight: boolean;
  pending: Range | null;      // ONE slot: the newest ask waiting for the answer in flight
  scrollTarget?: number;      // requested position until the rows and spacers agree
  waiters: (() => void)[];    // scrollToIndex calls waiting for the next answer
  observers: { intersection: IntersectionObserver; before: MutationObserver; after: MutationObserver };
}

const lists = new Map<number, ListState>();

function findClosestScrollContainer(element: HTMLElement | null): HTMLElement | null {
  // If we recurse up as far as body or the document root, return null so that the
  // IntersectionObserver observes intersection with the top-level scroll viewport
  // instead of the with body/documentElement which can be arbitrarily tall.
  // See https://github.com/dotnet/aspnetcore/issues/37659 for more about what this fixes.
  if (!element || element === document.body || element === document.documentElement) {
    return null;
  }

  const style = getComputedStyle(element);

  if (style.overflowY !== 'visible') {
    return element;
  }

  return findClosestScrollContainer(element.parentElement);
}

function isValidTableElement(element: HTMLElement | null): boolean {
  if (element === null) {
    return false;
  }

  return ((element instanceof HTMLTableElement && element.style.display === '') || element.style.display === 'table')
    || ((element instanceof HTMLTableSectionElement && element.style.display === '') || element.style.display === 'table-row-group');
}

/**
 * The list's first paint is the server's (`rendered`, drawn with no request). From here on the browser holds the heights (a runs array)
 * and asks for ranges. The observers' notices only make the browser compute its window again.
 */
export function init(dotNetHelper: DotNetObject, spacerBefore: HTMLElement, spacerAfter: HTMLElement, heights: number[], overscan: number,
  rendered: Range, rootMargin = 50): void {
  // If the component was disposed before the JS interop call completed, the element references may be null
  // or the elements may have been disconnected from the DOM. Return early to avoid errors.
  if (!spacerBefore || !spacerAfter || !spacerBefore.isConnected || !spacerAfter.isConnected) {
    return;
  }

  // Overflow anchoring can cause an ongoing scroll loop, because when we resize the spacers, the browser
  // would update the scroll position to compensate. Then the spacer would remain visible and we'd keep on
  // trying to resize it.
  const scrollContainer = findClosestScrollContainer(spacerBefore);
  (scrollContainer || document.documentElement).style.overflowAnchor = 'none';

  if (isValidTableElement(spacerAfter.parentElement)) {
    spacerBefore.style.display = 'table-row';
    spacerAfter.style.display = 'table-row';
  }

  const intersection = new IntersectionObserver(entries => {
    // A temporary clamp between the rows and spacers is not a request for a different window.
    if (state.inFlight && clampedTarget(state) !== undefined) return;
    if (entries.some(e => e.isIntersecting)) askWindow(dotNetHelper, false);
  }, { root: scrollContainer, rootMargin: `${rootMargin}px` });
  intersection.observe(spacerBefore);
  intersection.observe(spacerAfter);

  const reobserve = (spacer: HTMLElement): MutationObserver => {
    // Without the use of thresholds, IntersectionObserver only detects binary changes in visibility,
    // so if a spacer gets resized but remains visible, no additional callbacks will occur. By unobserving
    // and reobserving spacers when they get resized, the intersection callback will re-run if they remain visible.
    const options = { attributes: true };
    const observer = new MutationObserver((_mutations: MutationRecord[], self: MutationObserver): void => {
      if (!spacer.isConnected) return;
      if (isValidTableElement(spacer.parentElement)) {
        self.disconnect();
        spacer.style.display = 'table-row';
        self.observe(spacer, options);
      }
      intersection.unobserve(spacer);
      intersection.observe(spacer);
    });
    observer.observe(spacer, options);
    return observer;
  };

  const state: ListState = {
    runs: decodeRuns(heights), overscan, spacerBefore, spacerAfter,
    scroller: scrollContainer ?? (document.scrollingElement as HTMLElement | null) ?? document.documentElement,
    rendered, asked: rendered, inFlight: false, pending: null, waiters: [],
    observers: { intersection, before: reobserve(spacerBefore), after: reobserve(spacerAfter) },
  };
  lists.set(dotNetHelper._id, state);
  // The window counts as asked when the first paint drew it: nothing is asked until it changes. A list that starts scrolled past it asks.
  const inView = viewportWindow(state);
  if (inView.first >= rendered.first && inView.first + inView.count <= rendered.first + rendered.count) state.asked = inView;
  setSpacers(state, rendered);
}

// The viewport relative to the list. Its top can be negative when content precedes the list.
function viewport(state: ListState): { top: number; height: number } {
  const container = state.scroller;
  const viewTop = container === document.documentElement || container === document.scrollingElement ? 0 : container.getBoundingClientRect().top;
  return { top: viewTop - state.spacerBefore.getBoundingClientRect().top, height: container.clientHeight || window.innerHeight };
}

function viewportWindow(state: ListState): Range {
  const { top, height } = viewport(state);
  return windowOf(state.runs, Math.max(0, top), height, state.overscan);
}

// The spacers around a range, from the browser's own sums (as today: a fixed height, flex-shrink 0).
function setSpacers(state: ListState, range: Range): number {
  const total = offsetOf(state.runs, rowCount(state.runs));
  const before = offsetOf(state.runs, range.first);
  const after = total - offsetOf(state.runs, Math.min(rowCount(state.runs), range.first + range.count));
  state.spacerBefore.style.height = `${before}px`;
  state.spacerBefore.style.flexShrink = '0';
  state.spacerAfter.style.height = `${Math.max(0, after)}px`;
  state.spacerAfter.style.flexShrink = '0';
  return total;
}

// Asks for the window the viewport now needs: when its indices changed, or always (a diff touched the window).
function askWindow(dotNetHelper: DotNetObject, always: boolean): void {
  const state = lists.get(dotNetHelper._id);
  if (!state) return;
  const range = viewportWindow(state);
  if (!always && range.first === state.asked.first && range.count === state.asked.count) return;
  state.asked = range;
  send(dotNetHelper, state, range);
}

// One request in flight; a newer ask takes the ONE pending slot; on every answer (failed or not) the pending one is sent.
function send(dotNetHelper: DotNetObject, state: ListState, range: Range): void {
  if (state.inFlight) {
    state.pending = range;
    return;
  }
  state.inFlight = true;
  dotNetHelper.invokeMethodAsync('RenderRange', range.first, range.count).then(
    answer => answered(dotNetHelper, answer as Range | null),
    () => answered(dotNetHelper, null));
}

// A shorter set of rows can lower the scroll limit until the spacers catch up.
// Only restore the target if the reader is still at that temporary limit.
function clampedTarget({ scroller, scrollTarget }: ListState): number | undefined {
  if (scrollTarget !== undefined && scroller.scrollTop < scrollTarget &&
      scroller.scrollTop + scroller.clientHeight >= scroller.scrollHeight) return scrollTarget;
}

function answered(dotNetHelper: DotNetObject, rendered: Range | null): void {
  const state = lists.get(dotNetHelper._id);
  if (!state) return;   // disposed: the pending ask is dropped, nothing is sent
  state.inFlight = false;
  if (rendered) {
    const target = clampedTarget(state);
    state.rendered = rendered;
    setSpacers(state, rendered);   // from the range the answer SAYS it rendered: never ahead of the rows in the page
    if (target !== undefined) state.scroller.scrollTop = target;
  }
  const next = state.pending;
  state.pending = null;
  if (!next) state.scrollTarget = undefined;
  if (next) send(dotNetHelper, state, next);
  else for (const done of state.waiters.splice(0)) done();
}

/** One change of the rows: at row `at`, `remove` rows go and the rows of `insert` (a runs array) come. */
export interface Splice { at: number; remove: number; insert: number[]; followEnd?: boolean; }

/**
 * The rows changed: the splices are applied in order to the heights the browser holds. The spacers are set from the browser's own sums at once;
 * a change that touches the rows in the page (by index, or a height at unchanged indices) asks for the window again.
 */
export function diff(dotNetHelper: DotNetObject, splices: Splice[]): void {
  const state = lists.get(dotNetHelper._id);
  if (!state) return;
  const previous = state.runs;
  let appended = false;
  let touched = false;
  for (let i = 0; i < splices.length; i++) {
    const { at, remove, insert, followEnd } = splices[i];
    if (followEnd && at === rowCount(state.runs)) appended = true;
    const inserted = decodeRuns(insert);
    state.runs = spliceRuns(state.runs, at, remove, inserted);
    touched ||= at < state.rendered.first + state.rendered.count && at + Math.max(remove, rowCount(inserted)) >= state.rendered.first;
  }
  const total = setSpacers(state, state.rendered);
  state.scrollTarget = undefined;
  if (appended && previous.length) {
    // Test the old last row against the actual viewport once for the whole batch, excluding overscan.
    const { top, height } = viewport(state);
    const end = offsetOf(previous, rowCount(previous));
    const lastHeight = previous[previous.length - 1].height;
    if (lastHeight > 0 && top < end && top + height > end - lastHeight && total > top + height) {
      state.scrollTarget = state.scroller.scrollTop + total - (top + height);
      state.scroller.scrollTop = state.scrollTarget;
    }
  }
  askWindow(dotNetHelper, touched);
}

/**
 * Scrolls the list so the row at `index` is in view ('nearest': a row in view does not move, one above or below is brought just inside the
 * nearest edge; 'center': centred), at once, then asks for that window. Resolved when the range asked is answered.
 */
export function scrollToIndex(dotNetHelper: DotNetObject, index: number, align: string): Promise<void> {
  const state = lists.get(dotNetHelper._id);
  if (!state || !state.spacerBefore.isConnected) return Promise.resolve();
  const container = state.scroller;
  const viewTop = container === document.documentElement || container === document.scrollingElement ? 0 : container.getBoundingClientRect().top;
  const view = container.clientHeight || window.innerHeight;
  const listTop = state.spacerBefore.getBoundingClientRect().top - viewTop + container.scrollTop;
  const top = listTop + offsetOf(state.runs, index);
  const bottom = listTop + offsetOf(state.runs, index + 1);
  const at = container.scrollTop;
  let target: number | null = null;
  if (align === 'center') target = top - (view - (bottom - top)) / 2;
  else if (top < at) target = top;
  else if (bottom > at + view) target = bottom - view;
  if (target !== null) container.scrollTop = Math.max(0, target);
  askWindow(dotNetHelper, false);
  state.scrollTarget = state.inFlight && target !== null ? target : undefined;
  if (!state.inFlight) return Promise.resolve();
  return new Promise<void>(resolve => state.waiters.push(resolve));
}

export function dispose(dotNetHelper: DotNetObject): void {
  const state = lists.get(dotNetHelper._id);
  if (state) {
    state.observers.intersection.disconnect();
    state.observers.before.disconnect();
    state.observers.after.disconnect();
    for (const done of state.waiters.splice(0)) done();   // a waiting scroll completes quietly
    lists.delete(dotNetHelper._id);
  }

  // Always dispose the dotNetHelper to release the DotNetObjectReference,
  // even if init() returned early and no observers were created.
  dotNetHelper.dispose();
}
