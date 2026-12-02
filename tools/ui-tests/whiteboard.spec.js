const { test, expect } = require('@playwright/test');

// Whiteboard: the iPad app's bridge (faked here) opens the Apple Pencil board and sends a picture of it back.
// The fake has to be there before main.js builds the bridge, so it comes from an init script.
const PIXEL = 'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==';

async function layout(page, options, { app = true } = {}) {
  if (app) {
    await page.addInitScript((pixel) => {
      window.__opened = [];
      window.__asked = [];
      window.Android = {
        whiteboard: (key, id, title) => { window.__opened.push([id, title]); },
        whiteboardPreview: (key, id) => {
          window.__asked.push(id);
          setTimeout(() => window.onWhiteboard(id, window.__drawn ? pixel : ''), 10);
        },
      };
    }, PIXEL);
  }
  await page.goto('/panel/');
  await page.evaluate((options) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, shortcuts: [],
      pages: [{ id: 'test', title: 'Test', enabled: true, widgets: [{ id: 'wb', type: 'whiteboard', x: 0, y: 0, w: 12, h: 6, options }] }] }));
  }, options);
  await page.reload();
  await expect(page.locator('.w-whiteboard')).toBeVisible();
}

test('the whiteboard opens the iPad board for its own widget and shows its picture', async ({ page }) => {
  const errors = []; page.on('pageerror', (e) => errors.push(String(e)));
  await layout(page, { title: 'Ideas' });
  await expect(page.locator('.wb-note')).toHaveText('Tap to draw');
  await expect(page.locator('.wb-title')).toHaveText('Ideas');
  expect(await page.evaluate(() => window.__asked)).toEqual(['test/wb']);
  await page.locator('.w-whiteboard').click();
  expect(await page.evaluate(() => window.__opened)).toEqual([['test/wb', 'Ideas']]);
  // the app sends the new picture when the board closes
  await page.evaluate((pixel) => window.onWhiteboard('test/wb', pixel), PIXEL);
  await expect(page.locator('.wb-img')).toBeVisible();
  await expect(page.locator('.wb-note')).toBeHidden();
  // another widget's picture is not this one's
  await page.evaluate(() => window.onWhiteboard('test/other', ''));
  await expect(page.locator('.wb-img')).toBeVisible();
  expect(errors).toEqual([]);
});

test('without the iPad app the whiteboard says it needs it', async ({ page }) => {
  const errors = []; page.on('pageerror', (e) => errors.push(String(e)));
  await layout(page, {}, { app: false });
  await expect(page.locator('.wb-note')).toHaveText('Needs the PhoneBox iPad app');
  await expect(page.locator('.wb-title')).toBeHidden();
  expect(errors).toEqual([]);
});
