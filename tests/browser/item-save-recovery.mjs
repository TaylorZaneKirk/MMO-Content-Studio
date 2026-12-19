// Run with Node 22+ from the Studio root. Exercise the registered handlers and real
// request serialization offline. This minimal DOM does not test layout or native input.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

class Element extends EventTarget {
    dataset = {};
    classList = { toggle() {} };
    children = [];
    value = '';
    append(...nodes) { this.children.push(...nodes); }
    replaceChildren(...nodes) { this.children = nodes; }
    querySelectorAll() { return []; }
    checkValidity() { return true; }
    scrollIntoView() {}
    setAttribute() {}
    fire(event) { this.dispatchEvent(new Event(event)); }
    edit(value) { this.value = value; this.fire('input'); }
    find(predicate) {
        if (predicate(this)) return this;
        for (const child of this.children) {
            const match = child.find(predicate);
            if (match) return match;
        }
    }
}
const html = readFileSync('host/wwwroot/studio/index.html', 'utf8');
const nodes = new Map([...html.matchAll(/ id="([^"]+)"/g)].map(([, id]) => [id, new Element()]));
const $ = id => nodes.get(id);
const field = name => $('form-fields').find(node => node.name === name);
globalThis.window = new EventTarget();
globalThis.location = { search: '', hash: '' };
globalThis.confirm = () => true;
globalThis.document = Object.assign(new Element(), {
    body: new Element(), getElementById: $, createElement: () => new Element(), createTextNode: () => new Element()
});

const version = '2026-10-04T12:34:56.1234567+00:00';
const writes = [], previews = [], reads = [];
let outcome, remote;
const failure = (status, code) => Response.json({ success: false, errors: [{ code, message: code }] }, { status });
globalThis.fetch = async (url, options) => {
    const path = url.slice('/studio/api/'.length);
    if (path === 'session') return Response.json({ can_edit: true, trusted_home_lan: true });
    if (path === 'items/options') return Response.json({});
    if (path === 'assets') return Response.json({ assets: [] });
    if (path === 'items?search=') return Response.json({ items: [] });
    if (path.endsWith('/preview')) {
        previews.push(JSON.parse(options.body));
        return Response.json({ preview_signature: 'signature-' + previews.length, valid_for_draft: true, changes: [], messages: [] });
    }
    if (options.method === 'PUT') {
        const body = JSON.parse(options.body);
        writes.push({ path, body });
        if (outcome === 'conflict') return failure(409, 'item_version_conflict');
        remote = { ...body, item_id: path.split('/')[1], updated_at_utc: version, publication_state: 'Draft' };
        if (outcome === 'disconnect') throw new TypeError('Connection lost');
        return Response.json({ item: remote, database_committed: true, catalog_export: 'not_requested' });
    }
    reads.push(path);
    return remote ? Response.json(remote) : failure(404, 'item_not_found');
};
await import('../../host/wwwroot/studio/items.js');
async function click(id) {
    assert.ok(!$(id).disabled, id + ' disabled');
    $(id).fire('click');
    await new Promise(resolve => setImmediate(resolve));
}
async function submit(id) {
    await click('new-item');
    field('item_id').edit('temporary');
    field('item_id').edit(id);
    field('display_name').edit('Local');
    await click('preview');
    assert.equal(previews.at(-1).create_new, true);
    assert.equal(previews.at(-1).expected_updated_at_utc, null);
    await click('apply');
    assert.equal(writes.at(-1).path, 'items/' + id + '/draft');
    assert.equal(writes.at(-1).body.preview_signature, 'signature-' + previews.length);
    assert.equal(writes.at(-1).body.create_new, true);
}
function locked(id) {
    assert.equal(field('item_id').readOnly, true);
    field('item_id').edit('wrong_id');
    assert.equal(field('item_id').value, id);
    for (const action of ['preview', 'apply', 'new-item']) assert.equal($(action).disabled, true);
}

outcome = 'disconnect';
await submit('original');
locked('original');
field('display_name').edit('Edited after loss');
const old = field('item_id');
const optional = $('form-fields').find(node => node.type === 'checkbox' && node.checked);
optional.checked = false;
optional.fire('change');
assert.notEqual(old, field('item_id'));
old.edit('stale');
locked('original');
const committed = remote;
remote = null;
await click('reload-item');
locked('original');
assert.equal($('reconcile').hidden, true);
remote = committed;
await click('reload-item');
assert.equal($('reconcile').hidden, false);
remote = { ...committed, item_id: 'wrong_id' };
await click('reload-item');
$('keep-local').fire('click');
locked('original');
remote = committed;
await click('reload-item');
assert.deepEqual(reads, Array(4).fill('items/original'));
await click('keep-local');
assert.equal(field('display_name').value, 'Edited after loss');
assert.equal(field('item_id').readOnly, true);
await click('preview');
assert.equal(previews.at(-1).expected_updated_at_utc, version);
assert.equal(previews.at(-1).create_new, false);
assert.equal(writes.length, 1);
outcome = 'success';
await click('apply');
assert.equal(writes.at(-1).path, 'items/original/draft');
assert.equal(writes.at(-1).body.expected_updated_at_utc, version);
assert.equal(writes.at(-1).body.preview_signature, 'signature-' + previews.length);
assert.equal(writes.at(-1).body.create_new, false);
assert.equal(writes.at(-1).body.display_name, 'Edited after loss');

outcome = 'conflict';
await submit('taken');
locked('taken');
remote = { ...committed, item_id: 'taken', display_name: 'Other author' };
await click('reload-item');
await click('use-server');
assert.equal(field('display_name').value, 'Other author');
assert.equal(field('item_id').readOnly, true);

await submit('absent');
remote = null;
await click('reload-item');
assert.equal(reads.at(-1), 'items/absent');
assert.equal(field('display_name').value, 'Local');
assert.equal(field('item_id').value, 'absent');
assert.equal(field('item_id').readOnly, false);
assert.equal($('apply').disabled, true);
assert.equal(writes.length, 4);
outcome = 'success';
await click('preview');
assert.equal(writes.length, 4);
await click('apply');
assert.equal(writes.length, 5);
assert.equal(writes.at(-1).body.create_new, true);
assert.equal(writes.at(-1).body.expected_updated_at_utc, null);
assert.equal(field('item_id').readOnly, true);
console.log('PASS: original ID, temporary absence, stale comparison, conflict, explicit create');
