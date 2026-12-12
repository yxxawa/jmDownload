// Native windows use a new loopback port on restart. Use the authenticated app
// store for durable keys; standalone web and external-server clients stay local.
window.openJmUiStore = async function () {
  const token = window.__JMDOWNLOAD_TOKEN__;
  const native = !!token && (window.__JMDOWNLOAD_DESKTOP__ || window.__JMDOWNLOAD_PLATFORM__ === 'android');
  const keys = new Set(['jm-draft-v1','jm-recent-v2','jm-history-v2','jm-history-dismissed-v1','jm-logs-v2',
    'jm-theme-v2','jm-motion-v1','jm-layout-v1','jm-search-sort-v1','jm-search-time-v1','jm-reader-theme-v1','jm-haptics-v1']);
  const api = '/api/ui-state', headers = {Authorization:'Bearer ' + token, 'Content-Type':'application/json'};
  let saved = {}, pending = {}, writing = false, retry = 0;
  const read = (k) => { try { return localStorage.getItem(k); } catch { return null; } };
  const mirror = (k,v) => { try { localStorage.setItem(k,v); } catch {} };
  async function flush() {
    if (writing || !Object.keys(pending).length) return;
    writing = true;
    try {
      while (Object.keys(pending).length) {
        const batch = pending; pending = {};
        try {
          const response = await fetch(api, {method:'PATCH', headers, body:JSON.stringify(batch), redirect:'error'});
          if (!response.ok) throw Error(response.status);
        } catch (error) {
          pending = {...batch, ...pending};
          console.warn('界面记录尚未同步', error);
          clearTimeout(retry); retry = setTimeout(flush, 3000);
          break;
        }
      }
    } finally { writing = false; }
  }
  if (native) {
    try {
      const response = await fetch(api, {headers, cache:'no-store', redirect:'error'});
      if (!response.ok) throw Error(response.status);
      saved = await response.json();
      for (const k of keys) {
        if (Object.hasOwn(saved,k)) mirror(k,saved[k]);
        else { const old = read(k); if (old !== null) saved[k] = pending[k] = old; }
      }
      void flush();
    } catch (error) { console.warn('无法读取应用界面记录', error); }
  }
  const raw = (k, fallback) => (native && Object.hasOwn(saved,k) ? saved[k] : read(k)) ?? fallback;
  const setRaw = (k,v) => {
    mirror(k,v);
    if (native && keys.has(k) && saved[k] !== v) { saved[k] = pending[k] = v; void flush(); }
  };
  function downloadDraft() {
    try {
      const items = JSON.parse(raw('jm-draft-v1', '[]'));
      return new Map(items.filter(item => /^p?\d+$/.test(item?.id) && typeof item.title === 'string')
        .map(item => [String(item.id), { id: String(item.id), title: item.title }]));
    } catch { return new Map(); }
  }
  return {raw, setRaw, downloadDraft, get(k,fallback) { try { const v=raw(k,null); return v===null ? fallback : JSON.parse(v); } catch { return fallback; } },
    set(k,v) { setRaw(k,JSON.stringify(v)); }};
};
