// Serialize PUTs from the two shells. A late reply must never reset newer edits.
window.createDownloadForm = function ({ read, apply, api, status, toast }) {
  let revision = 0, timer, pending = Promise.resolve();
  async function save(showFeedback = false) {
    clearTimeout(timer);
    const version = ++revision;
    const body = JSON.stringify(read());
    status('saving', '正在保存…');
    pending = pending.catch(() => {}).then(() => api('/api/config', { method: 'PUT', body }));
    try {
      const config = await pending;
      if (version === revision) {
        apply(config);
        status('saved', '设置已保存');
        if (showFeedback) toast('设置已保存');
      }
      return config;
    } catch (error) {
      if (version === revision) status('error', '设置未保存');
      if (showFeedback) toast('设置保存失败', error.message, 'error');
      throw error;
    }
  }
  function schedule() {
    revision++;
    clearTimeout(timer);
    status('saving', '正在保存…');
    timer = setTimeout(() => save().catch(() => {}), 450);
  }
  // Treat a pasted URL as one item, not as its ID plus port, page or tracking numbers.
  function parseIds(text) {
    const ids = new Set();
    for (const value of String(text || '').replace(/\b(jm|p)[ \t]+(?=\d)/gi, '$1').split(/[\s,，;；、]+/)) {
      const route = value.match(/\/(albums?|photos?|chapter)\/(\d{3,})(?:[/?#]|$)/i);
      if (route) ids.add((/^album/i.test(route[1]) ? '' : 'p') + route[2]);
      else if (/^(?:jm|p)?\d{3,}$/i.test(value)) ids.add(value.toLowerCase().replace(/^jm/, ''));
    }
    return [...ids];
  }

  function updateBatchPreview() {
    const ids = parseIds(document.querySelector('#batchTextarea').value);
    const limit = ids.length > 200;
    const summary = limit ? '每次最多添加 200 个，请分批粘贴' : ids.length
      ? `已识别：${ids.slice(0, 4).join('、')}${ids.length > 4 ? '…' : ''}` : '等待输入';
    document.querySelector('#batchPreview').innerHTML = `<span>${summary}</span><strong>${ids.length} 个有效 ID</strong>`;
    document.querySelector('#confirmBatchButton').disabled = limit || !ids.length;
  }

  return { save, schedule, parseIds, updateBatchPreview };
};
