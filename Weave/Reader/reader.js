// Страница чтения Weave: epub.js внутри WebView2.
// Общение с C#:  C# -> JS  через PostWebMessageAsJson,  JS -> C#  через chrome.webview.postMessage.
(function () {
  'use strict';

  const COLORS = { yellow: '#F2D45C', green: '#8DC891', blue: '#7DB4E0', pink: '#EE9DBB' };

  let book = null;
  let rendition = null;
  let locationsReady = false;
  let flatToc = [];            // оглавление списком: { label, href, base, level }
  let searchMarks = [];        // CFI временных отметок поиска
  let pending = null;          // выделение, которое сейчас обрабатывает меню: { cfi, text, contents }
  let color = 'yellow';        // выбранный в меню цвет
  let lastWheel = 0;

  const $ = (id) => document.getElementById(id);
  const post = (msg) => window.chrome.webview.postMessage(msg);

  // ===================== СООБЩЕНИЯ ИЗ C# =====================
  window.chrome.webview.addEventListener('message', (e) => {
    const m = e.data;
    if (!m || !m.type) return;
    switch (m.type) {
      case 'open':       openBook(m); break;
      case 'next':       next(); break;
      case 'prev':       prev(); break;
      case 'goto-href':  safeDisplay(m.href); break;
      case 'goto-cfi':   gotoCfi(m.cfi, m.mark); break;
      case 'search':     search(m.query); break;
      case 'clear-search': clearSearchMarks(); break;
      case 'highlight-saved':
        addMark(m.cfi, m.color);
        closeMenu(true);
        toast(m.isQuote ? 'Сохранено в цитаты' : 'Выделение сохранено');
        break;
      case 'highlight-duplicate':
        closeMenu(true);
        toast('Это выделение уже сохранено');
        break;
      case 'highlight-error':
        toast('Не удалось сохранить выделение');
        break;
    }
  });

  // ===================== ОТКРЫТИЕ КНИГИ =====================
  async function openBook(m) {
    try {
      const resp = await fetch(m.url);
      if (!resp.ok) throw new Error('Не удалось прочитать файл книги.');
      const data = await resp.arrayBuffer();

      book = ePub(data);
      await book.ready;

      rendition = book.renderTo('viewer', {
        width: '100%', height: '100%', flow: 'paginated', spread: 'none'
      });

      // Оформление страницы (тема одна, размер шрифта фиксированный)
      rendition.themes.default({
        html: { background: '#FBF7F0 !important' },
        body: {
          color: '#3B2F22 !important',
          'font-family': 'Georgia, "Times New Roman", serif !important',
          'font-size': '20px !important',
          'line-height': '1.65 !important',
          padding: '0 14px !important'
        },
        img: { 'max-width': '100% !important', height: 'auto !important' },
        '::selection': { background: '#E3D0AE' }
      });

      // Клавиши, колесо и клики внутри страницы книги (это отдельный iframe)
      rendition.hooks.content.register((contents) => {
        const doc = contents.document;
        doc.addEventListener('keydown', onKey);
        doc.addEventListener('wheel', onWheel, { passive: true });
        doc.addEventListener('mousedown', () => closeMenu(false));
      });

      rendition.on('relocated', onRelocated);
      rendition.on('selected', onSelected);

      // Сохранённые выделения подсвечиваются при каждом показе главы
      (m.highlights || []).forEach((h) => addMark(h.cfi, h.color));

      sendToc();

      try {
        await rendition.display(m.cfi || undefined);
      } catch (err) {
        await rendition.display(); // позиция устарела или повреждена: открываем с начала
      }

      $('loading').hidden = true;
      post({ type: 'opened' });

      // Постраничная нумерация считается в фоне, чтение от этого не блокируется
      book.locations.generate(1600).then(() => {
        locationsReady = true;
        const loc = rendition.currentLocation();
        if (loc && loc.start) onRelocated(loc);
      }).catch(() => { /* останется приблизительный расчёт */ });

    } catch (err) {
      post({ type: 'error', message: String((err && err.message) || err) });
    }
  }

  async function sendToc() {
    try {
      const nav = await book.loaded.navigation;
      flatToc = [];
      const walk = (items, level) => (items || []).forEach((it) => {
        const href = it.href || '';
        flatToc.push({
          label: (it.label || '').trim() || 'Без названия',
          href: href,
          base: decodeURIComponent(href.split('#')[0]),
          level: level
        });
        walk(it.subitems, level + 1);
      });
      walk(nav.toc, 0);
      post({ type: 'toc', items: flatToc.map((t) => ({ label: t.label, href: t.href, level: t.level })) });
    } catch (err) {
      post({ type: 'toc', items: [] });
    }
  }

  // ===================== ПОЗИЦИЯ И ПРОГРЕСС =====================
  function onRelocated(loc) {
    if (!loc || !loc.start) return;
    closeMenu(false);

    const cfi = loc.start.cfi;
    let percent;
    let page = null, total = null;

    if (loc.atEnd) {
      percent = 100;
    } else if (locationsReady) {
      const p = book.locations.percentageFromCfi(cfi);
      percent = isFinite(p) ? p * 100 : 0;
    } else {
      // Locations ещё считаются: приблизительно по номеру главы и странице внутри неё
      const d = loc.start.displayed || { page: 1, total: 1 };
      const n = Math.max(book.spine.length, 1);
      percent = ((loc.start.index + (d.page - 1) / Math.max(d.total, 1)) / n) * 100;
    }

    if (locationsReady) {
      const idx = book.locations.locationFromCfi(cfi);
      if (isFinite(idx)) { page = idx + 1; total = book.locations.total + 1; }
    }

    // Какая строка оглавления соответствует текущей главе
    const base = decodeURIComponent((loc.start.href || '').split('#')[0]);
    let tocIndex = flatToc.findIndex((t) => t.base === base);
    if (tocIndex < 0) tocIndex = flatToc.findIndex((t) => t.base && (base.endsWith(t.base) || t.base.endsWith(base)));

    $('prev').disabled = !!loc.atStart;
    $('next').disabled = !!loc.atEnd;

    post({
      type: 'relocated',
      cfi: cfi,
      href: base,
      tocIndex: tocIndex,
      percent: Math.min(100, Math.max(0, percent)),
      page: page,
      total: total,
      exact: locationsReady || !!loc.atEnd
    });
  }

  // ===================== ЛИСТАНИЕ =====================
  function next() { if (rendition) rendition.next(); }
  function prev() { if (rendition) rendition.prev(); }

  $('next').addEventListener('click', next);
  $('prev').addEventListener('click', prev);

  function onKey(e) {
    const k = e.key;
    if ((e.ctrlKey || e.metaKey) && (k === 'f' || k === 'F' || k === 'а' || k === 'А')) {
      e.preventDefault();
      post({ type: 'focus-search' });
      return;
    }
    if (k === 'Escape') { closeMenu(true); post({ type: 'escape' }); return; }
    if ($('selmenu').hidden === false && !$('noteform').hidden) return; // печатаем заметку

    if (k === 'ArrowRight' || k === 'PageDown' || (k === ' ' && !e.shiftKey)) { e.preventDefault(); next(); }
    else if (k === 'ArrowLeft' || k === 'PageUp' || (k === ' ' && e.shiftKey)) { e.preventDefault(); prev(); }
  }
  window.addEventListener('keydown', onKey);

  function onWheel(e) {
    const now = Date.now();
    if (now - lastWheel < 350) return;   // одно «колесо» = одна страница
    lastWheel = now;
    if (e.deltaY > 0) next(); else if (e.deltaY < 0) prev();
  }
  window.addEventListener('wheel', onWheel, { passive: true });

  // ===================== ВЫДЕЛЕНИЯ =====================
  function addMark(cfi, colorName) {
    if (!rendition || !cfi) return;
    try {
      rendition.annotations.highlight(cfi, {}, null, 'hl-' + colorName, {
        fill: COLORS[colorName] || COLORS.yellow,
        'fill-opacity': '0.45',
        'mix-blend-mode': 'multiply'
      });
    } catch (err) { /* битый CFI: пропускаем, остальные выделения не страдают */ }
  }

  function onSelected(cfiRange, contents) {
    let range = null;
    try { range = rendition.getRange(cfiRange); } catch (e) { /* ignore */ }
    const text = ((range ? range.toString() : contents.window.getSelection().toString()) || '').trim();
    if (!text || !range) return;

    const r = range.getBoundingClientRect();
    const f = contents.document.defaultView.frameElement.getBoundingClientRect();
    pending = { cfi: cfiRange, text: text, contents: contents };
    openMenu(f.left + r.left + r.width / 2, f.top + r.bottom + 10);
  }

  function openMenu(x, y) {
    const menu = $('selmenu');
    $('noteform').hidden = true;
    $('selmain').hidden = false;
    menu.hidden = false;
    const w = menu.offsetWidth, h = menu.offsetHeight;
    menu.style.left = Math.max(8, Math.min(window.innerWidth - w - 8, x - w / 2)) + 'px';
    let top = y;
    if (top + h > window.innerHeight - 8) top = Math.max(8, y - h - 40); // не помещается снизу: показываем выше
    menu.style.top = top + 'px';
  }

  function closeMenu(clearSelection) {
    $('selmenu').hidden = true;
    $('noteform').hidden = true;
    $('noteText').value = '';
    $('noteQuote').checked = false;
    if (clearSelection && pending && pending.contents) {
      try { pending.contents.window.getSelection().removeAllRanges(); } catch (e) { /* ignore */ }
    }
    if (clearSelection) pending = null;
  }

  // Клики в меню не должны снимать выделение в тексте
  $('selmenu').addEventListener('mousedown', (e) => {
    if (e.target.tagName !== 'TEXTAREA' && e.target.tagName !== 'INPUT') e.preventDefault();
  });

  document.querySelectorAll('.dot').forEach((d) => d.addEventListener('click', () => {
    color = d.dataset.color;
    document.querySelectorAll('.dot').forEach((x) => x.classList.toggle('on', x === d));
  }));

  $('btnNote').addEventListener('click', () => {
    $('selmain').hidden = true;
    $('noteform').hidden = false;
    $('noteText').focus();
  });
  $('noteCancel').addEventListener('click', () => closeMenu(true));
  $('noteSave').addEventListener('click', () => save($('noteText').value.trim(), $('noteQuote').checked));
  $('btnQuote').addEventListener('click', () => save('', true));

  function save(note, isQuote) {
    if (!pending) return;
    post({
      type: 'save-highlight',
      cfi: pending.cfi,
      text: pending.text,
      color: color,
      note: note,
      isQuote: isQuote
    });
  }

  // ===================== ПОИСК ПО КНИГЕ =====================
  function clearSearchMarks() {
    searchMarks.forEach((c) => { try { rendition.annotations.remove(c, 'highlight'); } catch (e) { /* ignore */ } });
    searchMarks = [];
  }

  async function search(query) {
    if (!book) return;
    clearSearchMarks();
    query = (query || '').trim();
    const results = [];

    if (query) {
      const items = book.spine.spineItems.slice();
      const CHUNK = 6;
      for (let i = 0; i < items.length && results.length < 300; i += CHUNK) {
        const part = await Promise.all(items.slice(i, i + CHUNK).map(async (item) => {
          try {
            await item.load(book.load.bind(book));
            return item.find(query).map((f) => ({ cfi: f.cfi, excerpt: (f.excerpt || '').replace(/\s+/g, ' ').trim() }));
          } catch (e) {
            return [];
          } finally {
            item.unload();
          }
        }));
        part.forEach((arr) => arr.forEach((r) => results.push(r)));
      }
    }
    post({ type: 'search-results', query: query, results: results.slice(0, 300) });
  }

  async function gotoCfi(cfi, mark) {
    if (!rendition || !cfi) return;
    await safeDisplay(cfi);
    if (mark) {
      clearSearchMarks();
      try {
        rendition.annotations.highlight(cfi, {}, null, 'hl-search', {
          fill: '#E8A15B', 'fill-opacity': '0.5', 'mix-blend-mode': 'multiply'
        });
        searchMarks.push(cfi);
      } catch (e) { /* ignore */ }
    }
  }

  async function safeDisplay(target) {
    try { await rendition.display(target); } catch (e) { toast('Не удалось перейти к этому месту'); }
  }

  // ===================== МЕЛОЧИ =====================
  let toastTimer = 0;
  function toast(text) {
    const t = $('toast');
    t.textContent = text;
    t.hidden = false;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => { t.hidden = true; }, 2200);
  }

  post({ type: 'ready' });
})();
