/* GitHubGreen single-page console — no dependencies, no sub-pages, no inline scripts. */
(() => {
  'use strict';

  const OS_LABELS = { linux: 'Linux', windows: 'Windows', darwin: 'macOS' };
  const TOAST_ICONS = { success: 'i-check', error: 'i-alert', warn: 'i-alert', info: 'i-info' };

  const $ = (sel, root = document) => root.querySelector(sel);
  const $$ = (sel, root = document) => Array.from(root.querySelectorAll(sel));

  const state = {
    data: null,
    connected: true,
    failCount: 0,
    action: null,
    settingsDirty: false,
    convert: null,
    convertError: '',
    backupSelection: null,
    sigs: Object.create(null),
    rate: 0,
    baseBytes: null,
    baseAt: 0,
    refreshing: false,
  };

  /* ------------------------------ helpers ------------------------------ */

  function esc(value) {
    return String(value ?? '').replace(/[&<>"']/g, (ch) => ({
      '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;',
    }[ch]));
  }

  function icon(name, cls = 'icon') {
    return `<svg class="${cls}" aria-hidden="true"><use href="#${name}"></use></svg>`;
  }

  function clamp(value, min, max) {
    return Math.min(max, Math.max(min, value));
  }

  function fmtBytes(n) {
    n = Math.max(0, Number(n) || 0);
    if (n < 1024) return `${Math.round(n)} B`;
    const units = ['KiB', 'MiB', 'GiB', 'TiB', 'PiB'];
    let v = n;
    let i = -1;
    do { v /= 1024; i++; } while (v >= 1024 && i < units.length - 1);
    return `${v >= 100 ? v.toFixed(0) : v >= 10 ? v.toFixed(1) : v.toFixed(2)} ${units[i]}`;
  }

  function fmtRate(n) { return `${fmtBytes(n)}/s`; }
  function fmtMs(ms) { return `${Math.round(Number(ms) || 0)} ms`; }
  function pad2(n) { return String(n).padStart(2, '0'); }

  function fmtTime(ms) {
    if (!ms) return '--';
    const d = new Date(ms);
    return `${d.getFullYear()}-${pad2(d.getMonth() + 1)}-${pad2(d.getDate())} ${pad2(d.getHours())}:${pad2(d.getMinutes())}:${pad2(d.getSeconds())}`;
  }

  function timeAgo(ms) {
    if (!ms) return '尚未测速';
    const seconds = Math.max(0, Math.floor((Date.now() - ms) / 1000));
    if (seconds < 15) return '刚刚';
    if (seconds < 60) return `${seconds} 秒前`;
    if (seconds < 3600) return `${Math.floor(seconds / 60)} 分钟前`;
    if (seconds < 86400) return `${Math.floor(seconds / 3600)} 小时前`;
    return fmtTime(ms).slice(0, 10);
  }

  function fmtBackupName(name) {
    const m = /^hosts-(\d{4})(\d{2})(\d{2})-(\d{2})(\d{2})(\d{2})\.\d+\.bak$/.exec(name);
    return m ? `${m[1]}-${m[2]}-${m[3]} ${m[4]}:${m[5]}:${m[6]}` : name;
  }

  function latencyClass(ms) {
    if (ms <= 300) return 'fast';
    if (ms <= 800) return 'mid';
    return 'slow';
  }

  function latencyWidth(ms) {
    return Math.round(clamp(112 - (Number(ms) || 0) / 18, 16, 100));
  }

  function scanStats(scan) {
    if (!scan || !Array.isArray(scan.domains)) {
      return { total: 0, ok: 0, domains: [], okDomains: [], fastest: null, average: null };
    }
    const domains = scan.domains;
    const okDomains = domains
      .filter((d) => d && d.ok && d.ip && Number.isFinite(Number(d.latencyMs)))
      .slice()
      .sort((a, b) => Number(a.latencyMs) - Number(b.latencyMs));
    const fastest = okDomains.length ? Number(okDomains[0].latencyMs) : null;
    const average = okDomains.length
      ? okDomains.reduce((sum, d) => sum + Number(d.latencyMs), 0) / okDomains.length
      : null;
    return { total: domains.length, ok: okDomains.length, domains, okDomains, fastest, average };
  }

  function proxyURLForPort(data) {
    return `http://127.0.0.1:${data.settings.proxyPort}`;
  }

  function effectiveAction() {
    if (state.action) return state.action;
    const busy = state.data && state.data.busy;
    if (busy && busy.accelerating) return 'accelerate';
    if (busy && busy.scanning) return 'scan';
    return null;
  }

  function setText(target, text) {
    const el = typeof target === 'string' ? $(target) : target;
    if (!el) return;
    const value = String(text ?? '');
    if (el.textContent !== value) el.textContent = value;
  }

  function setDot(el, cls) {
    if (!el) return;
    el.className = `status-dot${cls ? ` ${cls}` : ''}`;
  }

  function setHTMLCached(key, el, html) {
    if (!el) return false;
    if (state.sigs[key] === html) return false;
    state.sigs[key] = html;
    el.innerHTML = html;
    return true;
  }

  function emptyState(iconName, title, hint, compact = false) {
    return `<div class="empty-state${compact ? ' compact' : ''}">${icon(iconName)}<p>${esc(title)}</p><span>${esc(hint)}</span></div>`;
  }

  async function api(path, { method = 'GET', body, timeout = 15000 } = {}) {
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), timeout);
    try {
      const headers = {};
      const init = { method, headers, signal: controller.signal };
      if (method !== 'GET') {
        headers['Content-Type'] = 'application/json';
        headers['X-GitHubGreen'] = '1';
        init.body = JSON.stringify(body ?? {});
      }
      const res = await fetch(path, init);
      let data = null;
      const ct = res.headers.get('content-type') || '';
      if (ct.includes('application/json')) {
        try { data = await res.json(); } catch (_) { data = null; }
      }
      if (!res.ok) {
        const err = new Error(data && data.error ? data.error : `请求失败（HTTP ${res.status}）`);
        err.status = res.status;
        throw err;
      }
      return data;
    } catch (err) {
      if (err && err.name === 'AbortError') throw new Error('请求超时，请确认 GitHubGreen 仍在运行');
      throw err;
    } finally {
      clearTimeout(timer);
    }
  }

  /* ------------------------------ toast ------------------------------ */

  function toast(title, message = '', type = 'info', timeout) {
    const region = $('#toast-region');
    if (!region) return;
    const el = document.createElement('div');
    el.className = `toast toast-${type}`;
    el.innerHTML = `${icon(TOAST_ICONS[type] || 'i-info')}
      <div class="toast-body"><strong class="toast-title">${esc(title)}</strong>${message ? `<div class="toast-msg">${esc(message)}</div>` : ''}</div>
      <button class="toast-close" type="button" aria-label="关闭通知">${icon('i-x')}</button>`;
    let removed = false;
    const remove = () => {
      if (removed) return;
      removed = true;
      el.classList.add('is-leaving');
      setTimeout(() => el.remove(), 230);
    };
    el.querySelector('.toast-close').addEventListener('click', remove);
    region.appendChild(el);
    while (region.children.length > 4) region.firstElementChild.remove();
    const ttl = timeout ?? (type === 'error' ? 7000 : type === 'warn' ? 6200 : 4500);
    setTimeout(remove, ttl);
  }

  /* ------------------------------ traffic rate ------------------------------ */

  function sampleTraffic(data) {
    const p = (data && data.proxy) || {};
    const now = performance.now();
    const total = p.running ? (Number(p.bytesUp) || 0) + (Number(p.bytesDown) || 0) : 0;
    if (!p.running) {
      state.rate = 0;
      state.baseBytes = 0;
      state.baseAt = now;
      return;
    }
    if (state.baseBytes === null || total < state.baseBytes) {
      state.baseBytes = total;
      state.baseAt = now;
      return;
    }
    const dt = (now - state.baseAt) / 1000;
    if (dt >= 0.35) {
      state.rate = Math.max(0, (total - state.baseBytes) / dt);
      state.baseBytes = total;
      state.baseAt = now;
    }
  }

  /* ------------------------------ controls ------------------------------ */

  function setBtnState(el, { label, disabled, loading, hidden } = {}) {
    if (!el) return;
    if (label !== undefined) {
      const lab = el.querySelector('.btn-label') || el.querySelector('span');
      if (lab) lab.textContent = label;
    }
    if (disabled !== undefined) el.disabled = !!disabled;
    if (loading !== undefined) el.classList.toggle('is-loading', !!loading);
    if (hidden !== undefined) el.hidden = !!hidden;
  }

  function syncControls() {
    const d = state.data;
    if (!d) return;
    const act = effectiveAction();
    const busy = !!act;
    const backendScan = !!(d.busy && d.busy.scanning);
    const backendAccel = !!(d.busy && d.busy.accelerating);
    const scanning = state.action === 'scan' || backendScan;
    const accelerating = state.action === 'accelerate' || backendAccel;
    const hasBackups = !!(d.hosts && d.hosts.backups && d.hosts.backups.length);

    setBtnState($('#btn-accelerate'), {
      label: accelerating ? '正在优选线路…' : (d.proxy.running ? '重新加速' : '一键加速'),
      disabled: busy,
      loading: accelerating,
    });
    setBtnState($('#btn-stop'), {
      label: state.action === 'stop' ? '正在停止…' : '停止加速',
      disabled: busy,
      loading: state.action === 'stop',
      hidden: !d.proxy.running,
    });
    setBtnState($('#btn-rescan'), {
      label: scanning ? '正在测速…' : '重新测速',
      disabled: busy,
      loading: scanning,
    });
    setBtnState($('#btn-proxy-toggle'), {
      label: state.action === 'proxy-toggle' ? '处理中…' : (d.proxy.running ? '停止代理' : '启动代理'),
      disabled: busy,
      loading: state.action === 'proxy-toggle',
    });
    setBtnState($('#btn-git-toggle'), {
      label: state.action === 'git-toggle' ? '处理中…' : (!d.git.installed ? '未检测到 Git' : d.git.managed ? '还原 Git 配置' : '配置 Git 代理'),
      disabled: busy || !d.git.installed,
      loading: state.action === 'git-toggle',
    });
    const hostsBusy = state.action === 'hosts-toggle';
    setBtnState($('#btn-hosts-toggle'), {
      label: hostsBusy ? '正在写入…' : (d.hosts.applied ? '更新 Hosts' : '写入 Hosts'),
      disabled: busy,
      loading: hostsBusy,
    });
    const removeBusy = state.action === 'hosts-remove';
    setBtnState($('#btn-hosts-remove'), {
      label: removeBusy ? '正在移除…' : '移除',
      disabled: busy,
      loading: removeBusy,
      hidden: !d.hosts.applied,
    });
    setBtnState($('#btn-hosts-restore'), {
      label: '恢复',
      disabled: busy || !hasBackups,
      loading: state.action === 'hosts-restore',
    });
    const backupSelect = $('#hosts-backup-select');
    if (backupSelect) backupSelect.disabled = busy || !hasBackups;
    setBtnState($('#btn-save-settings'), {
      label: state.action === 'save-settings' ? '保存中…' : '保存设置',
      disabled: busy,
      loading: state.action === 'save-settings',
    });
    setBtnState($('#btn-convert'), {
      label: state.action === 'convert' ? '解析中…' : '解析',
      disabled: busy,
      loading: state.action === 'convert',
    });
    setBtnState($('#btn-direct-download'), {
      label: state.action === 'download-input' ? '准备中…' : '下载',
      disabled: busy,
      loading: state.action === 'download-input',
    });
    setBtnState($('#btn-quit'), {
      disabled: busy,
      loading: state.action === 'quit',
    });
    const up = d.update || {};
    setBtnState($('#btn-update-check'), { label: up.state === 'checking' || state.action === 'update-check' ? '检查中…' : '检查更新', disabled: busy, loading: up.state === 'checking' || state.action === 'update-check' });
    setBtnState($('#btn-update-apply'), { label: up.state === 'downloading' ? '下载中…' : up.state === 'installing' ? '安装中…' : '下载并安装', disabled: busy, loading: up.state === 'downloading' || up.state === 'installing' || state.action === 'update-apply', hidden: !(up.hasUpdate && up.state !== 'installed') });
    setBtnState($('#btn-update-restart'), { label: state.action === 'update-restart' ? '正在重启…' : '立即重启', disabled: busy, loading: state.action === 'update-restart', hidden: !up.canRestart });

    $$('[data-dynamic="1"]').forEach((el) => {
      el.disabled = busy || el.dataset.locked === '1';
    });
    const progress = $('#global-progress');
    if (progress) progress.classList.toggle('is-active', busy);
    const main = $('.main');
    if (main) main.setAttribute('aria-busy', busy ? 'true' : 'false');
  }

  /* ------------------------------ render ------------------------------ */

  function renderConnectionState() {
    const pill = $('#top-status-pill');
    const pillText = $('#top-status-text');
    const pillDot = pill ? pill.querySelector('.status-dot') : null;
    if (!pill || !pillText) return;
    pill.classList.remove('is-on', 'is-busy', 'is-offline');

    if (!state.connected) {
      pill.classList.add('is-offline');
      setText(pillText, '控制台未连接');
      setDot(pillDot, 'err');
      return;
    }
    const d = state.data;
    if (!d) {
      setText(pillText, '连接中…');
      return;
    }
    const act = effectiveAction();
    if (act) {
      pill.classList.add('is-busy');
      setText(pillText, act === 'accelerate' ? '正在加速…' : act === 'scan' ? '正在测速…' : '正在处理…');
      setDot(pillDot, 'busy');
      return;
    }
    if (d.proxy && d.proxy.running) {
      pill.classList.add('is-on');
      setText(pillText, '加速中');
      setDot(pillDot, 'ok');
    } else {
      setText(pillText, '未加速');
      setDot(pillDot, '');
    }
  }

  function renderHero(d) {
    const stats = scanStats(d.scan);
    const min = stats.fastest;
    setText('#hero-ok-count', d.scan ? `${stats.ok} / ${stats.total}` : '0 / 0');
    setText('#hero-fastest', min !== null ? `最快 ${Math.round(min)} ms` : '最快 -- ms');
    setText('#hero-proxy-state', d.proxy.running ? '运行中' : '未启动');
    setText('#hero-proxy-addr', d.proxy.running ? d.proxy.addr : `127.0.0.1:${d.settings.proxyPort}`);
    setText('#hero-rate', fmtRate(state.rate));
    setText('#hero-traffic-total', `累计 ${fmtBytes((d.proxy.bytesUp || 0) + (d.proxy.bytesDown || 0))}`);

    const act = effectiveAction();
    let desc;
    if (act === 'accelerate') {
      desc = '正在收集候选 IP、逐个验证 TLS 与 HTTPS 并配置代理，请稍候…';
    } else if (act === 'scan') {
      desc = '正在重新优选线路并检测镜像可用性，通常需要十几秒…';
    } else if (d.proxy.running && stats.ok) {
      desc = `本地代理已接管 GitHub 流量 · 已优选 ${stats.ok} 个域名 · 最快 ${Math.round(stats.fastest)} ms · Git 已配置`;
    } else if (d.proxy.running) {
      desc = '本地代理运行中；还没有可用的测速结果，将回退到系统 DNS。建议重新测速。';
    } else if (stats.ok) {
      desc = `线路已测速，最快 ${Math.round(stats.fastest)} ms。点击「一键加速」启动本地代理并配置 Git。`;
    } else if (d.scan) {
      desc = '上次测速没有找到可用线路。请检查网络连接后重新测速。';
    } else {
      desc = '一键优选线路、启动本地智能代理并配置 Git，无需管理员权限。';
    }
    setText('#hero-desc', desc);
  }

  function renderProxyCard(d) {
    const running = !!(d.proxy && d.proxy.running);
    const port = d.settings.proxyPort;
    const addr = running ? d.proxy.addr : `127.0.0.1:${port}`;
    const addrEl = $('#proxy-addr');
    setText(addrEl, addr);
    if (addrEl) addrEl.title = addr;
    setText('#proxy-status-text', running ? `运行中 · ${addr}` : '未启动');
    setDot($('#proxy-dot'), running ? 'ok' : '');
    setText('#proxy-meta', running
      ? `${d.proxy.active} 个活动连接 · 累计传输 ${fmtBytes((d.proxy.bytesUp || 0) + (d.proxy.bytesDown || 0))}`
      : `未监听 · 默认端口 ${port}`);
  }

  function renderGitCard(d) {
    const g = d.git;
    const dot = $('#git-dot');
    const url = proxyURLForPort(d);
    const urlEl = $('#git-proxy-url');
    setText(urlEl, url);
    if (urlEl) urlEl.title = url;
    if (!g.installed) {
      setDot(dot, '');
      setText('#git-status-text', '未检测到 Git');
      setText('#git-meta', '安装 Git 后可使用自动加速；仍可手动设置代理地址');
    } else if (g.managed && d.proxy.running) {
      setDot(dot, 'ok');
      setText('#git-status-text', `已配置 · ${url.replace(/^http:\/\//, '')}`);
      setText('#git-meta', `影响 ${g.domains.length} 个 GitHub 域名 · 原配置${g.backedUp ? '已备份' : '已启用'}`);
    } else if (g.managed && !d.proxy.running) {
      setDot(dot, 'warn');
      setText('#git-status-text', '已配置，但本地代理未启动');
      setText('#git-meta', 'git 可能无法联网：请先启动代理，或还原 Git 配置');
    } else {
      setDot(dot, '');
      setText('#git-status-text', '未配置');
      setText('#git-meta', `影响 ${g.domains.length} 个 GitHub 域名 · 配置前会备份原值`);
    }
  }

  function renderHostsCard(d) {
    const h = d.hosts;
    const pathEl = $('#hosts-path');
    setText(pathEl, h.path);
    if (pathEl) pathEl.title = h.path;

    const badge = $('#hosts-badge');
    if (badge) {
      badge.textContent = h.applied ? '已启用' : (h.writable ? '可选' : '需管理员');
      badge.className = `badge${h.applied ? ' badge-green' : (!h.writable ? ' badge-warn' : '')}`;
    }
    if (h.applied) {
      setDot($('#hosts-dot'), 'ok');
      setText('#hosts-status-text', `已写入 ${h.entries} 条`);
    } else {
      setDot($('#hosts-dot'), '');
      setText('#hosts-status-text', '未写入');
    }
    const backups = h.backups || [];
    setText('#hosts-meta', h.applied
      ? `更新于 ${timeAgo(h.appliedAt)} · ${backups.length} 份备份${h.needsElevation ? ' · 写入需管理员授权' : ''}`
      : `${backups.length ? `${backups.length} 份备份 · ` : ''}${h.needsElevation ? '写入时需管理员授权' : '修改前自动备份'}`);

    const row = $('#hosts-backup-row');
    const sel = $('#hosts-backup-select');
    if (!row || !sel) return;
    if (!backups.length) {
      row.hidden = true;
      state.sigs.backups = '';
      sel.innerHTML = '';
      state.backupSelection = null;
      return;
    }
    row.hidden = false;
    const names = backups.map((b) => b.name);
    if (!state.backupSelection || !names.includes(state.backupSelection)) state.backupSelection = names[0];
    const sig = JSON.stringify(backups.map((b) => [b.name, b.size, b.modTime]));
    if (state.sigs.backups !== sig) {
      state.sigs.backups = sig;
      sel.innerHTML = backups.map((b) => `<option value="${esc(b.name)}">${esc(fmtBackupName(b.name))} · ${fmtBytes(b.size)}</option>`).join('');
    }
    if (sel.value !== state.backupSelection) sel.value = state.backupSelection;
  }

  function renderRoutes(d) {
    const scan = d.scan;
    const stats = scanStats(scan);
    const meta = $('#routes-meta');
    if (!scan) {
      setText(meta, '尚未测速 · 点击「重新测速」或「一键加速」');
    } else {
      setText(meta, `${stats.ok}/${stats.total} 可用${stats.fastest !== null ? ` · 最快 ${Math.round(stats.fastest)} ms` : ''}${stats.average !== null ? ` · 平均 ${Math.round(stats.average)} ms` : ''} · ${timeAgo(scan.at)}`);
    }
    const badge = $('#routes-count-badge');
    if (badge) {
      if (!scan) {
        badge.textContent = '未测速';
        badge.className = 'badge';
      } else if (stats.ok > 0 && stats.ok === stats.total) {
        badge.textContent = `${stats.ok}/${stats.total} 可用`;
        badge.className = 'badge badge-green';
      } else if (stats.ok > 0) {
        badge.textContent = `${stats.ok}/${stats.total} 可用`;
        badge.className = 'badge badge-warn';
      } else {
        badge.textContent = '无可用线路';
        badge.className = 'badge badge-red';
      }
    }

    const wrap = $('#routes-table-wrap');
    const empty = $('#routes-empty');
    const tbody = $('#routes-tbody');
    if (!scan || !scan.domains || !scan.domains.length) {
      if (wrap) wrap.hidden = true;
      if (empty) empty.hidden = false;
      setHTMLCached('routes-tbody', tbody, '');
      return;
    }
    if (wrap) wrap.hidden = false;
    if (empty) empty.hidden = true;

    const html = scan.domains.map((x) => {
      if (x.ok) {
        const fallbacks = Array.isArray(x.fallbackIps) ? x.fallbackIps.filter(Boolean) : [];
        const ipTitle = fallbacks.length ? ` title="备用 IP（连接前自动验证）：${esc(fallbacks.join('、'))}"` : '';
        const latencyTitle = ` title="来源：${esc(x.source || '未知')}"`;
        const statusBadge = x.tlsOnly
          ? `<span class="badge badge-warn" title="HTTPS 探测超时，已选用 TLS 可用节点；代理连接前会再次验证并自动切换备用 IP">${icon('i-alert')}仅 TLS</span>`
          : `<span class="badge badge-green"${fallbacks.length ? ` title="另有 ${fallbacks.length} 个备用 IP，连接前自动验证"` : ''}>${icon('i-check')}可用</span>`;
        return `
          <tr>
            <td data-label="域名"><span class="domain-name">${esc(x.domain)}</span></td>
            <td data-label="优选 IP"><code class="ip-cell"${ipTitle}>${esc(x.ip)}</code></td>
            <td data-label="延迟">
              <div class="latency-cell"${latencyTitle}>
                <div class="latency-bar" aria-hidden="true"><span class="${latencyClass(x.latencyMs)}" style="width:${latencyWidth(x.latencyMs)}%"></span></div>
                <span class="latency-num">${fmtMs(x.latencyMs)}</span>
              </div>
            </td>
            <td data-label="状态">${statusBadge}</td>
          </tr>`;
      }
      return `
        <tr>
          <td data-label="域名"><span class="domain-name">${esc(x.domain)}</span></td>
          <td data-label="优选 IP"><span class="muted">--</span></td>
          <td data-label="延迟"><span class="muted">--</span></td>
          <td data-label="状态">
            <div>
              <span class="badge badge-red" title="${esc(x.error || '')}">${icon('i-x')}不可用</span>
              <div class="row-error">${esc(x.error || '未通过验证')}</div>
            </div>
          </td>
        </tr>`;
    }).join('');
    setHTMLCached('routes-tbody', tbody, html);
  }

  function renderMirrorChips(d) {
    const mirrors = d.mirrors || [];
    const avail = mirrors.filter((m) => m.ok).length;
    const badge = $('#mirror-count-badge');
    if (badge) {
      badge.textContent = `${avail} / ${mirrors.length} 可用`;
      badge.className = `badge ${avail > 0 ? 'badge-green' : 'badge-warn'}`;
    }
    const chips = $('#mirror-chips');
    if (!mirrors.length) {
      setHTMLCached('mirror-chips', chips, '<span class="muted">暂无镜像配置</span>');
      return;
    }
    const html = mirrors.map((m) => {
      let dot = '';
      let cls = '';
      let val = '未检测';
      if (m.testedAt) {
        if (m.ok) { dot = 'ok'; cls = 'ok'; val = `${Number(m.latencyMs) || 0} ms`; }
        else { dot = 'err'; cls = 'err'; val = '不可用'; }
      }
      const title = `${m.template}${m.error ? ` · ${m.error}` : ''}`;
      const name = m.builtin ? m.name : `${m.name} · 自定义`;
      return `<span class="mirror-chip ${cls}" title="${esc(title)}"><span class="status-dot ${dot}"></span><span class="mirror-chip-name">${esc(name)}</span><span class="mirror-chip-val">${esc(val)}</span></span>`;
    }).join('');
    setHTMLCached('mirror-chips', chips, html);
  }

  function renderConvert() {
    const box = $('#convert-result');
    const errBox = $('#convert-error');
    if (errBox) {
      errBox.hidden = !state.convertError;
      if (state.convertError) errBox.textContent = state.convertError;
    }
    const c = state.convert;
    if (!box) return;
    if (!c) {
      box.hidden = true;
      setHTMLCached('convert-links', $('#convert-links'), '');
      return;
    }
    box.hidden = false;
    const rec = c.candidates && c.candidates[c.recommended];
    if (rec) {
      setText('#convert-reco-name', rec.name);
      let meta;
      if (rec.direct) meta = '没有已验证的镜像，将使用直连';
      else if (rec.available) meta = `${Number(rec.latencyMs) || 0} ms · 已通过文件校验`;
      else meta = '未检测';
      setText('#convert-reco-meta', meta);
    }
    setText('#convert-host', c.isGitHub ? `目标域名：${c.targetHost}` : `非 GitHub 域名：${c.targetHost} · 仅直连`);
    const html = (c.candidates || []).map((x, index) => {
      const isReco = index === c.recommended;
      const unavailable = !x.direct && !x.available;
      let status = '';
      if (!x.direct) {
        status = x.available
          ? `<span class="badge badge-green">${Number(x.latencyMs) || 0} ms</span>`
          : '<span class="badge badge-red">不可用</span>';
      }
      return `
        <div class="link-item${isReco ? ' is-reco' : ''}${unavailable ? ' is-unavailable' : ''}">
          <div class="link-main">
            <div class="link-name">
              <span>${esc(x.name)}</span>
              ${isReco ? '<span class="badge badge-green">推荐</span>' : ''}
              ${x.direct ? '<span class="badge badge-blue">直连</span>' : ''}
              ${status}
            </div>
            <code class="link-url">${esc(x.url)}</code>
          </div>
          <div class="link-actions">
            <button class="btn btn-ghost btn-sm" type="button" data-action="copy-link" data-index="${index}" aria-label="复制 ${esc(x.name)} 链接">${icon('i-copy')}<span>复制</span></button>
            <button class="btn btn-secondary btn-sm" type="button" data-action="download-link" data-index="${index}" data-dynamic="1"${unavailable ? ' disabled data-locked="1"' : ''}>${icon('i-download')}<span>下载</span></button>
          </div>
        </div>`;
    }).join('');
    setHTMLCached('convert-links', $('#convert-links'), html);
  }

  function renderDownloads(d) {
    const tasks = d.downloads || [];
    const list = $('#download-list');
    const empty = $('#downloads-empty');
    if (!tasks.length) {
      if (list) list.innerHTML = '';
      state.sigs.downloads = '';
      if (empty) empty.hidden = false;
      return;
    }
    if (empty) empty.hidden = true;
    const html = tasks.map((t) => {
      const total = Number(t.total) || 0;
      const done = Number(t.done) || 0;
      const isDone = t.status === 'done';
      const isFailed = t.status === 'failed';
      const isCanceled = t.status === 'canceled';
      const isDownloading = t.status === 'downloading';
      let percent = 0;
      if (isDone) percent = 100;
      else if (total > 0) percent = clamp((done / total) * 100, 0, 100);
      const indeterminate = isDownloading && total <= 0;
      const statusBadge = isDownloading
        ? '<span class="badge badge-blue">下载中</span>'
        : isDone
          ? `<span class="badge badge-green">${icon('i-check')}已完成</span>`
          : isFailed
            ? '<span class="badge badge-red">失败</span>'
            : '<span class="badge">已取消</span>';
      const trackClass = ['progress-track', indeterminate ? 'is-indeterminate' : '', isDone ? 'is-done' : '', isFailed ? 'is-failed' : ''].filter(Boolean).join(' ');
      const amount = total > 0 ? `${fmtBytes(done)} / ${fmtBytes(total)}` : fmtBytes(done);
      const speed = isDownloading && Number(t.speed) > 0 ? ` · ${fmtRate(t.speed)}` : '';
      const channel = t.source ? `通道 ${esc(t.source)}` : (isDownloading ? '正在选择通道…' : '未分配通道');
      let actions = '';
      if (isDownloading) {
        actions = `<button class="btn btn-ghost btn-sm" type="button" data-action="cancel-download" data-id="${esc(t.id)}" data-dynamic="1">${icon('i-x')}<span>取消</span></button>`;
      } else if (isFailed || isCanceled) {
        actions = `<button class="btn btn-secondary btn-sm" type="button" data-action="retry-download" data-id="${esc(t.id)}" data-dynamic="1">${icon('i-rotate')}<span>重试</span></button>
          <button class="icon-btn sm danger" type="button" data-action="remove-download" data-id="${esc(t.id)}" data-dynamic="1" aria-label="移除任务" title="移除任务">${icon('i-trash')}</button>`;
      } else {
        actions = `<button class="icon-btn sm danger" type="button" data-action="remove-download" data-id="${esc(t.id)}" data-dynamic="1" aria-label="移除任务记录（不删除文件）" title="移除记录（不删除文件）">${icon('i-trash')}</button>`;
      }
      return `
        <div class="download-item">
          <div class="download-top">
            <div class="download-main">
              <div class="download-name">${esc(t.filename || 'github-download')}</div>
              <div class="download-sub">${channel} · ${esc(t.path || '')}</div>
            </div>
            <div class="download-actions">${statusBadge}${actions}</div>
          </div>
          <div class="download-progress">
            <div class="${trackClass}" role="progressbar" aria-label="${esc(t.filename || '下载进度')}" aria-valuemin="0" aria-valuemax="100" aria-valuenow="${Math.round(percent)}">
              <span class="progress-fill" style="width:${percent.toFixed(1)}%"></span>
            </div>
            <div class="download-meta">
              <span class="mono">${amount}${speed}</span>
              <span>${isDone && t.finishedAt ? `完成于 ${timeAgo(t.finishedAt)}` : (isDownloading ? '保持页面开启即可' : '')}</span>
            </div>
            ${isFailed && t.error ? `<div class="download-error">${esc(t.error)}</div>` : ''}
          </div>
        </div>`;
    }).join('');
    setHTMLCached('downloads', list, html);
  }

  function renderSettings(d) {
    const p = d.platform;
    const s = d.settings;
    const version = `v${d.version}`;
    setText('#top-version', version);
    setText('#footer-version', version);
    setText('#about-platform', `${OS_LABELS[p.os] || p.os} · ${p.arch}${p.portable ? ' · 绿色便携模式' : ' · 自定义数据目录'}`);
    const badge = $('#portable-badge');
    if (badge) {
      badge.textContent = p.portable ? '绿色便携模式' : '数据目录';
      badge.className = `badge${p.portable ? ' badge-green' : ''}`;
    }
    for (const [sel, value] of [['#path-data', p.dataDir], ['#path-downloads', p.downloadsDir]]) {
      const el = $(sel);
      setText(el, value);
      if (el) el.title = value;
    }

    const formSig = JSON.stringify({ s, dataDir: p.dataDir });
    if (!state.settingsDirty && state.sigs['settings-form'] !== formSig) {
      state.sigs['settings-form'] = formSig;
      const portEl = $('#setting-port');
      const autoEl = $('#setting-auto');
      const mirrorsEl = $('#setting-mirrors');
      if (portEl) portEl.value = s.proxyPort;
      if (autoEl) autoEl.checked = !!s.autoAccelerate;
      if (mirrorsEl) mirrorsEl.value = (s.customMirrors || []).join('\n');
    }
  }

  function renderUpdate(d) {
    const u = d.update || {};
    const cur = u.currentVersion || d.version || '';
    let text = '自动升级：启动时自动检查 GitHub Release（使用 Release 产物）';
    if (u.state === 'checking') text = '正在检查 GitHub Release 更新…';
    else if (u.state === 'downloading') text = `正在下载 v${u.latestVersion || ''} 更新包（${u.assetName || ''}）…`;
    else if (u.state === 'installing') text = '校验通过，正在安装新版本…';
    else if (u.state === 'installed' || u.canRestart) text = `已安装 v${u.latestVersion || ''}，重启 GitHubGreen 后生效。`;
    else if (u.state === 'available') text = `发现新版本 v${u.latestVersion}（当前 v${cur}）：将下载对应平台的 GitHub Release 产物，校验 SHA-256 后替换程序。`;
    else if (u.state === 'upToDate') text = `已是最新版本 v${cur}。`;
    else if (u.state === 'error') text = `更新检查/安装失败：${u.error || '请稍后重试'}（当前 v${cur}）`;
    setText('#update-text', text);
  }

  function renderAll() {
    const d = state.data;
    if (!d) return;
    renderConnectionState();
    syncControls();
    renderHero(d);
    renderProxyCard(d);
    renderGitCard(d);
    renderHostsCard(d);
    renderRoutes(d);
    renderMirrorChips(d);
    renderConvert();
    renderDownloads(d);
    renderSettings(d);
    renderUpdate(d);
  }

  function applyState(data) {
    state.data = data;
    state.connected = true;
    sampleTraffic(data);
    renderAll();
  }

  async function refreshState() {
    if (state.refreshing) return;
    state.refreshing = true;
    try {
      const data = await api('/api/state', { timeout: 8000 });
      if (data) {
        state.failCount = 0;
        state.connected = true;
        applyState(data);
      }
    } catch (_) {
      state.failCount += 1;
      if (state.failCount >= 2) {
        state.connected = false;
        renderConnectionState();
      }
    } finally {
      state.refreshing = false;
    }
  }

  async function pollLoop() {
    await refreshState();
    const d = state.data;
    const hot = d && (
      (d.proxy && d.proxy.running)
      || (d.downloads || []).some((t) => t.status === 'downloading')
      || (d.busy && (d.busy.scanning || d.busy.accelerating))
      || !!state.action
    );
    setTimeout(pollLoop, document.hidden ? 5000 : (hot ? 1500 : 4000));
  }

  /* ------------------------------ actions ------------------------------ */

  async function runAction(btn, name, fn) {
    if (state.action) return;
    state.action = name;
    syncControls();
    if (btn) btn.classList.add('is-loading');
    try {
      await fn(btn);
    } catch (err) {
      toast('操作失败', err && err.message ? err.message : String(err), 'error');
    } finally {
      state.action = null;
      $$('.btn.is-loading').forEach((b) => b.classList.remove('is-loading'));
      if (state.data) renderAll();
      else syncControls();
    }
  }

  async function refreshConvertAfterScan() {
    if (!state.convert) return;
    try {
      const url = state.convert.input;
      state.convert = await api('/api/convert', { method: 'POST', body: { url }, timeout: 12000 });
      state.convertError = '';
    } catch (err) {
      state.convertError = err.message || '解析失败';
    }
    renderConvert();
  }

  async function doScanRequest() {
    const s = await api('/api/scan', { method: 'POST', body: {}, timeout: 75000 });
    applyState(s);
    await refreshConvertAfterScan();
    const st = scanStats(s.scan);
    const availMirrors = (s.mirrors || []).filter((m) => m.ok).length;
    if (st.ok > 0) {
      toast('线路优选完成', `${st.ok}/${st.total} 个域名可用 · 最快 ${Math.round(st.fastest)} ms · ${availMirrors}/${(s.mirrors || []).length} 个镜像可用`, 'success');
    } else {
      toast('未找到可用线路', '所有候选 IP 均未通过验证，请检查网络连接后重试。', 'warn');
    }
  }

  async function doAccelerate() {
    const resp = await api('/api/accelerate', { method: 'POST', body: {}, timeout: 90000 });
    if (resp.state) applyState(resp.state);
    await refreshConvertAfterScan();
    if (resp.ok) {
      const scanStep = (resp.steps || []).find((x) => x.key === 'scan');
      const gitStep = (resp.steps || []).find((x) => x.key === 'git');
      let msg = scanStep ? scanStep.detail : '线路优选完成';
      msg += `；本地代理 ${resp.state.proxy.addr} 已启动`;
      if (gitStep) {
        if (gitStep.skipped) msg += '；未检测到 Git，已跳过 Git 配置';
        else if (gitStep.ok) msg += '；Git 已配置';
        else msg += `；Git 配置失败（${gitStep.detail}）`;
      }
      const warn = gitStep && !gitStep.ok && !gitStep.skipped;
      toast('加速已开启', msg, warn ? 'warn' : 'success', warn ? 7000 : 6000);
    } else {
      const failed = (resp.steps || []).find((x) => !x.ok);
      toast('加速未完全成功', failed ? `${failed.label}：${failed.detail}` : '请查看页面状态后重试。', 'warn', 7000);
    }
  }

  async function doStopAccelerate() {
    const resp = await api('/api/accelerate/stop', { method: 'POST', body: {}, timeout: 20000 });
    if (resp.state) applyState(resp.state);
    if (resp.ok) {
      toast('已停止加速', '本地代理已停止，Git 配置已还原；Hosts 区块（如有）保持不变。', 'success');
    } else {
      const failed = (resp.steps || []).find((x) => !x.ok);
      toast('已停止代理，但还原未完成', failed ? `${failed.label}：${failed.detail}` : '请查看 Git 状态后重试。', 'warn', 7000);
    }
  }

  async function doProxyToggle() {
    const running = !!(state.data && state.data.proxy.running);
    const s = await api(running ? '/api/proxy/stop' : '/api/proxy/start', { method: 'POST', body: {}, timeout: 15000 });
    applyState(s);
    if (running) toast('代理已停止', '本地端口已关闭，系统其他网络不受影响。', 'success');
    else toast('代理已启动', `HTTP 代理监听 ${s.proxy.addr}，PAC 自动分流地址已就绪。`, 'success');
  }

  async function doGitToggle() {
    const g = state.data.git;
    if (g.managed) {
      const s = await api('/api/git/revert', { method: 'POST', body: {}, timeout: 20000 });
      applyState(s);
      toast('Git 配置已还原', g.backedUp ? '已恢复配置前的值，Git 不再经过本地代理。' : '已移除 GitHubGreen 写入的代理项。', 'success');
    } else {
      const s = await api('/api/git/apply', { method: 'POST', body: {}, timeout: 20000 });
      applyState(s);
      toast('Git 自动加速已开启', s.proxy.running ? `Git 的 GitHub 流量将走 ${s.proxy.addr}。` : 'Git 代理配置已写入。', 'success');
    }
  }

  async function doHostsToggle() {
    const s = await api('/api/hosts/apply', { method: 'POST', body: {}, timeout: 90000 });
    applyState(s);
    toast('Hosts 已写入', `${s.hosts.entries} 条优选记录已生效；修改前已自动备份，可随时恢复。`, 'success', 5500);
  }

  async function doHostsRemove() {
    const wasApplied = !!(state.data && state.data.hosts.applied);
    const s = await api('/api/hosts/remove', { method: 'POST', body: {}, timeout: 60000 });
    applyState(s);
    if (wasApplied) toast('已移除 Hosts 加速', '仅移除了 GitHubGreen 标记区块，其他 Hosts 记录保持不变。', 'success');
    else toast('无需移除', '当前 Hosts 中没有 GitHubGreen 区块。', 'info');
  }

  async function doHostsRestore(name) {
    const s = await api('/api/hosts/restore', { method: 'POST', body: { name }, timeout: 60000 });
    applyState(s);
    toast('Hosts 已恢复', `已恢复备份 ${fmtBackupName(name)}；恢复前的文件也已自动备份。`, 'success');
  }

  async function doConvert() {
    const input = $('#convert-input');
    if (!input) return;
    const raw = input.value.trim();
    if (!raw) {
      state.convert = null;
      state.convertError = '请先粘贴 GitHub 链接。';
      renderConvert();
      input.focus();
      return;
    }
    try {
      const resp = await api('/api/convert', { method: 'POST', body: { url: raw }, timeout: 15000 });
      state.convert = resp;
      state.convertError = '';
      renderConvert();
      try { localStorage.setItem('gg-convert-input', raw); } catch (_) { /* ignore */ }
    } catch (err) {
      state.convert = null;
      state.convertError = err.message || '链接解析失败';
      renderConvert();
    }
  }

  async function startDownload(url, mirror, successDetail) {
    const resp = await api('/api/download', { method: 'POST', body: { url, mirror }, timeout: 20000 });
    const task = resp && resp.task;
    toast('已开始下载', task ? `${task.filename} · ${successDetail}` : successDetail, 'success');
    try { localStorage.setItem('gg-convert-input', $('#convert-input').value.trim()); } catch (_) { /* ignore */ }
    await refreshState();
  }

  async function doDownloadInput() {
    const input = $('#convert-input');
    const raw = input ? input.value.trim() : '';
    if (!raw) {
      state.convert = null;
      state.convertError = '请先粘贴 GitHub 链接，再点击「下载」。';
      renderConvert();
      if (input) input.focus();
      return;
    }
    await startDownload(raw, 'auto', '自动选择最快可用镜像');
  }

  async function doDownloadLink(index) {
    const c = state.convert;
    const cand = c && c.candidates && c.candidates[Number(index)];
    if (!c || !cand) return;
    await startDownload(c.input, cand.direct ? 'direct' : cand.mirrorId, `通道：${cand.name}`);
  }

  async function doCancelDownload(id) {
    await api('/api/download/cancel', { method: 'POST', body: { id }, timeout: 15000 });
    await refreshState();
    toast('已取消下载', '未完成的临时文件已清理。', 'info');
  }

  async function doRetryDownload(id) {
    const resp = await api('/api/download/retry', { method: 'POST', body: { id }, timeout: 15000 });
    await refreshState();
    toast('已重新开始下载', resp && resp.task ? resp.task.filename : '任务已恢复', 'success');
  }

  async function doRemoveDownload(id) {
    const task = (state.data.downloads || []).find((t) => t.id === id);
    const wasDone = task && task.status === 'done';
    await api('/api/download/remove', { method: 'POST', body: { id }, timeout: 15000 });
    await refreshState();
    toast('已移除任务', wasDone ? '任务记录已移除，已下载的文件仍然保留。' : '下载任务已移除。', 'info');
  }

  async function doOpenFolder(target) {
    try {
      await api('/api/open', { method: 'POST', body: { target }, timeout: 10000 });
    } catch (err) {
      toast('无法打开目录', err.message || '当前环境没有可用的文件管理器。', 'error');
    }
  }

  async function doUpdateCheck() {
    const s = await api('/api/update/check', { method: 'POST', body: {}, timeout: 30000 });
    applyState(s);
    const u = s.update || {};
    if (u.hasUpdate) toast('发现新版本', `v${u.latestVersion} 可用（当前 v${u.currentVersion}），点击「下载并安装」。`, 'success', 6000);
    else if (u.state === 'upToDate') toast('已是最新版本', `当前版本 v${u.currentVersion}。`, 'info');
  }

  async function doUpdateApply() {
    const s = await api('/api/update/apply', { method: 'POST', body: {}, timeout: 300000 });
    applyState(s);
    toast('更新已安装', `v${(s.update || {}).latestVersion || ''} 已替换当前程序，点击「立即重启」生效。`, 'success', 7000);
  }

  async function doUpdateRestart() {
    await api('/api/update/restart', { method: 'POST', body: {}, timeout: 10000 });
    state.connected = false;
    renderConnectionState();
    toast('正在重启', '新版本将自动启动并打开控制台，当前页面可关闭。', 'info', 10000);
  }

  async function doQuit() {
    await runAction(null, 'quit', async () => {
      await api('/api/quit', { method: 'POST', body: {}, timeout: 10000 });
      state.connected = false;
      renderConnectionState();
      toast('GitHubGreen 已退出', '本地代理已停止，Git 配置已还原。现在可以关闭此页面。', 'info', 12000);
    });
  }

  async function copyText(text, title, detail) {
    const value = String(text ?? '');
    try {
      if (navigator.clipboard && window.isSecureContext) {
        await navigator.clipboard.writeText(value);
      } else {
        const ta = document.createElement('textarea');
        ta.value = value;
        ta.setAttribute('readonly', '');
        ta.style.position = 'fixed';
        ta.style.opacity = '0';
        document.body.appendChild(ta);
        ta.select();
        const ok = document.execCommand('copy');
        ta.remove();
        if (!ok) throw new Error('copy failed');
      }
      toast(title, detail || value, 'info', 3000);
    } catch (_) {
      toast('复制失败', '请手动选择文本后复制。', 'error');
    }
  }

  function showSettingsError(message) {
    const box = $('#settings-error');
    if (!box) return;
    box.hidden = !message;
    box.textContent = message || '';
  }

  async function saveSettings() {
    if (!state.data) return;
    const port = Number($('#setting-port').value);
    const auto = $('#setting-auto').checked;
    const lines = $('#setting-mirrors').value
      .split(/\r?\n/)
      .map((s) => s.trim())
      .filter((s) => s && !s.startsWith('#'));
    if (!Number.isInteger(port) || port < 1024 || port > 65535) {
      showSettingsError('代理端口必须是 1024–65535 之间的整数。');
      $('#setting-port').focus();
      return;
    }
    if (lines.length > 8) {
      showSettingsError('自定义镜像最多 8 个，请精简后再保存。');
      $('#setting-mirrors').focus();
      return;
    }
    showSettingsError('');
    const oldMirrors = JSON.stringify(state.data.settings.customMirrors || []);
    const oldPort = state.data.settings.proxyPort;
    let savedState = null;

    await runAction($('#btn-save-settings'), 'save-settings', async () => {
      try {
        const resp = await api('/api/settings', {
          method: 'POST',
          body: { proxyPort: port, autoAccelerate: auto, customMirrors: lines },
          timeout: 25000,
        });
        state.settingsDirty = false;
        savedState = resp.state;
        applyState(resp.state);
        if (resp.warning) {
          toast('设置已保存', resp.warning, 'warn', 7000);
        } else if (oldPort !== resp.state.settings.proxyPort) {
          toast('设置已保存', `代理端口已更新为 ${resp.state.settings.proxyPort}，运行中的代理已切换。`, 'success');
        } else {
          toast('设置已保存', '新设置已生效。', 'success');
        }
      } catch (err) {
        showSettingsError(err.message || '保存设置失败');
      }
    });

    if (!savedState) return;
    const newMirrors = JSON.stringify(savedState.settings.customMirrors || []);
    if (oldMirrors !== newMirrors && !state.action) {
      toast('正在重新检测', '自定义镜像列表已更新，正在重新测速并验证镜像…', 'info');
      await runAction($('#btn-rescan'), 'scan', doScanRequest);
    }
  }

  /* ------------------------------ events ------------------------------ */

  function bindEvents() {
    document.addEventListener('click', (event) => {
      const btn = event.target.closest('[data-action]');
      if (!btn) return;
      const action = btn.dataset.action;

      switch (action) {
        case 'accelerate':
          runAction(btn, 'accelerate', doAccelerate);
          break;
        case 'stop':
          runAction(btn, 'stop', doStopAccelerate);
          break;
        case 'scan':
          runAction(btn, 'scan', doScanRequest);
          break;
        case 'proxy-toggle':
          runAction(btn, 'proxy-toggle', doProxyToggle);
          break;
        case 'git-toggle':
          runAction(btn, 'git-toggle', doGitToggle);
          break;
        case 'hosts-toggle':
          runAction(btn, 'hosts-toggle', doHostsToggle);
          break;
        case 'hosts-remove':
          runAction(btn, 'hosts-remove', doHostsRemove);
          break;
        case 'hosts-restore': {
          const sel = $('#hosts-backup-select');
          const name = sel ? sel.value : '';
          if (!name) { toast('没有可恢复的备份', '', 'info'); break; }
          runAction(btn, 'hosts-restore', () => doHostsRestore(name));
          break;
        }
        case 'convert':
          runAction(btn, 'convert', doConvert);
          break;
        case 'download-input':
          runAction(btn, 'download-input', doDownloadInput);
          break;
        case 'download-link':
          runAction(btn, 'download-link', () => doDownloadLink(btn.dataset.index));
          break;
        case 'cancel-download':
          runAction(btn, 'cancel-download', () => doCancelDownload(btn.dataset.id));
          break;
        case 'retry-download':
          runAction(btn, 'retry-download', () => doRetryDownload(btn.dataset.id));
          break;
        case 'remove-download':
          runAction(btn, 'remove-download', () => doRemoveDownload(btn.dataset.id));
          break;
        case 'open-data':
          doOpenFolder('data');
          break;
        case 'open-downloads':
          doOpenFolder('downloads');
          break;
        case 'quit':
          doQuit();
          break;
        case 'update-check':
          runAction(btn, 'update-check', doUpdateCheck);
          break;
        case 'update-apply':
          runAction(btn, 'update-apply', doUpdateApply);
          break;
        case 'update-restart':
          runAction(btn, 'update-restart', doUpdateRestart);
          break;
        case 'copy-proxy': {
          if (!state.data) break;
          const addr = state.data.proxy.running ? state.data.proxy.addr : `127.0.0.1:${state.data.settings.proxyPort}`;
          copyText(addr, '已复制代理地址', addr);
          break;
        }
        case 'copy-pac': {
          if (!state.data) break;
          const url = `http://127.0.0.1:${state.data.settings.proxyPort}/pac`;
          copyText(url, '已复制 PAC 地址', url);
          break;
        }
        case 'copy-git-url': {
          if (!state.data) break;
          const url = proxyURLForPort(state.data);
          copyText(url, '已复制 Git 代理地址', url);
          break;
        }
        case 'copy-hosts-path': {
          if (!state.data) break;
          const path = state.data.hosts.path;
          copyText(path, '已复制 Hosts 路径', path);
          break;
        }
        case 'copy-link': {
          const c = state.convert;
          const cand = c && c.candidates && c.candidates[Number(btn.dataset.index)];
          if (cand) copyText(cand.url, '已复制加速链接', cand.url);
          break;
        }
        default:
          break;
      }
    });

    const form = $('#settings-form');
    if (form) {
      form.addEventListener('submit', (event) => {
        event.preventDefault();
        saveSettings();
      });
    }
    ['#setting-port', '#setting-auto', '#setting-mirrors'].forEach((sel) => {
      const el = $(sel);
      if (!el) return;
      const markDirty = () => { state.settingsDirty = true; };
      el.addEventListener('input', markDirty);
      el.addEventListener('change', markDirty);
    });

    const backupSelect = $('#hosts-backup-select');
    if (backupSelect) {
      backupSelect.addEventListener('change', () => { state.backupSelection = backupSelect.value; });
    }

    const convertInput = $('#convert-input');
    if (convertInput) {
      convertInput.addEventListener('input', () => {
        if (state.convertError) {
          state.convertError = '';
          renderConvert();
        }
      });
      convertInput.addEventListener('keydown', (event) => {
        if (event.key === 'Enter') {
          event.preventDefault();
          const btn = $('#btn-convert');
          if (btn && !btn.disabled) btn.click();
        }
      });
    }

    document.addEventListener('visibilitychange', () => {
      if (!document.hidden) refreshState();
    });
  }

  async function init() {
    bindEvents();
    try {
      const saved = localStorage.getItem('gg-convert-input');
      if (saved && $('#convert-input')) $('#convert-input').value = saved;
    } catch (_) { /* ignore */ }
    await refreshState();
    setTimeout(pollLoop, 400);
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', init);
  } else {
    init();
  }
})();
