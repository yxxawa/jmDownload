import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';

const window = {};
runInNewContext(readFileSync(new URL('../shared/download-form.js', import.meta.url), 'utf8'), { window, setTimeout, clearTimeout });

test('recognizes albums and chapters, de-duplicates, ignores tracking parameters', () => {
  const { parseIds } = window.createDownloadForm({});
  const ids = parseIds('JM101, jm 101，P 202; https://example.org:8080/album/303?page=456 /photo/404/ /chapter/505 123x');
  assert.deepEqual([...ids], ['101', 'p202', '303', 'p404', 'p505']);
  assert.equal(parseIds(Array.from({length: 201}, (_, i) => 100 + i).join(' ')).length, 201);
});

test('saves in order; a slow response cannot revert a more recent edit', async () => {
  let value = 'images';
  const applied = [], requests = [];
  const form = window.createDownloadForm({
    read: () => ({ output_format: value }), apply: config => applied.push(config.output_format), status() {},
    api: (_, options) => new Promise(resolve => requests.push(() => resolve(JSON.parse(options.body))))
  });
  const first = form.save();
  value = 'zip';
  const latest = form.save();
  await new Promise(setImmediate);
  assert.equal(requests.length, 1);
  requests[0]();
  await first;
  await new Promise(setImmediate);
  requests[1]();
  await latest;
  assert.deepEqual(applied, ['zip']);
});
