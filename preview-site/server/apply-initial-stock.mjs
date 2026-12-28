import { DatabaseSync } from 'node:sqlite';
import { existsSync } from 'node:fs';
import path from 'node:path';
import { createHash } from 'node:crypto';
import { createOrderStock } from './order-stock.mjs';
import { initialStock, initialStockTotals } from './initial-stock-2026-12-28.mjs';

const dataRoot = process.env.PREVIEW_DATA_DIR;
const database = dataRoot && path.join(dataRoot, 'orders.sqlite');
if (!database || !existsSync(database)) throw new Error('Set PREVIEW_DATA_DIR to the existing order database directory.');
if (process.argv.length !== 2 && process.argv[2] !== '--apply') throw new Error('Use --apply to write the snapshot.');
const db = new DatabaseSync(database);
const stock = createOrderStock(db);
const key = 'initial-stock-2026-12-28';
db.exec(`CREATE TABLE IF NOT EXISTS stock_import_rows (
  import_key TEXT NOT NULL, model TEXT NOT NULL, color TEXT NOT NULL, size TEXT NOT NULL,
  target INTEGER NOT NULL, applied_at TEXT NOT NULL,
  PRIMARY KEY(import_key,model,color,size)
);`);
const marker = db.prepare('SELECT target FROM stock_import_rows WHERE import_key=? AND model=? AND color=? AND size=?');
const mark = db.prepare('INSERT INTO stock_import_rows(import_key,model,color,size,target,applied_at) VALUES(?,?,?,?,?,?)');
const oldMovement = db.prepare('SELECT id FROM stock_movements WHERE request_key=?');
const requestKey = item => {
  const hex = createHash('sha256').update(`${key}|${item.model}|${item.color}|${item.size}`).digest('hex');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20, 32)}`;
};
try {
  console.log('Snapshot:', initialStock.length, 'positions,', initialStockTotals);
  if (process.argv[2] !== '--apply') {
    console.log('Dry run. No changes made.');
  } else {
    let applied = 0, unchanged = 0;
    for (const item of initialStock) {
      const done = marker.get(key, item.model, item.color, item.size);
      if (done) {
        if (done.target !== item.quantity) throw new Error('The snapshot changed after import started.');
        unchanged++; continue;
      }
      let product = stock.products().find(value => value.model === item.model &&
        value.color === item.color && value.size === item.size);
      if (!product) {
        stock.createProduct(item);
        product = stock.products().find(value => value.model === item.model &&
          value.color === item.color && value.size === item.size);
      }
      const operation = requestKey(item);
      if (!oldMovement.get(operation) && product.onHand !== item.quantity)
        stock.adjust(product.id, { delta: item.quantity - product.onHand,
          note: 'Начальные остатки из таблиц заказчика', requestKey: operation });
      mark.run(key, item.model, item.color, item.size, item.quantity, new Date().toISOString());
      applied++;
    }
    console.log('Imported:', applied, 'positions; previously imported:', unchanged);
  }
} finally { db.close(); }
