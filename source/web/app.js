(function () {
  'use strict';

  var TOKEN = (document.querySelector('meta[name="luma-token"]') || {}).content || '';
  var $ = function (sel, root) { return (root || document).querySelector(sel); };
  var $$ = function (sel, root) { return Array.prototype.slice.call((root || document).querySelectorAll(sel)); };

  var VIEW_TITLES = { display: '显示控制', templates: '模板', settings: '设置' };

  var ui = {
    data: null,
    sig: '',
    tplSig: '',
    view: 'display',
    cards: {},          // index -> card refs
    drag: {},           // key -> true
    pending: {},        // key -> { seq, value, until }
    seq: {},            // key -> number
    sendAt: {},         // key -> ms
    sendTimer: {},      // key -> timeout id
    sendBody: {},       // key -> { path, body, value }
    pollTimer: null,
    fastUntil: 0,
    offline: false,
    toastTimer: null,
    refreshing: false,
    modal: { mode: null, id: null, busy: false },
    autoBusy: false,
    tplBusy: false,
    confirmDel: { id: null, until: 0 },
    confirmTimer: null,
    stateSeq: 0,
    lastAppliedSeq: 0
  };

  // ------------------------------------------------------------------
  // API helpers
  // ------------------------------------------------------------------
  function api(path, body) {
    var opt = { method: body === undefined ? 'GET' : 'POST', headers: { 'X-Luma-Token': TOKEN } };
    if (body !== undefined) {
      opt.headers['Content-Type'] = 'application/json';
      opt.body = JSON.stringify(body);
    }
    return fetch(path, opt).then(function (r) {
      return r.json().catch(function () { return { ok: false, error: '响应格式错误' }; })
        .then(function (j) {
          if (!r.ok) {
            var err = new Error(j && j.error ? j.error : ('请求失败（HTTP ' + r.status + '）'));
            err.payload = j;
            throw err;
          }
          return j;
        });
    });
  }

  function clampPct(v) {
    v = Math.round(Number(v));
    if (!isFinite(v)) return 0;
    return Math.max(0, Math.min(100, v));
  }

  function kelvinOf(warmth) {
    var k = 6500 - 38 * clampPct(warmth);
    return Math.round(k / 100) * 100;
  }

  function esc(s) {
    return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) {
      return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
    });
  }

  // ------------------------------------------------------------------
  // Toast
  // ------------------------------------------------------------------
  function showToast(msg, isError) {
    var el = $('#toast');
    if (!el) return;
    el.textContent = msg;
    el.className = 'toast show' + (isError ? ' error' : '');
    clearTimeout(ui.toastTimer);
    ui.toastTimer = setTimeout(function () { el.className = 'toast'; }, isError ? 3200 : 2200);
  }

  // ------------------------------------------------------------------
  // Sidebar & views
  // ------------------------------------------------------------------
  function setSidebarCollapsed(collapsed) {
    var app = $('#app');
    if (!app) return;
    app.classList.toggle('collapsed', collapsed);
    var btn = $('#sidebarToggle');
    if (btn) {
      var label = collapsed ? '展开侧栏' : '收起侧栏';
      btn.setAttribute('aria-label', label);
      btn.title = label;
    }
    try { localStorage.setItem('luma.sidebar', collapsed ? 'collapsed' : 'open'); } catch (e) { }
  }

  function switchView(name) {
    if (!VIEW_TITLES[name]) name = 'display';
    ui.view = name;
    $$('.nav-item').forEach(function (b) {
      b.classList.toggle('active', b.getAttribute('data-view') === name);
    });
    ['display', 'templates', 'settings'].forEach(function (v) {
      var el = $('#view-' + v);
      if (el) el.hidden = (v !== name);
    });
    var c = $('#crumbs');
    if (c) c.innerHTML = '本机 <span class="sep">/</span> <b>' + VIEW_TITLES[name] + '</b>';
    var main = $('.main');
    if (main) {
      main.classList.toggle('display-mode', name === 'display');
      main.scrollTop = 0;
    }
    var cardsEl = $('#cards');
    if (cardsEl && name === 'display') cardsEl.scrollTop = 0;
    try { window.scrollTo(0, 0); } catch (e) { }
    if (name === 'templates') renderTemplates();
    if (name === 'settings') syncSettings();
  }

  // ------------------------------------------------------------------
  // Card DOM
  // ------------------------------------------------------------------
  var MONITOR_SVG =
    '<svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="#141413" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round">' +
    '<rect x="3" y="4.6" width="18" height="11.4" rx="2.3"></rect>' +
    '<path d="M12 16.4v2.8M8.6 19.2h6.8"></path></svg>';
  var LAYERS_SVG =
    '<svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round">' +
    '<path d="M12 3.8 20 7.7l-8 3.9-8-3.9 8-3.9Z"></path>' +
    '<path d="M4 12l8 3.9 8-3.9"></path>' +
    '<path d="M4 16.2l8 3.9 8-3.9"></path></svg>';
  var CLOCK_SVG =
    '<svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round">' +
    '<circle cx="12" cy="12" r="8.2"></circle><path d="M12 7.4V12l3 1.9"></path></svg>';

  function pad2(n) { n = String(n); return n.length < 2 ? '0' + n : n; }

  function scheduleSummary(start, end) {
    var s = start || '09:00', e = end || '18:00';
    var overnight = s > e; // HH:mm strings compare chronologically
    if (s === e) return '时段无效';
    return '每天 ' + s + ' – ' + (overnight ? '次日 ' : '') + e;
  }

  function cardHtml() {
    return '' +
      '<div class="card-head">' +
        '<div class="id-top">' +
          '<div class="mon-chip" aria-hidden="true">' + MONITOR_SVG + '</div>' +
          '<div class="id-text">' +
            '<div class="id-micro mono" data-role="micro"></div>' +
            '<div class="mon-name" data-role="name"></div>' +
            '<div class="res mono" data-role="res"></div>' +
          '</div>' +
        '</div>' +
        '<div class="card-tools">' +
          '<span class="mode-badge" data-role="badge" data-mode="pending"><i class="dot"></i><span data-role="badgeText">检测 DDC/CI 能力…</span></span>' +
          '<button class="btn-ghost reset-btn" type="button" data-role="reset">重置</button>' +
        '</div>' +
      '</div>' +
      '<div class="card-controls">' +
        '<div class="ctrl bright-col">' +
          '<div class="col-head">' +
            '<div class="label-line"><span class="card-label">亮度</span><span class="label-micro mono">BRIGHTNESS</span></div>' +
            '<div class="big-val-line"><span class="b-val" data-role="bVal">100</span><span class="b-unit">%</span></div>' +
          '</div>' +
          '<input class="range" type="range" min="0" max="100" step="1" value="100" data-field="brightness" aria-label="亮度">' +
          '<div class="col-foot">' +
            '<div class="chips" data-role="chips">' +
              '<button class="chip mono" type="button" data-v="25">25</button>' +
              '<button class="chip mono" type="button" data-v="50">50</button>' +
              '<button class="chip mono" type="button" data-v="75">75</button>' +
              '<button class="chip mono" type="button" data-v="100">100</button>' +
            '</div>' +
          '</div>' +
        '</div>' +
        '<div class="ctrl">' +
          '<div class="head-row"><span class="row-label">对比度</span><span class="row-value" data-role="cText">检测中…</span></div>' +
          '<input class="range" type="range" min="0" max="100" step="1" value="50" data-field="contrast" aria-label="对比度">' +
        '</div>' +
        '<div class="ctrl">' +
          '<div class="head-row"><span class="row-label">色温</span><span class="row-value bold" data-role="kText">6500K</span></div>' +
          '<input class="range warm-range" type="range" min="0" max="100" step="1" value="0" data-field="warmth" aria-label="色温">' +
        '</div>' +
      '</div>' +
      '<div class="card-mode">' +
        '<div class="mode-title">' +
          '<span class="card-label">分辨率与刷新率</span>' +
          '<span class="label-micro mono">DISPLAY MODE</span>' +
        '</div>' +
        '<div class="mode-controls">' +
          '<label class="mode-field"><span class="mode-field-label">分辨率</span><select class="mode-select" data-role="resSelect" aria-label="分辨率"></select></label>' +
          '<label class="mode-field"><span class="mode-field-label">刷新率</span><select class="mode-select hz-select" data-role="hzSelect" aria-label="刷新率"></select></label>' +
          '<button class="btn-soft mode-apply" type="button" data-role="modeApply">应用</button>' +
        '</div>' +
      '</div>';
  }

  function setRangeFill(input, value) {
    var p = clampPct(value) + '%';
    input.style.setProperty('--p', p);
  }

  function buildCards() {
    var wrap = $('#cards');
    wrap.innerHTML = '';
    ui.cards = {};
    var list = ui.data && ui.data.displays ? ui.data.displays : [];
    if (!list.length) {
      var empty = document.createElement('div');
      empty.className = 'empty-panel';
      empty.innerHTML = '<h3>未检测到显示器</h3><p>请检查显示器连接后点击「重新检测」。</p>';
      wrap.appendChild(empty);
      return;
    }
    list.forEach(function (d) {
      var el = document.createElement('article');
      el.className = 'card';
      el.setAttribute('data-index', String(d.index));
      el.innerHTML = cardHtml();
      wrap.appendChild(el);

      var refs = {
        el: el,
        micro: $('[data-role="micro"]', el),
        name: $('[data-role="name"]', el),
        res: $('[data-role="res"]', el),
        badge: $('[data-role="badge"]', el),
        badgeText: $('[data-role="badgeText"]', el),
        bVal: $('[data-role="bVal"]', el),
        chips: $$('[data-role="chips"] .chip', el),
        reset: $('[data-role="reset"]', el),
        cText: $('[data-role="cText"]', el),
        kText: $('[data-role="kText"]', el),
        resSelect: $('[data-role="resSelect"]', el),
        hzSelect: $('[data-role="hzSelect"]', el),
        modeApply: $('[data-role="modeApply"]', el),
        modeSig: '',
        ranges: {}
      };
      $$('input[type="range"]', el).forEach(function (inp) {
        refs.ranges[inp.getAttribute('data-field')] = inp;
      });

      bindCard(refs, d.index);
      ui.cards[d.index] = refs;
      syncCard(d.index);
    });
  }

  function displayByIndex(index) {
    var list = (ui.data && ui.data.displays) ? ui.data.displays : [];
    for (var i = 0; i < list.length; i++) if (list[i].index === index) return list[i];
    return null;
  }

  function parseResValue(v) {
    var m = /^(\d+)x(\d+)$/.exec(String(v || ''));
    if (!m) return null;
    return { width: parseInt(m[1], 10), height: parseInt(m[2], 10) };
  }

  function findModeGroup(d, width, height) {
    var modes = (d && d.modes) ? d.modes : [];
    for (var i = 0; i < modes.length; i++) {
      if (modes[i].width === width && modes[i].height === height) return modes[i];
    }
    return null;
  }

  function fillRefreshSelect(refs, group, preferredHz) {
    var sel = refs.hzSelect;
    if (!sel) return;
    sel.innerHTML = '';
    var rates = (group && group.refreshRates) ? group.refreshRates.slice() : [];
    rates.sort(function (a, b) { return b - a; });
    var chosen = null;
    if (preferredHz && rates.indexOf(preferredHz) >= 0) chosen = preferredHz;
    else if (rates.length) chosen = rates[0];
    rates.forEach(function (r) {
      var opt = document.createElement('option');
      opt.value = String(r);
      opt.textContent = r + ' Hz';
      sel.appendChild(opt);
    });
    if (chosen != null) sel.value = String(chosen);
    sel.disabled = !rates.length;
    if (refs.modeApply) refs.modeApply.disabled = !rates.length;
  }

  function fillModeSelects(refs, d, preferredW, preferredH, preferredHz) {
    var sel = refs.resSelect;
    if (!sel || !refs.hzSelect) return;
    sel.innerHTML = '';
    var modes = (d && d.modes && d.modes.length) ? d.modes : [];
    if (!modes.length && d && d.width && d.height) {
      modes = [{ width: d.width, height: d.height, refreshRates: [d.refreshRate || 60] }];
    }
    var match = null;
    modes.forEach(function (m) {
      var opt = document.createElement('option');
      opt.value = m.width + 'x' + m.height;
      opt.textContent = m.width + ' × ' + m.height;
      sel.appendChild(opt);
      if (m.width === preferredW && m.height === preferredH) match = m;
    });
    if (!match && modes.length) match = modes[0];
    if (match) {
      sel.value = match.width + 'x' + match.height;
      sel.disabled = modes.length <= 0;
      fillRefreshSelect(refs, match, preferredHz);
    } else {
      sel.disabled = true;
      refs.hzSelect.disabled = true;
      if (refs.modeApply) refs.modeApply.disabled = true;
    }
  }

  function bindCard(refs, index) {
    ['brightness', 'contrast', 'warmth'].forEach(function (field) {
      var inp = refs.ranges[field];
      if (!inp) return;
      var key = index + ':' + field;
      inp.addEventListener('input', function () {
        ui.drag[key] = true;
        var v = clampPct(inp.value);
        setLocalField(index, field, v);
        syncCard(index, field);
        syncMaster();
        var path = field === 'brightness' ? '/api/preset' : '/api/set';
        var body = field === 'brightness' ? { index: index, value: v } : { index: index, field: field, value: v };
        queueSend(key, path, body, v);
      });
      var end = function () {
        delete ui.drag[key];
        flushSend(key);
      };
      inp.addEventListener('change', end);
      inp.addEventListener('pointercancel', end);
      inp.addEventListener('blur', end);
    });

    refs.chips.forEach(function (btn) {
      btn.addEventListener('click', function () {
        var v = parseInt(btn.getAttribute('data-v'), 10);
        if (!isFinite(v)) return;
        var key = index + ':brightness';
        setLocalField(index, 'brightness', v);
        syncCard(index, 'brightness');
        syncMaster();
        queueSend(key, '/api/preset', { index: index, value: v }, v, true);
      });
    });

    if (refs.resSelect) {
      refs.resSelect.addEventListener('change', function () {
        var d = displayByIndex(index);
        var p = parseResValue(refs.resSelect.value);
        if (!d || !p) return;
        var group = findModeGroup(d, p.width, p.height);
        if (!group && d.modes && d.modes.length === 1) group = d.modes[0];
        fillRefreshSelect(refs, group, d.refreshRate);
      });
    }
    if (refs.modeApply) {
      refs.modeApply.addEventListener('click', function () {
        var p = parseResValue(refs.resSelect ? refs.resSelect.value : '');
        var hz = parseInt(refs.hzSelect ? refs.hzSelect.value : '0', 10);
        if (!p || !isFinite(hz) || hz <= 0) return;
        if (refs.modeApply.disabled) return;
        refs.modeApply.disabled = true;
        if (refs.resSelect) refs.resSelect.disabled = true;
        if (refs.hzSelect) refs.hzSelect.disabled = true;
        refs.modeApply.textContent = '切换中…';
        api('/api/mode', { index: index, width: p.width, height: p.height, refreshRate: hz }).then(function (res) {
          if (res && res.state) applyFreshState(res.state);
          showToast('已切换为 ' + p.width + ' × ' + p.height + ' @ ' + hz + ' Hz');
        }).catch(function (err) {
          showToast(err.message || '切换显示模式失败', true);
          refreshState(true);
        }).then(function () {
          if (ui.cards[index] !== refs) return;
          refs.modeApply.textContent = '应用';
          refs.modeApply.disabled = false;
          if (refs.resSelect) refs.resSelect.disabled = false;
          if (refs.hzSelect) refs.hzSelect.disabled = false;
        });
      });
    }

    refs.reset.addEventListener('click', function () {
      refs.reset.disabled = true;
      api('/api/reset', { index: index }).then(function (res) {
        if (res && res.state) applyFreshState(res.state);
      }).catch(function (err) {
        showToast(err.message || '重置失败', true);
      }).then(function () { refs.reset.disabled = false; });
    });
  }

  function setLocalField(index, field, value) {
    if (!ui.data || !ui.data.displays) return;
    ui.data.displays.forEach(function (d) {
      if (d.index !== index) return;
      d[field] = value;
      if (field === 'warmth') d.kelvin = kelvinOf(value);
    });
  }

  function syncCard(index, onlyField) {
    var d = null;
    var list = ui.data && ui.data.displays ? ui.data.displays : [];
    for (var i = 0; i < list.length; i++) if (list[i].index === index) { d = list[i]; break; }
    var refs = ui.cards[index];
    if (!d || !refs) return;

    refs.micro.textContent = 'DISPLAY ' + String(d.index).padStart(2, '0') + (d.primary ? ' · 主屏' : '');
    refs.name.textContent = d.name || ('显示器 ' + String(d.index).padStart(2, '0'));
    refs.name.title = d.name || '';
    refs.res.textContent = d.width + ' × ' + d.height + (d.refreshRate ? ' · ' + d.refreshRate + ' Hz' : '');
    var modeSig = JSON.stringify(d.modes || []) + '|' + (d.refreshRate || '');
    if (refs.modeSig !== modeSig) {
      refs.modeSig = modeSig;
      fillModeSelects(refs, d, d.width, d.height, d.refreshRate);
    }

    // backend badge
    var mode = d.backend || (d.ready ? (d.ddcBrightness ? 'ddc' : (!d.gammaOk ? 'unavailable' : (d.brightnessSupport === 'unsupported' ? 'unsupported' : 'software'))) : 'pending');
    var badgeText = '检测 DDC/CI 能力…';
    if (mode === 'ddc') badgeText = '硬件 DDC';
    else if (mode === 'unsupported') badgeText = '不支持 DDC';
    else if (mode === 'unavailable') badgeText = 'Gamma 不可用';
    else if (mode === 'software') badgeText = '软件 Gamma（DDC 未响应）';
    refs.badge.setAttribute('data-mode', mode);
    refs.badgeText.textContent = badgeText;

    // brightness
    var b = clampPct(d.brightness);
    refs.bVal.textContent = String(b);
    var br = refs.ranges.brightness;
    if (br && !ui.drag[index + ':brightness']) br.value = String(b);
    if (br) {
      setRangeFill(br, b);
      br.disabled = !(d.useDdcBrightness || d.gammaOk);
    }
    refs.chips.forEach(function (c) {
      var cv = parseInt(c.getAttribute('data-v'), 10);
      c.classList.toggle('active', cv === b);
    });

    // contrast
    var cr = refs.ranges.contrast;
    if (!d.ready) {
      refs.cText.textContent = '检测中…';
      refs.cText.className = 'row-value dim';
      if (cr) { cr.disabled = true; cr.value = String(clampPct(d.contrast)); setRangeFill(cr, d.contrast); }
    } else if (!d.ddcContrast) {
      refs.cText.textContent = d.contrastSupport === 'unsupported' ? 'DDC/CI 不支持' : 'DDC 未响应';
      refs.cText.className = 'row-value dim';
      if (cr) { cr.disabled = true; cr.value = String(clampPct(d.contrast)); setRangeFill(cr, d.contrast); }
    } else {
      var c = clampPct(d.contrast);
      refs.cText.textContent = c + '%';
      refs.cText.className = 'row-value bold';
      if (cr && !ui.drag[index + ':contrast']) cr.value = String(c);
      if (cr) { cr.disabled = false; setRangeFill(cr, c); }
    }

    // warmth
    var w = clampPct(d.warmth);
    var wr = refs.ranges.warmth;
    if (d.gammaOk) {
      refs.kText.textContent = kelvinOf(w) + 'K';
      refs.kText.className = 'row-value bold';
    } else {
      refs.kText.textContent = '不可用';
      refs.kText.className = 'row-value dim';
    }
    if (wr && !ui.drag[index + ':warmth']) wr.value = String(w);
    if (wr) { wr.disabled = !d.gammaOk; setRangeFill(wr, w); }
  }

  function masterValue() {
    var list = ui.data && ui.data.displays ? ui.data.displays : [];
    if (!list.length) return 100;
    var sum = 0;
    list.forEach(function (d) { sum += clampPct(d.brightness); });
    return Math.round(sum / list.length);
  }

  function syncMaster() {
    if (!ui.data) return;
    var mv = masterValue();
    var mn = $('#masterNum'); if (mn) mn.textContent = String(mv);
    var sm = $('#statMaster'); if (sm) sm.textContent = String(mv);
    var ms = $('#masterSlider');
    if (ms && !ui.drag.master) ms.value = String(mv);
    if (ms) setRangeFill(ms, mv);
    $$('#masterChips .chip').forEach(function (c) {
      c.classList.toggle('active', parseInt(c.getAttribute('data-v'), 10) === mv);
    });
  }

  function syncHeader() {
    var d = ui.data;
    if (!d) return;
    var list = d.displays || [];
    var cb = $('#countBadge'); if (cb) cb.textContent = String(list.length).padStart(2, '0');
    var sc = $('#statConnected'); if (sc) sc.textContent = String(list.length);
    var ddc = 0, soft = 0;
    list.forEach(function (x) {
      if (x.backend === 'ddc') ddc++;
      else if (x.backend === 'software' || x.backend === 'unavailable') soft++;
    });
    var sd = $('#statDdc'); if (sd) sd.textContent = String(ddc);
    var ss = $('#statSoft'); if (ss) ss.textContent = String(soft);

    var st = $('#statusText');
    if (st) {
      st.textContent = d.status || '';
      st.className = 'status-text' + (d.noticeLevel ? ' notice' : '');
    }
    var ver = $('#versionText');
    if (ver && d.version) ver.textContent = 'v' + d.version;
    var av = $('#aboutVersion'); if (av && d.version) av.textContent = 'v' + d.version;
    var ap = $('#aboutPort'); if (ap && d.port) ap.textContent = '127.0.0.1:' + d.port;
    var ad = $('#aboutDataDir');
    if (ad && d.dataDir) { ad.textContent = d.dataDir; ad.title = d.dataDir; }

    var pill = $('#connPill');
    var ct = $('#connText');
    var side = $('#sideStatus');
    var sideTitle = $('#sideStatusTitle');
    var sideSub = $('#sideStatusSub');
    var sidePort = $('#sidePort');
    if (ui.offline) {
      pill.classList.add('offline');
      ct.textContent = '本地服务已断开';
      if (side) side.classList.add('offline');
      if (sideTitle) sideTitle.textContent = '本地服务已断开';
      if (sideSub) sideSub.textContent = '请确认 Luma 仍在运行';
    } else {
      pill.classList.remove('offline');
      ct.textContent = '本地服务 · 127.0.0.1:' + d.port;
      if (side) side.classList.remove('offline');
      if (sideTitle) sideTitle.textContent = '本地服务运行中';
      if (sideSub) sideSub.textContent = d.status || (list.length + ' 台显示器');
      if (sidePort) sidePort.textContent = '127.0.0.1:' + d.port;
    }

    var cnt = $('#navTplCount');
    if (cnt) cnt.textContent = String((d.templates || []).length);
    syncSettings();
  }

  // ------------------------------------------------------------------
  // Templates
  // ------------------------------------------------------------------
  function findTemplate(id) {
    var list = (ui.data && ui.data.templates) || [];
    for (var i = 0; i < list.length; i++) if (list[i].id === id) return list[i];
    return null;
  }

  function renderTemplates() {
    var wrap = $('#templateList');
    if (!wrap) return;
    var list = (ui.data && ui.data.templates) || [];
    var cnt = $('#navTplCount');
    if (cnt) cnt.textContent = String(list.length);

    if (!list.length) {
      wrap.innerHTML = '<div class="empty-panel">' +
        '<div class="empty-ico">' + LAYERS_SVG + '</div>' +
        '<h3>还没有模板</h3>' +
        '<p>先在“显示控制”页调好每台显示器的亮度、对比度、色温、分辨率与刷新率，再点击“存模板”。模板名称可以自定义，之后切换场景一键就能恢复整套参数，也可以为模板设置每天固定的启用时段。</p>' +
        '</div>';
      return;
    }

    var now = Date.now();
    var html = '';
    list.forEach(function (t) {
      var armed = ui.confirmDel.id === t.id && ui.confirmDel.until > now;
      var chips = (t.displays || []).map(function (d) {
        var s = '<span class="tpl-chip"><b>' + esc(d.name || ('显示器 ' + d.index)) + '</b>' +
          '<span>亮度 ' + clampPct(d.brightness) + '%</span>';
        if (d.hasContrast) s += '<span class="sep">·</span><span>对比度 ' + clampPct(d.contrast) + '%</span>';
        s += '<span class="sep">·</span><span>色温 ' + (d.kelvin || kelvinOf(d.warmth)) + 'K</span>';
        if (d.hasMode && d.width && d.height && d.refreshRate) {
          s += '<span class="sep">·</span><span>' + d.width + ' × ' + d.height + ' @ ' + d.refreshRate + ' Hz</span>';
        }
        s += '</span>';
        return s;
      }).join('');
      var schedOn = !!t.scheduleEnabled;
      var start = t.start || '09:00';
      var end = t.end || '18:00';
      var schedActive = !!t.scheduled;
      var schedBadge = schedActive
        ? '<span class="sched-badge active"><i class="dot"></i>生效中</span>'
        : (schedOn
          ? '<span class="sched-badge armed"><i class="dot"></i>已排程 · 等待时段</span>'
          : '<span class="sched-badge"><i class="dot"></i>未启用</span>');
      html += '<article class="tpl-card" data-id="' + esc(t.id) + '">' +
        '<div class="tpl-top">' +
          '<div class="tpl-title-wrap">' +
            '<div class="tpl-ico" aria-hidden="true">' + LAYERS_SVG + '</div>' +
            '<div class="tpl-title-text">' +
              '<div class="tpl-name" title="' + esc(t.name) + '">' + esc(t.name) + '</div>' +
              '<div class="tpl-meta">' + (t.displays ? t.displays.length : 0) + ' 台显示器 · 更新于 <span class="mono">' + esc(t.updated || t.created || '') + '</span></div>' +
            '</div>' +
          '</div>' +
          '<div class="tpl-actions">' +
            '<button class="btn-primary" type="button" data-action="apply" data-id="' + esc(t.id) + '">应用</button>' +
            '<button class="btn-soft" type="button" data-action="rename" data-id="' + esc(t.id) + '">重命名</button>' +
            '<button class="btn-danger-ghost' + (armed ? ' armed' : '') + '" type="button" data-action="delete" data-id="' + esc(t.id) + '">' + (armed ? '确认删除？' : '删除') + '</button>' +
          '</div>' +
        '</div>' +
        '<div class="tpl-displays">' + chips + '</div>' +
        '<div class="tpl-schedule' + (schedOn ? ' on' : '') + '">' +
          '<div class="sched-left">' +
            '<span class="sched-ico" aria-hidden="true">' + CLOCK_SVG + '</span>' +
            '<span class="sched-title">定时启用</span>' +
            '<span class="sched-summary mono">' + esc(scheduleSummary(start, end)) + '</span>' +
            schedBadge +
          '</div>' +
          '<div class="sched-controls">' +
            '<input class="time-input" type="time" value="' + esc(start) + '" step="60" data-sched-field="start" aria-label="开始时间">' +
            '<span class="sched-dash">至</span>' +
            '<input class="time-input" type="time" value="' + esc(end) + '" step="60" data-sched-field="end" aria-label="结束时间">' +
            '<button class="switch sm" type="button" role="switch" aria-checked="' + (schedOn ? 'true' : 'false') + '" aria-label="定时启用" data-action="toggle-schedule" data-id="' + esc(t.id) + '"><span class="knob"></span></button>' +
          '</div>' +
        '</div>' +
      '</article>';
    });
    wrap.innerHTML = html;
  }

  function applyTemplate(id) {
    if (ui.tplBusy) return;
    var t = findTemplate(id);
    var nm = t ? t.name : '模板';
    ui.tplBusy = true;
    api('/api/templates/apply', { id: id }).then(function (res) {
      if (res.state) applyFreshState(res.state);
      var msg = '已应用模板「' + nm + '」';
      var warn = false;
      if (res.state && res.state.notice && res.state.noticeLevel >= 2) {
        msg += ' · ' + res.state.notice;
        warn = true;
      }
      showToast(msg, warn);
      switchView('display');
    }).catch(function (err) {
      showToast(err.message || '应用模板失败', true);
    }).then(function () { ui.tplBusy = false; });
  }

  function readScheduleInputs(card, t) {
    var sEl = card ? card.querySelector('[data-sched-field="start"]') : null;
    var eEl = card ? card.querySelector('[data-sched-field="end"]') : null;
    var start = sEl && sEl.value ? sEl.value.slice(0, 5) : ((t && t.start) || '09:00');
    var end = eEl && eEl.value ? eEl.value.slice(0, 5) : ((t && t.end) || '18:00');
    return { start: start, end: end };
  }

  function submitSchedule(id, enabled, start, end, okMsg) {
    api('/api/templates/schedule', { id: id, enabled: enabled, start: start, end: end }).then(function (res) {
      if (res.state) applyFreshState(res.state);
      if (ui.view === 'templates') renderTemplates();
      var fresh = findTemplate(id);
      var msg = okMsg || (enabled ? '已开启定时启用' : '已关闭定时启用');
      if (fresh && fresh.scheduled) msg += ' · 模板生效中';
      showToast(msg);
    }).catch(function (err) {
      showToast(err.message || '保存定时设置失败', true);
      if (ui.view === 'templates') renderTemplates();
      refreshState(true);
    });
  }

  function handleDeleteTemplate(id) {
    var now = Date.now();
    if (ui.confirmDel.id === id && ui.confirmDel.until > now) {
      ui.confirmDel = { id: null, until: 0 };
      clearTimeout(ui.confirmTimer);
      api('/api/templates/delete', { id: id }).then(function (res) {
        if (res.state) applyFreshState(res.state);
        renderTemplates();
        showToast('已删除模板');
      }).catch(function (err) {
        showToast(err.message || '删除模板失败', true);
        renderTemplates();
      });
    } else {
      ui.confirmDel = { id: id, until: now + 3000 };
      renderTemplates();
      clearTimeout(ui.confirmTimer);
      ui.confirmTimer = setTimeout(function () {
        if (ui.confirmDel.id === id) {
          ui.confirmDel = { id: null, until: 0 };
          if (ui.view === 'templates') renderTemplates();
        }
      }, 3050);
    }
  }

  // ------------------------------------------------------------------
  // Modal
  // ------------------------------------------------------------------
  function setModalError(msg) {
    var el = $('#modalError');
    if (el) el.textContent = msg || '';
  }

  function openTemplateModal(mode, id, currentName) {
    ui.modal.mode = mode;
    ui.modal.id = id || null;
    ui.modal.busy = false;
    var count = (ui.data && ui.data.displays) ? ui.data.displays.length : 0;
    $('#modalTitle').textContent = mode === 'rename' ? '重命名模板' : '存为模板';
    $('#modalSub').textContent = mode === 'rename'
      ? '修改模板名称，不会改变模板中保存的显示器参数。'
      : ('将当前 ' + count + ' 台显示器的亮度、对比度、色温、分辨率与刷新率保存为模板；同名的已有模板会被覆盖。');
    $('#modalConfirm').textContent = mode === 'rename' ? '重命名' : '保存模板';
    var input = $('#templateNameInput');
    input.value = currentName || '';
    input.maxLength = 24;
    setModalError('');
    $('#modalConfirm').disabled = false;
    $('#modalBackdrop').hidden = false;
    setTimeout(function () { try { input.focus(); input.select(); } catch (e) { } }, 20);
  }

  function closeModal() {
    ui.modal.mode = null;
    ui.modal.id = null;
    ui.modal.busy = false;
    $('#modalBackdrop').hidden = true;
    $('#modalConfirm').disabled = false;
  }

  function submitModal() {
    if (!ui.modal.mode || ui.modal.busy) return;
    var input = $('#templateNameInput');
    var name = (input.value || '').trim();
    if (!name) { setModalError('模板名称不能为空'); input.focus(); return; }
    if (name.length > 24) { setModalError('模板名称最多 24 个字符'); input.focus(); return; }
    var mode = ui.modal.mode;
    var id = ui.modal.id;
    var path = mode === 'rename' ? '/api/templates/rename' : '/api/templates/save';
    var body = mode === 'rename' ? { id: id, name: name } : { name: name };
    ui.modal.busy = true;
    var btn = $('#modalConfirm');
    btn.disabled = true;
    setModalError('');
    api(path, body).then(function (res) {
      ui.modal.busy = false;
      closeModal();
      if (res.state) applyFreshState(res.state);
      if (ui.view === 'templates') renderTemplates();
      showToast(mode === 'rename' ? '已重命名为「' + name + '」' : '已保存模板「' + name + '」');
    }).catch(function (err) {
      ui.modal.busy = false;
      btn.disabled = false;
      setModalError(err.message || '保存失败');
    });
  }

  // ------------------------------------------------------------------
  // Settings
  // ------------------------------------------------------------------
  function syncSettings() {
    var d = ui.data;
    if (!d) return;
    var a = d.autostart || {};
    var tg = $('#autostartToggle');
    var hint = $('#autostartHint');
    if (tg) {
      tg.setAttribute('aria-checked', a.enabled ? 'true' : 'false');
      tg.disabled = ui.autoBusy || a.supported === false;
    }
    if (hint) {
      if (a.enabled) hint.textContent = '已开启 · 登录后以 --minimized 在托盘启动：' + (a.command || '');
      else if (a.stale) hint.textContent = '检测到旧的启动项（路径与当前程序不一致），开启即可更新为：' + (a.command || '');
      else hint.textContent = '当前未开启 · 不会写入任何启动项';
    }
  }

  // ------------------------------------------------------------------
  // State sync
  // ------------------------------------------------------------------
  function signatureOf(data) {
    var list = (data && data.displays) || [];
    return list.map(function (d) {
      return [d.index, d.device, d.name, d.width, d.height, d.refreshRate || 0, d.primary ? 1 : 0].join('|');
    }).join('&&');
  }

  function applyState(state) {
    if (!state || !state.displays) return;
    var prev = ui.data;
    var now = Date.now();

    // Keep optimistic local values for controls currently being dragged or
    // waiting for their own write to complete.
    var merged = state.displays.map(function (nd) {
      var od = null;
      if (prev && prev.displays) {
        for (var i = 0; i < prev.displays.length; i++) {
          if (prev.displays[i].index === nd.index) { od = prev.displays[i]; break; }
        }
      }
      var out = {};
      for (var k in nd) if (Object.prototype.hasOwnProperty.call(nd, k)) out[k] = nd[k];
      if (od) {
        var mp = ui.pending.master;
        var masterBusy = ui.drag.master || (mp && mp.until > now);
        ['brightness', 'contrast', 'warmth'].forEach(function (field) {
          var key = nd.index + ':' + field;
          var p = ui.pending[key];
          if (ui.drag[key] || (p && p.until > now) || (field === 'brightness' && masterBusy)) {
            out[field] = od[field];
          }
        });
        if (out.warmth !== nd.warmth) out.kelvin = kelvinOf(out.warmth);
      }
      return out;
    });
    state = Object.assign({}, state, { displays: merged });

    ui.data = state;
    ui.offline = false;

    var sig = signatureOf(state);
    if (sig !== ui.sig || !Object.keys(ui.cards).length) {
      ui.sig = sig;
      buildCards();
    } else {
      merged.forEach(function (d) { syncCard(d.index); });
    }
    syncMaster();
    syncHeader();

    var tsig = JSON.stringify(state.templates || []);
    if (tsig !== ui.tplSig) {
      ui.tplSig = tsig;
      if (ui.view === 'templates') renderTemplates();
    }
    if (ui.view === 'settings') syncSettings();
  }

  function applyFreshState(state) {
    if (!state) return;
    ui.lastAppliedSeq = ++ui.stateSeq;
    applyState(state);
  }

  function refreshState(silent) {
    if (document.hidden && !silent) { schedulePoll(); return Promise.resolve(); }
    var seq = ++ui.stateSeq;
    return api('/api/state').then(function (state) {
      if (seq < ui.lastAppliedSeq) { schedulePoll(); return; }
      ui.lastAppliedSeq = seq;
      applyState(state);
      schedulePoll();
    }).catch(function (err) {
      if (seq < ui.lastAppliedSeq) { schedulePoll(); return; }
      ui.offline = true;
      syncHeader();
      schedulePoll();
    });
  }

  function schedulePoll() {
    clearTimeout(ui.pollTimer);
    var interval = Date.now() < ui.fastUntil ? 350 : 1000;
    ui.pollTimer = setTimeout(function () { refreshState(); }, interval);
  }

  // ------------------------------------------------------------------
  // Mutation queue (per-control throttle, coalesces slider drags)
  // ------------------------------------------------------------------
  function queueSend(key, path, body, value, immediate) {
    var now = performance.now();
    var seq = (ui.seq[key] || 0) + 1;
    ui.seq[key] = seq;
    ui.pending[key] = { seq: seq, value: value, until: Date.now() + 2500 };
    ui.sendBody[key] = { path: path, body: body, value: value };

    var last = ui.sendAt[key] || -1e9;
    var gap = immediate ? 0 : 45;
    if (now - last >= gap) {
      sendNow(key);
    } else if (!ui.sendTimer[key]) {
      var wait = Math.max(1, gap - (now - last));
      ui.sendTimer[key] = setTimeout(function () {
        delete ui.sendTimer[key];
        sendNow(key);
      }, wait);
    }
  }

  function flushSend(key) {
    if (!ui.sendBody[key]) return;
    if (ui.sendTimer[key]) return; // a trailing send is already scheduled
    var now = performance.now();
    if (now - (ui.sendAt[key] || -1e9) >= 45) sendNow(key);
  }

  function sendNow(key) {
    var item = ui.sendBody[key];
    if (!item) return;
    var seq = ui.seq[key];
    ui.sendAt[key] = performance.now();
    api(item.path, item.body).then(function (res) {
      var cur = ui.pending[key];
      if (cur && cur.seq === seq) {
        delete ui.pending[key];
        delete ui.sendBody[key];
      }
      if (res && res.state) applyFreshState(res.state);
    }).catch(function (err) {
      var cur = ui.pending[key];
      if (cur && cur.seq === seq) {
        delete ui.pending[key];
        delete ui.sendBody[key];
      }
      showToast(err.message || '设置失败', true);
      refreshState(true);
    });
  }

  // ------------------------------------------------------------------
  // Global controls
  // ------------------------------------------------------------------
  function bindGlobal() {
    // sidebar collapse
    var saved = 'open';
    try { saved = localStorage.getItem('luma.sidebar') || 'open'; } catch (e) { }
    setSidebarCollapsed(saved === 'collapsed');
    $('#sidebarToggle').addEventListener('click', function () {
      setSidebarCollapsed(!$('#app').classList.contains('collapsed'));
    });

    // view navigation
    $$('.nav-item').forEach(function (btn) {
      btn.addEventListener('click', function () {
        switchView(btn.getAttribute('data-view'));
      });
    });

    // master brightness
    var ms = $('#masterSlider');
    ms.addEventListener('input', function () {
      ui.drag.master = true;
      var v = clampPct(ms.value);
      if (ui.data) {
        ui.data.displays.forEach(function (d) { d.brightness = v; });
        ui.data.displays.forEach(function (d) { syncCard(d.index, 'brightness'); });
      }
      syncMaster();
      queueSend('master', '/api/preset', { index: 0, value: v }, v);
    });
    var endMaster = function () {
      delete ui.drag.master;
      flushSend('master');
    };
    ms.addEventListener('change', endMaster);
    ms.addEventListener('pointercancel', endMaster);
    ms.addEventListener('blur', endMaster);

    $$('#masterChips .chip').forEach(function (btn) {
      btn.addEventListener('click', function () {
        var v = parseInt(btn.getAttribute('data-v'), 10);
        if (!isFinite(v)) return;
        if (ui.data) {
          ui.data.displays.forEach(function (d) { d.brightness = v; });
          ui.data.displays.forEach(function (d) { syncCard(d.index, 'brightness'); });
        }
        syncMaster();
        queueSend('master', '/api/preset', { index: 0, value: v }, v, true);
      });
    });

    // refresh DDC probe
    var rb = $('#refreshBtn');
    rb.addEventListener('click', function () {
      if (ui.refreshing) return;
      ui.refreshing = true;
      rb.disabled = true;
      rb.textContent = '检测中…';
      api('/api/refresh', {}).then(function (res) {
        if (res && res.state) applyFreshState(res.state);
        ui.fastUntil = Date.now() + 4500;
        schedulePoll();
      }).catch(function (err) {
        showToast(err.message || '重新检测失败', true);
      }).then(function () {
        setTimeout(function () {
          ui.refreshing = false;
          rb.disabled = false;
          rb.textContent = '重新检测';
        }, 1200);
      });
    });

    // reset all
    var ra = $('#resetAllBtn');
    if (ra) {
      ra.addEventListener('click', function () {
        if (ra.disabled) return;
        ra.disabled = true;
        api('/api/reset', { index: 0 }).then(function (res) {
          if (res && res.state) applyFreshState(res.state);
          showToast('已将全部屏幕恢复为默认参数');
        }).catch(function (err) {
          showToast(err.message || '重置失败', true);
        }).then(function () { ra.disabled = false; });
      });
    }

    // template buttons
    var stb = $('#saveTemplateBtn');
    if (stb) stb.addEventListener('click', function () { openTemplateModal('save', null, ''); });

    var tl = $('#templateList');
    if (tl) {
      tl.addEventListener('click', function (ev) {
        var btn = ev.target && ev.target.closest ? ev.target.closest('button[data-action]') : null;
        if (!btn) return;
        var act = btn.getAttribute('data-action');
        var id = btn.getAttribute('data-id');
        if (act === 'apply') applyTemplate(id);
        else if (act === 'rename') {
          var t = findTemplate(id);
          if (t) openTemplateModal('rename', id, t.name);
        } else if (act === 'delete') handleDeleteTemplate(id);
        else if (act === 'toggle-schedule') {
          var ts = findTemplate(id);
          if (ts) {
            var card = btn.closest('.tpl-card');
            var times = readScheduleInputs(card, ts);
            var want = !ts.scheduleEnabled;
            submitSchedule(id, want, times.start, times.end, want ? '已开启定时启用' : '已关闭定时启用');
          }
        }
      });
      tl.addEventListener('change', function (ev) {
        var input = ev.target;
        if (!input || !input.getAttribute || !input.getAttribute('data-sched-field')) return;
        var card = input.closest('.tpl-card');
        if (!card) return;
        var id = card.getAttribute('data-id');
        var t = findTemplate(id);
        if (!t) return;
        var times = readScheduleInputs(card, t);
        if (times.start === times.end) {
          showToast('开始时间和结束时间不能相同', true);
          renderTemplates();
          return;
        }
        submitSchedule(id, !!t.scheduleEnabled, times.start, times.end, '已更新定时时段');
      });
    }

    // autostart toggle
    var tg = $('#autostartToggle');
    if (tg) {
      tg.addEventListener('click', function () {
        if (ui.autoBusy || !ui.data) return;
        var want = !(ui.data.autostart && ui.data.autostart.enabled);
        ui.autoBusy = true;
        syncSettings();
        api('/api/autostart', { enabled: want }).then(function (res) {
          ui.autoBusy = false;
          if (res.state) applyFreshState(res.state);
          showToast(want ? '已开启开机自启' : '已关闭开机自启');
        }).catch(function (err) {
          ui.autoBusy = false;
          showToast(err.message || '设置开机自启失败', true);
          syncSettings();
        });
      });
    }

    // quit
    $('#quitBtn').addEventListener('click', function () {
      showToast('正在退出 Luma…');
      api('/api/quit', {}).catch(function () { /* window is closing */ });
    });

    // modal events
    var backdrop = $('#modalBackdrop');
    $('#modalCancel').addEventListener('click', closeModal);
    $('#modalClose').addEventListener('click', closeModal);
    $('#modalConfirm').addEventListener('click', submitModal);
    backdrop.addEventListener('mousedown', function (ev) {
      if (ev.target === backdrop) closeModal();
    });
    var nameInput = $('#templateNameInput');
    nameInput.addEventListener('input', function () { setModalError(''); });
    nameInput.addEventListener('keydown', function (ev) {
      if (ev.key === 'Enter') { ev.preventDefault(); submitModal(); }
    });
    document.addEventListener('keydown', function (ev) {
      if (ev.key === 'Escape' && !backdrop.hidden) { ev.preventDefault(); closeModal(); }
    });

    window.addEventListener('focus', function () { refreshState(true); });
    document.addEventListener('visibilitychange', function () {
      if (!document.hidden) refreshState(true);
    });
  }

  // ------------------------------------------------------------------
  // Boot
  // ------------------------------------------------------------------
  function boot() {
    bindGlobal();
    switchView('display');
    var wrap = $('#cards');
    wrap.innerHTML = '<div class="skeleton-card"></div><div class="skeleton-card"></div>';
    refreshState();
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', boot);
  else boot();
})();