const timestamp = () => new Date().toISOString();
const integer = (value, label, minimum = 0) => {
  if (!Number.isSafeInteger(value) || value < minimum || value > 999999)
    throw new Error(`${label}: укажите целое число от ${minimum} до 999999.`);
  return value;
};
const field = (value, label, max) => {
  const result = String(value ?? '').trim();
  if (!result || result.length > max) throw new Error(`${label}: заполните поле (до ${max} символов).`);
  return result;
};

export function createOrderStock(db) {
  db.exec(`CREATE TABLE IF NOT EXISTS stock_products (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    model TEXT NOT NULL,
    color TEXT NOT NULL,
    size TEXT NOT NULL,
    quantity INTEGER NOT NULL DEFAULT 0 CHECK(quantity >= 0),
    created_at TEXT NOT NULL,
    UNIQUE(model, color, size)
  );
  CREATE TABLE IF NOT EXISTS order_stock_items (
    order_id INTEGER NOT NULL REFERENCES orders(id),
    product_id INTEGER NOT NULL REFERENCES stock_products(id),
    quantity INTEGER NOT NULL CHECK(quantity > 0),
    picked INTEGER NOT NULL DEFAULT 0 CHECK(picked IN (0,1)),
    picked_at TEXT,
    PRIMARY KEY(order_id, product_id)
  );
  CREATE TABLE IF NOT EXISTS stock_movements (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    product_id INTEGER NOT NULL REFERENCES stock_products(id),
    order_id INTEGER REFERENCES orders(id),
    delta INTEGER NOT NULL,
    kind TEXT NOT NULL,
    note TEXT NOT NULL DEFAULT '',
    request_key TEXT UNIQUE,
    created_at TEXT NOT NULL
  );
  CREATE INDEX IF NOT EXISTS stock_movements_product ON stock_movements(product_id, id DESC);`);
  const transaction = action => {
    db.exec('BEGIN IMMEDIATE');
    try { const value = action(); db.exec('COMMIT'); return value; }
    catch (error) { db.exec('ROLLBACK'); throw error; }
  };
  const order = id => {
    integer(id, 'Заказ', 1);
    const value = db.prepare('SELECT id, stock_revision AS stockRevision FROM orders WHERE id=? AND deleted_at IS NULL').get(id);
    if (!value) throw new Error('Заказ не найден.');
    return value;
  };
  const assertRevision = (row, revision) => {
    if (row.stockRevision !== revision) throw Object.assign(new Error('Состав заказа изменён на другом ПК. Обновите заказ.'), { status: 409 });
  };
  const items = id => db.prepare(`SELECT i.product_id AS productId, p.model, p.color, p.size,
    i.quantity, i.picked AS picked, i.picked_at AS pickedAt
    FROM order_stock_items i JOIN stock_products p ON p.id=i.product_id
    WHERE i.order_id=? ORDER BY p.model,p.color,p.size`).all(id).map(item => ({ ...item, picked: Boolean(item.picked) }));
  const products = () => db.prepare(`SELECT p.id,p.model,p.color,p.size,p.quantity AS onHand,
    COALESCE((SELECT SUM(i.quantity) FROM order_stock_items i JOIN orders o ON o.id=i.order_id
      WHERE i.product_id=p.id AND i.picked=0 AND o.deleted_at IS NULL),0) AS reserved
    FROM stock_products p ORDER BY p.model,p.color,p.size`).all()
    .map(product => ({ ...product, available: product.onHand - product.reserved }));
  const movements = (productId, limit = 100) => {
    integer(productId, 'Изделие', 1);
    return db.prepare(`SELECT m.id,m.product_id AS productId,m.order_id AS orderId,
      o.order_number AS orderNumber,m.delta,m.kind,m.note,m.created_at AS createdAt
      FROM stock_movements m LEFT JOIN orders o ON o.id=m.order_id
      WHERE m.product_id=? ORDER BY m.id DESC LIMIT ?`).all(productId, Math.min(500, integer(limit, 'Лимит', 1)));
  };
  const createProduct = body => transaction(() => {
    const model = field(body.model, 'Модель', 120);
    const color = field(body.color, 'Цвет', 80);
    const size = field(body.size, 'Размер', 40);
    const initialQuantity = body.initialQuantity === undefined ? 0 : integer(body.initialQuantity, 'Начальный остаток');
    let productId;
    try { productId = db.prepare('INSERT INTO stock_products(model,color,size,quantity,created_at) VALUES(?,?,?,?,?)')
      .run(model, color, size, initialQuantity, timestamp()).lastInsertRowid; }
    catch (error) {
      if (/UNIQUE/.test(error.message)) throw Object.assign(new Error('Такая модель, цвет и размер уже есть на складе.'), { status: 409 });
      throw error;
    }
    if (initialQuantity > 0) db.prepare('INSERT INTO stock_movements(product_id,delta,kind,note,created_at) VALUES(?,?,?,?,?)')
      .run(productId, initialQuantity, 'receipt', 'Начальный остаток из таблицы', timestamp());
    return products();
  });
  const adjust = (productId, body) => transaction(() => {
    integer(productId, 'Изделие', 1);
    const delta = Number(body.delta);
    if (!Number.isSafeInteger(delta) || !delta || Math.abs(delta) > 999999)
      throw new Error('Укажите ненулевое целое количество изделий.');
    const requestKey = body.requestKey || null;
    if (requestKey !== null && !/^[0-9a-f-]{36}$/i.test(requestKey)) throw new Error('Неверный ID операции.');
    const note = String(body.note ?? '').trim().slice(0, 300);
    if (requestKey) {
      const earlier = db.prepare('SELECT product_id AS productId,delta,note FROM stock_movements WHERE request_key=?').get(requestKey);
      if (earlier) {
        if (earlier.productId !== productId || earlier.delta !== delta || earlier.note !== note)
          throw Object.assign(new Error('ID операции уже использован с другими данными.'), { status: 409 });
        return products();
      }
    }
    const product = products().find(item => item.id === productId);
    if (!product) throw new Error('Изделие не найдено.');
    if (body.expectedOnHand !== undefined && product.onHand !== integer(body.expectedOnHand, 'Ожидаемый остаток'))
      throw Object.assign(new Error('Остаток изменился на другом ПК. Проверьте новое значение и сохраните ещё раз.'), { status: 409 });
    if (product.onHand + delta < product.reserved)
      throw Object.assign(new Error('Нельзя списать зарезервированные изделия или уйти в минус.'), { status: 409 });
    db.prepare('UPDATE stock_products SET quantity=quantity+? WHERE id=?').run(delta, productId);
    db.prepare('INSERT INTO stock_movements(product_id,delta,kind,note,request_key,created_at) VALUES(?,?,?,?,?,?)')
      .run(productId, delta, delta > 0 ? 'receipt' : 'adjustment', note, requestKey, timestamp());
    return products();
  });
  const setItems = (orderId, body) => transaction(() => {
    const row = order(orderId);
    assertRevision(row, body.stockRevision);
    if (!Array.isArray(body.items) || body.items.length > 100) throw new Error('Передайте список изделий заказа.');
    const requested = new Map();
    for (const item of body.items) {
      const productId = integer(item.productId, 'Изделие', 1);
      const quantity = integer(item.quantity, 'Количество', 1);
      if (requested.has(productId)) throw new Error('Изделие повторяется в заказе.');
      requested.set(productId, quantity);
    }
    const current = db.prepare('SELECT product_id AS productId,quantity,picked FROM order_stock_items WHERE order_id=?').all(orderId);
    for (const item of current) {
      if (item.picked && requested.get(item.productId) !== item.quantity)
        throw new Error('Уже собранную позицию нельзя менять. Верните изделия на склад отдельной операцией.');
    }
    for (const [productId, quantity] of requested) {
      const product = db.prepare('SELECT id,quantity FROM stock_products WHERE id=?').get(productId);
      if (!product) throw new Error('Изделие не найдено на складе.');
      const otherReserved = db.prepare(`SELECT COALESCE(SUM(i.quantity),0) AS total FROM order_stock_items i
        JOIN orders o ON o.id=i.order_id WHERE i.product_id=? AND i.order_id<>? AND i.picked=0 AND o.deleted_at IS NULL`)
        .get(productId, orderId).total;
      if (product.quantity - otherReserved < quantity && !current.some(item => item.productId === productId && item.picked))
        throw Object.assign(new Error('Недостаточно свободных изделий. Пополните склад или измените количество.'), { status: 409 });
    }
    db.prepare('DELETE FROM order_stock_items WHERE order_id=? AND picked=0').run(orderId);
    const insert = db.prepare('INSERT INTO order_stock_items(order_id,product_id,quantity) VALUES(?,?,?)');
    for (const [productId, quantity] of requested)
      if (!current.some(item => item.productId === productId && item.picked)) insert.run(orderId, productId, quantity);
    db.prepare('UPDATE orders SET stock_revision=stock_revision+1,updated_at=? WHERE id=?').run(timestamp(), orderId);
    return items(orderId);
  });
  const pick = (orderId, body) => transaction(() => {
    const row = order(orderId);
    assertRevision(row, body.stockRevision);
    const requested = body.productIds === undefined ? items(orderId).filter(item => !item.picked).map(item => item.productId) : body.productIds;
    if (!Array.isArray(requested) || !requested.length || new Set(requested).size !== requested.length)
      throw new Error('Выберите несобранные изделия.');
    const note = String(body.note ?? '').trim().slice(0, 300);
    for (const productId of requested) {
      integer(productId, 'Изделие', 1);
      const item = db.prepare('SELECT quantity,picked FROM order_stock_items WHERE order_id=? AND product_id=?').get(orderId, productId);
      if (!item || item.picked) throw Object.assign(new Error('Позиция уже собрана или удалена. Обновите заказ.'), { status: 409 });
      const changed = db.prepare('UPDATE stock_products SET quantity=quantity-? WHERE id=? AND quantity>=?')
        .run(item.quantity, productId, item.quantity);
      if (changed.changes !== 1) throw Object.assign(new Error('На складе недостаточно изделий.'), { status: 409 });
      db.prepare('UPDATE order_stock_items SET picked=1,picked_at=? WHERE order_id=? AND product_id=?')
        .run(timestamp(), orderId, productId);
      db.prepare('INSERT INTO stock_movements(product_id,order_id,delta,kind,note,created_at) VALUES(?, ?, ?, ?, ?, ?)')
        .run(productId, orderId, -item.quantity, 'order_pick', note, timestamp());
    }
    db.prepare('UPDATE orders SET stock_revision=stock_revision+1,updated_at=? WHERE id=?').run(timestamp(), orderId);
    return items(orderId);
  });
  return { products, movements, createProduct, adjust, items, setItems, pick };
}
