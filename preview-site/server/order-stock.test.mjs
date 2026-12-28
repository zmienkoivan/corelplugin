import test from 'node:test';
import assert from 'node:assert/strict';
import { DatabaseSync } from 'node:sqlite';
import { createOrderStock } from './order-stock.mjs';
import { createRemoteOrders } from './remote-orders.mjs';

function fixture() {
  const db = new DatabaseSync(':memory:');
  db.exec(`CREATE TABLE orders (id INTEGER PRIMARY KEY, order_number TEXT, stock_revision INTEGER NOT NULL DEFAULT 0,
    updated_at TEXT, deleted_at TEXT);
    INSERT INTO orders(id) VALUES(1),(2);`);
  return { db, stock: createOrderStock(db) };
}

test('reserve, pick and movement are atomic; a repeated pick cannot deduct stock again', () => {
  const { db, stock } = fixture();
  stock.createProduct({ model: 'Футболка', color: 'Синий', size: 'M' });
  stock.adjust(1, { delta: 10, note: 'Поставка' });
  stock.setItems(1, { stockRevision: 0, items: [{ productId: 1, quantity: 6 }] });
  assert.deepEqual(stock.products().map(({ onHand, reserved, available }) => [onHand, reserved, available]), [[10, 6, 4]]);
  assert.throws(() => stock.setItems(2, { stockRevision: 0, items: [{ productId: 1, quantity: 5 }] }), /Недостаточно/);
  assert.equal(stock.items(2).length, 0);
  stock.pick(1, { stockRevision: 1, productIds: [1] });
  assert.deepEqual(stock.products().map(({ onHand, reserved, available }) => [onHand, reserved, available]), [[4, 0, 4]]);
  assert.throws(() => stock.pick(1, { stockRevision: 1, productIds: [1] }), /изменён/);
  assert.throws(() => stock.pick(1, { stockRevision: 2, productIds: [1] }), /уже собрана/);
  assert.equal(stock.movements(1).filter(row => row.kind === 'order_pick').length, 1);
  db.close();
});

test('picked items are immutable and correction cannot consume reservations', () => {
  const { db, stock } = fixture();
  stock.createProduct({ model: 'Худи', color: 'Белый', size: 'L' });
  stock.adjust(1, { delta: 8 });
  stock.setItems(1, { stockRevision: 0, items: [{ productId: 1, quantity: 5 }] });
  assert.throws(() => stock.adjust(1, { delta: -4 }), /зарезервированные/);
  stock.pick(1, { stockRevision: 1 });
  assert.throws(() => stock.setItems(1, { stockRevision: 2, items: [] }), /Уже собранную/);
  assert.equal(stock.products()[0].onHand, 3);
  db.close();
});

test('repeating a receipt with the same request key changes stock once', () => {
  const { db, stock } = fixture();
  stock.createProduct({ model: 'Свитшот', color: 'Чёрный', size: 'XL' });
  const requestKey = 'c7564a95-f279-42c3-b02e-ce055dd32288';
  stock.adjust(1, { delta: 12, note: 'Поставка', requestKey });
  stock.adjust(1, { delta: 12, note: 'Поставка', requestKey });
  assert.equal(stock.products()[0].onHand, 12);
  assert.equal(stock.movements(1).length, 1);
  assert.throws(() => stock.adjust(1, { delta: 11, note: 'Поставка', requestKey }), /другими данными/);
  db.close();
});

test('inline stock edit rejects an outdated on-hand quantity', () => {
  const { db, stock } = fixture();
  stock.createProduct({ model: 'Футболка', color: 'Белый', size: 'S' });
  stock.adjust(1, { delta: 10 });
  stock.adjust(1, { delta: 1 });
  assert.throws(() => stock.adjust(1, { delta: -2, expectedOnHand: 10 }), /Остаток изменился/);
  assert.equal(stock.products()[0].onHand, 11);
  stock.adjust(1, { delta: -3, expectedOnHand: 11 });
  assert.equal(stock.products()[0].onHand, 8);
  db.close();
});

test('creating a missing size with stock records one receipt atomically', () => {
  const { db, stock } = fixture();
  assert.throws(() => stock.createProduct({ model: 'Лонгслив', color: 'Белый', size: 'M', initialQuantity: -1 }), /Начальный остаток/);
  assert.equal(stock.products().length, 0);
  stock.createProduct({ model: 'Лонгслив', color: 'Белый', size: 'M', initialQuantity: 7 });
  assert.equal(stock.products()[0].onHand, 7);
  assert.deepEqual(stock.movements(1).map(row => [row.kind, row.delta]), [['receipt', 7]]);
  assert.throws(() => stock.createProduct({ model: 'Лонгслив', color: 'Белый', size: 'M', initialQuantity: 7 }), /уже есть/);
  assert.equal(stock.products()[0].onHand, 7);
  db.close();
});

test('archiving an order releases its unpicked reservation', () => {
  const { db, stock } = fixture();
  stock.createProduct({ model: 'Поло', color: 'Зелёный', size: 'S' });
  stock.adjust(1, { delta: 4 });
  stock.setItems(1, { stockRevision: 0, items: [{ productId: 1, quantity: 4 }] });
  assert.equal(stock.products()[0].available, 0);
  db.prepare('UPDATE orders SET deleted_at=? WHERE id=1').run(new Date().toISOString());
  assert.equal(stock.products()[0].available, 4);
  db.close();
});

test('remote workstations proxy stock routes only when the server enables stock', async () => {
  const requests = [];
  const fetchImpl = async (url, options) => {
    requests.push({ url, ...options });
    return Response.json(url.endsWith('/connection') ? { stockEnabled: true } : []);
  };
  const remote = createRemoteOrders('https://orders.example/', 'secret', fetchImpl);
  assert.equal((await remote.read('/api/orders/stock/products')).status, 200);
  assert.equal((await remote.read('/api/orders/stock/products/3/movements')).status, 200);
  assert.equal((await remote.write('/api/orders/7/stock', 'PUT', { stockRevision: 0, items: [] })).status, 200);
  assert.equal(requests.length, 4);
  assert.ok(requests.every(request => request.headers['X-Admin-Key'] === 'secret'));
});
