const $ = s => document.querySelector(s);
const el = (tag, props = {}, ...kids) => { const e = Object.assign(document.createElement(tag), props); e.append(...kids); return e; };
const icon = name => {
  const s = document.createElementNS('http://www.w3.org/2000/svg', 'svg'), u = document.createElementNS(s.namespaceURI, 'use');
  u.setAttribute('href', '#i-' + name); s.append(u); return s;
};

let S = null;          // サーバーの状態。どの端末でも同じ
let O = null;          // 選択肢
let current = null;    // この端末で見ているページ
let onlyThis = false;  // 補正をこのページだけにかける
let opened = null;     // 手で開いた段。次の段に進んだら忘れる
let lastStep = 0;

// ---- 通信 ----

async function call(method, path, body) {
  try {
    const r = await fetch('api/' + path, { method, headers: { 'X-Webscan': '1', ...(body === undefined ? {} : { 'Content-Type': 'application/json' }) }, body: body === undefined ? undefined : JSON.stringify(body) });
    if (r.ok) return r.headers.get('content-type')?.includes('json') ? await r.json() : true;
    say((await r.json().catch(() => null))?.error ?? `うまくいきませんでした（${r.status}）`);
  } catch { say('サーバーとつながりません。'); }
  return null;
}

let note = null;
function say(text) { note = { text, of: S?.message }; showMessage(); }
function showMessage() {
  if (note && note.of !== S?.message) note = null;
  $('#message').textContent = note?.text ?? S?.message ?? '';
}

function listen() {
  const es = new EventSource('api/events');
  es.onmessage = e => { $('#lost').hidden = true; S = JSON.parse(e.data); draw(); };
  es.onerror = () => {
    $('#lost').hidden = false;
    // 自分でつなぎ直さない閉じ方をされたときだけ、こちらから開き直す
    if (es.readyState === EventSource.CLOSED) setTimeout(listen, 3000);
  };
}

// ---- 描く ----

/** 中身が変わったときだけ作り直す（押している途中のボタンを消さない） */
const drawn = {};
function once(key, value, make) {
  const v = JSON.stringify(value);
  if (drawn[key] === v) return;
  drawn[key] = v; make();
}

const page = () => S.pages.find(p => p.id === current);
const corrections = () => page()?.corrections ?? S.corrections;

function draw() {
  if (!S || !O) return;
  if (!page()) current = S.pages[0]?.id ?? null;
  drawPresets(); drawPages(); drawSettings(); drawCorrections(); drawSteps(); drawView(); drawSaved(); showMessage();
}

function drawPresets() {
  once('presets', S.presets, () => $('#presets').replaceChildren(...S.presets.map((p, i) => {
    const use = el('button', { className: 'use', onclick: () => call('POST', `presets/${i}/use`) }, el('strong', { textContent: p.name }), el('small', { textContent: p.detail }));
    use.setAttribute('aria-pressed', p.active);
    const more = el('button', { className: 'more', textContent: '⋮', title: '上書き・消す', onclick: () => editPreset(i, p) });
    more.setAttribute('aria-label', `${p.name}を変える`);
    return el('div', { className: 'preset' + (p.active ? ' active' : '') }, use, more);
  })));
}

async function editPreset(i, p) {
  const a = await ask(`設定ボタン「${p.name}」`, `上書きすると、今の設定（${S.summary}）になります。`, [['消す', 'remove', 'danger'], ['今の設定で上書き', 'over', 'main'], ['やめる', null, 'plain']]);
  if (a === 'over') call('PUT', `presets/${i}`);
  if (a === 'remove') call('DELETE', `presets/${i}`);
}

let dragging = null;
function drawPages() {
  $('#left').classList.toggle('none', !S.pages.length);
  $('#tools').classList.toggle('none', !S.pages.length);
  $('#clear').disabled = !S.pages.length || S.scanning || !!S.saving;
  $('#count').textContent = S.pages.length ? `${S.pages.filter(p => p.included).length} / ${S.pages.length}ページを保存` : '';
  once('pages', [S.pages.map(p => [p.id, p.v, p.included, p.label]), current], () => {
    const list = $('#pages'), old = new Map([...list.children].map(li => [li.dataset.id, li]));
    const items = S.pages.map((p, i) => {
      let li = old.get(p.id);
      if (!li) {
        const box = el('input', { type: 'checkbox', onchange: e => call('PATCH', `pages/${p.id}`, { turnBy: 0, included: e.target.checked }) });
        const pick = el('button', { className: 'thumb', onclick: () => { current = p.id; draw(); } }, el('img', { alt: '', draggable: false }));
        li = el('li', { draggable: true, onclick: e => { if (!e.target.closest('label,button')) { current = p.id; draw(); } } }, pick, el('label', {}, box, el('b'), el('span')));
        li.dataset.id = p.id;
        li.ondragstart = e => { dragging = p.id; li.classList.add('drag'); e.dataTransfer.effectAllowed = 'move'; e.dataTransfer.setData('text/plain', ''); };
        li.ondragend = () => { dragging = null; li.classList.remove('drag'); clearMarks(); };
        li.ondragover = e => {
          if (!dragging) return;
          e.preventDefault(); clearMarks();
          li.classList.add(after(e, li) ? 'toEnd' : 'to');
        };
        li.ondrop = e => {
          if (!dragging) return;
          e.preventDefault();
          const ids = S.pages.map(x => x.id), from = ids.indexOf(dragging);
          let to = ids.indexOf(p.id) + (after(e, li) ? 1 : 0);
          if (to > from) to--;
          if (from >= 0 && to !== from) call('POST', `pages/${dragging}/move`, { to });
          clearMarks();
        };
      }
      const src = `api/pages/${p.id}/thumb?v=${p.v}`, img = li.querySelector('img');
      if (img.getAttribute('src') !== src) img.src = src;
      li.className = (p.id === current ? 'now ' : '') + (p.included ? '' : 'out');
      li.querySelector('.thumb').setAttribute('aria-label', `${i + 1}ページ目を見る`);
      li.querySelector('input').checked = p.included;
      li.querySelector('b').textContent = i + 1;
      li.querySelector('label span').textContent = p.label;
      return li;
    });
    list.replaceChildren(...items);
    list.querySelector('.now')?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
  });
}
const after = (e, li) => { const r = li.getBoundingClientRect(); return e.clientY > r.top + r.height / 2; };
const clearMarks = () => document.querySelectorAll('#pages li').forEach(l => l.classList.remove('to', 'toEnd'));

/** 選択ボタンの並び。[値, 名前, 絵, 説明, 大きさ] */
function options(id, value, list, pick) {
  once(id, [value, list], () => $('#' + id).replaceChildren(...list.map(([v, label, ic, tip, size]) => {
    const b = el('button', { className: size ?? '', title: tip ?? '', onclick: () => pick(v) }, ...(ic ? [icon(ic)] : []), label);
    b.setAttribute('aria-pressed', v === value);
    return b;
  })));
}
const setScan = part => { S.scan = { ...S.scan, ...part }; draw(); call('PUT', 'scan-settings', S.scan); };

const Formats = [['Pdf', 'PDF', 'pdf', '全ページを1つのファイルに'], ['Jpeg', 'JPEG', 'jpeg', '1ページずつ画像に。写真向き'], ['Png', 'PNG', 'png', '1ページずつ画像に。劣化なしで、ファイルは大きめ']];

function drawSettings() {
  const s = S.scan;
  options('paper', s.paperId, O.papers.map(p => [p.id, p.name, null, p.tip, p.id === 'auto' ? 'big' : 'small']), v => setScan({ paperId: v }));
  $('#standardRow').hidden = s.paperId !== 'auto'; $('#standard').checked = s.standardSizes;
  options('source', s.source, [['Auto', '自動', null, 'ADFに原稿があればADF、なければ原稿台で読みます', 'big'], ['Feeder', 'ADF', null, '', 'small'], ['Platen', '原稿台', null, '', 'small']], v => setScan({ source: v }));
  options('side', s.duplex, [[true, '両面', 'duplex'], [false, '片面', 'simplex']], v => setScan({ duplex: v }));
  $('#side').hidden = s.source === 'Platen';
  options('color', s.color, [['Auto', '自動', null, '色が使われているページだけカラーにします', 'big'], ['Color', 'カラー', 'color', '', 'small'], ['Gray', 'モノクロ', 'gray', '濃淡を残す。ふつうの書類や写真に', 'small'], ['BlackWhite', '白黒', 'bw', '黒と白だけにする。文字だけの書類に', 'small']], v => setScan({ color: v }));
  options('format', s.format, Formats, v => setScan({ format: v }));
  const res = S.scanner.resolutions, list = [...new Set([...(res ? (s.source === 'Feeder' ? res.feeder : res.platen) ?? [] : [75, 100, 150, 200, 300, 600, 1200]), s.dpi])].sort((a, b) => a - b);
  once('dpi', [list, s.dpi], () => { $('#dpi').replaceChildren(...list.map(d => new Option(`${d} dpi`, d))); $('#dpi').value = s.dpi; });
  if (document.activeElement !== $('#name')) $('#name').value = S.nameTemplate;
  $('#skipBlank').checked = S.skipBlankPages; $('#download').checked = S.downloadOnSave;
  const days = [...new Set([1, 3, 7, 14, 30, 90, S.keepDays])].filter(d => d > 0).sort((a, b) => a - b);
  once('keep', S.keepDays, () => { $('#keep').replaceChildren(...days.map(d => new Option(`${d}日`, d)), new Option('自動では消さない', 0)); $('#keep').value = S.keepDays; });
  $('#keepHint').textContent = S.keepDays ? `保存から${S.keepDays}日を過ぎると、サーバーから自動で消えます。消えたファイルは戻せません。` : '';
}

const Sliders = [['whiten', '地色を白くする', 0], ['bleedThrough', '裏写りを消す', 0], ['textDarken', '文字を濃くする', 0], ['brightness', '明るさ', -100], ['contrast', 'コントラスト', -100]];
let sliding = 0;

function drawCorrections() {
  const c = corrections();
  $('#on').checked = S.correctionsOn; $('.switch span').textContent = S.correctionsOn ? 'オン' : 'オフ';
  if (!S.pages.length) onlyThis = false;
  options('scope', onlyThis, [[false, '全部のページ', 'pages', '次のスキャンにも使います'], [true, 'このページだけ', 'page']], v => { onlyThis = v; draw(); });
  $('#scope').hidden = !S.pages.length;
  const look = O.looks.find(l => Sliders.every(([k]) => l[k] === c[k]));
  once('looks', look?.name ?? '', () => {
    if (!$('#looks').children.length) $('#looks').append(...O.looks.map((l, i) => {
      const pic = el('i'); pic.style.backgroundPosition = `${i * 100 / 3}% 0`;
      return el('button', { title: l.tip, onclick: () => setCorrections(Object.fromEntries(Sliders.map(([k]) => [k, l[k]]))) }, pic, el('span', { textContent: l.name }));
    }));
    [...$('#looks').children].forEach((b, i) => b.setAttribute('aria-pressed', O.looks[i] === look));
  });
  const p = page();
  once('samples', [current, c.deskew, c.crop, c.autoTurn, p?.turns], async () => {
    const mine = drawn.samples;
    const r = await fetch('api/looks' + (current ? '?page=' + current : '')).catch(() => null);
    if (!r?.ok) { if (drawn.samples === mine) delete drawn.samples; return; }
    const reader = new FileReader();
    reader.onload = () => { if (drawn.samples === mine) $('#looks').querySelectorAll('i').forEach(i => i.style.backgroundImage = `url(${reader.result})`); };
    reader.readAsDataURL(await r.blob());
  });
  $('#lookHint').textContent = !S.correctionsOn ? '補正はオフです。このまま保存すると、色と傾きは元のままになります' : look?.tip ?? '自分で調整した仕上がり';
  document.querySelectorAll('[data-fix]').forEach(b => b.setAttribute('aria-pressed', c[b.dataset.fix]));
  if (!$('#sliders').children.length) $('#sliders').append(...Sliders.map(([k, name, min]) => {
    const out = el('output');
    const i = el('input', { type: 'range', min, max: 100, oninput: () => { out.textContent = i.value; setCorrections({ [k]: +i.value }, true); } });
    i.dataset.k = k;
    return el('label', {}, name, out, i);
  }));
  if (Date.now() > sliding) $('#sliders').querySelectorAll('input').forEach(i => { i.value = c[i.dataset.k]; i.previousElementSibling.textContent = c[i.dataset.k]; });
}

let sendTimer = 0;
function setCorrections(part, slide = false) {
  const c = { ...corrections(), ...part }, p = page();
  if (onlyThis && p) p.corrections = c;
  else { S.corrections = c; S.pages.forEach(x => x.corrections = c); }
  if (slide) sliding = Date.now() + 1000;
  const [path, method, body] = onlyThis && p ? [`pages/${p.id}`, 'PATCH', { turnBy: 0, corrections: c }] : ['corrections', 'PUT', c];
  clearTimeout(sendTimer);
  sendTimer = setTimeout(() => call(method, path, body), slide ? 150 : 0);
  drawCorrections();
}

// 設定 → スキャン → 補正 → 保存
function drawSteps() {
  const has = S.pages.length > 0, saved = has && S.saved;
  const failed = S.steps.at(-1)?.mark === '✕' && !has;
  const step = S.scanning || failed ? 2 : !has || saved ? 1 : 3;
  const isNow = i => i === step || (step === 3 && i === 4);
  if (step !== lastStep) { opened = null; lastStep = step; }
  const now = ['', saved ? '保存しました。次の原稿を置いてスキャン' : '原稿を置いて、スキャンを押す', S.scanning ? '読み取っています' : '下の知らせを確かめて、もう一度スキャン', '仕上がりを見て選ぶ', S.saving ? `保存しています… ${S.saving.done} / ${S.saving.total}` : '形式を選んで、保存を押す'];
  const c = corrections(), look = O.looks.find(l => Sliders.every(([k]) => l[k] === c[k]));
  const rest = ['', S.summary, has ? `${S.pages.length}ページ` : '', S.correctionsOn ? look?.name ?? '自分で調整' : 'オフ', saved ? '保存しました' : `${Formats.find(f => f[0] === S.scan.format)[1]}・${S.nameTemplate}`];
  const done = [0, has && step > 1, has && !S.scanning, saved, saved];
  document.querySelectorAll('.step').forEach(e => {
    const i = +e.dataset.step, n = isNow(i), d = done[i] && !n, open = opened?.[i] ?? n;
    e.classList.toggle('now', n); e.classList.toggle('done', !!d); e.classList.toggle('open', open);
    e.querySelector('.top').setAttribute('aria-expanded', open);
    e.querySelector('.no').textContent = d ? '✓' : i;
    e.querySelector('small').textContent = n ? now[i] : rest[i];
  });
  once('progress', S.steps, () => $('#progress').replaceChildren(...(S.steps.length ? S.steps : [{ mark: '', text: 'まだスキャンしていません' }]).map(x =>
    el('li', {}, el('span', { className: x.mark === '✓' ? 'ok' : x.mark === '✕' ? 'ng' : '', textContent: x.mark }), el('span', { textContent: x.text })))));

  const scan = $('#scan'), save = $('#save');
  scan.className = S.scanning ? 'stop' : !has || saved ? 'next' : '';
  scan.lastElementChild.textContent = S.scanning ? '中止' : 'スキャン';
  scan.disabled = !!S.saving;
  save.className = has && !saved && !S.scanning ? 'next' : '';
  save.disabled = S.scanning || !!S.saving || !S.pages.some(p => p.included);
  save.lastElementChild.textContent = S.saving ? `${S.saving.done} / ${S.saving.total}` : '保存';

  const sc = S.scanner;
  $('#scanner i').className = sc.error ? 'ng' : sc.connected ? 'ok' : '';
  $('#scanner span').textContent = sc.error ?? (sc.connected ? `${sc.name}${sc.busy ? '・使用中' : sc.feederLoaded ? '・ADFに原稿あり' : ''}` : 'スキャナーを確かめています…');
}

function drawSaved() {
  once('saved', [S.lastFiles, S.saved], () => {
    const files = S.saved ? S.lastFiles : [];
    $('#saved').replaceChildren(...files.slice(0, 5).map(n => el('div', {}, n, el('nav', {}, openLink(n, '開く'), getLink(n)))),
      ...(files.length > 1 ? [el('div', {}, el('a', { href: zipUrl(files), textContent: `${files.length}個をまとめてダウンロード` }))] : []));
    if (files.length) $('#steps').scrollTop = 0;
  });
}
const fileUrl = n => 'api/files/' + encodeURIComponent(n);
const zipUrl = names => 'api/zip?' + names.map(n => 'name=' + encodeURIComponent(n)).join('&');
const openLink = (n, text) => el('a', { href: fileUrl(n), target: '_blank', rel: 'noopener', textContent: text });
const getLink = n => el('a', { className: 'get', href: fileUrl(n) + '?download=true', textContent: 'ダウンロード' });

// ---- ページの表示 ----

const view = { zoom: 1, x: 0, y: 0, split: .5, compare: true, only: null, w: 0, h: 0, src: null };

async function drawView() {
  const p = page();
  $('#view').classList.toggle('empty', !p); $('#empty').hidden = !!p;
  document.querySelectorAll('#tools button').forEach(b => b.disabled = !p);
  $('#holdBefore').disabled = $('#holdAfter').disabled = $('#compare').disabled = !p || !S.correctionsOn;
  if (!p) { view.src = null; $('#sheet').hidden = true; place(); return; }
  const key = `${p.id}/${p.v}`;
  if (view.src === key) { place(); return; }
  view.src = key;
  // 前後の2枚がそろってから入れ替える。待っている間は前の表示のまま
  const [a, b] = await Promise.all(['after', 'before'].map(k => load(`api/pages/${p.id}/${k}?v=${p.v}`)));
  if (view.src !== key) return;
  if (!a || !b) { view.src = null; return; }
  if (view.page !== p.id || view.w !== a.naturalWidth || view.h !== a.naturalHeight) Object.assign(view, { zoom: 1, x: 0, y: 0 });
  Object.assign(view, { page: p.id, w: a.naturalWidth, h: a.naturalHeight });
  $('#after').src = a.src; $('#before').src = b.src;
  $('#sheet').hidden = false;
  place();
}
const load = src => new Promise(ok => { const i = new Image(); i.onload = () => ok(i); i.onerror = () => ok(null); i.src = src; });

function rect() {
  const v = $('#view').getBoundingClientRect(), pad = 20;
  const k = Math.min((v.width - pad * 2) / view.w, (v.height - pad * 2) / view.h) * view.zoom;
  const w = view.w * k, h = view.h * k;
  return { x: (v.width - w) / 2 + view.x, y: (v.height - h) / 2 + view.y, w, h, vw: v.width };
}

function place() {
  const shown = !$('#sheet').hidden && view.w > 0, comparing = shown && view.compare && S.correctionsOn && !view.only;
  $('#split').hidden = !comparing;
  $('#tagBefore').hidden = !(comparing || (shown && view.only === 'before'));
  $('#tagAfter').hidden = !(comparing || (shown && view.only === 'after'));
  if (!shown) return;
  const r = rect(), s = $('#sheet').style;
  s.width = r.w + 'px'; s.height = r.h + 'px'; s.transform = `translate(${r.x}px,${r.y}px)`;
  const at = r.x + r.w * view.split;
  const b = $('#before').style;
  b.visibility = comparing || view.only === 'before' ? 'visible' : 'hidden';
  b.clipPath = comparing ? `inset(0 ${(1 - view.split) * 100}% 0 0)` : 'none';
  $('#split').style.left = Math.min(Math.max(at, 0), r.vw) + 'px';
  $('#split').setAttribute('aria-valuenow', Math.round(view.split * 100));
}

function zoomAt(cx, cy, k) {
  const v = $('#view').getBoundingClientRect(), dx = cx - v.left - v.width / 2, dy = cy - v.top - v.height / 2;
  const next = Math.min(12, Math.max(.5, view.zoom * k)); k = next / view.zoom;
  view.x = dx - (dx - view.x) * k; view.y = dy - (dy - view.y) * k; view.zoom = next;
}

function wireView() {
  const v = $('#view'), touches = new Map();
  let splitting = false, lastTap = 0;
  v.addEventListener('pointerdown', e => {
    if (!page() || e.button) return;
    v.setPointerCapture(e.pointerId);
    touches.set(e.pointerId, [e.clientX, e.clientY]);
    splitting = touches.size === 1 && !!e.target.closest('#split');
  });
  v.addEventListener('pointermove', e => {
    const old = touches.get(e.pointerId);
    if (!old) return;
    const other = [...touches].find(([id]) => id !== e.pointerId)?.[1];
    touches.set(e.pointerId, [e.clientX, e.clientY]);
    if (splitting) { const r = rect(); view.split = Math.min(1, Math.max(0, (e.clientX - v.getBoundingClientRect().left - r.x) / r.w)); }
    else if (other) {
      const d = (a, b) => Math.hypot(a[0] - b[0], a[1] - b[1]) || 1;
      zoomAt((e.clientX + other[0]) / 2, (e.clientY + other[1]) / 2, d([e.clientX, e.clientY], other) / d(old, other));
      view.x += (e.clientX - old[0]) / 2; view.y += (e.clientY - old[1]) / 2;
    } else { view.x += e.clientX - old[0]; view.y += e.clientY - old[1]; }
    place();
  });
  const end = e => { touches.delete(e.pointerId); if (!touches.size) splitting = false; };
  v.addEventListener('pointerup', end); v.addEventListener('pointercancel', end);
  v.addEventListener('click', e => {
    // ダブルクリック（スマホはダブルタップ）で全体表示
    if (e.timeStamp - lastTap < 350 && !e.target.closest('#split')) { Object.assign(view, { zoom: 1, x: 0, y: 0 }); place(); }
    lastTap = e.timeStamp;
  });
  v.addEventListener('wheel', e => { if (!page()) return; e.preventDefault(); zoomAt(e.clientX, e.clientY, Math.exp(-e.deltaY * (e.deltaMode ? .06 : .002))); place(); }, { passive: false });
  $('#split').addEventListener('keydown', e => {
    const by = { ArrowLeft: -.02, ArrowRight: .02 }[e.key];
    if (by) { view.split = Math.min(1, Math.max(0, view.split + by)); place(); e.preventDefault(); }
  });
  new ResizeObserver(() => S && place()).observe(v);
  $('#compare').onclick = e => { view.compare = !view.compare; e.currentTarget.setAttribute('aria-pressed', view.compare); place(); };
  for (const [id, side] of [['#holdBefore', 'before'], ['#holdAfter', 'after']]) {
    const b = $(id), set = on => { view.only = on ? side : null; b.setAttribute('aria-pressed', on); place(); };
    b.addEventListener('pointerdown', e => { b.setPointerCapture(e.pointerId); set(true); });
    b.addEventListener('lostpointercapture', () => set(false));
    b.addEventListener('contextmenu', e => e.preventDefault());
    b.addEventListener('keydown', e => { if (e.key === ' ' || e.key === 'Enter') { e.preventDefault(); set(true); } });
    b.addEventListener('keyup', () => set(false)); b.addEventListener('blur', () => set(false));
  }
}

// ---- 聞く ----

function ask(title, body, buttons, input) {
  const d = $('#ask');
  d.querySelector('h2').textContent = title;
  $('#askBody').replaceChildren(body, ...(input ? [input] : []));
  return new Promise(ok => {
    d.querySelector('.buttons').replaceChildren(...buttons.map(([text, value, cls]) => el('button', { textContent: text, className: cls, onclick: () => { d.onclose = null; d.close(); ok(value); } })));
    d.onclose = () => ok(null);
    d.showModal();
    input?.focus();
  });
}

async function scan() {
  if (S.scanning) return call('POST', 'scan/stop');
  let more = S.pages.length > 0;
  // 保存し終えたページが残っているときは、続きなのか別の書類なのかを聞く
  if (more && S.saved) {
    const a = await ask('次のスキャンはどうしますか？', `保存した${S.pages.length}ページが残っています。`, [['やめる', null, 'plain'], ['今のページに足す', 'more', 'plain'], ['新しい書類にする', 'new', 'main']]);
    if (!a) return;
    more = a === 'more';
  }
  await call('POST', 'scan', { more });
}

async function clear() {
  if (!S.saved && await ask('まだ保存していません', `${S.pages.length}ページを消して、新しく始めますか？`, [['やめる', null, 'plain'], ['消す', 'yes', 'danger']]) !== 'yes') return;
  call('DELETE', 'pages');
}

// ---- 保存したスキャン ----

const size = n => n < 1e6 ? `${Math.max(1, Math.round(n / 1e3))} KB` : `${(n / 1e6).toFixed(1)} MB`;
const picked = () => [...document.querySelectorAll('#fileList input:checked')].map(i => i.value);

async function drawFiles() {
  const list = await call('GET', 'files');
  if (!list) return;
  $('#fileList').replaceChildren(...(list.length ? list.map(f => {
    const box = el('input', { type: 'checkbox', value: f.name, onchange: () => $('#zip').disabled = !picked().length });
    box.setAttribute('aria-label', `${f.name}を選ぶ`);
    const del = el('button', { title: '消す', onclick: () => {
      // ダイアログを重ねず、その行で確かめる
      const yes = el('button', { textContent: '消す', onclick: async () => { await call('DELETE', 'files/' + encodeURIComponent(f.name)); drawFiles(); } });
      del.replaceWith(yes); yes.focus(); yes.onblur = () => setTimeout(() => yes.replaceWith(del), 200);
    } }, icon('trash'));
    del.setAttribute('aria-label', `${f.name}を消す`);
    return el('div', { className: 'file' }, box, el('span', {}, openLink(f.name, f.name), el('small', { textContent: `${new Date(f.time).toLocaleString('ja-JP', { dateStyle: 'medium', timeStyle: 'short' })}・${size(f.size)}` })), getLink(f.name), del);
  }) : [el('p', { className: 'hint', textContent: 'まだありません。' })]));
  $('#zip').disabled = true;
}

// ---- 始める ----

document.querySelectorAll('.step .top').forEach(b => b.onclick = () => {
  const s = b.closest('.step');
  opened = { ...opened, [s.dataset.step]: !s.classList.contains('open') }; drawSteps();
});
document.querySelectorAll('[data-fix]').forEach(b => b.onclick = () => setCorrections({ [b.dataset.fix]: !corrections()[b.dataset.fix] }));
document.querySelectorAll('[data-do]').forEach(b => b.onclick = async () => {
  const p = page(), i = S.pages.indexOf(p);
  if (!p) return;
  switch (b.dataset.do) {
    case 'left': return call('PATCH', `pages/${p.id}`, { turnBy: -1 });
    case 'right': return call('PATCH', `pages/${p.id}`, { turnBy: 1 });
    case 'up': return i > 0 && call('POST', `pages/${p.id}/move`, { to: i - 1 });
    case 'down': return i < S.pages.length - 1 && call('POST', `pages/${p.id}/move`, { to: i + 1 });
    case 'delete':
      if (await ask(`${i + 1}ページ目を消しますか？`, '元には戻せません。保存から外すだけなら、一覧のチェックを外してください。', [['やめる', null, 'plain'], ['消す', 'yes', 'danger']]) !== 'yes') return;
      current = (S.pages[i + 1] ?? S.pages[i - 1])?.id ?? null;
      return call('DELETE', `pages/${p.id}`);
  }
});
$('#standard').onchange = e => setScan({ standardSizes: e.target.checked });
$('#dpi').onchange = e => setScan({ dpi: +e.target.value });
$('#skipBlank').onchange = e => call('PUT', 'output', { skipBlankPages: e.target.checked });
const sendName = () => $('#name').value !== S.nameTemplate ? call('PUT', 'output', { nameTemplate: $('#name').value }) : true;
$('#name').onchange = sendName;
$('#on').onchange = e => call('PUT', 'corrections/on', { on: e.target.checked });
$('#scan').onclick = scan;
$('#save').onclick = async () => {
  if (!await sendName()) return;
  const r = await call('POST', 'save');
  // 何個もあるときは zip にまとめる（続けて何度もダウンロードすると、ブラウザが止めることがある）
  if (r?.files?.length && S.downloadOnSave) download(r.files.length === 1 ? fileUrl(r.files[0]) + '?download=true' : zipUrl(r.files));
};
const download = href => { const a = el('a', { href, download: '' }); document.body.append(a); a.click(); a.remove(); };
$('#download').onchange = e => call('PUT', 'output', { downloadOnSave: e.target.checked });
$('#keep').onchange = e => call('PUT', 'output', { keepDays: +e.target.value });
$('#clear').onclick = clear;
$('#check').onclick = () => call('POST', 'scanner/check');
$('#addPreset').onclick = async () => {
  const name = el('input', { maxLength: 30, placeholder: '名前（例: ノート）' });
  if (await ask('今の設定をボタンにする', S.summary, [['やめる', null, 'plain'], ['追加', 'yes', 'main']], name) === 'yes') call('POST', 'presets', { name: name.value });
};
$('#openFiles').onclick = () => { $('#files').showModal(); drawFiles(); };
$('#closeFiles').onclick = () => $('#files').close();
$('#zip').onclick = () => { const n = picked(); if (n.length) location.href = zipUrl(n); };
wireView();

O = await fetch('api/options').then(r => r.json());
draw();
listen();
