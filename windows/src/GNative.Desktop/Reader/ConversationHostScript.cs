namespace GNative.Desktop.Reader;

/// <summary>
/// The page's own script. It draws the <see cref="PageState"/> it is sent, keeps one sandboxed, script-less frame per open
/// message, and posts the typed messages of <see cref="PageEvent"/>. It never touches message content except to size, search and
/// click-intercept the frames (the frames are same-origin only so the page can do exactly that).
/// </summary>
internal static class ConversationHostScript
{
    /// <summary>The script; <c>/*CONTRAST*/</c> is replaced with the body of the contrast safety net (or nothing).</summary>
    public const string Js = """
        (function () {
          'use strict';
          var ORIGIN = location.origin;
          var CONTRAST = function (document, window) { /*CONTRAST*/ };
          var I = { reply: '\uE248', replyAll: '\uE8C2', forward: '\uE72A', star: '\uE734', starOn: '\uE735', more: '\uE712', right: '\uE76C',
            down: '\uE70D', up: '\uE70E', attach: '\uE723', send: '\uE724', save: '\uE896', hide: '\uED1A', copy: '\uE8C8', ok: '\uE73E',
            close: '\uE711', alarm: '\uE7ED', popout: '\uE8A7', draft: '\uE70F', arrowUp: '\uE74A', warn: '\uE7BA', spark: '\uE945',
            pdf: '\uEA90', image: '\uEB9F', zip: '\uF012', file: '\uE8A5', check: '\uE73E', swap: '\uE8AB' };
          var S = null, gen = 0, rows = {}, replyObj = null, lastPosted = null, zoomNow = 1;
          var app = document.getElementById('app');
          var stateEl = el('div', 'state'), topEl = el('div', 'top'), listEl = el('div', 'list'), replyHost = el('div', 'replyhost');
          app.appendChild(stateEl); app.appendChild(topEl); app.appendChild(listEl); app.appendChild(replyHost);

          function post(o) { o.gn = 1; try { window.chrome.webview.postMessage(o); } catch (e) { /* no host: ignore */ } }
          function el(tag, cls, text) { var e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; }
          function ic(name, cls) { var s = el('span', 'ic' + (cls ? ' ' + cls : ''), I[name]); s.setAttribute('aria-hidden', 'true'); return s; }
          function btn(cls, label, child, fn) {
            var b = el('button', cls); b.type = 'button'; if (label) { b.setAttribute('aria-label', label); b.title = label; }
            if (child) b.appendChild(child);
            b.addEventListener('click', function (e) { e.stopPropagation(); fn(e); });
            return b;
          }
          function clear(e) { while (e.firstChild) e.removeChild(e.firstChild); return e; }
          function iconBtn(name, label, fn, on) { return btn('iconbtn' + (on ? ' on' : ''), label, ic(name), fn); }

          // ---- menus
          var openMenu = null;
          function closeMenu() { if (openMenu) { openMenu.remove(); openMenu = null; } }
          document.addEventListener('mousedown', function (e) { if (openMenu && !openMenu.contains(e.target)) closeMenu(); }, true);
          window.addEventListener('blur', closeMenu);
          function menu(anchor, items) {
            closeMenu();
            var m = el('div', 'menu'); m.setAttribute('role', 'menu');
            items.forEach(function (it) {
              if (it === '-') { m.appendChild(el('hr')); return; }
              var b = el('button', it.danger ? 'danger' : ''); b.type = 'button'; b.setAttribute('role', 'menuitem');
              var ck = el('span', 'ck'); if (it.check) ck.appendChild(ic('check')); b.appendChild(ck);
              b.appendChild(document.createTextNode(it.label)); b.disabled = !!it.disabled;
              b.addEventListener('click', function () { closeMenu(); it.fn(); });
              m.appendChild(b);
            });
            document.body.appendChild(m);
            var r = anchor.getBoundingClientRect();
            m.style.left = Math.max(8, Math.min(r.left, window.innerWidth - m.offsetWidth - 8)) + 'px';
            var below = r.bottom + 4, above = r.top - m.offsetHeight - 4;
            m.style.top = (below + m.offsetHeight < window.innerHeight || above < 8 ? below : above) + 'px';
            openMenu = m;
          }

          // ---- keys the page cannot use itself go to the app
          function editable(t) { return t && (t.tagName === 'TEXTAREA' || t.tagName === 'INPUT' || t.isContentEditable); }
          function fwd(e) {
            if (e.isComposing) return;
            var k = e.key, ctrl = e.ctrlKey || e.metaKey;
            if (k === 'Control' || k === 'Shift' || k === 'Alt' || k === 'Meta') return;
            if (ctrl && k === 'Enter') return;
            if (ctrl && editable(e.target) && !e.shiftKey && !e.altKey && /^[acvxyz]$/i.test(k)) return;
            if (!ctrl && !e.altKey) { if (editable(e.target) || !(/^[a-z0-9#!\[\]\/]$/i.test(k) || k === 'Escape')) return; }
            post({ t: 'key', key: k, ctrl: ctrl, shift: e.shiftKey, alt: e.altKey });
            if (ctrl || e.altKey) e.preventDefault();
          }
          document.addEventListener('keydown', fwd, true);

          // ---- header, banner, summary
          function chip(text, dot, color) {
            var c = el('span', 'chip');
            if (dot) { var d = el('span', dot === 'round' ? 'dot' : 'sq'); if (color) d.style.background = color; else if (dot === 'square') d.style.background = 'var(--text-3)'; c.appendChild(d); }
            c.appendChild(document.createTextNode(text)); return c;
          }
          function renderTop(s) {
            clear(topEl);
            var h = s.header, head = el('div', 'head');
            head.appendChild(el('h1', null, h.subject));
            var chips = el('div', 'chips');
            chips.appendChild(chip(h.account, 'round')); chips.appendChild(chip(h.mailbox));
            h.labels.forEach(function (l) { chips.appendChild(chip(l.title, 'square', l.color)); });
            if (h.countText) chips.appendChild(el('span', 'count', h.countText));
            head.appendChild(chips);
            if (h.snoozeText) {
              var sn = el('div', 'snooze'); sn.appendChild(ic('alarm')); sn.appendChild(document.createTextNode(h.snoozeText));
              sn.appendChild(el('span', 'dotsep', '\u00B7'));
              sn.appendChild(btn('', 'Unsnooze', document.createTextNode('Unsnooze'), function () { post({ t: 'unsnooze' }); }));
              head.appendChild(sn);
            }
            topEl.appendChild(head);
            if (s.banner) topEl.appendChild(banner(s.banner));
            if (s.summary) topEl.appendChild(summary(s.summary));
          }
          function banner(b) {
            var e = el('div', 'banner'), g = el('div', 'grow'), t = el('div');
            t.appendChild(el('div', 't', 'Code Requested')); if (b.caption) t.appendChild(el('div', 'cap', b.caption));
            g.appendChild(t);
            var action;
            if (b.kind === 'code') {
              var codes = el('div', 'codes'); codes.setAttribute('role', 'img'); codes.setAttribute('aria-label', b.label);
              b.groups.forEach(function (grp) { var gg = el('div', 'g'); grp.split('').forEach(function (ch) { gg.appendChild(el('div', 'c', ch)); }); codes.appendChild(gg); });
              g.appendChild(codes);
              var code = b.groups.join('');
              action = el('button', 'pri'); action.type = 'button';
              var label = el('span', null, 'Copy Code'); var icn = ic('copy'); icn.style.marginRight = '6px';
              action.appendChild(icn); action.appendChild(label);
              action.addEventListener('click', function () {
                post({ t: 'copyCode', code: code });
                icn.textContent = I.ok; label.textContent = 'Copied';
                setTimeout(function () { icn.textContent = I.copy; label.textContent = 'Copy Code'; }, 2000);
              });
            } else {
              action = btn('pri', null, document.createTextNode('Open Sign-in Link'), function () { post({ t: 'openSignInLink', id: b.messageId }); });
            }
            e.appendChild(g); e.appendChild(action); return e;
          }
          function summary(m) {
            var e = el('div', 'summary'), body = el('div', 'body');
            e.appendChild(ic('spark'));
            if (m.state === 'loading') { body.appendChild(el('span', 'hint', 'Summarizing\u2026')); }
            else if (m.state === 'text') { m.segments.forEach(function (sg) { body.appendChild(sg.bold ? el('b', null, sg.text) : document.createTextNode(sg.text)); }); }
            else if (m.state === 'failed') { body.appendChild(el('span', 'err', 'Couldn\u2019t summarize this conversation.')); }
            else { body.appendChild(el('span', 'hint', 'Set up an AI provider to summarize conversations. ')); body.appendChild(btn('sec', null, document.createTextNode('Set up AI\u2026'), function () { post({ t: 'setupAi' }); })); }
            e.appendChild(body);
            e.appendChild(iconBtn('close', 'Close summary', function () { post({ t: 'closeSummary' }); }));
            return e;
          }

          // ---- rows
          var NODE_TOP = { card: 12, collapsed: 4, draft: 4, earlier: 4, reply: 14 };
          function line(cls, style, top, bottomAuto, height) {
            var l = el('div', 'ln ' + cls); if (!style) { l.className += ' hide'; return l; }
            if (style === 'dashed') l.className += ' dashed';
            l.style.top = top + 'px'; if (bottomAuto) l.style.bottom = '0'; else l.style.height = height + 'px';
            return l;
          }
          function gutter(kind, above, below, nodeEl) {
            var g = el('div', 'gutter'), centre = NODE_TOP[kind] + 16;
            g.appendChild(line('a', above, 0, false, centre));
            g.appendChild(line('b', below, centre, true));
            nodeEl.style.top = NODE_TOP[kind] + 'px'; g.appendChild(nodeEl); return g;
          }
          function avatar(r) { var n = el('div', 'node' + (r.filled ? ' filled' : ''), r.initials || '@'); return n; }
          function rowKey(r) { return r.kind + '|' + (r.display || ''); }
          function destroyRow(R) { R.el.remove(); delete rows[R.id]; }
          function destroyAll() {
            Object.keys(rows).forEach(function (id) { rows[id].el.remove(); }); rows = {};
            clear(topEl); clear(listEl); clear(replyHost); replyObj = null;
          }
          function createRow(r) {
            var R = { id: r.id, key: rowKey(r), el: el('div', 'row'), main: el('div', 'main'), gut: null, frame: null, src: null };
            R.el.setAttribute('data-id', r.id); R.el.setAttribute('data-kind', r.display || r.kind); return R;
          }
          function drawRow(R, r) {
            var kind = r.kind === 'message' ? r.display : r.kind;
            var g = gutter(kind, r.above, r.below, r.kind === 'earlier' ? (function () { var n = el('div', 'node dash', String(r.count)); return n; })() : avatar(r));
            if (R.gut) R.el.replaceChild(g, R.gut); else { R.el.appendChild(g); R.el.appendChild(R.main); }
            R.gut = g;
            if (r.kind === 'earlier') { drawEarlier(R, r); }
            else if (r.kind === 'draft') { drawDraft(R, r); }
            else if (r.display === 'collapsed') { drawCollapsed(R, r); }
            else { drawCard(R, r); }
          }
          function drawEarlier(R, r) {
            var e = clear(R.main), w = el('div', 'earlier');
            var cap = el('button', 'cap'); cap.type = 'button'; cap.appendChild(ic('swap')); cap.appendChild(document.createTextNode('Show ' + r.count + ' earlier messages'));
            cap.addEventListener('click', function () { post({ t: 'expandEarlier' }); });
            w.appendChild(cap); w.appendChild(el('span', 'ppl', r.participants)); w.appendChild(el('span', 'mono', r.range)); e.appendChild(w);
          }
          function drawDraft(R, r) {
            var b = el('button', 'draftrow'); b.type = 'button'; b.setAttribute('aria-label', 'Draft: ' + (r.text || 'empty'));
            b.appendChild(el('span', 'tag', 'Draft')); b.appendChild(el('span', 'snip' + (r.text ? '' : ' empty'), r.text || 'Empty draft')); b.appendChild(ic('draft'));
            b.addEventListener('click', function () { post({ t: 'openDraft', id: r.id }); });
            clear(R.main).appendChild(b);
          }
          function drawCollapsed(R, r) {
            var b = el('button', 'collapsed'); b.type = 'button'; b.setAttribute('aria-label', r.sender + ', ' + r.snippet);
            b.appendChild(el('span', 'who' + (r.unread ? ' unread' : ''), r.sender)); b.appendChild(el('span', 'snip', r.snippet));
            b.appendChild(el('span', 'mono', r.dateText)); b.appendChild(ic('right'));
            b.addEventListener('click', function () { post({ t: 'toggleOpen', id: r.id }); });
            clear(R.main).appendChild(b);
          }

          // ---- the open message
          function drawCard(R, r) {
            if (!R.card) {
              R.card = { root: el('div', 'card'), head: el('div'), details: el('div'), remote: el('div'), wrap: el('div', 'bodywrap'), quote: el('div'), extras: el('div'), atts: el('div') };
              var c = R.card;
              [c.head, c.details, c.remote, c.wrap, c.quote, c.extras, c.atts].forEach(function (x) { c.root.appendChild(x); });
              R.frame = el('iframe', 'msg'); R.frame.setAttribute('sandbox', 'allow-same-origin'); R.frame.setAttribute('title', 'Message body'); R.frame.setAttribute('scrolling', 'no');
              R.frame.addEventListener('load', function () { hook(R); });
              c.wrap.appendChild(R.frame);
              clear(R.main).appendChild(c.root);
            }
            var c = R.card;
            // header
            var h = clear(c.head); h.className = 'chead';
            var left = el('div', 'l'), nm = btn('nm', 'Collapses the message', null, function () { post({ t: 'toggleOpen', id: r.id }); });
            nm.appendChild(el('b', null, r.sender)); if (r.senderEmail) nm.appendChild(el('span', null, r.senderEmail));
            left.appendChild(nm);
            var rc = btn('rc', 'Show details', null, function () { post({ t: 'toggleDetails', id: r.id }); });
            rc.appendChild(document.createTextNode(r.recipients)); rc.appendChild(ic(r.detailsOpen ? 'up' : 'down'));
            left.appendChild(rc); h.appendChild(left);
            h.appendChild(el('span', 'mono dt', r.dateText));
            var acts = el('div', 'acts');
            var st = iconBtn(r.starred ? 'starOn' : 'star', r.starred ? 'Unstar' : 'Star', function () { post({ t: 'star', id: r.id }); }, r.starred); st.className += ' st' + (r.starred ? ' on' : '');
            acts.appendChild(st);
            var hov = el('div', 'hov');
            hov.appendChild(iconBtn('replyAll', 'Reply All', function () { post({ t: 'reply', id: r.id, all: true }); }));
            hov.appendChild(iconBtn('forward', 'Forward', function () { post({ t: 'forward', id: r.id }); }));
            acts.appendChild(hov);
            acts.appendChild(iconBtn('reply', 'Reply', function () { post({ t: 'reply', id: r.id, all: false }); }));
            var more = iconBtn('more', 'More', function () {
              menu(more, [
                { label: 'Mark Unread from Here', fn: function () { post({ t: 'action', id: r.id, action: 'markUnread' }); } },
                { label: 'Show Original', fn: function () { post({ t: 'action', id: r.id, action: 'showOriginal' }); } },
                { label: 'Print Message', fn: function () { post({ t: 'action', id: r.id, action: 'print' }); } },
                r.canLook ? { label: r.onPaper ? 'View in Dark' : 'View in Light', fn: function () { post({ t: 'action', id: r.id, action: 'look' }); } } : null,
                { label: 'Download Attachments', disabled: !r.canDownload, fn: function () { post({ t: 'action', id: r.id, action: 'download' }); } },
                '-',
                { label: 'Trash Message', danger: true, fn: function () { post({ t: 'action', id: r.id, action: 'trash' }); } }
              ].filter(Boolean));
            });
            acts.appendChild(more); h.appendChild(acts);
            // details
            var d = clear(c.details); d.className = r.details ? 'details' : '';
            (r.details || []).forEach(function (x) { d.appendChild(el('span', 'k', x.label)); d.appendChild(el('span', 'v', x.value)); });
            // remote content strip
            var rm = clear(c.remote); rm.className = r.remote ? 'remote' : '';
            if (r.remote) {
              rm.appendChild(ic('hide')); rm.appendChild(el('span', null, r.remote.text));
              if (r.remote.showTrackers) {
                var n = r.remote.trackers.length, tr = btn('trk', null, document.createTextNode(n + ' tracker' + (n === 1 ? '' : 's') + ' blocked'), function () {
                  menu(tr, [{ label: 'Blocked trackers', disabled: true }].concat(r.remote.trackers.map(function (t) { return { label: t, disabled: true }; })));
                });
                rm.appendChild(tr);
              }
              rm.appendChild(el('span', 'grow'));
              if (r.remote.showLoad) rm.appendChild(btn('sec', null, document.createTextNode('Load images'), function () { post({ t: 'loadImages', id: r.id }); }));
            }
            // quote toggle, unsubscribe
            var q = clear(c.quote);
            if (r.hasQuote) { var qb = btn('qt', r.quoteOpen ? 'Hide quoted text' : 'Show quoted text', ic('more'), function () { post({ t: 'toggleQuote', id: r.id }); }); q.appendChild(qb); }
            var ex = clear(c.extras); ex.className = r.canUnsubscribe ? 'extras' : '';
            if (r.canUnsubscribe) ex.appendChild(btn('sec', null, document.createTextNode('Unsubscribe'), function () { post({ t: 'unsubscribe', id: r.id }); }));
            attachments(clear(c.atts), r);
            // the frame: only its address changes when the document does
            var src = ORIGIN + '/t/' + gen + '/m/' + r.doc + '?r=' + r.rev;
            if (R.src !== src) { R.src = src; R.frame.src = src; }
          }
          function attachments(box, r) {
            var a = r.attachments; box.className = a ? 'atts' : ''; if (!a) return;
            if (a.thumbs.length) {
              var t = el('div', 'thumbs');
              a.thumbs.forEach(function (x) {
                var im = el('img'); im.src = x.data; im.alt = x.name;
                var b = btn('thumb', x.name + ', ' + x.size + '. Opens a preview', im, function () { post({ t: 'previewAttachment', id: r.id, att: x.id }); });
                t.appendChild(b);
              });
              box.appendChild(t);
            }
            var f = el('div', 'files');
            a.files.forEach(function (x) {
              var b = el('button', 'file'); b.type = 'button'; b.setAttribute('aria-label', x.name + ', ' + x.size);
              b.appendChild(ic(x.icon)); b.appendChild(el('span', 'nm', x.name)); b.appendChild(el('span', 'mono', x.size));
              b.addEventListener('click', function () { post({ t: 'openAttachment', id: r.id, att: x.id }); }); f.appendChild(b);
            });
            if (a.summary) {
              f.appendChild(el('span', 'sum', a.summary));
              var all = el('button', 'sec'); all.type = 'button'; all.appendChild(ic('save')); all.appendChild(document.createTextNode(' Save all'));
              all.addEventListener('click', function () { post({ t: 'saveAll', id: r.id }); }); f.appendChild(all);
            }
            box.appendChild(f);
          }

          // ---- frames: size, links, keys, contrast
          function frameDoc(f) { try { return f.contentDocument; } catch (e) { return null; } }
          function fit(f) {
            var d = frameDoc(f); if (!d || !d.documentElement) return;
            var h = Math.ceil(d.documentElement.getBoundingClientRect().height);
            if (h > 0 && f.getAttribute('data-h') !== String(h)) { f.setAttribute('data-h', String(h)); f.style.height = h + 'px'; }
          }
          function hook(R) {
            var f = R.frame, d = frameDoc(f); if (!d || !d.documentElement) return;
            if (zoomNow !== 1) d.documentElement.style.zoom = String(zoomNow);
            fit(f);
            try { new ResizeObserver(function () { fit(f); }).observe(d.documentElement); } catch (e) { /* older engine */ }
            d.addEventListener('load', function () { fit(f); }, true);
            d.addEventListener('click', function (e) {
              var n = e.target; while (n && n.nodeName !== 'A' && n.nodeName !== 'AREA') n = n.parentNode;
              if (n) { e.preventDefault(); post({ t: 'link', href: n.getAttribute('href') || '' }); }
            }, true);
            d.addEventListener('keydown', fwd, true);
            try { CONTRAST(d, d.defaultView); } catch (e) { /* the safety net never blocks reading */ }
            fit(f);
          }
          function applyZoom(z) {
            zoomNow = z;
            Object.keys(rows).forEach(function (id) {
              var R = rows[id]; if (!R.frame) return; var d = frameDoc(R.frame);
              if (d && d.documentElement) { d.documentElement.style.zoom = z === 1 ? '' : String(z); fit(R.frame); }
            });
          }

          // ---- reply area
          function replyBuild() {
            var o = { sugRow: el('div', 'row'), sugMain: el('div', 'main'), row: el('div', 'row'), main: el('div', 'main') };
            o.sug = el('div', 'sugg'); o.sugMain.appendChild(o.sug);
            o.box = el('div', 'rbox'); o.recip = el('div', 'rrow'); o.ta = el('textarea', 'rt'); o.ta.rows = 1; o.ta.setAttribute('spellcheck', 'true');
            o.tool = el('div', 'rtool'); o.fail = el('div');
            o.box.appendChild(o.recip); o.box.appendChild(o.ta); o.box.appendChild(o.tool); o.box.appendChild(o.fail);
            o.main.appendChild(o.box);
            o.ta.addEventListener('input', function () { grow(o.ta); lastPosted = o.ta.value; post({ t: 'replyText', text: o.ta.value }); });
            o.ta.addEventListener('focus', function () { post({ t: 'replyFocus', focused: true }); });
            o.ta.addEventListener('blur', function () { post({ t: 'replyFocus', focused: false }); });
            o.ta.addEventListener('keydown', function (e) { if ((e.ctrlKey || e.metaKey) && e.key === 'Enter') { e.preventDefault(); post({ t: 'send' }); } });
            replyHost.appendChild(o.sugRow); replyHost.appendChild(o.row); return o;
          }
          function grow(t) { t.style.height = 'auto'; t.style.height = Math.min(t.scrollHeight, 260) + 'px'; }
          function renderReply(s) {
            var p = s.reply; if (!p) return;
            var o = replyObj || (replyObj = replyBuild());
            // suggestions row (the line runs through it on both sides)
            o.sugRow.hidden = !p.showSuggestions; clear(o.sugRow);
            if (p.showSuggestions) {
              var gs = gutter('collapsed', p.above, p.above, el('div')); gs.lastChild.style.display = 'none'; o.sugRow.appendChild(gs); o.sugRow.appendChild(o.sugMain);
              clear(o.sug);
              p.suggestions.forEach(function (t) { o.sug.appendChild(btn('s', null, document.createTextNode(t), function () { post({ t: 'suggestion', text: t }); })); });
              var mi = el('button', 'more'); mi.type = 'button'; mi.appendChild(ic('spark')); mi.appendChild(document.createTextNode('More ideas'));
              mi.addEventListener('click', function () { post({ t: 'moreIdeas' }); }); o.sug.appendChild(mi);
            }
            var node = el('div', 'node dash'); node.appendChild(ic('reply'));
            var g = gutter('reply', p.above, null, node);
            // only the gutter is replaced: the box holds the text field, which must keep its focus
            if (o.gut) o.row.replaceChild(g, o.gut); else { o.row.appendChild(g); o.row.appendChild(o.main); }
            o.gut = g;
            var focusing = !!document.activeElement && document.activeElement === o.ta;
            o.box.className = 'rbox' + (p.progress === 'failed' ? ' failed' : (focusing || p.focused || !p.isEmpty ? ' focus' : ''));
            if (p.text != null && p.text !== o.ta.value) { o.ta.value = p.text; lastPosted = p.text; }
            o.ta.placeholder = p.placeholder; o.ta.disabled = p.progress === 'sending'; o.ta.setAttribute('aria-label', p.placeholder); grow(o.ta);
            // recipients row
            clear(o.recip); o.recip.hidden = !p.showRecipients;
            if (p.showRecipients) {
              var mode = el('button', 'mode'); mode.type = 'button'; mode.appendChild(ic(p.all ? 'replyAll' : 'reply')); mode.appendChild(document.createTextNode(p.all ? 'Reply all' : 'Reply')); mode.appendChild(ic('down'));
              mode.addEventListener('click', function () { menu(mode, [
                { label: 'Reply', check: !p.all, fn: function () { post({ t: 'replyAll', all: false }); } },
                { label: 'Reply All', check: p.all, fn: function () { post({ t: 'replyAll', all: true }); } }]); });
              o.recip.appendChild(mode);
              p.targets.forEach(function (n) { o.recip.appendChild(el('span', 'pill', n)); });
              o.recip.appendChild(el('span', 'grow')); o.recip.appendChild(el('span', 'dim', 'Cc  Bcc'));
              o.recip.appendChild(iconBtn('popout', 'Pop Out', function () { post({ t: 'popOut' }); }));
            }
            // toolbar
            clear(o.tool);
            var from = el('button', 'from'); from.type = 'button'; from.setAttribute('aria-label', 'Send from');
            var dot = el('span', 'd'); dot.style.background = p.fromTint || 'var(--tint)'; from.appendChild(dot);
            from.appendChild(document.createTextNode('From ' + p.fromName)); from.appendChild(ic('swap'));
            from.addEventListener('click', function () { menu(from, p.from.map(function (f) { return { label: f.name, check: f.selected, fn: function () { post({ t: 'from', id: f.id }); } }; })); });
            o.tool.appendChild(from);
            var ai = el('button', 'ai'); ai.type = 'button'; ai.appendChild(ic('spark')); ai.appendChild(document.createTextNode('Draft with AI'));
            ai.addEventListener('click', function () { post({ t: 'draftWithAi' }); }); o.tool.appendChild(ai);
            o.tool.appendChild(el('span', 'grow')); o.tool.lastChild.style.flex = '1';
            if (p.queuedOffline) o.tool.appendChild(el('span', 'hint', 'sends when you\u2019re back online'));
            if (p.progress === 'editing' && p.isEmpty && !p.focused) o.tool.appendChild(el('span', 'mono', 'Ctrl+\u21B5'));
            var send;
            if (p.progress === 'sending') { send = el('span', 'send'); send.appendChild(el('span', 'spin')); }
            else if (p.offline && !p.isEmpty) { send = btn('send wide', 'Queue', null, function () { post({ t: 'send' }); }); send.appendChild(document.createTextNode('Queue')); }
            else { send = btn('send', 'Send', ic('arrowUp'), function () { post({ t: 'send' }); }); }
            o.tool.appendChild(send);
            clear(o.fail); o.fail.className = p.progress === 'failed' ? 'fail' : '';
            if (p.progress === 'failed') { o.fail.appendChild(ic('warn')); o.fail.appendChild(el('span', null, 'Couldn\u2019t send the reply.')); o.fail.appendChild(btn('', null, document.createTextNode('Retry'), function () { post({ t: 'send' }); })); }
            if (p.focused && document.activeElement !== o.ta && !o.ta.disabled && (!prevFocused)) { o.ta.focus(); }
            prevFocused = p.focused;
          }
          var prevFocused = false;

          // ---- render
          function renderState(phase) {
            clear(topEl); clear(listEl); clear(replyHost); replyObj = null; clear(stateEl); stateEl.hidden = phase === 'none'; topEl.hidden = listEl.hidden = replyHost.hidden = true;
            if (phase === 'loading') { stateEl.appendChild(el('div', 'spin')); stateEl.appendChild(el('div', null, 'Loading conversation\u2026')); }
            else if (phase === 'failed') {
              stateEl.appendChild(ic('warn')); stateEl.appendChild(el('div', 'title', 'Couldn\u2019t read this conversation.')); stateEl.appendChild(el('div', null, 'Check your connection and try again.'));
              stateEl.appendChild(btn('sec', null, document.createTextNode('Try Again'), function () { post({ t: 'retry' }); }));
            }
          }
          function render(s) {
            S = s;
            var root = document.documentElement.style;
            Object.keys(s.vars || {}).forEach(function (k) { root.setProperty(k, s.vars[k]); });
            root.setProperty('--tint', s.tint); root.colorScheme = s.isDark ? 'dark' : 'light';
            if (s.gen !== gen) { gen = s.gen; destroyAll(); }
            if (s.phase !== 'loaded') { destroyAll(); renderState(s.phase); return; }
            stateEl.hidden = true; topEl.hidden = listEl.hidden = replyHost.hidden = false;
            renderTop(s);
            var seen = {}, prev = null;
            s.rows.forEach(function (r) {
              seen[r.id] = true;
              var R = rows[r.id];
              if (R && R.key !== rowKey(r)) { destroyRow(R); R = null; }
              if (!R) { R = createRow(r); rows[r.id] = R; }
              drawRow(R, r);
              var want = prev ? prev.nextSibling : listEl.firstChild;
              if (want !== R.el) listEl.insertBefore(R.el, want);
              prev = R.el;
            });
            Object.keys(rows).forEach(function (id) { if (!seen[id]) destroyRow(rows[id]); });
            renderReply(s);
            if (Math.abs(s.zoom - zoomNow) > 0.001) applyZoom(s.zoom);
          }
          chrome.webview.addEventListener('message', function (e) {
            var d = e.data; if (typeof d === 'string') { try { d = JSON.parse(d); } catch (x) { return; } }
            if (d && d.phase) render(d);
          });

          // ---- calls from the app
          function sel(id) { var R = rows[id]; return R && R.frame ? R.frame.contentWindow : null; }
          window.gn = {
            find: function (id, q, back, wraps) {
              var w = sel(id); if (!w) return false;
              Object.keys(rows).forEach(function (k) { if (k !== id) { var o = sel(k); if (o) { try { o.getSelection().removeAllRanges(); } catch (e) { /* gone */ } } } });
              var ok = false; try { ok = w.find(q, false, !!back, !!wraps, false, false, false); } catch (e) { ok = false; }
              if (ok) {
                var s = w.getSelection();
                if (s && s.rangeCount) { var rr = s.getRangeAt(0).getBoundingClientRect(), fr = rows[id].frame.getBoundingClientRect(); window.scrollBy(0, fr.top + rr.top - window.innerHeight / 3); }
              }
              return ok;
            },
            clearFind: function () { Object.keys(rows).forEach(function (k) { var o = sel(k); if (o) { try { o.getSelection().removeAllRanges(); } catch (e) { /* gone */ } } }); },
            selectedText: function () { var t = []; Object.keys(rows).forEach(function (k) { var o = sel(k); if (o) { var x = o.getSelection().toString(); if (x) t.push(x); } }); return t.join('\n\n'); },
            heights: function () { var h = {}; Object.keys(rows).forEach(function (k) { if (rows[k].frame) h[k] = rows[k].frame.offsetHeight; }); return h; },
            frames: function () { return Object.keys(rows).filter(function (k) { return rows[k].frame; }).length; },
            focusReply: function () { if (replyObj) replyObj.ta.focus(); }
          };
          post({ t: 'ready' });
        })();
        """;
}
