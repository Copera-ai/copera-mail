namespace GNative.Desktop.Reader;

/// <summary>Style of the conversation page. Colours come only from the theme custom properties the page receives (the design tokens).</summary>
internal static class ConversationHostStyles
{
    public const string Css = """
        :root { --gutter: 60px; --lc: 33px; --av: 32px; --tr: 20px; --card: 12px; --sans: 'Segoe UI Variable Text','Segoe UI',sans-serif; --mono: 'Cascadia Mono',Consolas,monospace; }
        * { box-sizing: border-box; }
        [hidden] { display: none !important; }
        html { background: var(--bg-surface); color: var(--text); font: 14px/1.45 var(--sans); }
        body { margin: 0; padding-bottom: 28px; overflow-x: hidden; }
        button { font: inherit; color: inherit; background: none; border: 0; padding: 0; cursor: default; }
        button:focus-visible, textarea:focus-visible { outline: 2px solid var(--acc-n); outline-offset: 1px; }
        ::-webkit-scrollbar { width: 12px; }
        ::-webkit-scrollbar-thumb { background: var(--border); border-radius: 6px; border: 3px solid var(--bg-surface); }
        .ic { font-family: 'Segoe Fluent Icons','Segoe MDL2 Assets'; font-size: 14px; line-height: 1; display: inline-block; }
        .mono { font-family: var(--mono); font-size: 11px; color: var(--text-3); white-space: nowrap; }
        .state { display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 12px; height: 100vh; color: var(--text-3); font-size: 13px; }
        .state .title { font-size: 15px; font-weight: 600; color: var(--text); }
        .state .ic { font-size: 22px; color: var(--danger); }
        .spin { width: 18px; height: 18px; border: 2px solid var(--border); border-top-color: var(--text-2); border-radius: 50%; animation: spin 0.9s linear infinite; }
        @keyframes spin { to { transform: rotate(360deg); } }
        .sec { background: var(--bg-inset); border: 1px solid var(--border); border-radius: 8px; height: 30px; padding: 0 12px; font-size: 13px; }
        .sec:hover { background: var(--bg-hover); }
        .pri { background: var(--btn); color: var(--on-btn); border-radius: 8px; height: 32px; padding: 0 14px; font-size: 13px; font-weight: 600; }
        .iconbtn { width: 28px; height: 28px; border-radius: 7px; color: var(--text-2); display: inline-flex; align-items: center; justify-content: center; }
        .iconbtn:hover { background: var(--bg-hover); color: var(--text); }
        .iconbtn.on { color: var(--acc-a); }

        .head { padding: 10px var(--tr) 14px 23px; }
        .head h1 { font-size: 22px; line-height: 1.25; font-weight: 600; margin: 0 0 12px; user-select: text; }
        .chips { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
        .chip { display: inline-flex; align-items: center; gap: 6px; height: 22px; padding: 0 9px; border-radius: 11px; background: var(--bg-raised); border: 1px solid var(--border); font-size: 13px; color: var(--text-2); }
        .chip .dot { width: 8px; height: 8px; border-radius: 50%; background: var(--tint); }
        .chip .sq { width: 8px; height: 8px; border-radius: 2px; }
        .count { font-size: 13px; color: var(--text-3); }
        .snooze { display: flex; align-items: center; gap: 8px; margin-top: 12px; height: 34px; padding: 0 12px; background: var(--bg-inset); border: 1px solid var(--border); border-radius: 9px; font-size: 13px; }
        .snooze .ic { color: var(--acc-a); }
        .snooze .dotsep { color: var(--text-3); }
        .snooze button { color: var(--acc-n); }
        .banner { margin: 0 var(--tr) 14px 23px; padding: 16px; display: flex; align-items: center; gap: 16px; background: var(--bg-raised); border: 1px solid var(--tint); border-radius: var(--card); }
        .banner .grow { flex: 1; display: flex; flex-direction: column; gap: 10px; }
        .banner .t { font-size: 15px; font-weight: 600; }
        .banner .cap { font-size: 13px; color: var(--text-3); }
        .codes { display: flex; gap: 14px; }
        .codes .g { display: flex; gap: 6px; }
        .codes .c { width: 32px; height: 42px; display: flex; align-items: center; justify-content: center; font: 600 22px var(--mono); background: var(--bg-inset); border: 1px solid var(--border); border-radius: 8px; }
        .summary { margin: 0 var(--tr) 14px 23px; padding: 14px; display: flex; align-items: flex-start; gap: 10px; background: var(--bg-inset); border: 1px solid var(--border); border-radius: var(--card); font-size: 14px; }
        .summary .ic { color: var(--tint); margin-top: 3px; }
        .summary .body { flex: 1; user-select: text; }
        .summary b { font-weight: 600; }
        .summary .err { color: var(--danger); font-size: 13px; }
        .summary .hint { color: var(--text-2); font-size: 13px; }

        .row { display: flex; align-items: stretch; position: relative; }
        .gutter { position: relative; flex: none; width: var(--gutter); }
        .ln { position: absolute; left: calc(var(--lc) - 1px); width: 2px; background: var(--tint); }
        .ln.dashed { background: repeating-linear-gradient(to bottom, var(--tint) 0 4px, transparent 4px 8px); }
        .ln.hide { display: none; }
        .node { position: absolute; left: calc(var(--lc) - 16px); width: var(--av); height: var(--av); border-radius: 50%; box-shadow: 0 0 0 3px var(--bg-surface); background: var(--bg-surface); display: flex; align-items: center; justify-content: center; font-size: 12px; font-weight: 700; color: var(--tint); border: 1.5px solid var(--tint); }
        .node.filled { background: var(--tint); color: var(--on-acc); }
        .node.dash { border-style: dashed; font: 600 13px var(--mono); }
        .main { flex: 1; min-width: 0; padding-right: var(--tr); }
        .collapsed { display: flex; align-items: center; gap: 14px; height: 40px; width: 100%; text-align: left; }
        .collapsed:hover, .draftrow:hover { background: color-mix(in srgb, var(--bg-hover) 35%, transparent); }
        .collapsed .who { font-weight: 500; font-size: 15px; white-space: nowrap; }
        .collapsed .who.unread { font-weight: 700; }
        .collapsed .snip { flex: 1; min-width: 0; color: var(--text-3); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
        .collapsed .ic { color: var(--text-3); font-size: 11px; }
        .draftrow { display: flex; align-items: center; gap: 12px; height: 40px; width: 100%; text-align: left; }
        .draftrow .tag { height: 18px; padding: 0 6px; border: 1px solid var(--acc-a); color: var(--acc-a); border-radius: 4px; font-size: 12px; font-weight: 500; display: inline-flex; align-items: center; }
        .draftrow .snip { flex: 1; min-width: 0; color: var(--text-2); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
        .draftrow .snip.empty { color: var(--text-3); }
        .draftrow .ic { color: var(--text-3); font-size: 11px; }
        .earlier { display: flex; align-items: center; gap: 14px; height: 40px; }
        .earlier .cap { display: inline-flex; align-items: center; gap: 8px; height: 32px; padding: 0 14px; border-radius: 16px; background: var(--bg-raised); border: 1px solid var(--border); font-size: 15px; font-weight: 600; white-space: nowrap; }
        .earlier .ppl { flex: 1; min-width: 0; color: var(--text-3); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }

        .card { margin: 5px 0; padding: 14px 18px 18px; background: var(--bg-raised); border: 1px solid var(--border); border-radius: var(--card); }
        .chead { display: flex; align-items: flex-start; gap: 12px; }
        .chead .l { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 2px; }
        .chead .nm { display: flex; align-items: baseline; gap: 10px; text-align: left; min-width: 0; }
        .chead .nm b { font-size: 15px; font-weight: 600; white-space: nowrap; }
        .chead .nm span { font-size: 13px; color: var(--text-3); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
        .chead .rc { font-size: 13px; color: var(--text-3); display: inline-flex; align-items: center; gap: 4px; text-align: left; }
        .chead .rc .ic { font-size: 9px; }
        .chead .dt { padding-top: 3px; }
        .acts { display: flex; gap: 2px; }
        .acts .hov { display: none; gap: 2px; }
        .card:hover .acts .hov, .card:focus-within .acts .hov { display: flex; }
        .acts .st { display: none; }
        .card:hover .acts .st, .card:focus-within .acts .st, .acts .st.on { display: inline-flex; }
        .details { display: grid; grid-template-columns: auto 1fr; gap: 3px 10px; margin-top: 8px; font-size: 12px; user-select: text; }
        .details .k { color: var(--text-3); text-align: right; }
        .details .v { color: var(--text-2); }
        .remote { display: flex; align-items: center; gap: 10px; min-height: 40px; padding: 0 12px; margin-top: 16px; background: var(--bg-inset); border: 1px solid var(--border); border-radius: 9px; font-size: 13px; }
        .remote .ic { color: var(--text-3); }
        .remote .grow { flex: 1; }
        .remote .trk { font-size: 12px; color: var(--text-2); text-decoration: underline; }
        .bodywrap { margin-top: 16px; }
        .remote + .bodywrap { margin-top: 10px; }
        iframe.msg { display: block; width: 100%; height: 24px; border: 0; background: transparent; /* same colour scheme as the message document, else the frame gets an opaque canvas */ }
        .qt { margin-top: 8px; width: 34px; height: 20px; border-radius: 10px; background: var(--bg-inset); border: 1px solid var(--border); color: var(--text-2); display: flex; align-items: center; justify-content: center; }
        .extras { margin-top: 10px; display: flex; gap: 10px; }
        .atts { margin-top: 14px; display: flex; flex-direction: column; gap: 10px; }
        .thumbs { display: flex; flex-wrap: wrap; gap: 8px; }
        .thumb { width: 150px; height: 112px; border-radius: 8px; overflow: hidden; border: 1px solid var(--border); background: var(--bg-inset); padding: 0; }
        .thumb img { width: 100%; height: 100%; object-fit: cover; display: block; }
        .files { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
        .file { display: inline-flex; align-items: center; gap: 10px; height: 38px; padding: 0 12px; background: var(--bg-surface); border: 1px solid var(--border); border-radius: 9px; font-size: 15px; font-weight: 600; max-width: 100%; }
        .file .ic { color: var(--danger); font-size: 15px; }
        .file .nm { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
        .files .sum { margin-left: auto; font-size: 13px; color: var(--text-3); white-space: nowrap; }

        .menu { position: fixed; z-index: 50; min-width: 200px; padding: 4px; background: var(--bg-raised); border: 1px solid var(--border); border-radius: 10px; box-shadow: 0 8px 28px rgba(0,0,0,0.35); }
        .menu button { display: flex; align-items: center; width: 100%; height: 28px; padding: 0 10px; border-radius: 6px; font-size: 13px; text-align: left; gap: 8px; }
        .menu button:hover:not(:disabled) { background: var(--bg-hover); }
        .menu button:disabled { color: var(--text-3); }
        .menu button.danger { color: var(--danger); }
        .menu hr { border: 0; border-top: 1px solid var(--border); margin: 4px 0; }
        .menu .ck { width: 14px; font-size: 11px; }

        .sugg { display: flex; flex-wrap: wrap; align-items: center; gap: 10px; padding: 10px 0; }
        .sugg .s { height: 32px; padding: 0 14px; border: 1px solid var(--border); border-radius: 16px; font-size: 13px; }
        .sugg .s:hover { background: var(--bg-hover); }
        .sugg .more { height: 32px; padding: 0 8px; color: var(--text-2); font-size: 13px; display: inline-flex; align-items: center; gap: 6px; }
        .rbox { margin-top: 4px; padding: 14px 12px 12px 16px; background: var(--bg-inset); border: 1px solid var(--border); border-radius: var(--card); display: flex; flex-direction: column; gap: 10px; }
        .rbox.focus { border-color: var(--tint); box-shadow: inset 0 0 0 1px var(--tint); }
        .rbox.failed { border-color: var(--danger); box-shadow: inset 0 0 0 1px var(--danger); }
        .rrow { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
        .rrow .mode { display: inline-flex; align-items: center; gap: 6px; height: 28px; padding: 0 10px; border-radius: 7px; background: var(--bg-hover); font-size: 13px; }
        .rrow .pill { height: 28px; padding: 0 12px; border: 1px solid var(--border); border-radius: 14px; display: inline-flex; align-items: center; font-size: 13px; }
        .rrow .grow { flex: 1; }
        .rrow .dim { font-size: 13px; color: var(--text-3); }
        textarea.rt { width: 100%; resize: none; border: 0; outline: 0; background: transparent; color: var(--text); font: 14px/1.45 var(--sans); padding: 0; min-height: 21px; max-height: 260px; overflow-y: auto; }
        textarea.rt::placeholder { color: var(--text-3); }
        .rtool { display: flex; align-items: center; gap: 10px; }
        .from { display: inline-flex; align-items: center; gap: 8px; height: 30px; padding: 0 10px; border-radius: 7px; background: var(--bg-hover); font-size: 13px; }
        .from .d { width: 8px; height: 8px; border-radius: 50%; }
        .from .ic { font-size: 9px; color: var(--text-3); }
        .ai { display: inline-flex; align-items: center; gap: 6px; font-size: 13px; color: var(--text-2); }
        .hint { font-size: 12px; color: var(--text-3); }
        .send { width: 32px; height: 32px; border-radius: 16px; background: var(--tint); color: var(--on-acc); display: inline-flex; align-items: center; justify-content: center; }
        .send.wide { width: auto; padding: 0 14px; gap: 6px; font-weight: 600; font-size: 13px; }
        .fail { display: flex; align-items: center; gap: 8px; font-size: 13px; color: var(--danger); }
        .fail button { color: var(--text); text-decoration: underline; }
        """;
}
