
namespace Organizer.App.Views;

/// <summary>
/// The page the preview runs in: its HTML, styles and script (rendering, scroll sync,
/// checkbox and link clicks, the hybrid editor), built once per process.
/// </summary>
public sealed partial class MarkdownPreview
{
    // ----- the page -----------------------------------------------------------------------------

    private static string BuildShell() => $$$"""
        <!DOCTYPE html>
        <html>
        <head>
        <meta charset="utf-8">
        <base href="https://{{{VirtualHost}}}/">
        <style>
        :root {
          --fg: #1b1b1b; --fg2: #5c5c5c; --link: #005fb8; --border: #e0e0e0; --code-bg: #ebebeb;
          --quote: #8a8a8a; --table-alt: #f7f7f7; --mark: #fff3a3; --active: rgba(0, 95, 184, 0.06); --md: #a0a0a0;
        }
        html[data-theme="dark"] {
          color-scheme: dark;
          --fg: #f0f0f0; --fg2: #a6a6a6; --link: #4cc2ff; --border: #3a3a3a; --code-bg: #333333;
          --quote: #8a8a8a; --table-alt: #262626; --mark: #6b5d1a; --active: rgba(76, 194, 255, 0.08); --md: #7c7c7c;
        }
        html, body { background: transparent; margin: 0; }
        body {
          color: var(--fg); font: 14px/1.6 "Segoe UI Variable Text", "Segoe UI", system-ui, sans-serif;
          padding: 4px 16px 24px 16px; word-wrap: break-word; overflow-wrap: break-word;
        }
        body.hybrid { min-height: calc(100vh - 28px); box-sizing: border-box; cursor: text; }
        #content > :first-child { margin-top: 8px; }
        h1, h2, h3, h4, h5, h6 { font-family: "Segoe UI Variable Display", "Segoe UI", system-ui, sans-serif; font-weight: 600; line-height: 1.3; margin: 1.4em 0 0.5em; }
        h1 { font-size: 1.7em; } h2 { font-size: 1.4em; } h3 { font-size: 1.2em; } h4 { font-size: 1.05em; }
        h1, h2 { padding-bottom: 0.25em; border-bottom: 1px solid var(--border); }
        p, ul, ol, pre, table, blockquote { margin: 0 0 0.9em; }
        a { color: var(--link); text-decoration: none; } a:hover { text-decoration: underline; }
        code, pre { font-family: "Cascadia Mono", "Cascadia Code", Consolas, monospace; font-size: 0.92em; }
        code { background: var(--code-bg); padding: 0.1em 0.35em; border-radius: 4px; }
        pre { background: var(--code-bg); padding: 10px 12px; border-radius: 6px; overflow-x: auto; }
        pre code { background: none; padding: 0; }
        blockquote { border-left: 3px solid var(--border); margin-left: 0; padding: 0.1em 1em; color: var(--quote); }
        ul, ol { padding-left: 1.6em; }
        li + li { margin-top: 0.15em; }
        li.task-list-item { list-style: none; margin-left: -1.4em; }
        input[type=checkbox] { margin: 0 0.5em 0 0; vertical-align: -1px; }
        body.hybrid input[type=checkbox] { cursor: pointer; }
        hr { border: 0; border-top: 1px solid var(--border); margin: 1.4em 0; }
        table { border-collapse: collapse; max-width: 100%; }
        th, td { border: 1px solid var(--border); padding: 5px 10px; text-align: left; vertical-align: top; }
        th { font-weight: 600; } tbody tr:nth-child(even) { background: var(--table-alt); }
        img { max-width: 100%; height: auto; }
        mark { background: var(--mark); color: inherit; }
        del { color: var(--fg2); }
        .footnotes { font-size: 0.9em; color: var(--fg2); }
        .empty { color: var(--fg2); font-style: italic; }

        /* The block being edited: its raw Markdown in a text area that grows with its content. The text is drawn by a
           layer behind the text area, which shows only its caret, so that the Markdown markers can be dimmed. */
        .edit {
          position: relative; margin: 0 0 0.9em; border-left: 2px solid var(--link); border-radius: 0 4px 4px 0; background: var(--active);
          white-space: pre-wrap; word-wrap: break-word; overflow-wrap: break-word;
        }
        .edit > * {
          display: block; width: 100%; box-sizing: border-box; margin: 0; padding: 2px 8px 2px 6px; border: 0;
          font: inherit; line-height: inherit; white-space: inherit; word-wrap: inherit; overflow-wrap: inherit;
        }
        .edit > .layer { position: absolute; inset: 0; overflow: hidden; pointer-events: none; color: var(--fg); }
        .edit > textarea { position: relative; background: transparent; color: transparent; caret-color: var(--fg); resize: none; overflow: hidden; outline: none; }
        .edit .md { color: var(--md); }
        .edit.h1, .edit.h2, .edit.h3, .edit.h4, .edit.h5, .edit.h6 {
          font-family: "Segoe UI Variable Display", "Segoe UI", system-ui, sans-serif; font-weight: 600; line-height: 1.3; margin: 1.4em 0 0.5em;
        }
        .edit.h1 { font-size: 1.7em; } .edit.h2 { font-size: 1.4em; } .edit.h3 { font-size: 1.2em; } .edit.h4 { font-size: 1.05em; }
        .edit.mono { font-family: "Cascadia Mono", "Cascadia Code", Consolas, monospace; font-size: 0.92em; }
        .edit.pre { background: var(--code-bg); border-radius: 6px; }
        .edit.pre > * { padding: 10px 12px; }
        .edit.hr { margin: 1.4em 0; }
        li > .edit { margin: 0; }
        li.editing { list-style: none; margin-left: -1.6em; }
        li.editing.task-list-item { margin-left: -1.6em; }
        blockquote > .edit { color: var(--fg); }
        #mirror { position: absolute; top: 0; left: -10000px; visibility: hidden; white-space: pre-wrap; word-wrap: break-word; overflow-wrap: break-word; box-sizing: border-box; }
        </style>
        </head>
        <body>
        <div id="content"></div>
        <div id="mirror"></div>
        <script>
        (function () {
          const content = document.getElementById('content');
          const mirror = document.getElementById('mirror');
          const host = window.chrome && window.chrome.webview;
          if (!host) { return; }

          const mode = { hybrid: false, editable: true, spellCheck: false };
          let token = 0;
          let lines = [];          // the source lines; kept current by the page while a block is being edited
          let edit = null;         // { start, after, box, ta, layer, initial, original, insertedBefore, insertedAfter, sent }
          let pendingCommit = null; // the body sent when a block was left, until its rendering arrives; older renderings are skipped meanwhile
          let needsRefresh = false; // the next rendering from the editor is applied even while editing (a block is not where it belongs)
          let moving = false;      // the text area is being re-mounted: not a real blur

          function canEdit() { return mode.hybrid && mode.editable; }
          window.addEventListener('error', function (e) { host.postMessage('error:' + e.message + ' @' + e.lineno); });

          // ----- messages -----
          host.addEventListener('message', function (e) {
            const m = String(e.data);
            if (m.startsWith('doc:')) {
              applyDocument(JSON.parse(m.substring(4)));
            } else if (m.startsWith('mode:')) {
              applyMode(JSON.parse(m.substring(5)));
            } else if (m.startsWith('theme:')) {
              document.documentElement.dataset.theme = m.substring(6);
            } else if (m === 'scroll:top') {
              window.scrollTo(0, 0);
            } else if (m === 'focus') {
              focusFirst();
            }
          });

          function send(commit) {
            const text = lines.join('\n');
            if (commit) { pendingCommit = text; }
            host.postMessage('edit:' + JSON.stringify({ token: token, text: text, commit: !!commit }));
          }

          function applyDocument(doc) {
            if (doc.token !== token) {
              if (edit) { discardEdit(); }
              token = doc.token;
              pendingCommit = null;
            } else if (!doc.fromEditor) {
              if (edit) { discardEdit(); } // the body changed elsewhere (reload, another program): the block being edited is gone
              pendingCommit = null;
            } else if (pendingCommit !== null) {
              // Only the rendering of the last commit is current: one of an earlier commit or of keystrokes
              // before it would put the screen (and the lines) back to before that change.
              if (doc.source !== pendingCommit) { return; }
              pendingCommit = null;
            } else if (edit && !needsRefresh) {
              return; // echo of our own keystrokes; the screen is refreshed when the block is left
            }
            moving = true;
            try {
              render(doc.html, doc.source);
              if (edit) { remount(); }
            } finally {
              moving = false;
            }
          }

          function placeholder() {
            return '<p class="empty">' + (canEdit() ? 'Click here to start writing.' : 'Nothing to preview yet.') + '</p>';
          }

          function render(html, source) {
            content.innerHTML = html.length ? html : placeholder();
            lines = source.length ? source.split('\n') : [];
            needsRefresh = false;
            applyCheckboxes();
          }

          function applyMode(m) {
            Object.assign(mode, m);
            document.body.classList.toggle('hybrid', canEdit());
            if (!canEdit() && edit) { commit(); }
            applyCheckboxes();
            const empty = content.querySelector('p.empty');
            if (empty) { empty.textContent = canEdit() ? 'Click here to start writing.' : 'Nothing to preview yet.'; }
          }

          function applyCheckboxes() {
            content.querySelectorAll('input[type=checkbox]').forEach(function (cb) { cb.disabled = !canEdit(); });
          }

          // ----- blocks -----
          // The innermost element with line numbers under el (a list item's own text rather than the item with its sub-list).
          function leafOf(el) {
            let leaf = el && el.closest('[data-line]');
            while (leaf) {
              const inner = leaf.querySelector('[data-line]');
              if (!inner) { break; }
              leaf = inner;
            }
            return leaf;
          }

          // The element the text area replaces: a code block's <pre>, otherwise the leaf itself.
          function unitElement(leaf) {
            if (leaf.tagName === 'CODE' && leaf.parentElement && leaf.parentElement.tagName === 'PRE') { return leaf.parentElement; }
            return leaf;
          }

          // The line numbers on the blocks are kept current (see shiftLines), so this is only a safety clamp.
          function lineRange(leaf) {
            const s = +leaf.dataset.line, e = +leaf.dataset.lineEnd;
            return { s: Math.max(0, Math.min(s, lines.length)), e: Math.max(-1, Math.min(e, lines.length - 1)) };
          }

          // `lines` gained or lost `d` lines at line `at`: the blocks on screen from there on (including
          // the ones that only end there) are renumbered, so several changes can wait for the next render
          // without their line numbers going stale. A block that changed keeps its first line (keepStart).
          function shiftLines(at, d, keepStart) {
            if (!d) { return; }
            content.querySelectorAll('[data-line]').forEach(function (el) {
              const s = +el.dataset.line, e = +el.dataset.lineEnd;
              if (keepStart ? s > at : s >= at) { el.dataset.line = s + d; }
              if (e >= at) { el.dataset.lineEnd = e + d; }
            });
          }

          function leaves() {
            return Array.from(content.querySelectorAll('[data-line]')).filter(function (el) { return !el.querySelector('[data-line]'); });
          }

          function classFor(el) {
            const tag = el.tagName.toLowerCase();
            if (/^h[1-6]$/.test(tag)) { return tag; }
            if (tag === 'pre') { return 'mono pre'; }
            if (tag === 'table') { return 'mono'; }
            if (tag === 'hr') { return 'hr'; }
            return '';
          }

          // ----- editing -----
          function openAt(leaf, caret) {
            if (!canEdit() || !leaf) { return; }
            commit();
            const range = lineRange(leaf);
            const el = unitElement(leaf);
            const text = lines.slice(range.s, range.e + 1).join('\n');
            const ed = createEditor(text, classFor(el));
            edit = { start: range.s, after: lines.length - (range.e + 1), box: ed.box, ta: ed.ta, layer: ed.layer, initial: text, original: el, insertedBefore: 0, insertedAfter: 0, sent: false };
            mount(ed.box, el);
            placeCaret(ed.ta, caret, leaf);
          }

          // A new, empty block whose first line is `at`; blank lines keep it apart from its neighbours.
          function openNew(at) {
            if (!canEdit()) { return; }
            const before = lines.slice(0, at), tail = lines.slice(at);
            const insertedBefore = before.length && before[before.length - 1].trim() !== '' ? 1 : 0;
            const insertedAfter = tail.length && tail[0].trim() !== '' ? 1 : 0;
            lines = before.concat(insertedBefore ? [''] : [], insertedAfter ? [''] : [], tail);
            shiftLines(at, insertedBefore + insertedAfter, false);
            openBlank(at + insertedBefore, tail.length + insertedAfter, insertedBefore, insertedAfter, false, null);
          }

          // An empty block at line `start` with `after` lines behind it, placed where its lines fall among the blocks on
          // screen; after `afterEl` instead while the block just left is still on screen (its rendering is on its way).
          function openBlank(start, after, insertedBefore, insertedAfter, sent, afterEl) {
            const empty = content.querySelector('p.empty');
            if (empty) { empty.remove(); }
            const ed = createEditor('', '');
            edit = { start: start, after: after, box: ed.box, ta: ed.ta, layer: ed.layer, initial: '', original: null, insertedBefore: insertedBefore, insertedAfter: insertedAfter, sent: sent };
            if (afterEl && afterEl.isConnected) { afterEl.after(ed.box); } else { placeBlank(ed.box, start); }
            autosize(ed.ta);
            focusTextarea(ed.ta);
          }

          // Puts the text area of an empty block among the blocks on screen, where line `start` falls.
          function placeBlank(box, start) {
            const all = leaves();
            const next = all.find(function (el) { return lineRange(el).s >= start; });
            const prev = all.filter(function (el) { return lineRange(el).e < start; }).pop();
            const target = next ? topLevel(unitElement(next)) : null;
            if (target && prev && target.contains(prev)) {
              unitElement(prev).after(box); // between two items of one list: under the first until the next render
              needsRefresh = true;
            } else {
              content.insertBefore(box, target);
            }
          }

          function topLevel(el) {
            while (el.parentElement && el.parentElement !== content) { el = el.parentElement; }
            return el;
          }

          function createEditor(text, cls) {
            const box = document.createElement('div');
            box.className = 'edit ' + cls;
            const layer = document.createElement('div');
            layer.className = 'layer';
            const ta = document.createElement('textarea');
            ta.spellcheck = !!mode.spellCheck;
            ta.rows = 1;
            ta.value = text;
            ta.addEventListener('input', onInput);
            ta.addEventListener('blur', function () { if (!moving) { commit(); } });
            ta.addEventListener('keydown', onKeyDown);
            box.appendChild(layer);
            box.appendChild(ta);
            paint(ta, layer);
            return { box: box, ta: ta, layer: layer };
          }

          function mount(box, el) {
            el.replaceWith(box);
            const li = box.closest('li');
            if (li) { li.classList.add('editing'); }
            autosize(box.lastElementChild);
          }

          function unmount(box, original) {
            const li = box.closest('li');
            if (li) { li.classList.remove('editing'); }
            if (original) { box.replaceWith(original); } else { box.remove(); }
          }

          function focusTextarea(ta) {
            moving = true;
            try { ta.focus({ preventScroll: true }); } finally { moving = false; }
          }

          function syncLines() {
            const before = lines.slice(0, edit.start);
            const tail = edit.after ? lines.slice(lines.length - edit.after) : [];
            lines = before.concat(edit.ta.value.split('\n'), tail);
          }

          function onInput(e) {
            edit.sent = true;
            syncLines();
            paint(edit.ta, edit.layer);
            autosize(e.target);
            send(false);
          }

          // Leaves the block: its raw text goes back to being rendered.
          function commit() {
            if (!edit) { return; }
            const current = edit;
            edit = null;
            const changed = current.ta.value !== current.initial;
            unmount(current.box, current.original);
            if (changed) {
              // An existing block owned its initial lines; a new one owned none until something was typed.
              const was = current.original ? current.initial.split('\n').length : 0;
              shiftLines(current.start, current.ta.value.split('\n').length - was, !!current.original);
              send(true);
            } else {
              if (!current.original) { // a new block that stayed empty: its line and the blank lines around it go
                const at = current.start - current.insertedBefore;
                lines = lines.slice(0, at).concat(lines.slice(lines.length - current.after + current.insertedAfter));
                shiftLines(at, -(current.insertedBefore + current.insertedAfter), false); // the blocks were never numbered with the block's own line
              }
              if (current.sent) { send(true); } // the editor saw what was typed and deleted, or the blank lines
            }
            if (!content.childElementCount) { content.innerHTML = placeholder(); }
          }

          // Enter on an empty line finishes the block: it is rendered again and a new block is opened where the caret was.
          function finishOnEmptyLine(ta) {
            if (ta.selectionStart !== ta.selectionEnd || edit.box.classList.contains('pre')) { return false; }
            const b = lineBounds(ta);
            if (ta.value.substring(b.from, b.to).trim() !== '') { return false; }
            if (ta.value.trim() !== '') { finishBlock(ta, b); }
            return true; // an empty block gains nothing from more empty lines
          }

          function finishBlock(ta, b) {
            const value = ta.value;
            const k = (value.substring(0, b.from).match(/\n/g) || []).length; // the empty line's index within the block
            const rest = b.to < value.length ? value.substring(b.to + 1).split('\n') : null; // the block's lines below it
            const tail = edit.after ? lines.slice(lines.length - edit.after) : [];
            const following = rest ? rest[0] : tail[0];
            const insertedAfter = following !== undefined && following.trim() !== '' ? 1 : 0;
            if (insertedAfter) { ta.value = value.substring(0, b.to) + '\n' + value.substring(b.to); }
            syncLines();
            const start = edit.start + k + 1;
            const after = edit.after + insertedAfter + (rest ? rest.length : 0);
            const original = edit.original;
            commit();
            const sent = pendingCommit !== null; // the block just left changed: its rendering is on its way
            openBlank(start, after, rest ? 0 : 1, insertedAfter, sent, sent ? original : null);
          }

          function discardEdit() {
            const current = edit;
            edit = null;
            unmount(current.box, current.original);
          }

          // A fresh rendering arrived while a block is being edited: keep the text area, in its place in the new blocks.
          function remount() {
            const current = edit;
            const ta = current.ta;
            const selStart = ta.selectionStart, selEnd = ta.selectionEnd;
            const endInDom = lines.length - current.after - 1; // lines are the fresh rendering's here
            syncLines();
            const hit = leaves().filter(function (el) {
              const s = +el.dataset.line, e = +el.dataset.lineEnd;
              return e >= current.start && s <= endInDom;
            }).map(unitElement).filter(function (el, i, all) { return all.indexOf(el) === i; });
            if (hit.length) {
              current.original = hit[0];
              hit.slice(1).forEach(function (el) { el.remove(); });
              mount(current.box, hit[0]);
            } else {
              const empty = content.querySelector('p.empty');
              if (empty) { empty.remove(); }
              current.original = null;
              placeBlank(current.box, current.start);
              autosize(ta);
            }
            ta.focus({ preventScroll: true });
            ta.setSelectionRange(selStart, selEnd);
          }

          function autosize(ta) {
            ta.style.height = 'auto';
            ta.style.height = ta.scrollHeight + 'px';
          }

          // ----- caret -----
          function placeCaret(ta, caret, leaf) {
            let pos = ta.value.length;
            if (caret === 'start') {
              pos = 0;
            } else if (caret && typeof caret === 'object') {
              pos = mapCaret(ta.value, leaf.textContent, caret.rendered);
            } else if (/(^|\n)\s*(```|~~~)[^\n]*$/.test(ta.value)) {
              pos = ta.value.lastIndexOf('\n'); // a fenced block: before the closing fence, not after it
            }
            focusTextarea(ta);
            ta.setSelectionRange(pos, pos);
          }

          // Where in the leaf's rendered text the click landed.
          function caretFromPoint(x, y, leaf) {
            const range = document.caretRangeFromPoint(x, y);
            if (!range || !leaf.contains(range.startContainer)) { return 'end'; }
            const walker = document.createTreeWalker(leaf, NodeFilter.SHOW_TEXT);
            let offset = 0, node;
            while ((node = walker.nextNode())) {
              if (node === range.startContainer) {
                const rendered = offset + range.startOffset;
                const text = leaf.textContent;
                // past the end of a code block: on its last line, not after the newline that closes it
                return { rendered: rendered >= text.length && text.endsWith('\n') ? text.length - 1 : rendered };
              }
              offset += node.data.length;
            }
            return 'end';
          }

          // Source offset of the rendered-text offset: walks the source, consuming rendered characters as they appear in it.
          function mapCaret(source, rendered, offset) {
            let i = 0, j = 0;
            while (i < source.length && j < offset) {
              if (source[i] === rendered[j]) { j++; }
              i++;
            }
            return i;
          }

          // Is the caret on the first / last visual line of the text area? Measured on a mirror element.
          function caretEdges(ta) {
            const cs = getComputedStyle(ta);
            ['fontFamily', 'fontSize', 'fontWeight', 'fontStyle', 'lineHeight', 'letterSpacing', 'wordSpacing', 'paddingTop', 'paddingRight', 'paddingBottom', 'paddingLeft']
              .forEach(function (p) { mirror.style[p] = cs[p]; });
            mirror.style.borderLeft = cs.borderLeftWidth + ' solid transparent';
            mirror.style.width = ta.getBoundingClientRect().width + 'px';
            const pos = ta.selectionStart;
            mirror.textContent = '\u200b';
            const one = mirror.offsetHeight;
            mirror.textContent = ta.value.substring(0, pos) + '\u200b';
            const before = mirror.offsetHeight;
            mirror.textContent = ta.value + '\u200b';
            const all = mirror.offsetHeight;
            return { first: before <= one, last: before >= all };
          }

          // ----- keyboard -----
          function onKeyDown(e) {
            const ta = e.target;
            if (e.key === 'Escape') {
              e.preventDefault();
              commit();
            } else if (e.key === 'Tab' && !e.ctrlKey && !e.altKey) {
              e.preventDefault();
              if (e.shiftKey) { outdent(ta); } else { indent(ta); }
            } else if (e.key === 'Enter' && !e.shiftKey && !e.ctrlKey && !e.altKey) {
              if (continueList(ta) || finishOnEmptyLine(ta)) { e.preventDefault(); }
            } else if (e.ctrlKey && !e.altKey && (e.key === 'b' || e.key === 'B')) {
              e.preventDefault();
              wrap(ta, '**');
            } else if (e.ctrlKey && !e.altKey && (e.key === 'i' || e.key === 'I')) {
              e.preventDefault();
              wrap(ta, '_');
            } else if (e.key === 'ArrowUp' && !e.shiftKey && !e.ctrlKey && !e.altKey) {
              if (caretEdges(ta).first) { e.preventDefault(); moveTo(-1); }
            } else if (e.key === 'ArrowDown' && !e.shiftKey && !e.ctrlKey && !e.altKey) {
              if (caretEdges(ta).last) { e.preventDefault(); moveTo(1); }
            }
          }

          document.addEventListener('keydown', function (e) {
            if (e.ctrlKey && !e.altKey && (e.key === 's' || e.key === 'S')) {
              e.preventDefault();
              commit();
              host.postMessage('key:save');
            }
          });

          function insertText(ta, text) {
            document.execCommand('insertText', false, text); // undoable, unlike setting value
          }

          function wrap(ta, marker) {
            const start = ta.selectionStart, end = ta.selectionEnd;
            const selected = ta.value.substring(start, end);
            if (selected.length >= 2 * marker.length && selected.startsWith(marker) && selected.endsWith(marker)) {
              const inner = selected.substring(marker.length, selected.length - marker.length);
              insertText(ta, inner);
              ta.setSelectionRange(start, start + inner.length);
              return;
            }
            insertText(ta, marker + selected + marker);
            ta.setSelectionRange(start + marker.length, start + marker.length + selected.length);
          }

          function lineBounds(ta) {
            const v = ta.value;
            const from = v.lastIndexOf('\n', ta.selectionStart - 1) + 1;
            let to = v.indexOf('\n', ta.selectionEnd);
            if (to < 0) { to = v.length; }
            return { from: from, to: to };
          }

          function indent(ta) {
            const start = ta.selectionStart, end = ta.selectionEnd;
            if (ta.value.substring(start, end).indexOf('\n') < 0) {
              insertText(ta, '  ');
              return;
            }
            const b = lineBounds(ta);
            const block = ta.value.substring(b.from, b.to);
            const indented = '  ' + block.replace(/\n/g, '\n  ');
            ta.setSelectionRange(b.from, b.to);
            insertText(ta, indented);
            ta.setSelectionRange(b.from, b.from + indented.length);
          }

          function outdent(ta) {
            const b = lineBounds(ta);
            const block = ta.value.substring(b.from, b.to);
            const outdented = block.replace(/(^|\n) {1,2}/g, '$1');
            if (outdented === block) { return; }
            const start = ta.selectionStart, end = ta.selectionEnd;
            ta.setSelectionRange(b.from, b.to);
            insertText(ta, outdented);
            if (start === end) {
              const pos = Math.max(b.from, start - (block.length - outdented.length));
              ta.setSelectionRange(pos, pos);
            } else {
              ta.setSelectionRange(b.from, b.from + outdented.length);
            }
          }

          // Enter inside a list item starts the next item; Enter on an empty item ends the list, and the block with it.
          function continueList(ta) {
            if (ta.selectionStart !== ta.selectionEnd || edit.box.classList.contains('pre')) { return false; }
            const b = lineBounds(ta);
            const line = ta.value.substring(b.from, b.to);
            const m = /^(\s*)([-*+]|\d+)([.)]?)(\s+)(\[[ xX]\]\s+)?/.exec(line);
            if (!m || (/\d/.test(m[2]) && !m[3])) { return false; }
            if (line.trimEnd() === m[0].trimEnd()) {
              ta.setSelectionRange(b.from, b.to);
              insertText(ta, '');
              if (ta.value.trim() !== '') { finishBlock(ta, lineBounds(ta)); }
              return true;
            }
            const marker = m[3] ? (parseInt(m[2], 10) + 1) + m[3] : m[2];
            insertText(ta, '\n' + m[1] + marker + m[4] + (m[5] ? '[ ] ' : ''));
            return true;
          }

          // Up from the first line / Down from the last line: the neighbouring block.
          function moveTo(direction) {
            const box = edit.box;
            const all = Array.from(content.querySelectorAll('[data-line], div.edit')).filter(function (el) {
              return el === box || !el.querySelector('[data-line]');
            });
            const index = all.indexOf(box);
            let target = null;
            for (let i = index + direction; i >= 0 && i < all.length; i += direction) {
              if (all[i] !== box && !all[i].contains(box)) { target = all[i]; break; }
            }
            if (!target) { return; }
            openAt(target, direction < 0 ? 'end' : 'start');
          }

          function focusFirst() {
            if (!canEdit() || edit) { return; }
            const first = leaves()[0];
            if (first) { openAt(first, 'start'); } else { openNew(lines.length); }
          }

          // ----- clicks -----
          content.addEventListener('click', function (e) {
            const a = e.target.closest('a[href]');
            if (a) {
              const href = a.getAttribute('href') || '';
              if (href.startsWith('#')) { return; }
              e.preventDefault();
              host.postMessage('link:' + href);
              return;
            }
            if (!canEdit() || (edit && e.target === edit.ta)) { return; }
            if (e.target.matches('input[type=checkbox]')) {
              toggleTask(e.target);
              return;
            }
            const selection = window.getSelection();
            if (selection && !selection.isCollapsed) { return; } // text was selected to be copied
            openAtPoint(e.clientX, e.clientY);
          });

          document.body.addEventListener('click', function (e) {
            if (e.target === document.body && canEdit()) { openAtPoint(e.clientX, e.clientY); }
          });

          function openAtPoint(x, y) {
            commit();
            const target = document.elementFromPoint(x, y) || content;
            const hit = target.closest('[data-line]');
            if (hit && !hit.querySelector('[data-line]')) {
              openAt(hit, caretFromPoint(x, y, hit));
              return;
            }
            const near = nearestLeaf(y, hit || content);
            if (near) { openAt(near.leaf, near.caret); } else { openNew(lines.length); }
          }

          // A click between blocks: the block above it (below the last block of the document: a new one).
          function nearestLeaf(y, scope) {
            const all = leaves().filter(function (el) { return scope.contains(el); });
            let above = null;
            for (const el of all) {
              const r = el.getBoundingClientRect();
              if (r.top <= y && y <= r.bottom) { return { leaf: el, caret: 'end' }; }
              if (r.bottom < y) { above = el; }
            }
            if (!above) { return all.length ? { leaf: all[0], caret: 'start' } : null; }
            if (scope === content && above === all[all.length - 1]) { return null; }
            return { leaf: above, caret: 'end' };
          }

          function toggleTask(cb) {
            const leaf = leafOf(cb);
            if (!leaf) { return; }
            commit();
            const range = lineRange(leaf);
            const line = lines[range.s];
            const toggled = line.replace(/^(\s*(?:[-*+]|\d+[.)])\s+\[)([ xX])\]/, function (_, p, c) { return p + (c === ' ' ? 'x' : ' ') + ']'; });
            if (toggled === line) { return; }
            lines[range.s] = toggled;
            send(true);
          }

          // ----- markers -----
          // The layer behind the text area: the same text, Markdown markers dimmed.
          function paint(ta, layer) {
            layer.innerHTML = highlight(ta.value) + '\n';
          }

          function esc(s) { return s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;'); }
          function md(s) { return '<span class="md">' + esc(s) + '</span>'; }

          const fenceLine = /^\s*(```|~~~)/;
          const ruleLine = /^\s*([-*_])(\s*\1){2,}\s*$/;
          const setextLine = /^\s*=+\s*$/;
          const delimiterLine = /^\s*\|?(\s*:?-+:?\s*\|)*\s*:?-+:?\s*\|?\s*$/;
          const prefixMarker = /^\s*(?:>\s?|#{1,6}(?=\s|$)\s*|[-*+](?=\s)\s*(?:\[[ xX]\](?=\s)\s*)?|\d+[.)](?=\s)\s*)/;
          const inlineMarker = /(\\[^\n])|(`+)([\s\S]*?)\2(?!`)|(!?\[)([^\]\n]*)(\]\([^)\n]*\)|\]\[[^\]\n]*\])|\*{1,3}|(?<![A-Za-z0-9])_{1,3}|_{1,3}(?![A-Za-z0-9])|~{1,2}|==|\||`+/g;

          function highlight(text) {
            return text.split('\n').map(highlightLine).join('\n');
          }

          function highlightLine(line) {
            if (fenceLine.test(line) || ruleLine.test(line) || setextLine.test(line) || delimiterLine.test(line)) { return md(line); }
            let out = '', rest = line, m;
            while ((m = prefixMarker.exec(rest))) {
              out += md(m[0]);
              rest = rest.substring(m[0].length);
              if (m[0].trimStart()[0] === '#') { break; }
            }
            return out + highlightInline(rest);
          }

          function highlightInline(text) {
            const re = new RegExp(inlineMarker.source, 'g');
            let out = '', last = 0, m;
            while ((m = re.exec(text))) {
              out += esc(text.substring(last, m.index));
              last = m.index + m[0].length;
              if (m[1]) {
                out += esc(m[1]);
              } else if (m[2]) {
                out += md(m[2]) + esc(m[3]) + md(m[2]);
              } else if (m[4]) {
                out += md(m[4]) + highlightInline(m[5]) + md(m[6]);
              } else {
                out += md(m[0]);
              }
            }
            return out + esc(text.substring(last));
          }

          host.postMessage('ready');
        })();
        </script>
        </body>
        </html>
        """;
}
