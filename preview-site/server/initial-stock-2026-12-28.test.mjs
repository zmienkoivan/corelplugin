import test from 'node:test';
import assert from 'node:assert/strict';
import { DatabaseSync } from 'node:sqlite';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, rmSync } from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { initialStock, initialStockTotals } from './initial-stock-2026-12-28.mjs';

test('initial stock matches the supplied size tables', () => {
  assert.equal(initialStockTotals['Футболка оверсайз 180 г'], 1858);
  assert.equal(initialStockTotals['Футболка оверсайз 250 г'], 253);
  assert.equal(initialStockTotals.Лонгслив, 712);
  const quantity = (model, color, size) => initialStock.find(item =>
    item.model === model && item.color === color && item.size === size)?.quantity;
  assert.equal(quantity('Футболка оверсайз 180 г', 'Чёрный', 'L'), 182);
  assert.equal(quantity('Футболка оверсайз 180 г', 'Белый', '3XL'), 17);
  assert.equal(quantity('Футболка оверсайз 250 г', 'Белый', 'S'), 1);
  assert.equal(quantity('Футболка оверсайз 250 г', 'Белый', 'XXL'), 7);
  assert.equal(quantity('Футболка оверсайз 250 г', 'Чёрный', 'S'), 12);
  assert.equal(quantity('Футболка оверсайз 250 г', 'Чёрный', 'M'), 34);
  assert.equal(quantity('Футболка оверсайз 250 г', 'Чёрный', 'L'), 73);
  assert.equal(quantity('Футболка оверсайз 250 г', 'Чёрный', 'XL'), 72);
  assert.equal(quantity('Футболка оверсайз 250 г', 'Чёрный', 'XXL'), 54);
  assert.equal(quantity('Лонгслив', 'Зелёный', 'XS'), 5);
  assert.equal(new Set(initialStock.map(item => `${item.model}|${item.color}|${item.size}`)).size, initialStock.length);
  assert.ok(initialStock.every(item => Number.isSafeInteger(item.quantity) && item.quantity > 0));
});

test('snapshot import is repeatable without topping up later stock changes', () => {
  const directory = mkdtempSync(path.join(os.tmpdir(), 'vanya-stock-import-'));
  try {
    const db = new DatabaseSync(path.join(directory, 'orders.sqlite'));
    db.exec('CREATE TABLE orders(id INTEGER PRIMARY KEY, order_number TEXT, deleted_at TEXT);');
    db.close();
    const run = () => spawnSync(process.execPath,
      [fileURLToPath(new URL('./apply-initial-stock.mjs', import.meta.url)), '--apply'],
      { env: { ...process.env, PREVIEW_DATA_DIR: directory }, encoding: 'utf8' });
    const first = run(); assert.equal(first.status, 0, first.stderr);
    const opened = new DatabaseSync(path.join(directory, 'orders.sqlite'));
    assert.equal(opened.prepare('SELECT SUM(quantity) AS total FROM stock_products').get().total, 2823);
    opened.prepare("UPDATE stock_products SET quantity=quantity-1 WHERE model='Лонгслив' AND color='Зелёный' AND size='XS'").run();
    opened.close();
    const second = run(); assert.equal(second.status, 0, second.stderr);
    const final = new DatabaseSync(path.join(directory, 'orders.sqlite'));
    assert.equal(final.prepare('SELECT SUM(quantity) AS total FROM stock_products').get().total, 2822);
    assert.equal(final.prepare('SELECT COUNT(*) AS count FROM stock_movements').get().count, initialStock.length);
    final.close();
  } finally { rmSync(directory, { recursive: true, force: true }); }
});
