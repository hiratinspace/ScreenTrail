import { expect, test, type Page } from '@playwright/test';

// The pinned scene is drawn from the scroll position alone: a place in the scene looks the same however
// the visitor got there, and a re-measure (a resized window) draws it again as it was.

/** Scrolls to a share of the scene's pinned run: 0 as it pins under the header, 1 as it lets go. */
async function toScene(page: Page, at: number) {
  await page.locator('#scene').evaluate((el, f) => {
    const r = el.getBoundingClientRect();
    scrollTo({ top: r.top + scrollY - 60 + (r.height - innerHeight + 60) * f, behavior: 'instant' });
  }, at);
  await page.waitForTimeout(100);
  await page.evaluate(() => new Promise((ok) => requestAnimationFrame(() => requestAnimationFrame(ok))));
}

/** Everything the scene's script writes while it plays. */
function frame(page: Page) {
  return page.evaluate(() => {
    const q = (s: string) => document.querySelector<HTMLElement>(s)!;
    const all = (s: string) => Array.from(document.querySelectorAll<HTMLElement>(s));
    const note = q('#scene-note'), head = q('#playhead'), wall = q('#wall');
    // Class lists compare as sets: the order classes were added in is not something a visitor sees.
    const cls = (el: Element) => [...el.classList].sort().join(' ');
    return {
      tally: [q('#tally').textContent, cls(q('#tally'))],
      label: q('#ph-label').textContent,
      playhead: [head.style.width, head.style.transform, head.style.opacity],
      note: [note.style.opacity, note.style.transform, cls(note)],
      wall: [cls(wall), wall.style.transform],
      caps: all('.cap').map((c) => c.classList.contains('on')),
      days: all('#wall .day').map((d) => d.classList.contains('now')),
      tiles: all('#wall .tile').map((t) => `${t.classList.contains('healed')}/${t.style.opacity}`),
      lines: all('#scene-note .sn-body h3, #scene-note .sn-body .ln').map((l) => l.style.getPropertyValue('--o')),
      stamp: document.querySelector('#scene-note .sn-stamp')?.classList.contains('on') ?? null,
    };
  });
}

test('a place in the pinned scene looks the same however it is reached', async ({ page }) => {
  await page.goto('/');
  await page.evaluate(() => document.fonts.ready);
  for (const at of [0.2, 0.45, 0.8]) {
    await toScene(page, at);
    const first = await frame(page);
    // Through to the end of the scene, back to the top of the page, and to the same place again.
    await toScene(page, 1.2);
    await page.evaluate(() => scrollTo({ top: 0, behavior: 'instant' }));
    await toScene(page, at);
    expect(await frame(page)).toEqual(first);
    // A second scroll event at the same place changes nothing.
    await toScene(page, at);
    expect(await frame(page)).toEqual(first);
  }
});

test('a resized window draws the opening note again where it was', async ({ page }) => {
  await page.goto('/');
  await page.evaluate(() => document.fonts.ready);
  const size = page.viewportSize()!;
  await toScene(page, 0.45);
  const before = await frame(page);
  expect(before.note[1]).not.toBe('');
  await page.setViewportSize({ width: size.width - 40, height: size.height });
  await toScene(page, 0.45);
  await page.setViewportSize(size);
  await toScene(page, 0.45);
  expect(await frame(page)).toEqual(before);
});
