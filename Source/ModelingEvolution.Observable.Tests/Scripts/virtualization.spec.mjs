import { test, expect } from '@playwright/test';

const row = id => ({ id, height: [32, 40, 48][id % 3] + (id > 1000 ? 4 : 0) });
const source = (first = 1) => Array.from({ length: 1000 }, (_, i) => row(first + i));
const click = (page, name) => page.getByRole('button', { name, exact: true }).click();

async function enableFollowEnd(page) {
  const toggle = page.getByRole('switch', { name: 'Follow end' });
  await expect(toggle).not.toBeChecked();
  await page.getByText('Follow end', { exact: true }).click();
  await expect(toggle).toBeChecked();
}

async function open(page, navigate, late = false) {
  // The sample also works offline with system fonts.
  await page.route('https://fonts.googleapis.com/**', route => route.abort());
  const path = late ? '/virtualized/late' : '/virtualized';
  if (navigate) {
    await page.goto('/');
    await page.locator('[data-interactive="True" i]').waitFor();
    const document = await page.evaluateHandle(() => window.document);
    const navigation = page.getByRole('navigation', { name: 'Virtualized list examples' });
    const link = late
      ? navigation.getByRole('link', { name: /virtualized list that loads/i })
      : navigation.getByRole('heading', { level: 1 }).getByRole('link', { name: /virtualized list with 1,000/i });
    await link.click();
    await expect(page).toHaveURL(path);
    expect(await document.evaluate(original => original === window.document)).toBe(true);
  } else {
    await page.goto(path);
  }
  return page.getByTestId('list');
}

// Check the whole drawn range, including overscan, against the expected collection.
// Both spacers must account for exactly the rows outside that range.
async function checkList(list, rows) {
  const offsets = [0];
  for (const { height } of rows) offsets.push(offsets.at(-1) + height);
  const total = offsets.at(-1);
  await expect.poll(() => list.evaluate(el => el.scrollHeight)).toBe(total);
  const viewport = await list.evaluate(el => el.clientHeight);

  for (const top of [0, offsets[Math.floor(rows.length / 2)], total - viewport]) {
    await expect(async () => {
      // The browser can clamp scrollTop while a shorter window replaces the previous rows.
      await list.evaluate((el, y) => { el.scrollTop = y; }, top);
      const actual = await list.evaluate(el => ({
        top: el.scrollTop,
        before: el.firstElementChild.offsetHeight,
        after: el.lastElementChild.offsetHeight,
        rows: Array.from(el.querySelectorAll('[data-id]'), r => ({
          id: Number(r.dataset.id), height: r.offsetHeight,
        })),
      }));
      expect(actual.top).toBe(top);
      expect(actual.rows.length).toBeGreaterThan(0);
      expect(actual.rows.length).toBeLessThan(rows.length);
      const first = rows.findIndex(r => r.id === actual.rows[0].id);
      expect(first).toBeGreaterThanOrEqual(0);
      const end = first + actual.rows.length;
      expect(actual.rows).toEqual(rows.slice(first, end));
      expect(actual.before).toBe(offsets[first]);
      expect(actual.after).toBe(total - offsets[end]);
      expect(actual.before).toBeLessThanOrEqual(top);
      expect(offsets[end]).toBeGreaterThanOrEqual(top + viewport);
    }).toPass();
  }
}

for (const navigate of [false, true]) {
  test.describe(navigate ? 'by navigation' : 'by address', () => {
    test('mixed heights and scrolling', async ({ page }) => {
      const list = await open(page, navigate);
      for (const height of [720, 960]) {
        await page.setViewportSize({ width: 1280, height });
        await expect.poll(() => list.evaluate(el => {
          const padding = parseFloat(getComputedStyle(el.parentElement).paddingBottom);
          return {
            bottom: Math.round(el.getBoundingClientRect().bottom + padding),
            pageHeight: document.scrollingElement.scrollHeight,
          };
        })).toEqual({ bottom: height, pageHeight: height });
        await checkList(list, source());
      }
    });

    test('empty first render followed by a full source', async ({ page }) => {
      await page.addInitScript(() => {
        const observer = new MutationObserver(() => {
          const list = document.querySelector('[data-testid="list"]');
          if (list?.children.length === 2 && !list.querySelector('[data-id]')) {
            window.emptySpacer = list.firstElementChild;
          }
        });
        observer.observe(document, { childList: true, subtree: true });
      });
      const list = await open(page, navigate, true);
      await checkList(list, source());
      expect(await list.evaluate(el => el.firstElementChild === window.emptySpacer)).toBe(true);
    });

    test('follow end is opt-in and brings the appended row into view', async ({ page }) => {
      const list = await open(page, navigate);
      await checkList(list, source());
      const end = await list.evaluate(el => el.scrollTop);
      const height = await list.evaluate(el => el.scrollHeight);
      await click(page, 'Add at end');
      await expect.poll(() => list.evaluate(el => el.scrollHeight)).toBe(height + row(1001).height);
      expect(await list.evaluate(el => el.scrollTop)).toBe(end);

      await enableFollowEnd(page);
      await list.evaluate(el => { el.scrollTop = el.scrollHeight; });
      await expect(list.locator('[data-id="1001"]')).toBeInViewport();
      await click(page, 'Add at end');
      await expect(list.locator('[data-id="1002"]')).toBeInViewport();
      await expect(list.locator(':scope > :last-child')).toHaveCSS('height', '0px');
      expect(await list.evaluate(el => el.scrollTop + el.clientHeight)).toBe(height + row(1001).height + row(1002).height);
    });

    test('follow end preserves the reading position in the middle', async ({ page }) => {
      const list = await open(page, navigate);
      await checkList(list, source());
      await enableFollowEnd(page);
      const height = await list.evaluate(el => el.scrollHeight);
      await list.evaluate(el => { el.scrollTop = el.scrollHeight / 2; });
      await expect(list.locator('[data-id="502"]')).toBeInViewport();
      await click(page, 'Add at end');
      await expect.poll(() => list.evaluate(el => el.scrollHeight)).toBe(height + row(1001).height);
      expect(await list.evaluate(el => el.scrollTop)).toBe(height / 2);
      await expect(list.locator('[data-id="502"]')).toBeInViewport();
    });

    test('a last row rendered only for overscan does not follow', async ({ page }) => {
      const list = await open(page, navigate);
      await checkList(list, source());
      await enableFollowEnd(page);
      const top = await list.evaluate((el, distance) => el.scrollTop -= distance, row(1000).height + 1);
      const last = list.locator('[data-id="1000"]');
      await expect(last).toBeAttached();
      await expect(last).not.toBeInViewport();
      const height = await list.evaluate(el => el.scrollHeight);
      await click(page, 'Add at end');
      await expect.poll(() => list.evaluate(el => el.scrollHeight)).toBe(height + row(1001).height);
      expect(await list.evaluate(el => el.scrollTop)).toBe(top);
    });

    test('another source and a subsequent edit', async ({ page }) => {
      const list = await open(page, navigate);
      await checkList(list, source());
      await click(page, 'Another source');
      const rows = source(1001);
      await checkList(list, rows);
      await click(page, 'Remove first');
      rows.shift();
      await checkList(list, rows);
    });

    test('inserts, removal, move, replacement and height change', async ({ page }) => {
      const list = await open(page, navigate);
      const rows = source();
      await checkList(list, rows);
      for (const [action, edit] of [
        ['Add at top', () => rows.unshift(row(1001))],
        ['Add in middle', () => rows.splice(Math.floor(rows.length / 2), 0, row(1002))],
        ['Add at end', () => rows.push(row(1003))],
        ['Remove first', () => rows.shift()],
        ['Move first to end', () => rows.push(rows.shift())],
        ['Replace first', () => { rows[0] = row(1004); }],
        ['Change first visible height', () => { rows[0].height += 16; }],
      ]) {
        await test.step(action, async () => {
          await click(page, action);
          edit();
          await checkList(list, rows);
        });
      }
    });

    test('follow end keeps the last visible row in view when a filter reveals a suffix', async ({ page }) => {
      const list = await open(page, navigate);
      await expect.poll(() => list.evaluate(el => el.scrollHeight)).toBe(source().reduce((n, r) => n + r.height, 0));

      // Advance the sample's ID counter before choosing the source. Only 5000–5003 lack a 4.
      for (let i = 0; i < 3; i++) await click(page, 'Replace first');
      for (let i = 0; i < 4; i++) await click(page, 'Another source');
      await expect(list.locator('[data-id="4004"]')).toBeAttached();
      const rows = Array.from({ length: 1000 }, (_, i) => {
        const id = 4004 + i;
        return { id, height: 32 + id % 3 * 8 + Math.floor((id - 1) / 1000) * 4 };
      });
      const height = rows.reduce((n, r) => n + r.height, 0);
      await expect.poll(() => list.evaluate(el => el.scrollHeight)).toBe(height);
      const size = page.viewportSize();
      await page.setViewportSize({ ...size, height: size.height - await list.evaluate(el => el.clientHeight) + 180 });
      await enableFollowEnd(page);
      await page.getByRole('textbox').fill('4');
      await click(page, 'Apply filter');
      await checkList(list, rows.slice(0, -4));

      const id = await list.locator('[data-id]').last().getAttribute('data-id');
      expect(id).toBe('4999');
      const position = () => list.evaluate((el, id) => {
        const rect = el.querySelector(`[data-id="${id}"]`)?.getBoundingClientRect();
        const origin = el.getBoundingClientRect().top;
        return { top: el.scrollTop, max: el.scrollHeight - el.clientHeight, viewport: el.clientHeight,
          row: rect ? [rect.top - origin, rect.bottom - origin] : null };
      }, id);
      const before = await position();
      expect(height - (before.max + before.viewport)).toBeGreaterThan(before.viewport);
      const last = list.locator(`[data-id="${id}"]`);
      await expect(last).toBeInViewport();

      await click(page, 'Clear filter');
      await expect.poll(() => list.evaluate(el => el.scrollHeight)).toBe(height);
      const after = await position();
      console.log(JSON.stringify({ id, before, after }));
      expect.soft(after.top, 'Clearing the filter must preserve scrollTop').toBe(before.top);
      await expect(last, 'The previous last row must remain in view').toBeInViewport();
    });

    test('apply and clear the view filter', async ({ page }) => {
      const list = await open(page, navigate);
      const rows = source();
      await checkList(list, rows);
      await page.getByRole('textbox').fill('7');
      await click(page, 'Apply filter');
      await checkList(list, rows.filter(r => String(r.id).includes('7')));
      await click(page, 'Clear filter');
      await checkList(list, rows);
    });
  });
}

// One public scroll request after each edit. Only the initial position is set by the test.
for (const count of [1003, 402]) {
  const middle = Math.floor(count / 2);
  const fromMiddle = (middle - 3) * 48;
  for (const [action, start, index, edge] of [
    ['Append', 0, count, 304],
    ['Insert in middle', fromMiddle, middle, 144],
    ['Insert in middle', 0, middle, 304],
    ['Insert after first', fromMiddle, 1, 0],
  ]) {
    test(`${count} rows, ${action} from ${start} and scroll once`, async ({ page }) => {
      await page.route('https://fonts.googleapis.com/**', route => route.abort());
      await page.goto('/virtualized/scroll?short=' + (count === 402));
      const list = page.getByTestId('list');
      await expect.poll(() => list.evaluate(el => el.scrollHeight)).toBe(count * 48);
      if (start) {
        await list.evaluate((el, y) => { el.scrollTop = y; }, start);
        await expect(list.locator(`[data-id="${middle}"]`)).toBeInViewport({ ratio: 1 });
      }
      expect(await list.evaluate(el => el.scrollTop)).toBe(start);

      // Read layout as rows change, even if the matching spacers arrive before the next paint.
      await list.evaluate(el => {
        window.samples = [];
        const measure = () => window.samples.push({
          rows: el.querySelectorAll('[data-id]').length, top: el.scrollTop, max: el.scrollHeight - el.clientHeight,
          before: el.firstElementChild.offsetHeight, after: el.lastElementChild.offsetHeight,
        });
        measure();
        new MutationObserver(measure).observe(el, { childList: true, attributes: true, subtree: true });
      });
      await click(page, action);
      const id = count + 1;
      await expect(page.locator('output')).toHaveText(String(id));
      const actual = await list.evaluate((el, id) => {
        const rect = el.querySelector(`[data-id="${id}"]`)?.getBoundingClientRect();
        const origin = el.getBoundingClientRect().top;
        return {
          top: el.scrollTop, max: el.scrollHeight - el.clientHeight, height: el.clientHeight,
          row: rect ? [rect.top - origin, rect.bottom - origin] : null,
        };
      }, id);
      console.log(JSON.stringify({ count, action, start, id, actual, samples: await page.evaluate(() => window.samples) }));
      expect(actual).toEqual({ top: index * 48 - edge, max: id * 48 - 352, height: 352, row: [edge, edge + 48] });
    });
  }
}
