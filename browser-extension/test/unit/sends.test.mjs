// node --test browser-extension/test/unit
// What the background browser takes for sending. Its script stands in ErrandPage.swift, and the Windows and Linux app has the
// same one. The page here is a small stand-in, so this tests the rules and not a browser: ErrandTests.swift has real pages.
import assert from 'node:assert/strict';
import fs from 'node:fs';
import test from 'node:test';
import vm from 'node:vm';

const source = fs.readFileSync(new URL('../../../Sources/Jarvis/Errands/ErrandPage.swift', import.meta.url), 'utf8');
const shim = source.split('private static let shim = """')[1].split('"""')[0];

class Node {
  constructor(name) { this.name = name; this.children = []; this.above = null; }
  get parentElement() { return this.above instanceof Element ? this.above : null; }
  get baseURI() { return this.page.address; }
  getRootNode() { return this.above ? this.above.getRootNode() : this; }
}
class Element extends Node {
  constructor(name, attrs) { super(name); this.localName = name; this.attrs = attrs; this.typed = null; }
  getAttribute(name) { return this.attrs[name] ?? null; }
  getClientRects() { return 'hidden' in this.attrs ? [] : [{}]; }
  querySelectorAll(selector) { return this.children.filter((c) => c instanceof Element).flatMap((c) => [...(selector.split(', ').some((s) => c.is(s)) ? [c] : []), ...c.querySelectorAll(selector)]); }
  querySelector(selector) { return this.querySelectorAll(selector)[0] ?? null; }
  is(selector) {
    if (selector.startsWith('[contenteditable]')) return 'contenteditable' in this.attrs && this.attrs.contenteditable !== 'false';
    const [, name, key, value] = selector.match(/^([a-z]*)(?:\[([a-z]+)(?:=([a-z]+))?\])?$/);
    return (!name || this.localName === name) && (!key || (value ? this[key] === value : key in this.attrs));
  }
  get type() { return this.localName === 'button' ? this.attrs.type ?? 'submit' : this.localName === 'input' ? this.attrs.type ?? 'text' : this.localName === 'textarea' ? 'textarea' : undefined; }
  get text() { return this.children.map((c) => (typeof c === 'string' ? c : c.text)).join(''); }
  get innerText() { return this.typed ?? this.text; }
  get defaultValue() { return this.localName === 'textarea' ? this.text : this.attrs.value ?? ''; }
  get value() { return ['input', 'textarea', 'button'].includes(this.localName) ? this.typed ?? this.defaultValue : undefined; }
  get isContentEditable() { return this.is('[contenteditable]'); }
  get readOnly() { return 'readonly' in this.attrs; }
  get disabled() { return 'disabled' in this.attrs; }
  get control() {
    if (this.localName !== 'label') return undefined;
    return 'for' in this.attrs ? this.page.all.find((e) => e.attrs.id === this.attrs.for) ?? null : this.querySelector('input, button, select, textarea');
  }
  get protocol() { return new URL(this.attrs.href, this.page.address).protocol; }
  get form() {
    if (!['input', 'textarea', 'button', 'select'].includes(this.localName)) return undefined;
    if (this.attrs.form) return this.page.all.find((e) => e.attrs.id === this.attrs.form) ?? null;
    for (let n = this.above; n; n = n.above) if (n instanceof HTMLFormElement) return n;
    return null;
  }
}
class HTMLFormElement extends Element {
  get elements() { return this.page.all.filter((e) => e.form === this && e.type !== 'image'); }
}

/** Plain markup, each tag closed but for `input`. A field of a form hides the form's own property of that name, as in a browser. */
function page(html, address = 'https://shop.example/buy') {
  const top = { all: [], address }, root = new Node('document');
  let at = root;
  for (const [, close, name, attrs, text] of html.matchAll(/<(\/)?([a-z-]+)([^>]*)>|([^<]+)/g)) {
    if (text) at.children.push(text);
    else if (close) at = at.above;
    else {
      const found = Object.fromEntries([...attrs.matchAll(/([a-z-]+)(?:="([^"]*)")?/g)].map(([, key, value]) => [key, value ?? '']));
      const el = new (name === 'form' ? HTMLFormElement : Element)(name, found);
      Object.assign(el, { page: top, above: at });
      at.children.push(el);
      top.all.push(el);
      if (name !== 'input') at = el;
    }
  }
  for (const el of top.all) if (el.attrs.name && el.form) Object.defineProperty(el.form, el.attrs.name, { value: el });
  const document = { activeElement: null, querySelectorAll: (s) => root.children.filter((c) => c instanceof Element).flatMap((c) => [...(s.split(', ').some((one) => c.is(one)) ? [c] : []), ...c.querySelectorAll(s)]) };
  const context = vm.createContext({ Node, Element, HTMLFormElement, document, URL, location: { href: address } });
  vm.runInContext(shim, context);
  const byId = (id) => top.all.find((e) => e.attrs.id === id);
  context.__bensonPageAgent = { resolve: ({ id }) => { const el = byId(id); if (!el) throw new Error('gone'); return el; } };
  const plain = (value) => JSON.parse(JSON.stringify(value));
  return {
    byId, type: (id, text) => { byId(id).typed = text; },
    press: (id, ...typed) => plain(context.__bensonPress(id, 'd1', typed)),
    enter: (id) => { document.activeElement = byId(id); return plain(context.__bensonSends()); }
  };
}

const asks = (said) => said.sends && !said.search;

/** Types in `f` and in `g`, then presses `b`. */
function pressed(html, texts = { f: 'Sam' }) {
  const shop = page(html);
  for (const [id, text] of Object.entries(texts)) if (shop.byId(id)) shop.type(id, text);
  return { said: shop.press('b', ...Object.entries(texts)), shop };
}

// Typed into the fields by their ids. Then the control "b" is pressed. ErrandTests.swift reads the same cases. Some say more:
// `several`, a search with more than one field, `posts`, a form that posts, and `others`, what stands in another form.
const cases = JSON.parse(fs.readFileSync(new URL('sends.json', import.meta.url), 'utf8'));
const sending = cases.filter((one) => one.sends).map((one) => [one.name, one.html, Object.fromEntries(one.typed)]), harmless = cases.filter((one) => !one.sends).map((one) => [one.name, one.html, Object.fromEntries(one.typed)]);
for (const { name, html, typed, sends, ...more } of cases.filter((one) => Object.keys(one).length > 4)) {
  test(`says more: ${name}`, () => {
    const { said } = pressed(html, Object.fromEntries(typed));
    for (const [key, value] of Object.entries(more)) assert.equal(said[key], value, `${key}: ${JSON.stringify(said)}`);
  });
}
for (const [name, html, texts] of sending) {
  test(`sends: ${name}`, () => {
    const shop = page(html), all = texts;
    for (const [id, text] of Object.entries(all)) {
      const el = shop.byId(id);
      if (el) (el.localName === 'div' && !el.isContentEditable ? el.children[0] : el).typed = text;
    }
    const said = shop.press('b', ...Object.entries(all));
    assert.ok(asks(said), JSON.stringify(said));
    assert.equal(said.text, Object.values(all).join(', '), 'the user reads what goes out');
    assert.deepEqual(said.searched, []);
  });
}

for (const [name, html, texts] of harmless) {
  test(`sends nothing: ${name}`, () => {
    const { said } = pressed(html, texts);
    assert.ok(!asks(said), JSON.stringify(said));
  });
}

test('nothing waits once its field is empty', () => {
  const chat = '<textarea id="f"></textarea><button id="b">Neuer Chat</button>';
  assert.ok(asks(pressed(chat).said));
  const { shop } = pressed(chat);
  shop.type('f', '');
  assert.ok(!asks(shop.press('b', ['f', 'Sam'])));
});

test('what the user has filled in counts, and what the page has put there does not', () => {
  const form = '<form method="post"><input id="f" value="1"><input type="password" id="g"><button id="b">OK</button></form>';
  assert.ok(!page(form).press('b').sends, 'how many');
  const shop = page(form);
  shop.type('f', '2');
  shop.type('g', 'x');
  const said = shop.press('b');
  assert.ok(asks(said));
  assert.equal(said.text, '2, a password', 'and a password is not shown');
});

test('a search that was sent is over, and a message that waits elsewhere is not', () => {
  const html = '<form role="search"><input id="f"><button id="b">Los</button></form><input id="g"><button id="c">Senden</button>';
  const { said, shop } = pressed(html, { f: 'mug', g: 'Hello' });
  assert.deepEqual([asks(said), said.searched], [true, []], 'the message may go with it');
  shop.type('g', '');
  assert.deepEqual(shop.press('b', ['f', 'mug'], ['g', 'Hello']).searched, ['f']);
});

test('where a form goes', () => {
  const to = (html) => pressed(html).said.to;
  assert.equal(to('<form method="post" action="https://pay.example/x"><input id="f"><button id="b">OK</button></form>'), 'https://pay.example/x');
  assert.equal(to('<form action="/here"><input id="f"><button id="b" formaction="//pay.example/y">OK</button></form>'), 'https://pay.example/y');
  assert.equal(to('<form action="https://pay.example/x"><input id="f" name="action"><button id="b">OK</button></form>'), 'https://pay.example/x', 'a field called "action" hides nothing');
  assert.equal(to('<form><input id="f"><button id="b">OK</button></form>'), '');
  assert.equal(to('<form action="javascript:go()"><input id="f"><button id="b">OK</button></form>'), '');
  assert.equal(pressed('<form action="https://pay.example/x"><button id="b">OK</button></form>', {}).said.to, 'https://pay.example/x', 'also with nothing in it');
});

test('Return sends what the button would', () => {
  for (const [, html] of sending.filter(([name]) => /another language|no name|says nothing|for a button|posts|script|e-mail/.test(name))) {
    const shop = page(html);
    shop.type('f', 'Sam');
    assert.ok(asks(shop.enter('f')), html);
  }
  for (const [, html] of harmless.slice(0, 6)) {
    const shop = page(html);
    shop.type('f', 'mug');
    assert.ok(!asks(shop.enter('f')), html);
  }
  for (const [more, search] of [['', true], [' autocomplete="address-level2"', false]]) {
    const shop = page(`<form action="/find"><input id="f" role="combobox"><input id="g"${more}><button>Suche</button></form>`);
    shop.type('f', 'Paris');
    shop.type('g', 'Rome');
    assert.deepEqual(shop.enter('f'), { label: 'Suche', text: 'Paris, Rome', sends: true, search, several: search, to: 'https://shop.example/find', posts: false, form: '', others: '', searched: [] });
  }
});

/** Return presses the first button of its form, and one form can stand around a search box and an order. */
test('Return in a search box that has more in its form', () => {
  const order = '<button id="b" name="order">Zahlungspflichtig bestellen</button>', box = '<input type="search" id="f" name="q">', part = (html) => `<div role="search">${html}</div>`;
  const enter = (html) => { const shop = page(`<form method="post">${html}</form>`); shop.type('f', 'mug'); return { said: shop.enter('f'), shop }; };
  for (const [html, label, posts] of [
    [box + '<a href="/terms">AGB</a>' + order, 'Zahlungspflichtig bestellen', true], [part(box) + order, 'Zahlungspflichtig bestellen', true], [box + '<button>Suchen</button>' + order, 'Suchen', true],
    [part(box + '<button>Suchen</button>') + order, 'Suchen', false], [box + '<button>Suchen</button>', 'Suchen', false], [box, '', false]
  ]) {
    const { said, shop } = enter(html);
    assert.deepEqual([said.label, said.search, said.posts], [label, true, posts], html);
    if (label === shop.byId('b')?.text) assert.equal(said.form, shop.press('b', ['f', 'mug']).form, 'a yes for Return is one for the button');
  }
  assert.equal(page('<input type="search" id="f">').enter('f').posts, false, 'no form');
});

/** One yes holds for the same press again, so two forms may only be the same when a press on them does the same. */
test('which form it is', () => {
  const which = (html, address) => page(html, address).press('b').form;
  const cart = (more = '') => `<form method="post" action="/cart/add${more}"><input type="hidden" name="id" value="${more}"><input type="number" name="quantity" value="1"><button id="b" name="add" value="${more}">In den Warenkorb</button></form>`;
  assert.ok(which(cart()));
  assert.equal(which(cart('/12')), which(cart('/13')), 'another mug');
  const step = (fields, more = '') => `<form method="post"${more}>${fields}<input type="hidden" name="token"><button id="b">Weiter</button></form>`;
  const steps = [step('<input type="radio" name="parcel">'), step('<input type="radio" name="payment">'), step('', ' action="/terms"'), step('', ' action="/order"'), step('<input type="checkbox">', ' action="/order2"')].map((html) => which(html));
  assert.equal(new Set(steps).size, steps.length, 'the steps of an order are not the same press');
  assert.notEqual(which(step(''), 'https://shop.example/1'), which(step(''), 'https://shop.example/2'), 'the page itself, when the form does not say where it goes');
  const both = (value) => `<form method="post" action="/x"><button id="b" name="do" value="${value}">OK</button></form>`;
  assert.notEqual(which(both('save')), which(both('buy')));
  for (const html of ['<form><button id="b">Weiter</button></form>', '<form action="/x"><button id="b">Weiter</button></form>', '<button id="b">Weiter</button>']) assert.equal(which(html), '', html);
});

/** How many questions a form of several pages costs. Each step shows its own fields, and the page stays the same one. */
test('each step of a longer form asks once', () => {
  const steps = [['<input id="s1"><button id="b">Weiter</button>', 's1'], ['<input id="s2"><input id="s3"><button id="b">Weiter</button>', 's2', 's3'], ['<p>Alles richtig?</p><button id="b">Absenden</button>']];
  for (const wrap of [(s) => s, (s) => `<form>${s}</form>`]) {
    const typed = [];
    const asked = steps.map(([html, ...ids]) => {
      const shop = page(wrap(html));
      for (const id of ids) {
        shop.type(id, `about ${id}`);
        typed.push([id, `about ${id}`]);
      }
      return asks(shop.press('b', ...typed));
    });
    assert.deepEqual(asked, [true, true, true]);
  }
});
