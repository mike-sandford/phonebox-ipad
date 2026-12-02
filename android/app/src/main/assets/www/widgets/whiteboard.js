import { $, PREVIEW, bridge, h, haptic, t } from '../main.js';
import { W } from '../registry.js';

// ---------------------------------------------------------------- whiteboard
// Draw with the Apple Pencil. In the iPad app a tap opens a full-screen PencilKit board, whose "Save to Notes" button
// hands the drawing to the share sheet and so to Apple Notes (an app cannot write into Notes by itself). The drawing
// stays on the iPad, one per widget, and the widget shows a picture of it. Panels without the board (the Android app,
// the editor's preview) say that it needs the iPad app.

// pictures arrive from the app as window.onWhiteboard(id, dataURL), "" for an empty board
const boards = new Map(); // id -> Set of paint functions
window.onWhiteboard = (id, url) => { for (const paint of boards.get(id) || []) paint(url); };

W.whiteboard = {
  bare: true, needs: [],
  create(box, { o, page, w }) {
    const id = `${page.id}/${w.id}`;
    const title = String(o.title ?? '').trim();
    const img = h('img', 'wb-img');
    img.alt = '';
    img.hidden = true;
    const head = h('div', 'wb-title', title);
    head.hidden = !title;
    const note = h('div', 'wb-note');
    box.append(img, head, note);

    const can = !PREVIEW && !!(bridge && bridge.whiteboard && bridge.whiteboardPreview);
    if (!can) { note.textContent = t('w.whiteboard.ipad'); return {}; }

    const paint = (url) => {
      img.hidden = !url;
      if (url) img.src = url; else img.removeAttribute('src');
      note.hidden = !!url;
      note.textContent = url ? '' : t('w.whiteboard.tap');
    };
    paint('');
    if (!boards.has(id)) boards.set(id, new Set());
    boards.get(id).add(paint);
    bridge.whiteboardPreview(id);

    box.addEventListener('click', () => {
      if (!$('overview').hidden) return;
      haptic();
      bridge.whiteboard(id, title);
    });

    return {
      destroy() {
        const set = boards.get(id);
        if (set) { set.delete(paint); if (!set.size) boards.delete(id); }
      },
    };
  },
};
