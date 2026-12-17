/* GitHubGreen Android — single-page WebView console (no sub-pages, no confirm dialogs). */
(() => {
  'use strict';

  const bridge = window.GGAndroid || null;
  const $ = (sel, root = document) => root.querySelector(sel);
  const $$ = (sel, root = document) => Array.from(root.querySelectorAll(sel));
  const TOAST_ICONS = { success: 'i-check', error: 'i-alert', warn: 'i-alert', info: 'i-info' };

  const state = {
    data: null,
    convert: null,
    convertError: '',
    settingsDirty: false,
    lastEventSeq: -1,
    vpnPending: false,
    sigs: Object.create(null),
  };

  /* ------------------------------ helpers ------------------------------ */

  function esc(value) {
    return String(value ?? '').replace(/[&<>"']/g, (ch) => ({
      '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;',
    }[ch]));
  }
  function icon(name, cls = 'icon') { return `<svg class="${cls}" aria-hidden="true"><use href="#${name}"></use></svg>`; }
  function clamp(v, min, max) { return Math.min(max, Math.max(min, v)); }
  function pad2(n) { return String(n).padStart(2, '0'); }
  function fmtMs(ms) { return `${Math.round(Number(ms) || 0)} ms`; }

  function fmtBytes(n) {
    n = Math.max(0, Number(n) || 0);
    if (n < 1024) return `${Math.round(n)} B`;
    const units = ['KiB', 'MiB', 'GiB', 'TiB'];
    let v = n;
    let i = -1;
    do { v /= 1024; i++; } while (v >= 1024 && i < units.length - 1);
    return `${v >= 100 ? v.toFixed(0) : v >= 10 ? v.toFixed(1) : v.toFixed(2)} ${units[i]}`;
  }
  function fmtRate(n) { return `${fmtBytes(n)}/s`; }

  function timeAgo(ms) {
    if (!ms) return '尚未测速';
    const s = Math.max(0, Math.floor((Date.now() - ms) / 1000));
    if (s < 15) return '刚刚';
    if (s < 60) return `${s} 秒前`;
    if (s < 3600) return `${Math.floor(s / 60)} 分钟前`;
    if (s < 86400) return `${Math.floor(s / 3600)} 小时前`;
    const d = new Date(ms);
    return `${d.getFullYear()}-${pad2(d.getMonth() + 1)}-${pad2(d.getDate())}`;
  }

  function latencyClass(ms) { return ms <= 300 ? 'fast' : ms <= 800 ? 'mid' : 'slow'; }
  function latencyWidth(ms) { return Math.round(clamp(112 - (Number(ms) || 0) / 18, 16, 100)); }

  function scanStats(scan) {
    if (!scan || !Array.isArray(scan.domains)) return { total: 0, ok: 0, domains: [], fastest: null };
    const okDomains = scan.domains.filter((d) => d && d.ok && d.ip);
    const fastest = okDomains.length ? Math.min(...okDomains.map((d) => Number(d.latencyMs) || 0)) : null;
    return { total: scan.domains.length, ok: okDomains.length, domains: scan.domains, fastest };
  }

  function setText(target, value) {
    const el = typeof target === 'string' ? $(target) : target;
    if (!el) return;
    const v = String(value ?? '');
    if (el.textContent !== v) el.textContent = v;
  }
  function setHTMLCached(key, el, html) {
    if (!el || state.sigs[key] === html) return;
    state.sigs[key] = html;
    el.innerHTML = html;
  }

  function toast(title, message = '', type = 'info', ttl) {
    const region = $('#toast-region');
    if (!region) return;
    const el = document.createElement('div');
    el.className = `toast toast-${type}`;
    el.innerHTML = `${icon(TOAST_ICONS[type] || 'i-info')}
      <div class="toast-body"><strong class="toast-title">${esc(title)}</strong>${message ? `<div class="toast-msg">${esc(message)}</div>` : ''}</div>
      <button class="toast-close" type="button" aria-label="关闭通知">${icon('i-x')}</button>`;
    let removed = false;
    const remove = () => { if (removed) return; removed = true; el.classList.add('is-leaving'); setTimeout(() => el.remove(), 220); };
    el.querySelector('.toast-close').addEventListener('click', remove);
    region.appendChild(el);
    while (region.children.length > 3) region.firstElementChild.remove();
    setTimeout(remove, ttl ?? (type === 'error' ? 6500 : type === 'warn' ? 6000 : 4200));
  }

  function callBridge(name, ...args) {
    if (!bridge || typeof bridge[name] !== 'function') return '';
    try { return bridge[name](...args); } catch (err) { toast('操作失败', err && err.message ? err.message : String(err), 'error'); return '操作失败'; }
  }

  function pollAfter(ms = 180) { setTimeout(poll, ms); }

  /* ------------------------------ conversion ------------------------------ */

  function normalizeUrl(rawInput) {
    let raw = String(rawInput || '').trim().replace(/^["']+|["']+$/g, '');
    if (!raw) throw new Error('请先粘贴 GitHub 链接。');
    if (!raw.includes('://')) raw = `https://${raw}`;
    let u;
    try { u = new URL(raw); } catch (_) { throw new Error('链接格式不正确'); }
    if (u.protocol !== 'http:' && u.protocol !== 'https:') throw new Error('仅支持 http/https 链接');
    if (!u.hostname) throw new Error('链接格式不正确');
    if (u.username || u.password) throw new Error('请勿在链接中包含账号或 Token');
    return u.toString();
  }

  function isGitHubHost(host) {
    const h = String(host || '').toLowerCase().replace(/\.$/, '');
    return h === 'github.com' || h === 'www.github.com' || h.endsWith('.github.com') || h.endsWith('.githubusercontent.com');
  }

  function buildConversion(rawInput) {
    const canonical = normalizeUrl(rawInput);
    const u = new URL(canonical);
    const host = u.hostname.toLowerCase();
    const isGH = isGitHubHost(host);
    const mirrors = (state.data && state.data.mirrors) || [];
    const candidates = [];
    if (isGH) {
      for (const m of mirrors) {
        candidates.push({ mirrorId: m.id, name: m.name + (m.builtin ? '' : ' · 自定义'), url: m.template.replace('{url}', canonical), available: !!m.ok, latencyMs: m.latencyMs || 0, direct: false });
      }
    }
    const directIndex = candidates.length;
    candidates.push({ mirrorId: 'direct', name: 'GitHub 直连', url: canonical, available: true, latencyMs: 0, direct: true });
    let recommended = candidates.findIndex((c) => !c.direct && c.available);
    if (recommended < 0) recommended = directIndex;
    return { input: canonical, targetHost: host, isGitHub: isGH, candidates, recommended };
  }

  function doConvert() {
    const input = $('#convert-input');
    const raw = input ? input.value.trim() : '';
    try {
      state.convert = buildConversion(raw);
      state.convertError = '';
      try { localStorage.setItem('gg-android-input', raw); } catch (_) { /* ignore */ }
    } catch (err) {
      state.convert = null;
      state.convertError = err.message || '链接解析失败';
    }
    renderConvert();
  }

  function doDownloadInput() {
    const input = $('#convert-input');
    const raw = input ? input.value.trim() : '';
    if (!raw) {
      state.convert = null;
      state.convertError = '请先粘贴 GitHub 链接，再点击「下载」。';
      renderConvert();
      return;
    }
    try { normalizeUrl(raw); } catch (err) {
      state.convert = null;
      state.convertError = err.message || '链接无效';
      renderConvert();
      return;
    }
    state.convertError = '';
    renderConvert();
    const err = callBridge('download', raw, 'auto');
    if (err) { state.convertError = err; renderConvert(); }
    try { localStorage.setItem('gg-android-input', raw); } catch (_) { /* ignore */ }
    pollAfter(200);
  }

  /* ------------------------------ render ------------------------------ */

  function renderTop(d) {
    const pill = $('#top-status-pill');
    const text = $('#top-status-text');
    const dot = pill ? pill.querySelector('.status-dot') : null;
    if (!pill || !text || !dot) return;
    pill.classList.remove('is-on', 'is-busy');
    const setDot = (cls) => { dot.className = `status-dot${cls ? ` ${cls}` : ''}`; };
    if (d.scanning) {
      pill.classList.add('is-busy'); setText(text, '正在测速…'); setDot('busy');
    } else if (d.vpnRunning) {
      pill.classList.add('is-on'); setText(text, 'DNS 加速中'); setDot('ok');
    } else {
      setText(text, '未加速'); setDot('');
    }
    setText('#footer-version', `v${d.version}`);
  }

  function renderHero(d) {
    const stats = scanStats(d.scan);
    const vpnRunning = !!d.vpnRunning;
    const scanning = !!d.scanning;
    setText('#m-ok', d.scan ? `${stats.ok} / ${stats.total}` : '--');
    setText('#m-fast', stats.fastest !== null ? fmtMs(stats.fastest) : '--');
    const mirrors = d.mirrors || [];
    setText('#m-mirrors', mirrors.length ? `${mirrors.filter((m) => m.ok).length} / ${mirrors.length}` : '--');

    let desc;
    if (scanning) desc = '正在收集候选 IP 并验证 TLS 与 HTTPS，请稍候…';
    else if (vpnRunning && stats.ok) desc = `DNS 加速运行中 · 已接管 ${stats.ok} 个 GitHub 域名 · 最快 ${Math.round(stats.fastest)} ms`;
    else if (vpnRunning) desc = 'DNS 加速已开启，但还没有可用线路。请关闭后重新测速，或直接点「重新测速」。';
    else if (stats.ok) desc = `线路已测速，最快 ${Math.round(stats.fastest)} ms。点「开启 DNS 加速」并授权 VPN 即可生效。`;
    else if (d.scan) desc = '上次测速没有可用线路，请检查网络后重新测速。';
    else desc = '开启后，系统 DNS 中的 GitHub 域名会解析到优选 IP；不转发其他流量。';
    setText('#hero-desc', desc);

    const btnVpn = $('#btn-vpn');
    const btnScan = $('#btn-scan');
    if (state.vpnPending && (vpnRunning || scanning)) state.vpnPending = false;
    if (btnVpn) {
      btnVpn.disabled = !vpnRunning && (scanning || state.vpnPending);
      btnVpn.classList.toggle('is-loading', !vpnRunning && (scanning || state.vpnPending));
      const lab = btnVpn.querySelector('.btn-label');
      if (lab) lab.textContent = vpnRunning ? '关闭 DNS 加速' : (scanning ? '正在测速…' : state.vpnPending ? '请求 VPN 授权…' : '开启 DNS 加速');
      const use = btnVpn.querySelector('use');
      if (use) use.setAttribute('href', vpnRunning ? '#i-stop' : '#i-zap');
    }
    if (btnScan) {
      btnScan.disabled = scanning;
      btnScan.classList.toggle('is-loading', scanning);
      const lab = btnScan.querySelector('.btn-label');
      if (lab) lab.textContent = scanning ? '正在测速…' : '重新测速';
    }
    const notice = $('#private-dns-notice');
    if (notice) notice.hidden = !d.privateDnsOn;
    const progress = $('#global-progress');
    if (progress) progress.classList.toggle('is-active', scanning || state.vpnPending);
  }

  function renderRoutes(d) {
    const scan = d.scan;
    const stats = scanStats(scan);
    const meta = $('#routes-meta');
    if (!scan) setText(meta, '尚未测速 · 点「重新测速」或直接开启 DNS 加速');
    else setText(meta, `${stats.ok}/${stats.total} 可用${stats.fastest !== null ? ` · 最快 ${Math.round(stats.fastest)} ms` : ''} · ${timeAgo(scan.at)} · 用时 ${(Number(scan.durationMs) / 1000).toFixed(1)} 秒`);
    const badge = $('#routes-badge');
    if (badge) {
      if (!scan) { badge.textContent = '未测速'; badge.className = 'badge'; }
      else if (stats.ok === stats.total && stats.ok > 0) { badge.textContent = `${stats.ok}/${stats.total} 可用`; badge.className = 'badge badge-green'; }
      else if (stats.ok > 0) { badge.textContent = `${stats.ok}/${stats.total} 可用`; badge.className = 'badge badge-warn'; }
      else { badge.textContent = '无可用线路'; badge.className = 'badge badge-red'; }
    }
    const wrap = $('#routes-table');
    const empty = $('#routes-empty');
    if (!scan || !scan.domains || !scan.domains.length) {
      if (wrap) { wrap.hidden = true; wrap.innerHTML = ''; }
      state.sigs.routes = '';
      if (empty) empty.hidden = false;
      return;
    }
    if (wrap) wrap.hidden = false;
    if (empty) empty.hidden = true;
    const html = scan.domains.map((x) => {
      if (x.ok) {
        const fb = Array.isArray(x.fallbackIps) ? x.fallbackIps.filter(Boolean) : [];
        const badgeHtml = x.tlsOnly
          ? `<span class="badge badge-warn" title="HTTPS 探测超时，已选用 TLS 可用节点">${icon('i-alert')}仅 TLS</span>`
          : `<span class="badge badge-green"${fb.length ? ` title="另有 ${fb.length} 个备用 IP"` : ''}>${icon('i-check')}可用</span>`;
        return `<div class="route-row">
          <span class="route-domain">${esc(x.domain)}</span>
          <span class="route-status">${badgeHtml}</span>
          <button class="route-ip" type="button" data-action="copy-ip" data-ip="${esc(x.ip)}" aria-label="复制 ${esc(x.domain)} 的 IP ${esc(x.ip)}">${esc(x.ip)}${icon('i-copy')}</button>
          <div class="latency-cell" title="来源：${esc(x.source || '未知')}"><div class="latency-bar" aria-hidden="true"><span class="${latencyClass(x.latencyMs)}" style="width:${latencyWidth(x.latencyMs)}%"></span></div><span class="latency-num">${fmtMs(x.latencyMs)}</span></div>
        </div>`;
      }
      return `<div class="route-row bad">
        <span class="route-domain">${esc(x.domain)}</span>
        <span class="route-status"><span class="badge badge-red">不可用</span></span>
        <span class="route-error">${esc(x.error || '未通过验证')}</span>
      </div>`;
    }).join('');
    setHTMLCached('routes', wrap, html);
  }

  function renderMirrors(d) {
    const mirrors = d.mirrors || [];
    const avail = mirrors.filter((m) => m.ok).length;
    const badge = $('#mirror-badge');
    if (badge) {
      badge.textContent = `${avail} / ${mirrors.length} 可用`;
      badge.className = `badge ${avail > 0 ? 'badge-green' : 'badge-warn'}`;
    }
    const chips = $('#mirror-chips');
    if (!mirrors.length) { setHTMLCached('mirrors', chips, '<span class="muted">暂无镜像配置</span>'); return; }
    const html = mirrors.map((m) => {
      let dot = '', cls = '', val = '未检测';
      if (m.testedAt) {
        if (m.ok) { dot = 'ok'; cls = 'ok'; val = `${Number(m.latencyMs) || 0} ms`; }
        else { dot = 'err'; cls = 'err'; val = '不可用'; }
      }
      const title = `${m.template}${m.error ? ` · ${m.error}` : ''}`;
      const name = m.builtin ? m.name : `${m.name} · 自定义`;
      return `<span class="mirror-chip ${cls}" title="${esc(title)}"><span class="status-dot ${dot}"></span><span class="mirror-chip-name">${esc(name)}</span><span class="mirror-chip-val">${esc(val)}</span></span>`;
    }).join('');
    setHTMLCached('mirrors', chips, html);
  }

  function renderConvert() {
    const errBox = $('#convert-error');
    if (errBox) {
      errBox.hidden = !state.convertError;
      if (state.convertError) errBox.textContent = state.convertError;
    }
    const box = $('#convert-result');
    const c = state.convert;
    if (!box) return;
    if (!c) {
      box.hidden = true;
      setHTMLCached('convert', $('#convert-links'), '');
      return;
    }
    box.hidden = false;
    const rec = c.candidates[c.recommended];
    if (rec) {
      setText('#convert-reco-name', rec.name);
      setText('#convert-reco-meta', rec.direct ? '没有已验证镜像，将使用直连' : (rec.available ? `${Number(rec.latencyMs) || 0} ms · 已通过文件校验` : '未检测'));
    }
    setText('#convert-host', c.isGitHub ? `目标：${c.targetHost}` : `非 GitHub：${c.targetHost} · 仅直连`);
    const html = c.candidates.map((x, index) => {
      const isReco = index === c.recommended;
      const unavailable = !x.direct && !x.available;
      let status = '';
      if (!x.direct) status = x.available ? `<span class="badge badge-green">${Number(x.latencyMs) || 0} ms</span>` : '<span class="badge badge-red">不可用</span>';
      return `<div class="link-item${isReco ? ' is-reco' : ''}${unavailable ? ' is-unavailable' : ''}">
        <div class="link-main">
          <div class="link-name"><span>${esc(x.name)}</span>${isReco ? '<span class="badge badge-green">推荐</span>' : ''}${x.direct ? '<span class="badge badge-blue">直连</span>' : ''}${status}</div>
          <code class="link-url">${esc(x.url)}</code>
        </div>
        <div class="link-actions">
          <button class="btn btn-ghost btn-sm" type="button" data-action="copy-link" data-index="${index}">${icon('i-copy')}<span>复制</span></button>
          <button class="btn btn-secondary btn-sm" type="button" data-action="download-link" data-index="${index}"${unavailable ? ' disabled' : ''}>${icon('i-download')}<span>下载</span></button>
        </div>
      </div>`;
    }).join('');
    setHTMLCached('convert', $('#convert-links'), html);
  }

  function renderDownloads(d) {
    const tasks = d.downloads || [];
    const list = $('#download-list');
    const empty = $('#downloads-empty');
    if (!tasks.length) {
      if (list) { list.innerHTML = ''; state.sigs.downloads = ''; }
      if (empty) empty.hidden = false;
      return;
    }
    if (empty) empty.hidden = true;
    const html = tasks.map((t) => {
      const total = Number(t.total) || 0, done = Number(t.done) || 0;
      const isDone = t.status === 'done', isFailed = t.status === 'failed', isCanceled = t.status === 'canceled', isDownloading = t.status === 'downloading';
      let percent = isDone ? 100 : total > 0 ? clamp((done / total) * 100, 0, 100) : 0;
      const indeterminate = isDownloading && total <= 0;
      const badge = isDownloading ? '<span class="badge badge-blue">下载中</span>' : isDone ? `<span class="badge badge-green">${icon('i-check')}已完成</span>` : isFailed ? '<span class="badge badge-red">失败</span>' : '<span class="badge">已取消</span>';
      const track = ['progress-track', indeterminate ? 'is-indeterminate' : '', isDone ? 'is-done' : '', isFailed ? 'is-failed' : ''].filter(Boolean).join(' ');
      const amount = total > 0 ? `${fmtBytes(done)} / ${fmtBytes(total)}` : fmtBytes(done);
      const speed = isDownloading && Number(t.speed) > 0 ? ` · ${fmtRate(t.speed)}` : '';
      const source = t.source ? `通道 ${esc(t.source)}` : (isDownloading ? '正在选择通道…' : '未分配通道');
      let actions = '';
      if (isDownloading) {
        actions = `<button class="btn btn-ghost btn-sm" type="button" data-action="cancel-download" data-id="${esc(t.id)}">${icon('i-x')}<span>取消</span></button>`;
      } else if (isFailed || isCanceled) {
        actions = `<button class="btn btn-secondary btn-sm" type="button" data-action="retry-download" data-id="${esc(t.id)}">${icon('i-rotate')}<span>重试</span></button><button class="icon-btn danger" type="button" data-action="remove-download" data-id="${esc(t.id)}" aria-label="移除任务">${icon('i-trash')}</button>`;
      } else {
        actions = `<button class="btn btn-secondary btn-sm" type="button" data-action="open-download" data-id="${esc(t.id)}">${icon('i-folder')}<span>打开</span></button><button class="icon-btn danger" type="button" data-action="remove-download" data-id="${esc(t.id)}" aria-label="移除记录（不删除文件）">${icon('i-trash')}</button>`;
      }
      return `<div class="download-item">
        <div class="download-top">
          <div class="download-main">
            <div class="download-name">${esc(t.filename || 'github-download')}</div>
            <div class="download-sub">${source}${isDone ? ' · 已保存到 系统「下载/GitHubGreen」' : ''}</div>
          </div>
          <div class="download-side">${badge}<div class="download-actions">${actions}</div></div>
        </div>
        <div class="download-progress">
          <div class="${track}" role="progressbar" aria-label="${esc(t.filename || '下载进度')}" aria-valuemin="0" aria-valuemax="100" aria-valuenow="${Math.round(percent)}"><span class="progress-fill" style="width:${percent.toFixed(1)}%"></span></div>
          <div class="download-meta"><span class="mono">${amount}${speed}</span><span>${isDone ? '可点「打开」查看' : (isDownloading ? '保持应用运行' : '')}</span></div>
          ${isFailed && t.error ? `<div class="download-error">${esc(t.error)}</div>` : ''}
        </div>
      </div>`;
    }).join('');
    setHTMLCached('downloads', list, html);
  }

  function renderSettings(d) {
    const sig = JSON.stringify({ m: d.customMirrors || [], err: false });
    if (!state.settingsDirty && state.sigs.settingsForm !== sig) {
      state.sigs.settingsForm = sig;
      const el = $('#setting-mirrors');
      if (el) el.value = (d.customMirrors || []).join('\n');
    }
  }

  function renderUpdate(d) {
    const u = d.update || {};
    const box = $('#update-notice');
    if (!box) return;
    const show = !!(u.hasUpdate && u.apkUrl);
    box.hidden = !show;
    if (!show) return;
    const st = u.state || 'available';
    const pct = clamp(Number(u.progress) || 0, 0, 100);
    const total = Number(u.total) || 0;
    const done = Number(u.done) || 0;
    const speed = Number(u.speed) || 0;
    if (st === 'ready') {
      setText('#update-title', `新版本 v${u.latestVersion} 已准备安装`);
    } else {
      setText('#update-title', `发现新版本 v${u.latestVersion}（当前 v${u.currentVersion || ''}）`);
    }
    let desc;
    if (st === 'downloading') {
      const amount = total > 0 ? `${fmtBytes(done)} / ${fmtBytes(total)}` : fmtBytes(done);
      desc = `正在应用内下载更新包… ${amount}${speed > 0 ? ' · ' + fmtRate(speed) : ''}`;
    } else if (st === 'verifying') {
      desc = '下载完成，正在校验 SHA-256…';
    } else if (st === 'ready') {
      desc = '更新包已下载并通过校验，点击「立即安装」调起系统安装界面；同签名覆盖升级会保留数据与设置。';
    } else if (st === 'error') {
      desc = `更新失败：${u.error || '请稍后重试'}；可点击「重试更新」重新下载。`;
    } else {
      desc = '点击「下载更新」在应用内下载 APK 并校验 SHA-256，随后点击「立即安装」覆盖升级，数据与设置会保留。';
    }
    setText('#update-desc', desc);
    const btn = $('#btn-update-open');
    if (btn) {
      const busy = st === 'downloading' || st === 'verifying';
      btn.disabled = busy;
      btn.textContent = st === 'downloading' ? `下载中 ${Math.round(pct)}%`
        : st === 'verifying' ? '校验中…'
        : st === 'ready' ? '立即安装'
        : st === 'error' ? '重试更新'
        : '下载更新';
    }
    const prog = $('#update-progress');
    if (prog) {
      const visible = st === 'downloading' || st === 'verifying';
      prog.hidden = !visible;
      if (visible) {
        const indeterminate = st === 'downloading' && total <= 0;
        const track = $('#update-track');
        const fill = $('#update-fill');
        const meta = $('#update-meta');
        if (track) {
          track.classList.toggle('is-indeterminate', indeterminate);
          track.setAttribute('aria-valuenow', String(Math.round(pct)));
        }
        if (fill) fill.style.width = indeterminate ? '34%' : `${pct.toFixed(1)}%`;
        if (meta) meta.textContent = st === 'verifying'
          ? '正在校验 SHA-256…'
          : `${fmtBytes(done)}${total > 0 ? ' / ' + fmtBytes(total) : ''}`;
      }
    }
  }

  function render(d) {
    state.data = d;
    renderUpdate(d);
    renderTop(d);
    renderHero(d);
    renderRoutes(d);
    renderMirrors(d);
    renderConvert();
    renderDownloads(d);
    renderSettings(d);
  }

  function applyState(d) {
    const ev = d.event;
    if (state.lastEventSeq < 0) {
      state.lastEventSeq = ev ? ev.seq : 0;
    } else if (ev && ev.seq > state.lastEventSeq) {
      state.lastEventSeq = ev.seq;
      toast(ev.title, ev.message, ev.type || 'info');
      state.vpnPending = false;
    }
    if (state.vpnPending && (d.vpnRunning || d.scanning)) state.vpnPending = false;
    render(d);
  }

  function poll() {
    if (bridge) {
      try {
        const raw = bridge.getState();
        if (raw) applyState(JSON.parse(raw));
      } catch (err) {
        // Ignore transient bridge errors while the WebView is pausing/resuming.
      }
    }
    setTimeout(poll, 850);
  }

  /* ------------------------------ actions ------------------------------ */

  function onActionClick(event) {
    const btn = event.target.closest('[data-action]');
    if (!btn) return;
    const action = btn.dataset.action;
    if (action === 'copy-ip') {
      const ip = btn.dataset.ip || '';
      callBridge('copy', ip);
      toast('已复制 IP', ip, 'info', 2200);
    } else if (action === 'copy-link') {
      const c = state.convert;
      const cand = c && c.candidates[Number(btn.dataset.index)];
      if (cand) { callBridge('copy', cand.url); toast('已复制加速链接', cand.url, 'info', 2600); }
    } else if (action === 'download-link') {
      const c = state.convert;
      const cand = c && c.candidates[Number(btn.dataset.index)];
      if (!c || !cand) return;
      if (!cand.direct && !cand.available) return;
      const err = callBridge('download', c.input, cand.direct ? 'direct' : cand.mirrorId);
      if (err) toast('无法开始下载', err, 'error');
      pollAfter(180);
    } else if (action === 'cancel-download') {
      callBridge('cancelDownload', btn.dataset.id);
      pollAfter(180);
    } else if (action === 'retry-download') {
      const err = callBridge('retryDownload', btn.dataset.id);
      if (err) toast('无法重试', err, 'error');
      pollAfter(180);
    } else if (action === 'remove-download') {
      callBridge('removeDownload', btn.dataset.id);
      pollAfter(180);
    } else if (action === 'open-download') {
      const err = callBridge('openDownload', btn.dataset.id);
      if (err) toast('无法打开文件', err, 'warn');
    }
  }

  function bindEvents() {
    document.addEventListener('click', onActionClick);

    const btnVpn = $('#btn-vpn');
    if (btnVpn) btnVpn.addEventListener('click', () => {
      const d = state.data;
      if (!d) return;
      if (d.vpnRunning) {
        state.vpnPending = false;
        callBridge('stopVpn');
        pollAfter(200);
      } else {
        if (d.scanning) return;
        state.vpnPending = true;
        render(d);
        callBridge('startVpn');
        pollAfter(700);
      }
    });

    const btnScan = $('#btn-scan');
    if (btnScan) btnScan.addEventListener('click', () => {
      if (state.data && state.data.scanning) return;
      callBridge('scan');
      pollAfter(250);
    });

    const btnUpdate = $('#btn-update-open');
    if (btnUpdate) btnUpdate.addEventListener('click', () => {
      const u = state.data && state.data.update;
      if (!u || !u.hasUpdate) return;
      if (u.state === 'ready') {
        const err = callBridge('installUpdate');
        if (err) toast('无法安装更新', err, 'error');
      } else {
        const err = callBridge('downloadUpdate');
        if (err) toast('无法开始更新', err, 'error');
      }
      pollAfter(150);
    });
    const btnPrivate = $('#btn-private-dns');
    if (btnPrivate) btnPrivate.addEventListener('click', () => callBridge('openPrivateDnsSettings'));
    const btnConvert = $('#btn-convert');
    if (btnConvert) btnConvert.addEventListener('click', doConvert);
    const btnDownload = $('#btn-download');
    if (btnDownload) btnDownload.addEventListener('click', doDownloadInput);

    const input = $('#convert-input');
    if (input) {
      input.addEventListener('input', () => {
        if (state.convertError) { state.convertError = ''; renderConvert(); }
      });
      input.addEventListener('keydown', (e) => {
        if (e.key === 'Enter') { e.preventDefault(); input.blur(); doConvert(); }
      });
    }

    const mirrorsInput = $('#setting-mirrors');
    if (mirrorsInput) {
      mirrorsInput.addEventListener('input', () => {
        state.settingsDirty = true;
        const box = $('#settings-error');
        if (box) box.hidden = true;
      });
    }
    const btnSave = $('#btn-save-mirrors');
    if (btnSave) btnSave.addEventListener('click', () => {
      const el = $('#setting-mirrors');
      const box = $('#settings-error');
      const err = callBridge('saveCustomMirrors', el ? el.value : '');
      if (err) {
        if (box) { box.hidden = false; box.textContent = err; }
        return;
      }
      if (box) box.hidden = true;
      state.settingsDirty = false;
      state.sigs.settingsForm = '';
      toast('已保存镜像设置', '正在重新测速并检测镜像…', 'info', 3000);
      pollAfter(250);
    });
  }

  function init() {
    bindEvents();
    try {
      const saved = localStorage.getItem('gg-android-input');
      if (saved && $('#convert-input')) $('#convert-input').value = saved;
    } catch (_) { /* ignore */ }
    callBridge('checkUpdate');
    poll();
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init);
  else init();
})();
