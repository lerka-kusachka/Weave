// Страница чтения Weave: epub.js внутри WebView2.
// Общение с C#:  C# -> JS  через PostWebMessageAsJson,  JS -> C#  через chrome.webview.postMessage.
(function () {
  'use strict';

  const COLORS = { yellow: '#F2D45C', green: '#8DC891', blue: '#7DB4E0', pink: '#EE9DBB' };
  const PAGE_BG = '#FFFFFF';          // цвет «листа» книги (тот же, что --page в reader.css)
  const FONT_MIN = 14, FONT_MAX = 30, FONT_DEFAULT = 18;
  // epub.js имеет порог двухстраничного вида по умолчанию 800 CSS-пикселей.
  // В небольшом окне окно чтения уже этого порога. Разрешаем разворот в любой ширине.
  const MIN_SPREAD_WIDTH = 1;

  // Настройки читателя (размер шрифта и режим страницы) запоминаются между запусками
  function loadPref(key, fallback) {
    try { const v = localStorage.getItem(key); return v === null ? fallback : v; } catch (e) { return fallback; }
  }
  function savePref(key, value) {
    try { localStorage.setItem(key, String(value)); } catch (e) { /* не критично */ }
  }
  let fontSize = Math.min(FONT_MAX, Math.max(FONT_MIN, parseInt(loadPref('weave.fontSize', FONT_DEFAULT), 10) || FONT_DEFAULT));
  let spread = loadPref('weave.spread', 'none') === 'always' ? 'always' : 'none';

  let book = null;
  let rendition = null;
  let locationsReady = false;
  const LOCATIONS_CHARACTERS = 1600;  // keep old location numbering stable
  const LOCATIONS_CACHE_PREFIX = 'weave.locations.epub.v1.1600.';

  // Numbered locations in EPUB are text positions, not physical printed pages.
  // Cache them by SHA-256 of the actual EPUB; changing the book invalidates the cache.
  function restoreLocations(cacheKey, targetBook) {
    if (!cacheKey) return false;
    try {
      const cached = localStorage.getItem(cacheKey);
      if (!cached) return false;
      const positions = JSON.parse(cached);
      if (!Array.isArray(positions) || positions.length === 0 ||
          !positions.every((v) => typeof v === 'string' && v.startsWith('epubcfi('))) {
        localStorage.removeItem(cacheKey);
        return false;
      }
      targetBook.locations.load(positions);
      return true;
    } catch (e) { return false; }
  }

  function cacheLocations(cacheKey, targetBook) {
    if (!cacheKey) return;
    try {
      const data = targetBook.locations.save();
      // Don't exhaust browser localStorage quota for very large EPUBs.
      if (data.length < 2500000) localStorage.setItem(cacheKey, data);
    } catch (e) { /* Quota exceeded or storage unavailable: reader still works. */ }
  }
  let flatToc = [];            // оглавление списком: { label, href, base, level }
  let requestedTocIndex = -1;  // пункт, на который читатель нажал вручную
  let requestedTocBase = '';
  let searchMarks = [];        // CFI временных отметок поиска
  let pending = null;          // выделение, которое сейчас обрабатывает меню: { cfi, text, contents }
  let color = 'yellow';        // выбранный в меню цвет
  let explicitAnchor = null;   // точное начало записи, открытой из заметок/цитат
  let pendingSeekPercent = null; // переход по шкале, ожидающий полной нумерации EPUB
  let spreadSwitchId = 0;
  let spreadTransition = false;
  let colorRequestId = 0;
  const colorRequests = new Map();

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
      case 'goto-href':  safeDisplay(m.href, m.tocIndex); break;
      case 'goto-cfi':   gotoCfi(m.cfi, m.mark); break;
      case 'search':     search(m.query); break;
      case 'clear-search': clearSearchMarks(); break;
      case 'font':       changeFont(m.delta); break;
      case 'spread':     setSpread(m.value); break;
      case 'seek-percent': seekToPercent(m.percent); break;
      case 'highlight-saved':
        addMark(m.cfi, m.color);
        closeMenu(true);
        toast(m.isQuote ? 'Сохранено в цитаты' : 'Выделение сохранено');
        break;
      case 'highlight-color-result': {
        const req = colorRequests.get(m.requestId);
        colorRequests.delete(m.requestId);
        if (m.status === 'error') {
          // Возврат подсветки при ошибке записи в БД (если цвет уже не выбирали заново).
          if (req && storedMarks.get(m.cfi) === m.color) {
            if (req.oldColor) addMark(m.cfi, req.oldColor);
            else removeMark(m.cfi);
          }
          toast('Не удалось изменить цвет выделения');
        } else if (m.status === 'updated') {
          toast(m.isQuote ? 'Цвет цитаты изменён' : 'Цвет заметки изменён');
        } else if (m.status === 'created') {
          toast('Цвет выделения сохранён');
        }
        break;
      }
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
  // Сохраняем в базе полный CFI выделения. Для перемещения используем его НАЧАЛО,
  // чтобы режим одной/двух страниц не смещал переход к цитате.
  // Для CFI-точек (закладки) возвращаем значение без изменений.
  function startOfCfi(cfi) {
    if (typeof cfi !== 'string' || !cfi.startsWith('epubcfi(')) return cfi;
    const body = cfi.slice(8, -1);
    if (!cfi.endsWith(')')) return cfi;
    const commas = [];
    for (let i = 0; i < body.length; i++) {
      if (body[i] === ',') {
        let escapes = 0;
        for (let j = i - 1; j >= 0 && body[j] === '^'; j--) escapes++;
        if (escapes % 2 === 0) commas.push(i);
      }
    }
    if (commas.length !== 2) return cfi;
    return 'epubcfi(' + body.slice(0, commas[0]) + body.slice(commas[0] + 1, commas[1]) + ')';
  }

  async function showAtCfi(cfi) {
    const start = startOfCfi(cfi);
    if (!cfi) return rendition.display();
    try { return await rendition.display(start); }
    catch (err) {
      if (start !== cfi) return rendition.display(cfi);
      throw err;
    }
  }

  async function openBook(m) {
    try {
      storedMarks.clear();
      requestedTocIndex = -1;
      requestedTocBase = '';
      clearTimeout(resizeTimer);
      clearTimeout(highlightTimer);
      locationsReady = false;
      pendingSeekPercent = null;
      spreadSwitchId++;
      spreadTransition = false;
      colorRequests.clear();
      storedMarks.clear();
      explicitAnchor = m.jumpToNote && m.cfi ? startOfCfi(m.cfi) : null;
      const resp = await fetch(m.url);
      if (!resp.ok) throw new Error('Не удалось прочитать файл книги.');
      const data = await resp.arrayBuffer();

      book = ePub(data);
      await book.ready;
      const openedBook = book;
      const locationCacheKey = m.fileHash
        ? LOCATIONS_CACHE_PREFIX + String(m.fileHash) : null;
      locationsReady = restoreLocations(locationCacheKey, openedBook);

      document.body.classList.toggle('two', spread === 'always');
      rendition = book.renderTo('viewer', {
        width: '100%', height: '100%', flow: 'paginated', spread: spread,
        minSpreadWidth: MIN_SPREAD_WIDTH
      });

      // Оформление страницы (тема одна). Размер шрифта задаётся отдельно кнопками A- / A+.
      rendition.themes.default({
        html: {
          background: PAGE_BG + ' !important',
          margin: '0 !important',
          padding: '0 !important',
          height: '100% !important',
          'box-sizing': 'border-box !important'
        },
        body: {
          color: '#3B2F22 !important',
          'font-family': 'Georgia, "Times New Roman", serif !important',
          'line-height': '1.65 !important',
          margin: '0 !important',
          padding: '32px 18px 32px 18px !important',
          'box-sizing': 'border-box !important',
          'overflow-wrap': 'break-word !important'
        },
        p: {
          margin: '0 0 0.75em 0 !important'
        },
        img: {
          'max-width': '100% !important',
          'max-height': 'calc(100vh - 220px) !important',
          width: 'auto !important',
          height: 'auto !important',
          display: 'block !important',
          margin: '0 auto !important',
          'object-fit': 'contain !important'
        },
        svg: { 'max-width': '100% !important', height: 'auto !important' },
        '::selection': { background: '#E3D0AE' }
      });
      rendition.themes.override('font-size', fontSize + 'px', true);

      // Клавиши и клики внутри страницы книги (это отдельный iframe).
      // Колесо мыши не листает книгу и не прокручивает страницы EPUB.
      rendition.hooks.content.register((contents) => {
        const doc = contents.document;
        doc.addEventListener('keydown', onKey);
        doc.addEventListener('wheel', blockBookWheel, { capture: true, passive: false });
        doc.addEventListener('mousedown', () => closeMenu(false));
      });

      rendition.on('relocated', onRelocated);
      rendition.on('selected', onSelected);
      // После подгрузки главы/восстановления разворота подсветка должна
      // рассчитываться по тексту новой верстки, а не старым пикселям.
      rendition.on('rendered', scheduleMarks);

      // Сохранённые выделения подсвечиваются при каждом показе главы
      (m.highlights || []).forEach((h) => addMark(h.cfi, h.color));

      sendToc();

      try {
        await showAtCfi(m.cfi);
      } catch (err) {
        await rendition.display(); // позиция устарела или повреждена: открываем с начала
      }

      $('loading').hidden = true;
      post({ type: 'opened' });
      post({ type: 'prefs', spread: spread, fontSize: fontSize });

      // Для этой книги повторно используем ранее рассчитанную нумерацию.
      // epub.js по умолчанию искусственно ждёт 100 мс после КАЖДОЙ главы,
      // что для длинных книг превращалось в десятки секунд ожидания.
      if (!locationsReady) {
        openedBook.locations.pause = 0;
        openedBook.locations.generate(LOCATIONS_CHARACTERS).then(() => {
          if (book !== openedBook) return;
          locationsReady = true;
          cacheLocations(locationCacheKey, openedBook);
          const queued = pendingSeekPercent;
          pendingSeekPercent = null;
          if (queued !== null) seekToPercent(queued);
          else {
            const loc = rendition && rendition.currentLocation();
            if (loc && loc.start) onRelocated(loc);
          }
        }).catch(() => { /* номер главы остаётся доступен */ });
      }

    } catch (err) {
      post({ type: 'error', message: String((err && err.message) || err) });
    }
  }

  async function sendToc() {
    try {
      const nav = await book.loaded.navigation;
      flatToc = [];
      requestedTocIndex = -1;
      requestedTocBase = '';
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

  // ===================== АКТИВНЫЙ ПУНКТ ОГЛАВЛЕНИЯ =====================
  // В EPUB несколько пунктов TOC могут вести в один XHTML (href отличается только #id).
  // По одному имени файла определить выбранную главу невозможно: берём CFI якорей
  // из уже показанного документа epub.js. Никаких дополнительных загрузок глав.
  function decodeHref(value) {
    try { return decodeURIComponent(value || ''); }
    catch (e) { return value || ''; }
  }

  function normalizedBase(value) {
    return decodeHref(String(value || '').split('#')[0]).replace(/\\/g, '/').replace(/^\.\//, '');
  }

  function sameSection(a, b) {
    a = normalizedBase(a); b = normalizedBase(b);
    return !!a && !!b && (a === b || a.endsWith('/' + b) || b.endsWith('/' + a));
  }

  function tocAnchorId(href) {
    const n = String(href || '').indexOf('#');
    return n >= 0 ? decodeHref(String(href).slice(n + 1)) : '';
  }

  function tocIndexForLocation(loc) {
    const start = loc.start.cfi;
    const end = loc.end && loc.end.cfi;
    const base = loc.start.href || '';
    const candidates = [];
    for (let i = 0; i < flatToc.length; i++) {
      if (sameSection(flatToc[i].base, base)) candidates.push(i);
    }
    if (!candidates.length) return -1;
    // Во время перехода по клику сохраняем точно выбранный пункт. Позже,
    // при листании стрелками, этот приоритет сбрасывается.
    if (requestedTocIndex >= 0 && candidates.includes(requestedTocIndex) &&
        sameSection(requestedTocBase, base)) return requestedTocIndex;

    // Объект Contents содержит актуальные элементы главы и умеет конвертировать
    // DOM-узел в EPUB CFI. Его epubcfi.compare учитывает положение в тексте.
    const contents = rendition && rendition.getContents
      ? rendition.getContents().find(c => c && c.sectionIndex === loc.start.index)
      : null;
    const comparer = contents && contents.epubcfi;
    if (contents && comparer && start && typeof comparer.compare === 'function') {
      const doc = contents.document;
      let best = -1, bestCfi = null;
      let requestedWithinPage = false;
      for (const i of candidates) {
        const id = tocAnchorId(flatToc[i].href);
        let element = id ? doc.getElementById(id) : doc.body;
        if (!element && id) element = doc.getElementsByName(id)[0] || null;
        if (!element) continue;
        try {
          const anchorCfi = contents.cfiFromNode(element);
          // При переходе по TOC заголовок может быть ПОСЕРЕДИНЕ видимой
          // страницы, тогда start.cfi стоит перед ним. Не сбрасываем выделение.
          if (i === requestedTocIndex && end &&
              comparer.compare(anchorCfi, start) >= 0 &&
              comparer.compare(anchorCfi, end) <= 0) requestedWithinPage = true;
          if (comparer.compare(anchorCfi, start) <= 0 &&
              (bestCfi === null || comparer.compare(anchorCfi, bestCfi) >= 0)) {
            bestCfi = anchorCfi;
            best = i;
          }
        } catch (e) { /* отдельный нестандартный якорь не ломает TOC */ }
      }
      if (requestedWithinPage) return requestedTocIndex;
      if (best >= 0) return best;
    }

    // Для EPUB с нестандартными/отсутствующими якорями хотя бы сохраняем
    // выбор пользователя, пока он читает соответствующий файл главы.
    if (requestedTocIndex >= 0 && candidates.includes(requestedTocIndex) &&
        sameSection(requestedTocBase, base)) return requestedTocIndex;
    return candidates[0];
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

    // Учитываем заголовки внутри одного XHTML, а не только имя файла.
    const base = normalizedBase(loc.start.href || '');
    const tocIndex = tocIndexForLocation(loc);
    if (requestedTocIndex >= 0 && !sameSection(requestedTocBase, base)) {
      requestedTocIndex = -1;
      requestedTocBase = '';
    }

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
      chapterPage: loc.start.displayed ? loc.start.displayed.page : null,
      exact: locationsReady || !!loc.atEnd
    });
  }

  // По шкале: преобразуем процент в CFI, а не в номер видимого разворота.
  async function seekToPercent(value) {
    if (!book || !rendition) return;
    const percent = Math.max(0, Math.min(100, Number(value)));
    if (!Number.isFinite(percent)) return;
    if (!locationsReady) {
      pendingSeekPercent = percent;
      toast('Подготавливаем переход по книге…');
      return;
    }
    try {
      const cfi = book.locations.cfiFromPercentage(Math.min(percent, 99.999) / 100);
      if (!cfi) throw new Error('Адрес страницы не определён');
      explicitAnchor = null;
      requestedTocIndex = -1;
      requestedTocBase = '';
      clearTimeout(anchorRestoreTimer);
      await rendition.display(cfi);
    } catch (e) { toast('Не удалось перейти к выбранному месту'); }
  }

  // ===================== РАЗМЕР ШРИФТА И РЕЖИМ СТРАНИЦЫ =====================
  function currentCfi() {
    try {
      const loc = rendition && rendition.currentLocation();
      return loc && loc.start ? loc.start.cfi : null;
    } catch (e) { return null; }
  }

  // При изменении размеров WebView2 epub.js должен только перепагинировать текст.
  // Раньше здесь после resize запускался display(currentCfi()) — асинхронное
  // повторное открытие старой позиции. При максимизации оно могло "перепрыгнуть"
  // на другой разворот и сбить отображение сохранённого фрагмента.
  let resizeTimer = 0;
  let highlightTimer = 0;
  const storedMarks = new Map();

  // Диапазоны CFI хранятся неизменными; при перепагинации пересоздаём ТОЛЬКО
  // геометрию подсветки. Иначе SVG-маска остаётся в координатах старой страницы.
  function repaintMarks() {
    if (!rendition) return;
    for (const [cfi, shade] of storedMarks) {
      try { rendition.annotations.remove(cfi, 'highlight'); } catch (e) { /* ignore */ }
      createMark(cfi, shade);
    }
  }
  function scheduleMarks() {
    clearTimeout(highlightTimer);
    highlightTimer = setTimeout(repaintMarks, 180);
  }
  let anchorRestoreTimer = 0;
  function reflow() {
    if (!rendition || spreadTransition) return;
    const v = $('viewer');
    if (!v || v.clientWidth < 80 || v.clientHeight < 80) return;
    // При смене размеров не берём rendition.currentLocation().start.cfi:
    // это НАЧАЛО СТРАНИЦЫ, а не цитаты. После перепагинации оно меняется.
    const target = explicitAnchor;
    try { rendition.resize(v.clientWidth, v.clientHeight); }
    catch (e) { /* rendition ещё загружается */ }
    if (target) {
      clearTimeout(anchorRestoreTimer);
      anchorRestoreTimer = setTimeout(() => {
        if (rendition && explicitAnchor === target)
          rendition.display(target).catch(() => { /* останемся на показанной странице */ });
      }, 100);
    }
    scheduleMarks();
  }
  function scheduleReflow() {
    clearTimeout(resizeTimer);
    resizeTimer = setTimeout(reflow, 160);
  }
  window.addEventListener('resize', scheduleReflow);
  // Changing mode alters #viewer width without changing the window itself.
  // A ResizeObserver is necessary so epub.js never keeps stale column widths.
  const viewerElement = $('viewer');
  if (typeof ResizeObserver !== 'undefined') {
    let lastViewerSize = '';
    new ResizeObserver((entries) => {
      const box = entries[0] && entries[0].contentRect;
      if (!box) return;
      const size = Math.round(box.width) + 'x' + Math.round(box.height);
      if (size !== lastViewerSize) { lastViewerSize = size; scheduleReflow(); }
    }).observe(viewerElement);
  }

  function changeFont(delta) {
    const next = Math.min(FONT_MAX, Math.max(FONT_MIN, fontSize + (Number(delta) || 0)));
    if (next === fontSize) { toast('Размер шрифта: ' + fontSize); return; }
    fontSize = next;
    savePref('weave.fontSize', fontSize);
    if (!rendition) return;
    rendition.themes.override('font-size', fontSize + 'px', true);
    scheduleReflow();
    toast('Размер шрифта: ' + fontSize);
  }

  // При смене режима epub.js меняет layout, но оставляет iframe-страницы
  // старого режима. Из-за этого сбоку иногда видна половина третьего листа.
  // Полностью пересоздаём текущий разворот (НЕ всю книгу) по сохранённому CFI.
  async function setSpread(mode) {
    const wanted = mode === 'always' ? 'always' : 'none';
    spread = wanted;
    savePref('weave.spread', spread);
    post({ type: 'prefs', spread, fontSize });
    if (!rendition) {
      document.body.classList.toggle('two', wanted === 'always');
      return;
    }
    const id = ++spreadSwitchId;
    const anchor = explicitAnchor || currentCfi();
    spreadTransition = true;
    clearTimeout(resizeTimer);
    document.body.classList.toggle('two', wanted === 'always');
    try {
      // Ждём расчёта новой фактической ширины viewer после переключения CSS.
      await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
      if (id !== spreadSwitchId || !rendition) return;
      const v = $('viewer');
      rendition.spread(wanted, MIN_SPREAD_WIDTH);
      rendition.resize(v.clientWidth, v.clientHeight);
      // В отличие от одиночного resize, переключение режима требует clear.
      // epub.js сама делает такой clear при смене направления чтения.
      if (rendition.manager && typeof rendition.manager.clear === 'function')
        rendition.manager.clear();
      if (anchor) await rendition.display(anchor);
      else await rendition.display();
      if (id === spreadSwitchId) scheduleMarks();
    } catch (e) {
      if (id === spreadSwitchId) toast('Не удалось перестроить разворот');
    } finally {
      if (id === spreadSwitchId) {
        spreadTransition = false;
        scheduleReflow();
      }
    }
  }

  // ===================== ЛИСТАНИЕ =====================
  function next() { explicitAnchor = null; requestedTocIndex = -1; requestedTocBase = ''; clearTimeout(anchorRestoreTimer); if (rendition) rendition.next(); }
  function prev() { explicitAnchor = null; requestedTocIndex = -1; requestedTocBase = ''; clearTimeout(anchorRestoreTimer); if (rendition) rendition.prev(); }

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

  // Прокрутка колёсиком не управляет страницами книги.
  // Исключение — поле ввода заметки: в нём можно прокручивать длинный текст.
  function blockBookWheel(e) {
    const element = e.target;
    if (element && typeof element.closest === 'function' && element.closest('#noteform')) return;
    if (e.cancelable) e.preventDefault();
    e.stopPropagation();
  }
  window.addEventListener('wheel', blockBookWheel, { capture: true, passive: false });

  // ===================== ВЫДЕЛЕНИЯ =====================
  function createMark(cfi, colorName) {
    if (!rendition || !cfi) return;
    try {
      rendition.annotations.highlight(cfi, {}, null, 'hl-' + colorName, {
        fill: COLORS[colorName] || COLORS.yellow,
        'fill-opacity': '0.45',
        'mix-blend-mode': 'multiply'
      });
    } catch (err) { /* битый CFI: остальные подсветки остаются */ }
  }
  function addMark(cfi, colorName) {
    if (!cfi) return;
    if (storedMarks.has(cfi)) {
      try { rendition.annotations.remove(cfi, 'highlight'); } catch (e) { /* ignore */ }
    }
    storedMarks.set(cfi, colorName);
    createMark(cfi, colorName);
  }

  function removeMark(cfi) {
    storedMarks.delete(cfi);
    try { if (rendition) rendition.annotations.remove(cfi, 'highlight'); } catch (e) { /* ignore */ }
  }

  function onSelected(cfiRange, contents) {
    let range = null;
    try { range = rendition.getRange(cfiRange); } catch (e) { /* ignore */ }
    const text = ((range ? range.toString() : contents.window.getSelection().toString()) || '').trim();
    if (!text || !range) return;

    const r = range.getBoundingClientRect();
    const f = contents.document.defaultView.frameElement.getBoundingClientRect();
    pending = { cfi: cfiRange, text: text, contents: contents };
    openMenu(f.left + r.left + r.width / 2, f.top + r.top, f.top + r.bottom);
  }

  // Запоминаем обе границы выделения, чтобы форма всегда целиком помещалась на экране.
  let menuAnchor = null;

  function placeMenu() {
    const menu = $('selmenu');
    if (menu.hidden || !menuAnchor) return;
    const w = menu.offsetWidth, h = menu.offsetHeight;
    const viewportHeight = window.visualViewport ? window.visualViewport.height : window.innerHeight;
    const usableHeight = Math.max(0, viewportHeight - 16);
    const left = Math.max(8, Math.min(window.innerWidth - w - 8, menuAnchor.x - w / 2));
    const below = menuAnchor.bottom + 10;
    const above = menuAnchor.top - h - 10;
    let top;
    if (below + h <= viewportHeight - 8) top = below;
    else if (above >= 8) top = above;
    else top = Math.max(8, Math.min(viewportHeight - h - 8, below));
    menu.style.left = left + 'px';
    menu.style.top = Math.min(top, Math.max(8, usableHeight - h + 8)) + 'px';
  }

  function openMenu(x, top, bottom) {
    menuAnchor = { x, top, bottom };
    const menu = $('selmenu');
    menu.classList.remove('form');
    $('noteform').hidden = true;
    $('selmain').hidden = false;
    menu.hidden = false;
    placeMenu();
  }

  window.addEventListener('resize', placeMenu);
  if (window.visualViewport) window.visualViewport.addEventListener('resize', placeMenu);

  function closeMenu(clearSelection) {
    $('selmenu').hidden = true;
    $('selmenu').classList.remove('form');
    $('noteform').hidden = true;
    $('noteText').value = '';
    $('noteQuote').checked = false;
    if (clearSelection && pending && pending.contents) {
      try { pending.contents.window.getSelection().removeAllRanges(); } catch (e) { /* ignore */ }
    }
    if (clearSelection) pending = null;
    menuAnchor = null;
  }

  // Клики в меню не должны снимать выделение в тексте
  $('selmenu').addEventListener('mousedown', (e) => {
    if (e.target.tagName !== 'TEXTAREA' && e.target.tagName !== 'INPUT') e.preventDefault();
  });

  document.querySelectorAll('.dot').forEach((d) => d.addEventListener('click', () => {
    color = d.dataset.color;
    document.querySelectorAll('.dot').forEach((x) => x.classList.toggle('on', x === d));
    if (!pending || !pending.cfi || !pending.text) return;
    const oldColor = storedMarks.get(pending.cfi) || null;
    // Изменяем цвет немедленно в тексте; сохранение выполняется в SQLite без дубликата.
    addMark(pending.cfi, color);
    const requestId = ++colorRequestId;
    colorRequests.set(requestId, { oldColor });
    post({ type: 'apply-highlight-color', requestId,
      cfi: pending.cfi, text: pending.text, color });
  }));

  $('btnNote').addEventListener('click', () => {
    $('selmain').hidden = true;
    $('selmenu').classList.add('form');
    $('noteform').hidden = false;
    placeMenu(); // меню выросло: пересчитываем позицию до показа клавиатуры/курсора
    $('noteText').focus();
  });
  $('noteCancel').addEventListener('click', () => closeMenu(true));
  $('noteSave').addEventListener('click', () => save($('noteText').value.trim(), $('noteQuote').checked));
  $('btnQuote').addEventListener('click', () => save('', true));

  // ===================== СМАЙЛИКИ В ЗАМЕТКЕ =====================
  // Набрали «<3» или «:)» — текст сам превращается в сердечко или смайлик.
  // Эмодзи записаны кодами, чтобы файл не зависел от кодировки.
  const HEART = [
    ['</3', '\u{1F494}'],        // разбитое сердце
    ['<3',  '\u2764\uFE0F']     // сердце
  ];
  const FACES = [
    [':-)', '\u{1F642}'], [':)', '\u{1F642}'], ['(:', '\u{1F642}'],
    [':-(', '\u{1F641}'], [':(', '\u{1F641}'],
    [';-)', '\u{1F609}'], [';)', '\u{1F609}'],
    [':-D', '\u{1F603}'], [':D', '\u{1F603}'],
    ['xD', '\u{1F606}'], ['XD', '\u{1F606}'],
    [':-P', '\u{1F61B}'], [':P', '\u{1F61B}'], [':p', '\u{1F61B}'],
    [':-O', '\u{1F62E}'], [':O', '\u{1F62E}'], [':o', '\u{1F62E}'],
    [":'(", '\u{1F622}'],
    [':*', '\u{1F618}'],
    ['B)', '\u{1F60E}'], ['8)', '\u{1F60E}'],
    [':|', '\u{1F610}']
  ];
  const escapeRe = (s) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  const byLength = (a, b) => b[0].length - a[0].length;
  const HEART_MAP = new Map(HEART);
  const FACE_MAP = new Map(FACES);
  // Сердечко заменяем где угодно, смайлики только после пробела или в начале строки (чтобы «Note:Detail» не менялось)
  const HEART_RE = new RegExp('(' + HEART.slice().sort(byLength).map((p) => escapeRe(p[0])).join('|') + ')$');
  const FACE_RE = new RegExp('(^|\\s)(' + FACES.slice().sort(byLength).map((p) => escapeRe(p[0])).join('|') + ')$');

  $('noteText').addEventListener('input', (e) => {
    const ta = e.target;
    if (e.isComposing || ta.selectionStart !== ta.selectionEnd) return;
    const pos = ta.selectionStart;
    const before = ta.value.slice(0, pos);

    let token = null, emoji = null, start = 0;
    let m = HEART_RE.exec(before);
    if (m) {
      token = m[1]; emoji = HEART_MAP.get(token); start = pos - token.length;
    } else if ((m = FACE_RE.exec(before))) {
      token = m[2]; emoji = FACE_MAP.get(token); start = pos - token.length;
    }
    if (emoji) ta.setRangeText(emoji, start, pos, 'end');
  });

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
    requestedTocIndex = -1;
    requestedTocBase = '';
    explicitAnchor = startOfCfi(cfi);
    await showAtCfi(cfi).catch(() => toast('Не удалось перейти к этому месту'));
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

  async function safeDisplay(target, tocIndex) {
    if (!rendition) return;
    explicitAnchor = null;
    clearTimeout(anchorRestoreTimer);
    if (Number.isInteger(tocIndex) && tocIndex >= 0 && tocIndex < flatToc.length) {
      requestedTocIndex = tocIndex;
      requestedTocBase = flatToc[tocIndex].base;
    } else {
      requestedTocIndex = -1;
      requestedTocBase = '';
    }
    try { await rendition.display(target); }
    catch (e) { toast('Не удалось перейти к этому месту'); }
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
