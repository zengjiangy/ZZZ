using Microsoft.Web.WebView2.Core;
using ZZZ.Configuration;

namespace ZZZ.Services;

public static class WebDarkModeService
{
    public const string SmartScript = """
        (() => {
          const apply = () => {
            if (!document.documentElement) return;
            document.documentElement.dataset.zzzSmartDark = '1';
            document.documentElement.style.setProperty('color-scheme', 'dark', 'important');
            document.documentElement.style.setProperty('background-color', '#111318', 'important');
          };
          apply();
          document.addEventListener('DOMContentLoaded', apply, { once: true });
        })();
        """;

    public const string ResetScript = """
        (() => {
          try {
            window.__zzzStrongDarkActive = false;
            if (window.__zzzStrongDarkObserver) {
              try { window.__zzzStrongDarkObserver.disconnect(); } catch {}
              window.__zzzStrongDarkObserver = null;
            }
            if (window.__zzzStrongDarkRestorers && typeof window.__zzzStrongDarkRestorers.forEach === 'function') {
              window.__zzzStrongDarkRestorers.forEach((saved, el) => {
                try {
                  if (!el || !el.style) return;
                  for (const [prop, entry] of Object.entries(saved)) {
                    if (entry.value) el.style.setProperty(prop, entry.value, entry.priority);
                    else el.style.removeProperty(prop);
                  }
                } catch {}
              });
              window.__zzzStrongDarkRestorers.clear();
            }
            document.getElementById('zzz-strong-dark-style')?.remove();
            const root = document.documentElement;
            if (root && (root.dataset.zzzSmartDark === '1' || root.dataset.zzzForceDark === '1')) {
              root.style.removeProperty('color-scheme');
              root.style.removeProperty('background');
              root.style.removeProperty('background-color');
              delete root.dataset.zzzSmartDark;
              delete root.dataset.zzzForceDark;
            }
            if (document.body && document.body.dataset.zzzForceDark === '1') {
              document.body.style.removeProperty('background-color');
              delete document.body.dataset.zzzForceDark;
            }
          } catch {}
        })();
        """;

    // Native Chromium auto-dark does most of the work. This fallback remaps bright
    // DOM colors, including dynamically inserted content and open shadow roots.
    public const string ForceScript = """
        (() => {
          if (window.__zzzStrongDarkActive) return;
          window.__zzzStrongDarkActive = true;
          const SKIP = new Set(['IMG','VIDEO','CANVAS','SVG','PICTURE','IFRAME','OBJECT','EMBED']);
          const seen = new WeakSet();
          const restorers = window.__zzzStrongDarkRestorers = window.__zzzStrongDarkRestorers || new Map();
          const setTracked = (el, prop, value) => {
            let saved = restorers.get(el);
            if (!saved) { saved = Object.create(null); restorers.set(el, saved); }
            if (!(prop in saved)) {
              saved[prop] = { value: el.style.getPropertyValue(prop), priority: el.style.getPropertyPriority(prop) };
            }
            el.style.setProperty(prop, value, 'important');
          };
          const scheduleIdle = callback => window.requestIdleCallback
            ? window.requestIdleCallback(callback, { timeout: 100 })
            : window.setTimeout(() => {
              const started = Date.now();
              callback({ timeRemaining: () => Math.max(0, 8 - Date.now() + started) });
            }, 16);
          const parse = value => {
            const m = value && value.match(/rgba?\((\d+)[, ]+(\d+)[, ]+(\d+)(?:[, /]+([\d.]+))?\)/i);
            return m ? [+m[1], +m[2], +m[3], m[4] === undefined ? 1 : +m[4]] : null;
          };
          const luminance = c => (0.2126*c[0] + 0.7152*c[1] + 0.0722*c[2]) / 255;
          const darken = c => {
            const max = Math.max(c[0], c[1], c[2]) || 1;
            const scale = Math.min(1, 54 / max);
            return `rgb(${Math.round(c[0]*scale)},${Math.round(c[1]*scale)},${Math.round(c[2]*scale)})`;
          };
          const lighten = c => {
            const max = Math.max(c[0], c[1], c[2]);
            const scale = Math.min(5, 226 / Math.max(1, max));
            return `rgb(${Math.min(238,Math.round(c[0]*scale+24))},${Math.min(238,Math.round(c[1]*scale+24))},${Math.min(238,Math.round(c[2]*scale+24))})`;
          };
          const remap = el => {
            if (!window.__zzzStrongDarkActive || !(el instanceof Element) || SKIP.has(el.tagName) || seen.has(el)) return;
            seen.add(el);
            const s = getComputedStyle(el);
            const bg = parse(s.backgroundColor);
            const fg = parse(s.color);
            if (bg && bg[3] > .08 && luminance(bg) > .62)
              setTracked(el, 'background-color', darken(bg));
            if (fg && fg[3] > .2 && luminance(fg) < .43)
              setTracked(el, 'color', lighten(fg));
            for (const p of ['border-top-color','border-right-color','border-bottom-color','border-left-color']) {
              const c = parse(s.getPropertyValue(p));
              if (c && c[3] > .08 && luminance(c) > .58) setTracked(el, p, '#41444b');
            }
            if (el.shadowRoot) processRoot(el.shadowRoot);
          };
          const processRoot = (root, deadline = null) => {
            if (!window.__zzzStrongDarkActive) return;
            const all = root.querySelectorAll ? Array.from(root.querySelectorAll('*')) : [];
            let i = 0;
            const batch = currentDeadline => {
              if (!window.__zzzStrongDarkActive) return;
              let processed = 0;
              while (i < all.length && (processed === 0 || !currentDeadline || currentDeadline.timeRemaining() > 2)) {
                remap(all[i++]);
                processed++;
              }
              if (i < all.length && window.__zzzStrongDarkActive) scheduleIdle(batch);
            };
            batch(deadline);
          };
          const start = () => {
            if (!window.__zzzStrongDarkActive || !document.documentElement) return;
            document.documentElement.dataset.zzzForceDark = '1';
            document.documentElement.style.setProperty('color-scheme','dark','important');
            document.documentElement.style.setProperty('background','#111318','important');
            if (document.body) {
              document.body.dataset.zzzForceDark = '1';
              document.body.style.setProperty('background-color','#111318','important');
              processRoot(document);
              const pendingRoots = new Set();
              let flushScheduled = false;
              const flushAddedRoots = deadline => {
                flushScheduled = false;
                if (!window.__zzzStrongDarkActive) { pendingRoots.clear(); return; }
                let processed = 0;
                while (pendingRoots.size && (processed === 0 || !deadline || deadline.timeRemaining() > 2)) {
                  const root = pendingRoots.values().next().value;
                  pendingRoots.delete(root);
                  remap(root);
                  processRoot(root, deadline);
                  processed++;
                }
                if (pendingRoots.size && window.__zzzStrongDarkActive) scheduleFlush();
              };
              const scheduleFlush = () => {
                if (flushScheduled || !window.__zzzStrongDarkActive) return;
                flushScheduled = true;
                scheduleIdle(flushAddedRoots);
              };
              const observer = new MutationObserver(records => {
                if (!window.__zzzStrongDarkActive) { observer.disconnect(); return; }
                for (const record of records) {
                  for (const node of record.addedNodes) {
                    if (node instanceof Element) pendingRoots.add(node);
                  }
                }
                scheduleFlush();
              });
              window.__zzzStrongDarkObserver = observer;
              observer.observe(document.documentElement, { childList:true, subtree:true });
            }
            const style = document.createElement('style');
            style.id = 'zzz-strong-dark-style';
            style.textContent = `
              :root { color-scheme: dark !important; }
              ::selection { background:#65558f !important; color:#fff !important; }
              input,textarea,select,button { color-scheme:dark !important; border-color:#454850 !important; }
              a:link { color:#8ab4f8 !important; } a:visited { color:#c7a0ff !important; }
              img,video,picture,canvas,svg { filter:none !important; }
              ::-webkit-scrollbar { width:11px; height:11px; }
              ::-webkit-scrollbar-thumb { background:#4a4d55; border-radius:8px; border:2px solid #202228; }
              ::-webkit-scrollbar-track { background:#202228; }
            `;
            (document.head || document.documentElement).appendChild(style);
          };
          if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start, {once:true}); else start();
        })();
        """;

    public static string ScriptFor(WebContentDarkMode mode) => mode switch
    {
        WebContentDarkMode.Smart => SmartScript,
        WebContentDarkMode.Force => ForceScript,
        _ => string.Empty
    };

    public static async Task ApplyNativeModeAsync(CoreWebView2 core, WebContentDarkMode mode)
    {
        core.Profile.PreferredColorScheme = mode == WebContentDarkMode.Off
            ? CoreWebView2PreferredColorScheme.Light
            : CoreWebView2PreferredColorScheme.Dark;
        try
        {
            var enabled = mode == WebContentDarkMode.Force ? "true" : "false";
            await core.CallDevToolsProtocolMethodAsync("Emulation.setAutoDarkModeOverride", $"{{\"enabled\":{enabled}}}");
        }
        catch { /* Older runtimes still receive the CSS/DOM fallback. */ }
    }
}
