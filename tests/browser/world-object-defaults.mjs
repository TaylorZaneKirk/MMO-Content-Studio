// Run with Node 22+ from the Studio root. Exercise the registered handlers and real
// request serialization offline. This minimal DOM does not test layout or native input.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

class Element extends EventTarget {
    dataset = {};
    classList = { toggle() {} };
    children = [];
    set value(value) { this.textValue = String(value); }
    get value() { return this.textValue ?? ''; }
    append(...nodes) { this.children.push(...nodes); }
    replaceChildren(...nodes) { this.children = nodes; }
    querySelectorAll() { return []; }
    setCustomValidity() {}
    querySelector() { return null; }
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
const html = readFileSync('host/wwwroot/studio/world-objects.html', 'utf8');
const nodes = new Map([...html.matchAll(/ id="([^"]+)"/g)].map(([, id]) => [id, new Element()]));
const $ = id => nodes.get(id);
const field = name => $('form-fields').find(node => node.name === name);
globalThis.window = new EventTarget();
globalThis.location = { search: '', hash: '' };
let confirmations = 0;
globalThis.confirm = () => { confirmations++; return true; };
globalThis.document = Object.assign(new Element(), {
    body: new Element(), getElementById: $, createElement: () => new Element(), createTextNode: () => new Element()
});
globalThis.cancelAnimationFrame = () => {};
assert.match(html, /<button id="new-object"[^>]* disabled/);
const defaults = {
    display_name: 'New World Object', blocks_movement: false, footprint_width_tiles: 1, footprint_height_tiles: 1,
    visual_texture_path: 'res://assets/maps/objects/world_objects/', source_width: 32, source_height: 32,
    visual_anchor_offset_x: 0, visual_anchor_offset_y: 0, visual_render_scale: 1, visual_animation_fps: null,
    public_interactions: [], visual_animation_frames: []
};
const saved = { definition_id: 'sign', publication_state: 'Draft', updated_at_utc: '2026-10-04T12:34:56Z',
    draft: { ...defaults, display_name: 'Sign', visual_texture_path: 'res://assets/sign.png' } };
const ok = data => Response.json({ success: true, data, errors: [] });
const failed = () => Response.json({ success: false, errors: [{ message: 'Offline' }] }, { status: 503 });
const requests = [], previews = [];
const started = Promise.withResolvers();
globalThis.fetch = async (url, options) => {
    if (url === '/studio/api/session') return Response.json({ can_edit: true, trusted_home_lan: true });
    if (url === '/studio/api/world-objects/options') {
        const pending = Promise.withResolvers();
        requests.push(pending);
        started.resolve();
        return pending.promise;
    }
    if (url === '/studio/api/world-objects?search=') return ok({ items: [saved] });
    if (url === '/studio/api/world-objects/sign') return ok(saved);
    if (url === '/studio/api/world-objects/local/preview') {
        previews.push(JSON.parse(options.body));
        return ok({ applicable: true, preview_signature: 'offline', changes: [], messages: [] });
    }
    throw new Error('Unexpected request ' + url);
};
const settle = () => new Promise(resolve => setImmediate(resolve));
function blocked(message) {
    assert.equal($('new-object').disabled, true);
    assert.match($('defaults-status').textContent, message);
    const before = field('display_name');
    $('new-object').fire('click'); // Force dispatch even on a disabled button.
    assert.equal(field('display_name'), before);
    assert.equal(confirmations, 0);
}
function refresh() {
    $('refresh-list').fire('click');
    blocked(/Loading/);
    return requests.at(-1);
}
const startup = import('../../host/wwwroot/studio/world-objects.js');
await started.promise;
await settle();
blocked(/Loading/);
$('object-list').children[0].fire('click');
await settle();
assert.equal(field('display_name').value, 'Sign');
requests[0].resolve(failed());
await startup;
blocked(/Offline.*Refresh/);
field('display_name').edit('Edited sign');
assert.equal($('preview').disabled, false);
const stale = refresh();
for (const invalid of [null, {}, { ...defaults, source_width: 0 }, { ...defaults, public_interactions: [null] },
    { ...defaults, visual_animation_frames: [42] }, { ...defaults, visual_animation_fps: undefined }]) {
    refresh().resolve(ok({ defaults: invalid }));
    await settle();
    blocked(/invalid.*Refresh/);
}
stale.resolve(ok({ defaults }));
await settle();
blocked(/invalid.*Refresh/);
assert.equal(field('display_name').value, 'Edited sign');
const lateFailure = refresh();
const custom = { ...defaults, display_name: 'From host', visual_anchor_offset_x: -2.75,
    public_interactions: [{ action_id: 'read', label: 'Read', is_default: true }] };
refresh().resolve(ok({ defaults: custom }));
await settle();
lateFailure.resolve(failed());
await settle();
assert.equal($('defaults-status').textContent, '');
assert.equal($('new-object').disabled, false);
assert.equal(field('display_name').value, 'Edited sign');
$('new-object').fire('click');
await settle();
assert.equal(confirmations, 1);
assert.equal(field('display_name').value, 'From host');
field('definition_id').edit('local');
field('visual_texture_path').edit('res://assets/sign.png');
field('public_interactions.0.label').edit('Inspect');
confirmations = 0;
refresh().resolve(failed());
await settle();
blocked(/Refresh/);
assert.equal($('preview').disabled, false);
$('preview').fire('click');
await settle();
assert.deepEqual(previews[0].draft, { ...custom, visual_texture_path: 'res://assets/sign.png', public_interactions: [{ ...custom.public_interactions[0], label: 'Inspect' }] });
refresh().resolve(ok({ defaults }));
await settle();
assert.equal(field('public_interactions.0.label').value, 'Inspect');
assert.equal($('apply').disabled, false);
$('new-object').fire('click');
await settle();
assert.equal(field('display_name').value, defaults.display_name);
console.log('PASS: pending, failure, malformed defaults, stale responses, retry, existing edit and open draft preview retention');
