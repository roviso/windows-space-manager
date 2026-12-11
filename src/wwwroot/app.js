/* Space Manager for Windows: zero-dependency, XSS-safe DOM (no innerHTML with data). */
(() => {
	'use strict';
	const $ = (id) => document.getElementById(id);
	const S = {
		cfg: null, drives: [], view: 'cleanup', path: null,
		list: null, tree: null, insights: null, audit: null, recycle: null, dupes: null,
		jobs: [], jobState: {}, sel: new Map(), sort: { k: 'size', d: -1 }, filter: '', limit: 400,
		cleanupFilter: 'all', appsFilter: '', loading: false, err: null,
	};
	const PATH_VIEWS = new Set(['explore', 'files', 'types', 'bloat', 'dupes']);
	const VIEWS = [
		['cleanup', 'Clean up', 'sparkle'], ['explore', 'Explore', 'grid'], ['files', 'Largest files', 'file'],
		['types', 'Types & age', 'pie'], ['bloat', 'Dev bloat', 'box'], ['dupes', 'Duplicates', 'copy'],
		['recycle', 'Recycle Bin', 'trash'], ['apps', 'Apps', 'apps'],
	];

	/* ------------------------------------------------------------ dom helpers */
	function h(tag, props, ...kids) {
		const el = document.createElement(tag);
		if (props) for (const [k, v] of Object.entries(props)) {
			if (v == null || v === false) continue;
			if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
			else if (k === 'class') el.className = v;
			else if (k === 'style') el.style.cssText = v;
			else if (k === 'value') el.value = v;
			else if (k === 'checked') el.checked = !!v;
			else el.setAttribute(k, v === true ? '' : v);
		}
		for (const kid of kids.flat(Infinity)) if (kid != null && kid !== false) el.append(kid instanceof Node ? kid : String(kid));
		return el;
	}
	const ICONS = {
		folder: 'M3 7.5A1.5 1.5 0 0 1 4.5 6H9l2 2h8.5A1.5 1.5 0 0 1 21 9.5v8a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 17.5z',
		file: 'M7 3h7l4 4v14H7z M14 3v4h4',
		trash: 'M4 7h16 M10 11v6 M14 11v6 M6 7l1 13h10l1-13 M9 7V4h6v3',
		up: 'M12 19V5 M6 11l6-6 6 6',
		grid: 'M4 4h7v9H4z M13 4h7v5h-7z M13 11h7v9h-7z M4 15h7v5H4z',
		sparkle: 'M12 3v4 M12 17v4 M3 12h4 M17 12h4 M6 6l2.5 2.5 M15.5 15.5 18 18 M6 18l2.5-2.5 M15.5 8.5 18 6',
		pie: 'M12 3a9 9 0 1 0 9 9h-9z M14.5 3.3a9 9 0 0 1 6.2 6.2h-6.2z',
		box: 'M3 7l9-4 9 4-9 4z M3 7v10l9 4 9-4V7 M12 11v10',
		copy: 'M8 8h12v12H8z M16 8V4H4v12h4',
		apps: 'M4 4h6v6H4z M14 4h6v6h-6z M4 14h6v6H4z M14 14h6v6h-6z',
		bolt: 'M13 3 5 14h6l-1 7 8-11h-6z',
		shield: 'M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6z',
		open: 'M14 4h6v6 M20 4l-9 9 M18 14v6H4V6h6',
		x: 'M6 6l12 12 M18 6 6 18',
		sun: 'M12 3v2 M12 19v2 M3 12h2 M19 12h2 M5.6 5.6 7 7 M17 17l1.4 1.4 M5.6 18.4 7 17 M17 7l1.4-1.4 M12 8a4 4 0 1 0 0 8 4 4 0 0 0 0-8z',
		moon: 'M20 14.5A8 8 0 0 1 9.5 4 8 8 0 1 0 20 14.5z',
		scan: 'M4 12a8 8 0 0 1 14-5.3 M20 12a8 8 0 0 1-14 5.3 M18 3v4h-4 M6 21v-4h4',
		restore: 'M4 10h11a5 5 0 0 1 0 10H9 M8 6 4 10l4 4',
		term: 'M4 5h16v14H4z M8 10l3 2-3 2 M13 15h3',
		cloud: 'M7 18a4 4 0 0 1-.6-8A6 6 0 0 1 18 9a4.5 4.5 0 0 1-.5 9z',
		check: 'M5 12l4 4 10-10',
	};
	function icon(name) {
		const s = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
		s.setAttribute('viewBox', '0 0 24 24'); s.setAttribute('class', 'i'); s.setAttribute('aria-hidden', 'true');
		const p = document.createElementNS('http://www.w3.org/2000/svg', 'path');
		p.setAttribute('d', ICONS[name] || ICONS.file); s.append(p);
		return s;
	}
	const fill = (el, ...nodes) => el.replaceChildren(...nodes.flat(Infinity).filter((n) => n != null && n !== false));

	/* ------------------------------------------------------------ format */
	const UNITS = ['B', 'KB', 'MB', 'GB', 'TB', 'PB'];
	function split(n) {
		if (n == null || isNaN(n)) return ['—', ''];
		if (n < 1024) return [String(n), 'B'];
		let i = 0, v = n;
		while (v >= 1024 && i < UNITS.length - 1) { v /= 1024; i++; }
		return [v.toFixed(v >= 100 ? 0 : v >= 10 ? 1 : 2), UNITS[i]];
	}
	const bytes = (n) => n == null ? '—' : split(n).join(' ');
	const num = (n) => n == null ? '—' : Number(n).toLocaleString('en-US');
	const pct = (a, b) => b > 0 ? (a / b) * 100 : 0;
	function ago(sec) {
		if (!sec) return '—';
		const d = (Date.now() / 1000 - sec) / 86400;
		if (d < 1) return 'today';
		if (d < 2) return 'yesterday';
		if (d < 60) return Math.floor(d) + ' days ago';
		if (d < 730) return Math.floor(d / 30.4) + ' months ago';
		return (d / 365).toFixed(1) + ' years ago';
	}
	const secs = (s) => s < 10 ? s.toFixed(2) + ' s' : s < 120 ? s.toFixed(1) + ' s' : Math.floor(s / 60) + ' min ' + Math.round(s % 60) + ' s';
	const tail = (p) => (p || '').replace(/\\$/, '').split('\\').pop() || p;

	/* ------------------------------------------------------------ api */
	async function api(url, opt = {}, retried) {
		const res = await fetch(url, {
			method: opt.method || 'GET',
			headers: { 'Content-Type': 'application/json', 'X-SM-Token': S.cfg ? S.cfg.token : '' },
			body: opt.body ? JSON.stringify(opt.body) : undefined,
		});
		let data = null;
		try { data = await res.json(); } catch { /* empty body */ }
		if (res.status === 403 && !retried) { S.cfg = await (await fetch('/api/config')).json(); return api(url, opt, true); }
		if (!res.ok) throw new Error((data && data.error) || res.status + ' ' + res.statusText);
		return data;
	}
	const post = (url, body) => api(url, { method: 'POST', body: body || {} });
	const q = (p) => encodeURIComponent(p);

	function toast(msg, kind) {
		const t = h('div', { class: 'toast' + (kind ? ' ' + kind : '') }, msg);
		$('toasts').append(t);
		setTimeout(() => t.remove(), kind === 'error' ? 6500 : 3800);
	}
	const fail = (e) => toast(e.message || String(e), 'error');
	async function copy(text) {
		try { await navigator.clipboard.writeText(text); toast('Copied: ' + text); } catch { toast('Copy failed', 'error'); }
	}
	const reveal = (path) => post('/api/reveal', { path }).catch(fail);

	/* ------------------------------------------------------------ tooltip */
	function tipOn(ev, title, lines) {
		const t = $('tip');
		fill(t, h('b', null, title), ...lines.map((l) => h('div', { class: 'm' }, l)));
		t.classList.add('on');
		const x = Math.min(ev.clientX + 14, innerWidth - t.offsetWidth - 10), y = Math.min(ev.clientY + 16, innerHeight - t.offsetHeight - 10);
		t.style.left = x + 'px'; t.style.top = y + 'px';
	}
	const tipOff = () => $('tip').classList.remove('on');
	const withTip = (el, title, lines) => { el.addEventListener('mousemove', (e) => tipOn(e, title, lines())); el.addEventListener('mouseleave', tipOff); return el; };

	/* ------------------------------------------------------------ routing */
	function readHash() {
		const p = new URLSearchParams(location.hash.slice(1));
		return { view: p.get('view'), path: p.get('path') };
	}
	function writeHash() {
		const p = new URLSearchParams({ view: S.view });
		if (S.path) p.set('path', S.path);
		history.replaceState(null, '', '#' + p);
	}
	function go(view, path) {
		if (view) S.view = view;
		if (path != null && path !== S.path) { S.path = path; S.sel.clear(); S.filter = ''; S.limit = 400; }
		writeHash();
		$('main').scrollTop = 0;
		load();
	}
	const parentOf = (p) => { if (/^[A-Za-z]:\\?$/.test(p)) return p; const x = p.replace(/\\[^\\]+\\?$/, ''); return /^[A-Za-z]:$/.test(x) ? x + '\\' : x; };

	/* ------------------------------------------------------------ data loading */
	let loadSeq = 0;
	async function load() {
		const seq = ++loadSeq;
		S.loading = true; S.err = null;
		renderAll();
		try {
			const v = S.view;
			if (PATH_VIEWS.has(v)) {
				S.list = await api('/api/list?path=' + q(S.path));
				S.path = S.list.path;
				if (S.list.indexed) {
					if (v === 'explore') S.tree = await api('/api/tree?path=' + q(S.path));
					if (v === 'files' || v === 'types' || v === 'bloat') S.insights = await api('/api/insights?path=' + q(S.path));
					if (v === 'dupes') S.dupes = await api('/api/dupes?path=' + q(S.path));
				}
				writeHash();
			} else if (v === 'cleanup' || v === 'apps') {
				S.audit = await api('/api/audit');
			} else if (v === 'recycle') {
				S.recycle = await api('/api/recycle');
			}
		} catch (e) { if (seq === loadSeq) S.err = e.message; }
		if (seq !== loadSeq) return;
		S.loading = false;
		renderAll();
	}
	async function loadDrives() {
		try { S.drives = await api('/api/drives'); } catch (e) { /* keep old */ }
		renderRail();
	}

	/* ------------------------------------------------------------ render: shell */
	function renderAll() { renderRail(); renderTop(); renderHero(); renderView(); }

	function renderRail() {
		fill($('drives'), S.drives.map((d, i) => {
			const used = d.total - d.free;
			const on = S.path && S.path.toUpperCase().startsWith(d.name.toUpperCase()) && PATH_VIEWS.has(S.view);
			const hot = d.free / d.total < 0.1;
			return h('button', { class: 'drive' + (on ? ' on' : ''), type: 'button', onclick: () => go(S.view === 'cleanup' || !PATH_VIEWS.has(S.view) ? 'explore' : S.view, d.name) },
				h('div', { class: 'drive-top' }, h('span', { class: 'drive-letter' }, d.name.replace('\\', '')), h('span', { class: 'drive-label' }, d.label || d.type), h('span', { class: 'tiny dim mono' }, d.fs)),
				h('div', { class: 'drive-bar', role: 'img', 'aria-label': `${bytes(used)} used of ${bytes(d.total)}` },
					h('i', { class: hot ? 'hot' : (d.index ? 'idx' : ''), style: `width:${pct(used, d.total)}%;animation-delay:${i * 80}ms` })),
				h('div', { class: 'drive-meta' }, h('span', null, h('b', { class: 'mono' }, bytes(d.free)), ' free'), h('span', { class: 'mono' }, bytes(d.total))));
		}));

		const admin = S.cfg && S.cfg.admin;
		fill($('engine'),
			h('div', { class: 'engine-head' }, h('span', { class: 'dot ' + (admin ? 'live' : 'warm') }), admin ? 'MFT turbo engine' : 'Parallel walk engine'),
			h('div', null, admin
				? 'Reads the NTFS Master File Table directly. Whole drives index in seconds; every folder after that is instant.'
				: 'Fast multi-threaded folder walk. Run as administrator to read the NTFS Master File Table directly instead.'),
			admin ? null : h('button', { class: 'btn sm primary', type: 'button', onclick: elevate }, icon('bolt'), 'Relaunch as admin'));

		const counts = {
			recycle: S.recycle ? S.recycle.count : null,
			apps: S.audit && S.audit.apps ? S.audit.apps.length : null,
		};
		fill($('nav'), VIEWS.map(([k, label, ic]) => h('button', {
			type: 'button', 'aria-current': S.view === k ? 'page' : null,
			onclick: () => go(k, PATH_VIEWS.has(k) && !S.path ? defaultPath() : null),
		}, icon(ic), label, counts[k] != null ? h('span', { class: 'badge' }, num(counts[k])) : null)));

		const th = document.documentElement.dataset.theme;
		fill($('theme'), icon(th === 'dark' ? 'sun' : 'moon'));
		if (S.cfg) { $('ver').textContent = 'v' + S.cfg.version + ' · ' + S.cfg.cores + ' threads'; $('brandSub').textContent = 'Windows · ' + S.cfg.machine; }
	}

	function renderTop() {
		const inp = $('path');
		if (document.activeElement !== inp) inp.value = PATH_VIEWS.has(S.view) ? (S.path || '') : '';
		fill($('up'), icon('up'));
		if (S.cfg) fill($('quick'), S.cfg.quick.map((x) => h('button', { class: 'chip-btn', type: 'button', onclick: () => go(PATH_VIEWS.has(S.view) ? S.view : 'explore', x.path) }, x.label)));
		const running = S.jobs.filter((j) => j.status === 'running');
		const pill = $('jobsBtn');
		pill.classList.toggle('busy', running.length > 0);
		fill(pill, running.length ? h('span', { class: 'spinner' }) : icon('check'), running.length ? running[0].title + (running.length > 1 ? ` +${running.length - 1}` : '') : 'Idle');

		const c = $('crumbs');
		if (!PATH_VIEWS.has(S.view) || !S.path) { c.replaceChildren(); return; }
		const parts = S.path.replace(/\\$/, '').split('\\');
		const nodes = [];
		parts.forEach((p, i) => {
			const target = i === 0 ? p + '\\' : parts.slice(0, i + 1).join('\\');
			if (i) nodes.push(h('span', { class: 'sep' }, '›'));
			nodes.push(h('button', { type: 'button', onclick: () => go(null, target) }, i === 0 ? p + '\\' : p));
		});
		fill(c, nodes);
	}

	/* ------------------------------------------------------------ hero */
	const heroAnim = { from: 0, to: 0 };
	function bigNumber(n, kicker, lineNodes, actions, extra) {
		const [val, unit] = split(n);
		const valEl = h('span', { class: 'num' }, val);
		// count-up from the previous value
		if (n != null && heroAnim.to !== n) {
			const from = heroAnim.to || 0, start = performance.now(), dur = 650;
			heroAnim.to = n;
			const step = (t) => {
				const k = Math.min(1, (t - start) / dur), e = 1 - Math.pow(1 - k, 3);
				const cur = split(from + (n - from) * e);
				valEl.textContent = cur[1] === unit ? cur[0] : val;
				if (k < 1 && valEl.isConnected) requestAnimationFrame(step); else valEl.textContent = val;
			};
			requestAnimationFrame(step);
		}
		return [
			h('div', null,
				h('div', { class: 'hero-kicker' }, kicker),
				h('div', { class: 'hero-big' }, valEl, h('span', { class: 'unit' }, unit)),
				h('div', { class: 'hero-line' }, lineNodes)),
			h('div', { class: 'hero-actions' }, actions),
			extra,
		];
	}

	function scanJobFor(path) {
		return S.jobs.find((j) => j.kind === 'scan' && j.status === 'running' && (!path || j.title.includes(path.slice(0, 2))));
	}
	function scanBar(job) {
		if (!job) return null;
		const el = Math.max(0.1, Date.now() / 1000 - job.start);
		const det = job.total > 0;
		return h('div', { class: 'scanbar' },
			h('div', { class: 'track' }, h('div', { class: 'fill' + (det ? '' : ' indet'), style: `width:${det ? pct(job.done, job.total) : 35}%` })),
			h('div', { class: 'scanstats' },
				job.files ? h('span', null, h('b', null, num(job.files)), ' files') : null,
				job.files ? h('span', null, h('b', null, num(Math.round(job.files / el))), ' files/s') : null,
				!job.files && det ? h('span', null, h('b', null, num(job.done) + ' / ' + num(job.total))) : null,
				job.bytes ? h('span', null, h('b', null, bytes(job.bytes))) : null,
				h('span', null, h('b', { class: 'stopwatch' }, el.toFixed(1) + ' s')),
				h('span', { class: 'dim' }, job.phase || '')));
	}

	function renderHero() {
		const hero = $('hero');
		const v = S.view;
		if (PATH_VIEWS.has(v)) {
			const L = S.list;
			const job = scanJobFor(S.path);
			if (!L) { fill(hero, h('div', null, h('div', { class: 'sk', style: 'height:16px;width:140px;margin-bottom:12px' }), h('div', { class: 'sk', style: 'height:52px;width:280px' })), job ? scanBar(job) : null); return; }
			const drive = S.drives.find((d) => L.path.toUpperCase().startsWith(d.name.toUpperCase()));
			const line = [];
			if (L.indexed) {
				line.push(h('span', null, h('b', null, num(L.files)), ' files'));
				if (drive) line.push(h('span', null, h('b', null, pct(L.size, drive.total - drive.free).toFixed(1) + '%'), ` of ${drive.name.slice(0, 2)} used space`));
				if (L.logical > L.size * 1.05) line.push(h('span', null, h('b', null, bytes(L.logical)), ' logical (compressed/cloud files)'));
				const ix = L.index;
				line.push(h('span', { class: 'dim' }, `Indexed ${num(ix.files)} files in `, h('b', { class: 'stopwatch' }, secs(ix.seconds)), ` · ${ix.engine === 'mft' ? 'MFT turbo' : 'parallel walk'} · ${ago(ix.at)}`, ix.errors ? ` · ${num(ix.errors)} unreadable` : ''));
			} else line.push(h('span', null, 'Not indexed yet. Sizes of sub-folders appear after a scan.'));
			fill(hero, bigNumber(L.indexed ? L.size : null, [tail(L.path) || L.path, L.indexed ? null : h('span', { class: 'risk review' }, 'not scanned')], line, [
				h('button', { class: 'btn ' + (L.indexed ? '' : 'primary'), type: 'button', disabled: !!job, onclick: () => scan(S.path) }, icon('scan'), L.indexed ? 'Rescan' : scanLabel(S.path)),
				h('button', { class: 'btn ghost', type: 'button', onclick: () => reveal(S.path) }, icon('open'), 'Open in Explorer'),
			], scanBar(job)));
			return;
		}
		if (v === 'cleanup') {
			const A = S.audit && !S.audit.none ? S.audit : null;
			const job = S.jobs.find((j) => j.kind === 'audit' && j.status === 'running');
			fill(hero, bigNumber(A ? A.summary.safe : null, 'Safe to clear right now', A ? [
				h('span', null, h('b', null, bytes(A.summary.review)), ' to review'),
				h('span', null, h('b', null, bytes(A.summary.careful)), ' handle with care'),
				h('span', { class: 'dim' }, `Audited ${A.culprits.length} locations in `, h('b', { class: 'stopwatch' }, secs(A.seconds)), ' · ' + ago(A.at)),
			] : [h('span', null, job ? 'Auditing known space hogs…' : 'No audit yet.')], [
				h('button', { class: 'btn', type: 'button', disabled: !!job, onclick: runAudit }, icon('scan'), 'Re-audit'),
				h('button', { class: 'btn ghost', type: 'button', onclick: () => post('/api/open-settings', { page: 'storagesense' }).catch(fail) }, icon('open'), 'Storage settings'),
			], job ? scanBar(job) : null));
			return;
		}
		if (v === 'recycle') {
			const R = S.recycle;
			fill(hero, bigNumber(R ? R.total : null, 'Waiting in the Recycle Bin', R ? [
				h('span', null, h('b', null, num(R.count)), ' items still using disk space'),
				h('span', { class: 'dim' }, 'Space only returns to the drive after emptying.'),
			] : [], [
				h('button', { class: 'btn danger', type: 'button', disabled: !R || !R.count, onclick: emptyBin }, icon('trash'), 'Empty Recycle Bin'),
				h('button', { class: 'btn ghost', type: 'button', onclick: () => post('/api/open-settings', { page: 'recyclebin' }).catch(fail) }, icon('open'), 'Open in Explorer'),
			]));
			return;
		}
		if (v === 'apps') {
			const apps = S.audit && S.audit.apps ? S.audit.apps : null;
			fill(hero, bigNumber(apps ? apps.reduce((a, x) => a + (x.size || 0), 0) : null, 'Installed programs', apps ? [
				h('span', null, h('b', null, num(apps.length)), ' programs'),
				h('span', null, h('b', null, num(apps.filter((a) => a.measured).length)), ' measured on disk, the rest use the size the installer reported'),
			] : [], [
				h('button', { class: 'btn ghost', type: 'button', onclick: () => post('/api/open-settings', { page: 'appsfeatures' }).catch(fail) }, icon('open'), 'Settings › Apps'),
			]));
		}
	}

	/* ------------------------------------------------------------ views */
	function renderView() {
		const el = $('view');
		if (S.err) { fill(el, emptyState('Something went wrong', S.err, [h('button', { class: 'btn', type: 'button', onclick: load }, icon('scan'), 'Try again')])); return; }
		const fn = { cleanup: viewCleanup, explore: viewExplore, files: viewFiles, types: viewTypes, bloat: viewBloat, dupes: viewDupes, recycle: viewRecycle, apps: viewApps }[S.view];
		fill(el, fn(), selbar());
		if (S.view === 'explore') drawTreemap();
	}
	const skeleton = (n = 7) => h('div', null, Array.from({ length: n }, (_, i) => h('div', { class: 'sk sk-row', style: `opacity:${1 - i * 0.11}` })));
	const emptyState = (title, text, btns) => h('div', { class: 'empty' }, h('h3', null, title), h('p', null, text), btns ? h('div', { class: 'row-btns' }, btns) : null);
	const sectionHead = (title, text, right) => h('div', { class: 'section-head' }, h('div', { class: 'grow' }, h('h2', null, title), text ? h('p', null, text) : null), right);
	const riskChip = (level) => h('span', { class: 'risk ' + level }, { safe: 'Safe', review: 'Review', careful: 'Careful', blocked: 'Protected', normal: '' }[level] || level);

	function needIndex() {
		if (S.loading && !S.list) return skeleton();
		if (S.list && S.list.indexed) return null;
		const admin = S.cfg && S.cfg.admin;
		return emptyState('This folder has not been scanned yet',
			admin ? 'Indexing reads the whole drive\'s Master File Table at once. Typical drives finish in 2–10 seconds, and every folder is instant afterwards.'
				: 'The parallel walker sizes every sub-folder of this location. Relaunch as administrator to index entire drives from the Master File Table in seconds instead.',
			[h('button', { class: 'btn primary', type: 'button', disabled: !!scanJobFor(S.path), onclick: () => scan(S.path) }, icon('scan'), scanLabel(S.path)),
				admin ? null : h('button', { class: 'btn', type: 'button', onclick: elevate }, icon('bolt'), 'Relaunch as admin')]);
	}
	function scanLabel(path) {
		const d = S.drives.find((x) => path && path.toUpperCase().startsWith(x.name.toUpperCase()));
		return d && d.mft ? `Index ${d.name.slice(0, 2)} (MFT)` : 'Scan this folder';
	}

	/* ---- selection ---- */
	function toggleSel(path, size, on) {
		if (on) S.sel.set(path, size || 0); else S.sel.delete(path);
		const bar = $('view').querySelector('.selbar');
		const fresh = selbar();
		if (bar && fresh) bar.replaceWith(fresh); else if (bar) bar.remove(); else if (fresh) $('view').append(fresh);
	}
	function selbar() {
		if (!S.sel.size) return null;
		const total = [...S.sel.values()].reduce((a, b) => a + b, 0);
		const paths = [...S.sel.keys()];
		return h('div', { class: 'selbar' },
			h('span', null, h('b', { class: 'mono' }, num(S.sel.size)), ' selected · ', h('b', { class: 'mono' }, bytes(total))),
			h('button', { class: 'btn sm primary', type: 'button', onclick: () => openDelete(paths, false) }, icon('trash'), 'Move to Recycle Bin'),
			h('button', { class: 'btn sm ghost', type: 'button', onclick: () => openDelete(paths, true) }, 'Delete permanently'),
			h('button', { class: 'btn sm ghost', type: 'button', onclick: () => { S.sel.clear(); renderView(); } }, 'Clear'));
	}
	const cbx = (path, size, risk) => h('input', {
		type: 'checkbox', class: 'cbx', 'aria-label': 'Select ' + path, checked: S.sel.has(path), disabled: risk === 'blocked',
		onchange: (e) => toggleSel(path, size, e.target.checked),
	});

	/* ---- clean up ---- */
	function viewCleanup() {
		const A = S.audit && !S.audit.none ? S.audit : null;
		if (!A) return S.loading || S.jobs.some((j) => j.kind === 'audit' && j.status === 'running') ? skeleton() : emptyState('No audit yet', 'The audit measures 34 well-known Windows space hogs: temp folders, update caches, crash dumps, browser and developer caches, Docker/WSL disks and more.', [h('button', { class: 'btn primary', type: 'button', onclick: runAudit }, icon('scan'), 'Run audit')]);
		const list = A.culprits.filter((c) => c.size > 0 && (S.cleanupFilter === 'all' || c.safety === S.cleanupFilter));
		const max = Math.max(1, ...list.map((c) => c.size));
		const seg = (k, l) => h('button', { class: 'seg-btn', type: 'button', 'aria-pressed': String(S.cleanupFilter === k), onclick: () => { S.cleanupFilter = k; renderView(); } }, l);
		const recyc = A.culprits.find((c) => c.id === 'recycle');
		const bulk = A.culprits.filter((c) => c.safety === 'safe' && c.size > 0 && c.action && c.action.bulk);
		const cleaning = S.jobs.find((j) => j.kind === 'clean' && j.status === 'running');
		return [
			h('div', { class: 'strip' },
				h('div', null, h('span', { class: 'k' }, h('span', { class: 'dot live' }), 'Safe to clear'), h('span', { class: 'v' }, bytes(A.summary.safe)),
					bulk.length ? h('button', { class: 'btn sm primary', type: 'button', style: 'justify-self:start;margin-top:4px', disabled: !!cleaning, onclick: () => openCleanAll(bulk) },
						icon('sparkle'), cleaning ? 'Cleaning…' : `Clean ${bulk.length} safe items · ${bytes(bulk.reduce((a, c) => a + c.size, 0))}`)
						: h('span', { class: 'tiny dim' }, 'Caches, temp files and dumps that regenerate')),
				h('div', null, h('span', { class: 'k' }, h('span', { class: 'dot warm' }), 'Review first'), h('span', { class: 'v' }, bytes(A.summary.review))),
				h('div', null, h('span', { class: 'k' }, h('span', { class: 'dot', style: 'background:var(--careful)' }), 'Careful'), h('span', { class: 'v' }, bytes(A.summary.careful))),
				h('div', null, h('span', { class: 'k' }, icon('trash'), 'Recycle Bin'), h('span', { class: 'v' }, bytes(recyc ? recyc.size : 0)))),
			h('div', null,
				sectionHead('Known space hogs', 'Measured on this PC, largest first. Clean runs the official cleanup for that item; Browse lets you pick files yourself.',
					h('div', { class: 'tabs-inline' }, seg('all', 'All'), seg('safe', 'Safe'), seg('review', 'Review'), seg('careful', 'Careful'))),
				h('div', { class: 'panel rows' }, list.length ? list.map((c, i) => h('div', { class: 'row cul-row', style: `--i:${i}` },
					h('div', { class: 'name' },
						h('span', null,
							h('span', { class: 'title' }, c.name),
							h('span', { class: 'sub wrap' }, c.desc, c.tip ? ' ' + c.tip : ''),
							c.cmd ? h('span', { class: 'sub', style: 'margin-top:5px' }, h('code', { class: 'cmd', title: 'Click to copy', onclick: () => copy(c.cmd) }, c.cmd)) : null)),
					h('div', { class: 'bar' }, h('i', { class: c.safety, style: `width:${pct(c.size, max)}%;--i:${i}` })),
					h('div', { class: 'size' }, bytes(c.size)),
					h('div', null, riskChip(c.safety)),
					h('div', { class: 'acts' },
						cleanBtn(c, cleaning),
						c.id === 'recycle' ? h('button', { class: 'icon-btn', type: 'button', title: 'Open the Recycle Bin view', 'aria-label': 'Open the Recycle Bin view', onclick: () => go('recycle') }, icon('trash')) :
							c.paths.length ? h('button', { class: 'icon-btn', type: 'button', title: 'Browse in Space Manager', 'aria-label': 'Browse ' + c.name, onclick: () => go('explore', c.path) }, icon('folder')) : null,
						c.paths.length ? h('button', { class: 'icon-btn', type: 'button', title: 'Open in Explorer', 'aria-label': 'Open in Explorer', onclick: () => reveal(c.path) }, icon('open')) : null)))
					: h('div', { class: 'row' }, h('span', { class: 'muted' }, 'Nothing in this group.')))),
			installersSection(A),
		];
	}
	function installersSection(A) {
		if (!A.installers || !A.installers.length) return null;
		const total = A.installers.reduce((a, x) => a + x.size, 0);
		const max = A.installers[0].size;
		return h('div', null,
			sectionHead('Old installers & archives in Downloads', `${num(A.installers.length)} files, ${bytes(total)}. Setup files are rarely needed after installing.`),
			h('div', { class: 'panel rows' }, A.installers.slice(0, 60).map((f, i) => h('div', { class: 'row file-row', style: `--i:${i}` },
				cbx(f.path, f.size, 'normal'),
				h('div', { class: 'name' }, h('span', { class: 'tile-icon' }, icon('file')), h('span', null, h('span', { class: 'title' }, f.name), h('span', { class: 'sub' }, f.path))),
				h('div', { class: 'bar' }, h('i', { style: `width:${pct(f.size, max)}%;--i:${i}` })),
				h('div', { class: 'size' }, bytes(f.size)),
				h('div', { class: 'mono dim tiny' }, '.' + f.ext),
				h('div', { class: 'when dim tiny' }, ago(f.mtime)),
				h('div', { class: 'acts' }, h('button', { class: 'icon-btn', type: 'button', 'aria-label': 'Show in Explorer', onclick: () => reveal(f.path) }, icon('open')))))));
	}

	/* ---- explore ---- */
	function viewExplore() {
		const L = S.list;
		if (!L) return skeleton();
		const parts = [];
		const gate = needIndex();
		if (gate) parts.push(gate);
		else parts.push(h('div', null,
			h('div', { class: 'tm', id: 'tm', role: 'img', 'aria-label': 'Treemap of ' + L.path }),
			legend()));
		parts.push(entriesPanel(L));
		return parts;
	}
	function entriesPanel(L) {
		const f = S.filter.toLowerCase();
		let rows = L.entries.filter((e) => !f || e.name.toLowerCase().includes(f));
		const k = S.sort.k, d = S.sort.d;
		rows = rows.slice().sort((a, b) => {
			const x = a[k] ?? -1, y = b[k] ?? -1;
			return (typeof x === 'string' ? x.localeCompare(y) : x - y) * d;
		});
		const max = Math.max(1, ...rows.map((r) => r.size || 0));
		const total = L.size || rows.reduce((a, r) => a + (r.size || 0), 0);
		const sortBtn = (key, label, r) => h('button', { class: r ? 'r' : '', type: 'button', onclick: () => { S.sort = { k: key, d: S.sort.k === key ? -S.sort.d : (key === 'name' ? 1 : -1) }; renderView(); } },
			label, S.sort.k === key ? (S.sort.d < 0 ? ' ↓' : ' ↑') : '');
		const shown = rows.slice(0, S.limit);
		return h('div', { class: 'panel' },
			h('div', { class: 'toolbar' },
				h('input', { type: 'search', placeholder: 'Filter this folder…', 'aria-label': 'Filter by name', value: S.filter, oninput: (e) => { S.filter = e.target.value; const pos = e.target.selectionStart; renderView(); const i = $('view').querySelector('.toolbar input'); i.focus(); i.setSelectionRange(pos, pos); } }),
				h('span', { class: 'muted tiny' }, `${num(rows.length)} of ${num(L.count)} items`),
				L.count > L.entries.length ? h('span', { class: 'dim tiny' }, `(largest ${num(L.entries.length)} listed)`) : null),
			h('div', { class: 'list-head file-row' }, h('span'), sortBtn('name', 'Name'), h('span', null, 'Share'), sortBtn('size', 'Size', true), sortBtn('files', 'Files', true), sortBtn('mtime', 'Modified'), h('span')),
			h('div', { class: 'rows' }, shown.map((e, i) => entryRow(e, i, max, total)),
				rows.length > shown.length ? h('div', { class: 'row', style: 'justify-content:center' }, h('button', { class: 'btn sm', type: 'button', onclick: () => { S.limit += 600; renderView(); } }, `Show ${num(Math.min(600, rows.length - shown.length))} more`)) : null,
				!rows.length ? h('div', { class: 'row' }, h('span', { class: 'muted' }, S.filter ? 'No names match the filter.' : 'This folder is empty.')) : null));
	}
	function entryRow(e, i, max, total) {
		const open = () => e.dir ? go(null, e.path) : reveal(e.path);
		return h('div', { class: 'row file-row', style: `--i:${i}` },
			cbx(e.path, e.size, e.risk),
			h('div', { class: 'name' },
				h('span', { class: 'tile-icon' + (e.dir ? ' dir' : '') }, icon(e.cloud ? 'cloud' : e.dir ? 'folder' : 'file')),
				h('span', null,
					h('a', { class: 'title', href: '#', style: 'color:inherit;text-decoration:none', onclick: (ev) => { ev.preventDefault(); open(); } }, e.name),
					h('span', { class: 'sub' }, e.dir ? (e.files != null ? num(e.files) + ' files' : 'folder') : (e.cloud ? 'cloud-only placeholder' : e.logical > e.size * 1.5 && e.size ? `compressed · ${bytes(e.logical)} logical` : '')))),
			h('div', { class: 'bar', title: e.size != null ? pct(e.size, total).toFixed(1) + '% of this folder' : '' }, e.size != null ? h('i', { class: e.dir ? 'dir' : '', style: `width:${pct(e.size, max)}%;--i:${i}` }) : null),
			h('div', { class: 'size' }, e.size == null ? h('span', { class: 'dim' }, '—') : bytes(e.size)),
			h('div', { class: 'mono dim tiny', style: 'text-align:right' }, e.files == null ? '' : num(e.files)),
			h('div', { class: 'when dim tiny' }, ago(e.mtime)),
			h('div', { class: 'acts' }, riskChip(e.risk),
				h('button', { class: 'icon-btn', type: 'button', title: 'Show in Explorer', 'aria-label': 'Show in Explorer', onclick: () => reveal(e.path) }, icon('open')),
				e.risk !== 'blocked' ? h('button', { class: 'icon-btn', type: 'button', title: 'Move to Recycle Bin', 'aria-label': 'Move to Recycle Bin', onclick: () => openDelete([e.path], false) }, icon('trash')) : null));
	}

	/* ---- treemap ---- */
	const BRANCH = ['#4a6b94', '#3d8070', '#7a5a90', '#8c6b38', '#6c7f3a', '#8d4d5b', '#3a6e8c', '#7b6a58', '#5b6f9e', '#4f7d4f'];
	const CATS = [
		['Video', '#c0583a', 'mp4 mkv mov avi wmv webm m4v flv ts mts 3gp'],
		['Images', '#c79a2e', 'jpg jpeg png gif webp heic raw cr2 nef arw dng psd tif tiff bmp svg ico'],
		['Audio', '#9a6bb8', 'mp3 flac wav aac m4a ogg opus wma aiff'],
		['Archives & disks', '#5d9152', 'zip 7z rar tar gz tgz xz bz2 zst iso img vhd vhdx vmdk qcow2 cab wim esd'],
		['Programs', '#b3475f', 'exe msi dll sys msix appx msp ocx drv efi mui'],
		['Code & dev', '#3f8ea8', 'js mjs cjs ts tsx jsx py pyc pyd cs java class jar go rs c cpp h hpp json map node whl o obj pdb lib so a wasm ipynb'],
		['Documents', '#9c8a64', 'pdf doc docx xls xlsx ppt pptx txt md csv epub rtf odt'],
		['Data & caches', '#6e7480', 'db sqlite sqlite3 ldb log dat pak bin blob idx etl evtx tmp cache edb'],
	];
	const EXT2CAT = {};
	CATS.forEach(([name, color, exts]) => exts.split(' ').forEach((x) => { EXT2CAT[x] = color; }));
	const catColor = (name) => EXT2CAT[(name.match(/\.([^.]+)$/) || [])[1]?.toLowerCase()] || '#596070';
	function legend() {
		return h('div', { class: 'legend' },
			h('span', null, h('i', { style: 'background:linear-gradient(90deg,#4a6b94,#3d8070,#7a5a90)' }), 'Folders (one hue per branch)'),
			CATS.map(([n, c]) => h('span', null, h('i', { style: 'background:' + c }), n)));
	}
	function worst(row, s, side) {
		let mx = 0, mn = Infinity;
		for (const n of row) { if (n.a > mx) mx = n.a; if (n.a < mn) mn = n.a; }
		const s2 = s * s, w2 = side * side;
		return Math.max((w2 * mx) / s2, s2 / (w2 * mn));
	}
	function squarify(items, x, y, w, hgt) {
		const total = items.reduce((a, b) => a + b.size, 0);
		if (!total || w <= 0 || hgt <= 0) return [];
		const nodes = items.filter((i) => i.size > 0).map((i) => ({ item: i, a: (i.size / total) * w * hgt }));
		const out = [];
		let i = 0;
		while (i < nodes.length) {
			const side = Math.min(w, hgt);
			let row = [nodes[i]], sum = nodes[i].a, best = worst(row, sum, side);
			i++;
			while (i < nodes.length) {
				const s2 = sum + nodes[i].a, r2 = row.concat(nodes[i]), w2 = worst(r2, s2, side);
				if (w2 > best) break;
				row = r2; sum = s2; best = w2; i++;
			}
			const thick = sum / side;
			let off = 0;
			for (const n of row) {
				const len = n.a / thick;
				out.push(w >= hgt ? { item: n.item, x, y: y + off, w: thick, h: len } : { item: n.item, x: x + off, y, w: len, h: thick });
				off += len;
			}
			if (w >= hgt) { x += thick; w -= thick; } else { y += thick; hgt -= thick; }
		}
		return out;
	}
	function withRest(node) {
		const items = (node.kids || []).slice();
		if (node.rest > 0) items.push({ name: 'Smaller items', size: node.rest, other: true, path: node.path });
		return items;
	}
	function drawTreemap() {
		const el = $('tm');
		if (!el || !S.tree || S.tree.indexed === false) return;
		el.replaceChildren();
		const W = el.clientWidth, H = el.clientHeight;
		const total = S.tree.size;
		let n = 0;
		const tile = (it, x, y, w, hh, color, depth) => {
			const t = h('div', { class: 't', style: `left:${x}px;top:${y}px;width:${w}px;height:${hh}px;background:${color};--i:${n++}` },
				w > 54 && hh > 30 ? h('div', { class: 'lbl' }, it.name, h('small', null, bytes(it.size))) : null);
			if (it.dir) t.addEventListener('click', () => go(null, it.path));
			else if (!it.other) t.addEventListener('dblclick', () => reveal(it.path));
			return withTip(t, it.other ? 'Smaller items' : it.path, () => [bytes(it.size) + ' · ' + pct(it.size, total).toFixed(2) + '% of this folder', it.dir ? num(it.files) + ' files · click to open' : it.other ? 'below the listing cut-off' : 'double-click to show in Explorer']);
		};
		squarify(withRest(S.tree), 0, 0, W, H).forEach((r, i) => {
			const it = r.item, p = 1.5;
			const x = r.x + p, y = r.y + p, w = r.w - p * 2, hh = r.h - p * 2;
			if (w < 2 || hh < 2) return;
			const base = it.other ? '#3a3f47' : it.dir ? BRANCH[i % BRANCH.length] : catColor(it.name);
			const kids = it.dir ? withRest(it) : [];
			if (it.dir && kids.length && w > 80 && hh > 56) {
				const g = h('div', { class: 'grp', style: `left:${x}px;top:${y}px;width:${w}px;height:${hh}px;background:color-mix(in oklab, ${base} 45%, #0d0e10);--i:${i}` },
					h('div', { class: 'grp-h', onclick: () => go(null, it.path) }, it.name, h('span', { class: 's' }, bytes(it.size))));
				squarify(kids, 2, 20, w - 4, hh - 22).forEach((c, j) => {
					if (c.w < 3 || c.h < 3) return;
					const ci = c.item;
					const col = ci.other ? `color-mix(in oklab, ${base} 40%, #2a2e34)` : ci.dir ? `color-mix(in oklab, ${base}, white ${4 + (j % 5) * 3}%)` : `color-mix(in oklab, ${catColor(ci.name)} 80%, ${base})`;
					g.append(tile(ci, c.x + 1, c.y + 1, c.w - 2, c.h - 2, col, 2));
				});
				el.append(g);
			} else el.append(tile(it, x, y, w, hh, base, 1));
		});
		if (!el.children.length) el.append(h('div', { class: 'empty', style: 'border:0' }, h('p', null, 'Nothing to draw: this folder is empty.')));
	}

	/* ---- largest files ---- */
	function insightsGate() { return needIndex() || (!S.insights || S.insights.indexed === false ? skeleton() : null); }
	function viewFiles() {
		const g = insightsGate();
		if (g) return g;
		const files = S.insights.topFiles;
		if (!files.length) return emptyState('No large files here', 'Nothing in this folder is 50 MB or larger.');
		const max = files[0].size;
		return h('div', null,
			sectionHead('Largest files', `The ${num(files.length)} biggest files (50 MB+) anywhere under ${tail(S.path)}.`),
			h('div', { class: 'panel rows' }, files.slice(0, S.limit).map((f, i) => {
				const risk = riskOf(f.path);
				return h('div', { class: 'row file-row', style: `--i:${i}` },
					cbx(f.path, f.size, risk),
					h('div', { class: 'name' }, h('span', { class: 'tile-icon', style: `color:${catColor(f.name)}` }, icon(f.cloud ? 'cloud' : 'file')),
						h('span', null, h('span', { class: 'title' }, f.name), h('span', { class: 'sub' }, f.path))),
					h('div', { class: 'bar' }, h('i', { style: `width:${pct(f.size, max)}%;background:${catColor(f.name)};--i:${i}` })),
					h('div', { class: 'size' }, bytes(f.size)),
					h('div'),
					h('div', { class: 'when dim tiny' }, ago(f.mtime)),
					h('div', { class: 'acts' }, riskChip(risk), h('button', { class: 'icon-btn', type: 'button', 'aria-label': 'Show in Explorer', onclick: () => reveal(f.path) }, icon('open'))));
			})));
	}
	// Client-side mirror of the server's most common verdicts, for list display only; the server re-checks before deleting.
	function riskOf(p) {
		const s = p.toLowerCase();
		if (/^[a-z]:\\windows\\(?!temp\\|softwaredistribution\\download\\|minidump\\|logs\\)/.test(s)) return 'blocked';
		if (/^[a-z]:\\program files( \(x86\))?\\/.test(s) || /^[a-z]:\\programdata\\/.test(s)) return 'careful';
		if (/\\(node_modules|\.venv|__pycache__|\.next|\.gradle)(\\|$)/.test(s) || /\\appdata\\local\\temp\\/.test(s)) return 'safe';
		if (/\\appdata\\/.test(s)) return 'review';
		return 'normal';
	}

	/* ---- types & age ---- */
	function viewTypes() {
		const g = insightsGate();
		if (g) return g;
		const T = S.insights.types.slice(0, 24), A = S.insights.ages;
		const tmax = Math.max(1, ...T.map((t) => t.size)), amax = Math.max(1, ...A.map((a) => a.size));
		const total = A.reduce((a, b) => a + b.size, 0);
		const old = A.filter((a) => a.bucket >= 4).reduce((x, y) => x + y.size, 0);
		return h('div', { class: 'two' },
			h('div', null,
				sectionHead('Space by file type', 'Extensions ranked by space on disk.'),
				h('div', { class: 'panel rows' }, T.map((t, i) => h('div', { class: 'row simple-row', style: `--i:${i}` },
					h('div', { class: 'name' }, h('span', { class: 'tile-icon mono', style: `color:${catColor('x.' + t.ext)};font-size:10.5px;width:44px` }, t.ext === '(none)' ? '—' : '.' + t.ext.slice(0, 5)),
						h('span', null, h('span', { class: 'title' }, t.ext === '(none)' ? 'No extension' : '.' + t.ext), h('span', { class: 'sub' }, num(t.files) + ' files'))),
					h('div', { class: 'bar' }, h('i', { style: `width:${pct(t.size, tmax)}%;background:${catColor('x.' + t.ext)};--i:${i}` })),
					h('div', { class: 'size' }, bytes(t.size)),
					h('div', { class: 'dim tiny mono', style: 'text-align:right' }, pct(t.size, total).toFixed(1) + '%'),
					h('div'))))),
			h('div', null,
				sectionHead('Last modified', `${bytes(old)} (${pct(old, total).toFixed(0)}%) has not changed in over a year.`),
				h('div', { class: 'panel' }, h('div', { class: 'hist' }, A.map((a, i) => h('div', { class: 'col' + (a.bucket >= 4 ? ' old' : ''), style: `--i:${i}` },
					h('div', { class: 'v' }, bytes(a.size)),
					h('div', { class: 'well' }, h('i', { style: `height:${Math.max(2, pct(a.size, amax))}%;--i:${i}` })),
					h('div', { class: 'l' }, a.label, h('br'), h('span', { class: 'mono' }, num(a.files) + ' files')))))),
				h('p', { class: 'muted tiny', style: 'margin-top:10px' }, 'Old is not the same as unneeded: check the Largest files view for stale videos, ISOs and VM disks.')));
	}

	/* ---- dev bloat ---- */
	function viewBloat() {
		const g = insightsGate();
		if (g) return g;
		const B = S.insights.devBloat;
		if (!B.length) return emptyState('No dependency bloat found', 'No node_modules, .venv, __pycache__, .next, Rust target/ or .NET bin/obj folders over 1 MB under this folder.');
		const max = B[0].size, total = B.reduce((a, b) => a + b.size, 0);
		const stale = B.filter((b) => Date.now() / 1000 - b.mtime > 90 * 86400);
		return h('div', null,
			sectionHead('Regenerable dependency & build folders', `${num(B.length)} folders, ${bytes(total)}. Each one is rebuilt by npm install, pip install, cargo build or dotnet build.`,
				stale.length ? h('button', { class: 'btn sm', type: 'button', onclick: () => { stale.forEach((b) => S.sel.set(b.path, b.size)); renderView(); } }, icon('check'), `Select ${num(stale.length)} untouched for 90+ days`) : null),
			h('div', { class: 'panel rows' }, B.map((b, i) => h('div', { class: 'row file-row', style: `--i:${i}` },
				cbx(b.path, b.size, 'safe'),
				h('div', { class: 'name' }, h('span', { class: 'tile-icon dir' }, icon('box')), h('span', null, h('span', { class: 'title' }, b.path.split('\\').slice(-2, -1)[0] + ' › ' + b.name), h('span', { class: 'sub' }, b.path))),
				h('div', { class: 'bar' }, h('i', { class: 'safe', style: `width:${pct(b.size, max)}%;--i:${i}` })),
				h('div', { class: 'size' }, bytes(b.size)),
				h('div', { class: 'mono dim tiny', style: 'text-align:right' }, num(b.files)),
				h('div', { class: 'when dim tiny' }, ago(b.mtime)),
				h('div', { class: 'acts' }, h('button', { class: 'icon-btn', type: 'button', 'aria-label': 'Show in Explorer', onclick: () => reveal(b.path) }, icon('open')))))));
	}

	/* ---- duplicates ---- */
	function viewDupes() {
		const g = needIndex();
		if (g) return g;
		const D = S.dupes;
		const job = S.jobs.find((j) => j.kind === 'dupes' && j.status === 'running');
		const startBtn = h('button', { class: 'btn primary', type: 'button', disabled: !!job, onclick: findDupes }, icon('copy'), job ? 'Hashing…' : D && !D.none ? 'Search again' : 'Find duplicates');
		if (!D || D.none) return emptyState('Find duplicate files', 'Files of exactly the same size are grouped instantly from the index, then confirmed with a 64 KB fingerprint and a full SHA-256. Cloud-only files are skipped so nothing downloads.', [startBtn, job ? scanBar(job) : null]);
		if (!D.groups.length) return emptyState('No duplicates over 1 MB', `Checked ${num(D.candidates)} same-size files under ${tail(D.path)}.`, [startBtn]);
		const autoSel = () => { D.groups.forEach((gr) => gr.files.slice(1).forEach((f) => S.sel.set(f.path, gr.size))); renderView(); };
		return h('div', null,
			sectionHead('Duplicate files', `${num(D.groups.length)} groups. Removing the extra copies frees ${bytes(D.wasted)}. The oldest copy of each group is listed first.`,
				h('div', { class: 'tabs-inline' }, h('button', { class: 'btn sm', type: 'button', onclick: autoSel }, icon('check'), 'Select all but the oldest copy'), startBtn)),
			h('div', { style: 'display:grid;gap:12px' }, D.groups.slice(0, 120).map((gr, gi) => h('div', { class: 'panel', style: `animation:rise .5s var(--ease) both;animation-delay:${Math.min(gi, 20) * 30}ms` },
				h('div', { class: 'toolbar' }, h('b', { class: 'mono' }, bytes(gr.size)), h('span', { class: 'muted tiny' }, `× ${gr.count} copies · ${bytes(gr.wasted)} reclaimable · sha256 ${gr.hash}…`)),
				h('div', { class: 'rows' }, gr.files.map((f, i) => h('div', { class: 'row file-row', style: `--i:${i}` },
					cbx(f.path, gr.size, riskOf(f.path)),
					h('div', { class: 'name' }, h('span', { class: 'tile-icon', style: `color:${catColor(f.path)}` }, icon('file')), h('span', null, h('span', { class: 'title' }, tail(f.path)), h('span', { class: 'sub' }, f.path))),
					h('div', null, i === 0 ? h('span', { class: 'risk safe' }, 'oldest · keep') : null),
					h('div', { class: 'size' }, bytes(gr.size)), h('div'),
					h('div', { class: 'when dim tiny' }, ago(f.mtime)),
					h('div', { class: 'acts' }, h('button', { class: 'icon-btn', type: 'button', 'aria-label': 'Show in Explorer', onclick: () => reveal(f.path) }, icon('open'))))))))));
	}

	/* ---- recycle bin ---- */
	function viewRecycle() {
		const R = S.recycle;
		if (!R) return skeleton();
		if (R.error) return emptyState('Could not read the Recycle Bin', R.error);
		if (!R.items.length) return emptyState('The Recycle Bin is empty', R.count ? `Windows reports ${num(R.count)} items, but they belong to another drive or account.` : 'Everything you recycle from here lands in the bin first, so you can restore it.');
		const max = R.items[0].size || 1;
		return h('div', null,
			sectionHead('Recycled items', 'Restore puts an item back where it was. Delete forever frees its space immediately.'),
			h('div', { class: 'panel rows' }, R.items.slice(0, S.limit).map((it, i) => h('div', { class: 'row simple-row', style: `--i:${i}` },
				h('div', { class: 'name' }, h('span', { class: 'tile-icon' + (it.dir ? ' dir' : '') }, icon(it.dir ? 'folder' : 'file')), h('span', null, h('span', { class: 'title' }, it.name), h('span', { class: 'sub' }, it.original))),
				h('div', { class: 'bar' }, h('i', { style: `width:${pct(it.size, max)}%;--i:${i}` })),
				h('div', { class: 'size' }, bytes(it.size)),
				h('div', { class: 'dim tiny' }, 'deleted ' + ago(it.deleted)),
				h('div', { class: 'acts' },
					h('button', { class: 'btn sm', type: 'button', onclick: () => post('/api/recycle/restore', { id: it.id }).then((r) => { toast('Restored to ' + r.restored); load(); }).catch(fail) }, icon('restore'), 'Restore'),
					h('button', { class: 'icon-btn', type: 'button', title: 'Delete forever', 'aria-label': 'Delete forever', onclick: () => purgeItem(it) }, icon('trash')))))));
	}

	/* ---- apps ---- */
	function viewApps() {
		const apps = S.audit && S.audit.apps;
		if (!apps) return S.loading ? skeleton() : emptyState('No app list yet', 'Programs are read from the registry and measured on disk during the audit.', [h('button', { class: 'btn primary', type: 'button', onclick: runAudit }, 'Run audit')]);
		const f = S.appsFilter.toLowerCase();
		const list = apps.filter((a) => !f || (a.name + ' ' + (a.publisher || '')).toLowerCase().includes(f));
		const max = Math.max(1, ...list.map((a) => a.size || 0));
		return h('div', { class: 'panel' },
			h('div', { class: 'toolbar' },
				h('input', { type: 'search', placeholder: 'Filter programs…', 'aria-label': 'Filter programs', value: S.appsFilter, oninput: (e) => { S.appsFilter = e.target.value; const pos = e.target.selectionStart; renderView(); const i = $('view').querySelector('.toolbar input'); i.focus(); i.setSelectionRange(pos, pos); } }),
				h('span', { class: 'muted tiny' }, `${num(list.length)} programs · Store apps are managed in Settings`)),
			h('div', { class: 'rows' }, list.slice(0, S.limit).map((a, i) => h('div', { class: 'row simple-row', style: `--i:${i}` },
				h('div', { class: 'name' }, h('span', { class: 'tile-icon' }, icon('apps')), h('span', null, h('span', { class: 'title' }, a.name), h('span', { class: 'sub' }, [a.publisher, a.version && 'v' + a.version, a.location].filter(Boolean).join(' · ')))),
				h('div', { class: 'bar' }, h('i', { class: 'dir', style: `width:${pct(a.size || 0, max)}%;--i:${i}` })),
				h('div', { class: 'size', title: a.measured ? 'Measured on disk' : 'Size reported by the installer' }, a.size ? bytes(a.size) : '—', a.measured ? '' : h('span', { class: 'dim tiny' }, ' est.')),
				h('div', { class: 'dim tiny' }, a.installed ? a.installed.replace(/(\d{4})(\d{2})(\d{2})/, '$1-$2-$3') : ''),
				h('div', { class: 'acts' },
					a.location ? h('button', { class: 'icon-btn', type: 'button', title: 'Browse install folder', 'aria-label': 'Browse install folder', onclick: () => go('explore', a.location) }, icon('folder')) : null,
					a.uninstall ? h('button', { class: 'btn sm', type: 'button', onclick: () => openUninstall(a) }, 'Uninstall') : null)))));
	}

	/* ------------------------------------------------------------ actions */
	function modal(title, body, buttons) {
		const root = $('modalRoot');
		let onKey;
		const close = () => { root.replaceChildren(); document.removeEventListener('keydown', onKey); };
		onKey = (e) => { if (e.key === 'Escape') close(); };
		document.addEventListener('keydown', onKey);
		const back = h('div', { class: 'modal-back', onclick: (e) => { if (e.target === back) close(); } },
			h('div', { class: 'modal', role: 'dialog', 'aria-modal': 'true', 'aria-label': title }, h('h3', null, title), h('div', { class: 'mb' }, body), h('div', { class: 'mf' }, buttons(close))));
		fill(root, back);
		const first = back.querySelector('input, .btn.primary, .btn.danger');
		if (first) first.focus();
		return close;
	}

	async function openDelete(paths, permanent) {
		let pre;
		try { pre = await post('/api/precheck', { paths, permanent }); } catch (e) { fail(e); return; }
		const ok = pre.items.filter((i) => i.level !== 'blocked' && i.exists);
		const size = ok.reduce((a, i) => a + (i.size || 0), 0);
		const input = pre.confirm ? h('input', { id: 'confirmIn', 'aria-describedby': 'confirmHelp', autocomplete: 'off', spellcheck: 'false' }) : null;
		modal(permanent ? 'Delete permanently?' : 'Move to the Recycle Bin?', [
			h('div', null, `${num(ok.length)} item(s) · ${bytes(size)}`, pre.blocked ? h('span', { class: 'muted' }, ` · ${pre.blocked} protected item(s) will be skipped`) : null),
			h('ul', null, pre.items.map((i) => h('li', { class: i.level === 'blocked' ? 'blocked' : '' }, h('span', { class: 'p', title: i.path }, i.path), h('span', { class: 'mono tiny' }, bytes(i.size)), riskChip(i.level)))),
			pre.items.some((i) => i.level === 'careful') ? h('div', { class: 'note warn' }, 'Some items belong to installed programs. Deleting them can break those apps; uninstalling from the Apps view is safer.') : null,
			permanent ? h('div', { class: 'note warn' }, 'Permanent deletion skips the Recycle Bin and cannot be undone.')
				: h('div', { class: 'note' }, 'Recycled items can be restored from the Recycle Bin view. Their space is freed once the bin is emptied. If an item is too big for the bin, Windows will ask before deleting it outright.'),
			input ? h('div', { class: 'field' }, h('label', { for: 'confirmIn' }, `Type ${pre.confirm} to confirm`), input, h('span', { class: 'help', id: 'confirmHelp' }, 'Required for permanent deletes and program files.')) : null,
		], (close) => [
			h('button', { class: 'btn ghost', type: 'button', onclick: close }, 'Cancel'),
			h('button', {
				class: 'btn ' + (permanent ? 'danger' : 'primary'), type: 'button', disabled: !ok.length,
				onclick: async () => {
					if (input && input.value.trim() !== pre.confirm) { input.focus(); input.style.borderColor = 'var(--careful)'; return; }
					try {
						const r = await post('/api/delete', { paths: ok.map((i) => i.path), permanent, confirm: input ? input.value.trim() : null });
						close(); S.sel.clear(); renderView();
						toast(permanent ? 'Deleting…' : 'Moving to the Recycle Bin…');
						pollSoon(r);
					} catch (e) { fail(e); }
				},
			}, icon('trash'), permanent ? 'Delete permanently' : 'Move to Recycle Bin'),
		]);
	}

	function typedModal(title, bodyText, word, actionLabel, fn) {
		const input = h('input', { id: 'confirmIn', autocomplete: 'off', spellcheck: 'false' });
		modal(title, [h('div', null, bodyText), h('div', { class: 'field' }, h('label', { for: 'confirmIn' }, `Type ${word} to confirm`), input)], (close) => [
			h('button', { class: 'btn ghost', type: 'button', onclick: close }, 'Cancel'),
			h('button', { class: 'btn danger', type: 'button', onclick: async () => {
				if (input.value.trim() !== word) { input.focus(); input.style.borderColor = 'var(--careful)'; return; }
				try { await fn(input.value.trim()); close(); } catch (e) { fail(e); }
			} }, actionLabel),
		]);
	}
	/* ---- one-click cleanups (the server owns the commands; we only send the item id) ---- */
	function cleanBtn(c, cleaning) {
		const a = c.action;
		if (!a) return null;
		if (cleaning && cleaning.title === 'Clean ' + c.name) return h('button', { class: 'btn sm', type: 'button', disabled: true }, h('span', { class: 'spinner' }), 'Cleaning…');
		if (a.kind === 'recycle') {
			return h('button', { class: 'btn sm primary', type: 'button', disabled: !c.size, onclick: async () => { try { S.recycle = await api('/api/recycle'); emptyBin(); } catch (e) { fail(e); } } }, icon('trash'), a.label);
		}
		if (a.kind === 'open') {
			return h('button', { class: 'btn sm', type: 'button', title: a.note || '', onclick: () => post('/api/clean', { id: c.id }).then(() => toast(a.note || 'Opened')).catch(fail) }, icon('open'), a.label);
		}
		return h('button', {
			class: 'btn sm' + (a.needsAdmin ? '' : ' primary'), type: 'button', disabled: !!cleaning || !c.size,
			title: a.needsAdmin ? 'Needs administrator' : 'Preview and run the cleanup', onclick: () => openClean(c),
		}, icon(a.needsAdmin ? 'shield' : 'sparkle'), a.label);
	}

	const stepList = (steps) => h('ul', null, steps.map((s) => h('li', { style: 'grid-template-columns:52px minmax(0,1fr)' },
		h('span', { class: 'risk ' + (s.type === 'run' ? 'safe' : s.type === 'empty' ? 'review' : 'blocked'), style: 'justify-self:start' }, s.type),
		h('span', { style: 'min-width:0' }, h('span', { class: 'p', style: 'display:block', title: s.text }, s.text), s.why ? h('span', { class: 'tiny dim' }, s.why) : null))));
	const permanentNote = (steps) => steps.some((s) => s.type === 'empty')
		? h('div', { class: 'note' }, 'Emptied folders are deleted permanently, not moved to the Recycle Bin, so the space comes back immediately. The folders themselves stay; files in use are skipped.') : null;

	function openClean(c) {
		const a = c.action;
		const input = a.confirm ? h('input', { id: 'confirmIn', autocomplete: 'off', spellcheck: 'false' }) : null;
		modal(`${a.label}: ${c.name}`, [
			h('div', null, 'Currently using ', h('b', { class: 'mono', style: 'color:var(--ink)' }, bytes(c.size)), '. This will:'),
			stepList(a.steps),
			a.note ? h('div', { class: 'note' + (a.confirm ? ' warn' : '') }, a.note) : null,
			permanentNote(a.steps),
			a.needsAdmin ? h('div', { class: 'note warn' }, 'This cleanup needs administrator rights. Relaunch Space Manager as admin, then click it again.') : null,
			input ? h('div', { class: 'field' }, h('label', { for: 'confirmIn' }, `Type ${a.confirm} to confirm`), input) : null,
		], (close) => [
			h('button', { class: 'btn ghost', type: 'button', onclick: close }, 'Cancel'),
			a.needsAdmin
				? h('button', { class: 'btn primary', type: 'button', onclick: () => { close(); elevate(); } }, icon('bolt'), 'Relaunch as admin')
				: h('button', {
					class: 'btn primary', type: 'button', onclick: async () => {
						if (input && input.value.trim() !== a.confirm) { input.focus(); input.style.borderColor = 'var(--careful)'; return; }
						try {
							pollSoon(await post('/api/clean', { id: c.id, confirm: input ? input.value.trim() : null }));
							close();
							toast('Cleaning ' + c.name + '…');
						} catch (e) { fail(e); }
					},
				}, icon('sparkle'), 'Clean now'),
		]);
	}

	function openCleanAll(list) {
		const total = list.reduce((a, c) => a + c.size, 0);
		modal(`Clean ${list.length} safe items?`, [
			h('div', null, 'Up to ', h('b', { class: 'mono', style: 'color:var(--ink)' }, bytes(total)), ' of caches, temp files and dumps that regenerate on their own. Items run one after another.'),
			h('ul', null, list.map((c) => h('li', { style: 'grid-template-columns:minmax(0,1fr) auto' },
				h('span', { style: 'min-width:0' }, h('span', { style: 'display:block;color:var(--ink)' }, c.name),
					h('span', { class: 'tiny dim mono', style: 'display:block;white-space:nowrap;overflow:hidden;text-overflow:ellipsis' }, c.action.steps.filter((s) => s.type !== 'skip').map((s) => s.text).join('  ·  '))),
				h('span', { class: 'mono tiny' }, bytes(c.size))))),
			permanentNote(list.flatMap((c) => c.action.steps)),
			h('div', { class: 'note' }, 'Close browsers and chat apps first for the best result. Review and Careful items are never included; clean those one at a time.'),
		], (close) => [
			h('button', { class: 'btn ghost', type: 'button', onclick: close }, 'Cancel'),
			h('button', {
				class: 'btn primary', type: 'button', onclick: async () => {
					try { pollSoon(await post('/api/clean', { ids: list.map((c) => c.id) })); close(); toast('Cleaning ' + list.length + ' items…'); } catch (e) { fail(e); }
				},
			}, icon('sparkle'), 'Clean all'),
		]);
	}

	function showCleanResult(r) {
		const partial = r.items.filter((it) => it.after > it.before * 0.25 && it.after > 50 * 1048576);
		modal(r.freed > 0 ? `Freed ${bytes(r.freed)}` : 'Cleanup finished', [
			h('ul', null, r.items.map((it) => h('li', { style: 'grid-template-columns:minmax(0,1fr) auto' },
				h('span', { style: 'min-width:0;color:var(--ink)' }, it.name, h('span', { class: 'tiny dim mono' }, `  ${bytes(it.before)} → ${bytes(it.after)}`)),
				h('span', { class: 'mono', style: 'color:var(--safe)' }, '−' + bytes(it.freed))))),
			partial.length ? h('div', { class: 'note warn' }, `Some files in ${partial.map((p) => p.name).join(', ')} were in use. Close the related apps and clean again to free the rest.`) : null,
			h('details', null, h('summary', { style: 'cursor:pointer;color:var(--ink)' }, 'Details and command output'),
				r.items.map((it) => it.steps.map((s) => h('div', { style: 'margin-top:10px' },
					h('div', { class: 'tiny', style: 'display:flex;gap:6px;align-items:center;color:' + (s.ok ? 'var(--ink-2)' : 'var(--careful)') }, icon(s.ok ? 'check' : 'x'), h('span', { class: 'mono' }, s.text)),
					s.output ? h('pre', { class: 'cmd', style: 'display:block;white-space:pre-wrap;max-height:180px;overflow:auto;margin:4px 0 0;cursor:text' }, s.output) : null)))),
		], (close) => [h('button', { class: 'btn primary', type: 'button', onclick: close }, 'Done')]);
	}

	const emptyBin = () => typedModal('Empty the Recycle Bin?', `${num(S.recycle.count)} items (${bytes(S.recycle.total)}) on every drive will be permanently deleted.`, 'EMPTY', 'Empty Recycle Bin',
		async (w) => { await post('/api/recycle/empty', { confirm: w }); toast('Recycle Bin emptied: ' + bytes(S.recycle.total) + ' freed'); load(); loadDrives(); });
	const purgeItem = (it) => typedModal('Delete forever?', `${it.original} (${bytes(it.size)}) will be permanently deleted.`, 'DELETE', 'Delete forever',
		async (w) => { await post('/api/recycle/purge', { id: it.id, confirm: w }); toast('Deleted ' + it.name); load(); loadDrives(); });
	function openUninstall(a) {
		modal('Uninstall ' + a.name + '?', [h('div', null, 'This starts the program\'s own uninstaller, which may show its own window or ask for administrator permission.'), h('code', { class: 'cmd', style: 'white-space:normal' }, a.uninstall)], (close) => [
			h('button', { class: 'btn ghost', type: 'button', onclick: close }, 'Cancel'),
			h('button', { class: 'btn danger', type: 'button', onclick: async () => { try { await post('/api/uninstall', { key: a.key }); close(); toast('Uninstaller started for ' + a.name + '. Re-audit when it finishes.'); } catch (e) { fail(e); } } }, 'Start uninstaller'),
		]);
	}

	async function scan(path) {
		try { const r = await post('/api/scan', { path }); toast(r.engine === 'mft' ? 'Reading the Master File Table…' : 'Scanning ' + path + '…'); pollSoon(r); } catch (e) { fail(e); }
	}
	async function runAudit() { try { pollSoon(await post('/api/audit/run')); } catch (e) { fail(e); } }
	async function findDupes() { try { pollSoon(await post('/api/dupes', { path: S.path })); } catch (e) { fail(e); } }
	async function elevate() {
		try {
			await post('/api/elevate');
			toast('Approve the Windows prompt. Space Manager restarts as administrator.');
			const until = Date.now() + 60000;
			const tick = async () => {
				try { const c = await (await fetch('/api/config')).json(); if (c.admin) { location.reload(); return; } } catch { /* restarting */ }
				if (Date.now() < until) setTimeout(tick, 700);
			};
			setTimeout(tick, 1200);
		} catch (e) { fail(e); }
	}

	/* ------------------------------------------------------------ jobs */
	let pollTimer;
	const pollSoon = (r) => { if (r && r.job) S.jobState[r.job] = 'running'; clearTimeout(pollTimer); pollTimer = setTimeout(pollJobs, 250); };
	async function pollJobs() {
		clearTimeout(pollTimer);
		try { S.jobs = await api('/api/jobs'); } catch { pollTimer = setTimeout(pollJobs, 2000); return; }
		const finished = [];
		for (const j of S.jobs) {
			const prev = S.jobState[j.id];
			if (prev === 'running' && j.status !== 'running') finished.push(j);
			S.jobState[j.id] = j.status;
		}
		for (const j of finished) onJobDone(j);
		const running = S.jobs.some((j) => j.status === 'running');
		renderTop(); renderJobs();
		const nRun = S.jobs.filter((j) => j.status === 'running').length;
		if (running || finished.length) renderHero();
		if (nRun !== S.nRun && !S.sel.size && !document.querySelector('.toolbar input:focus')) renderView(); // keep buttons/progress in sync
		S.nRun = nRun;
		pollTimer = setTimeout(pollJobs, running ? 500 : 3000);
	}
	async function onJobDone(j) {
		if (j.status === 'error') { toast(j.title + ' failed: ' + j.error, 'error'); }
		if (j.status !== 'done' && j.status !== 'error') return;
		if (j.kind === 'scan' && j.status === 'done') {
			toast(`Indexed ${num(j.files)} files in ${secs(j.end - j.start)}`);
			loadDrives();
			if (PATH_VIEWS.has(S.view)) load();
		}
		if (j.kind === 'audit' && (S.view === 'cleanup' || S.view === 'apps')) load();
		if (j.kind === 'dupes' && S.view === 'dupes') load();
		if (j.kind === 'clean' && j.status === 'done') {
			try { const r = await api('/api/job?id=' + j.id); if (r.result) showCleanResult(r.result); } catch { /* ignore */ }
			loadDrives();
			if (S.view === 'cleanup' || PATH_VIEWS.has(S.view)) load();
		}
		if (j.kind === 'delete') {
			try {
				const r = await api('/api/job?id=' + j.id);
				const failed = r.result && r.result.failed ? r.result.failed : [];
				if (j.status === 'done') toast(`${j.title.startsWith('Recycle') ? 'Recycled' : 'Deleted'} ${bytes(j.bytes)}` + (failed.length ? ` · ${failed.length} failed: ${failed[0].error}` : ''), failed.length ? 'error' : null);
			} catch { /* ignore */ }
			loadDrives();
			load();
		}
	}
	function renderJobs() {
		fill($('closeJobs'), icon('x'));
		fill($('jobsBody'), S.jobs.length ? S.jobs.map((j) => h('div', { class: 'job ' + j.status },
			h('div', { class: 'jt' }, j.status === 'running' ? h('span', { class: 'spinner' }) : icon(j.status === 'done' ? 'check' : 'x'), j.title),
			j.status === 'running' ? scanBar(j) : h('div', { class: 'js' }, j.status === 'error' ? j.error : `${j.status} in ${secs((j.end || 0) - j.start)}` + (j.files ? ` · ${num(j.files)} files` : '') + (j.bytes ? ` · ${bytes(j.bytes)}` : '')),
			j.status === 'running' ? h('button', { class: 'btn sm ghost', type: 'button', onclick: () => post('/api/job/cancel', { id: j.id }).then(pollSoon).catch(fail) }, 'Cancel') : null))
			: h('div', { class: 'muted tiny' }, 'No jobs yet.'));
	}

	/* ------------------------------------------------------------ boot */
	function defaultPath() {
		const sys = S.drives.find((d) => d.index) || S.drives[0];
		return S.cfg.admin && sys ? sys.name : S.cfg.home;
	}
	function applyTheme(t) {
		document.documentElement.dataset.theme = t;
		localStorage.setItem('sm-theme', t);
		renderRail();
		if (S.view === 'explore') drawTreemap();
	}
	function wire() {
		$('pathForm').addEventListener('submit', (e) => { e.preventDefault(); const p = $('path').value.trim(); if (p) go(PATH_VIEWS.has(S.view) ? S.view : 'explore', p); });
		$('up').addEventListener('click', () => { if (S.path) go(PATH_VIEWS.has(S.view) ? S.view : 'explore', parentOf(S.path)); });
		$('theme').addEventListener('click', () => applyTheme(document.documentElement.dataset.theme === 'dark' ? 'light' : 'dark'));
		$('jobsBtn').addEventListener('click', () => $('drawer').classList.toggle('open'));
		$('closeJobs').addEventListener('click', () => $('drawer').classList.remove('open'));
		document.addEventListener('keydown', (e) => {
			if (e.key === 'Backspace' && e.altKey === false && !/INPUT|TEXTAREA/.test(document.activeElement.tagName) && PATH_VIEWS.has(S.view) && S.path) go(null, parentOf(S.path));
		});
		let rt;
		window.addEventListener('resize', () => { clearTimeout(rt); rt = setTimeout(drawTreemap, 150); });
		window.addEventListener('hashchange', () => { const x = readHash(); if (x.view && (x.view !== S.view || (x.path && x.path !== S.path))) go(x.view, x.path); });
	}
	async function init() {
		document.querySelector('.main').id = 'main';
		document.documentElement.dataset.theme = localStorage.getItem('sm-theme') || 'dark';
		wire();
		try { S.cfg = await (await fetch('/api/config')).json(); } catch { fill($('view'), emptyState('Space Manager is not running', 'Start SpaceManager.exe again, then reload this page.')); return; }
		await loadDrives();
		const x = readHash();
		S.view = VIEWS.some(([k]) => k === x.view) ? x.view : 'cleanup';
		S.path = x.path || defaultPath();
		api('/api/recycle').then((r) => { S.recycle = r; renderRail(); }).catch(() => {});
		pollJobs();
		load();
	}
	init();
})();
