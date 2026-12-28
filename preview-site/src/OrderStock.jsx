import React, { useEffect, useRef, useState } from 'react';
import './order-stock.css';

const commonSizes = ['XS', 'S', 'M', 'L', 'XL', 'XXL', '3XL', '4XL', '5XL'];
const sortSizes = (a, b) => {
  const left = commonSizes.indexOf(a.toUpperCase());
  const right = commonSizes.indexOf(b.toUpperCase());
  if (left !== -1 || right !== -1) return (left === -1 ? 999 : left) - (right === -1 ? 999 : right);
  return a.localeCompare(b, 'ru', { numeric: true });
};
const colorSamples = {
  'белый': '#ffffff', 'чёрный': '#17191c', 'красный': '#c90000',
  'винный': '#8d240e', 'вино': '#512d35', 'изумрудный': '#006f58',
  'экрю-молоко': '#f1eee4', 'серый-бетон': '#c5c7c9', 'роза-пыль': '#e9c3c0',
  'изолента': '#1755c8', 'тёмно-синий': '#155488', 'голубой меланж': '#78aede',
  'бежевый': '#ebe2c7', 'кофейный': '#ab9b8f', 'светло-серый': '#cbcbcb',
  'фиолетовый': '#372177', 'сладкая мята': '#a7c9b5', 'холодная мята': '#abc2c1',
  'розовый': '#dcb2ab', 'фиалка': '#ddd5e8', 'желток': '#f1dbb2',
  'зелёный': '#00684e', 'голубой': '#c8d9f3'
};
function ColorLabel({ color }) {
  const sample = colorSamples[color.trim().toLocaleLowerCase('ru-RU')];
  return <span className="stock-color-label"><span aria-hidden="true"
    className={`stock-color-sample${sample ? '' : ' stock-color-sample-unknown'}`}
    style={sample ? { backgroundColor: sample } : undefined} />{color}</span>;
}

export default function OrderStock({ api, order, onSaved, onClose }) {
  const [products, setProducts] = useState([]);
  const [lines, setLines] = useState(() => Object.fromEntries((order?.stockItems || []).map(item => [item.productId, String(item.quantity)])));
  const [product, setProduct] = useState({ model: '', color: '', size: '' });
  const [delta, setDelta] = useState({});
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [movements, setMovements] = useState(null);
  const [query, setQuery] = useState('');
  const [selectedProductId, setSelectedProductId] = useState(null);
  const adjustRequest = useRef(null);
  useEffect(() => { let active = true; api('/stock/products').then(value => { if (active) setProducts(value); })
    .catch(err => { if (active) setError(err.message); }); return () => { active = false; }; }, []);
  useEffect(() => { setLines(Object.fromEntries((order?.stockItems || []).map(item => [item.productId, String(item.quantity)]))); }, [order?.id, order?.stockRevision]);
  const picked = new Set((order?.stockItems || []).filter(item => item.picked).map(item => item.productId));
  const remaining = (order?.stockItems || []).filter(item => !item.picked);
  const compositionChanged = Boolean(order && products.some(item => (lines[item.id] ?? '') !==
    String(order.stockItems?.find(line => line.productId === item.id)?.quantity ?? '')));
  const sizes = [...new Set(products.map(item => item.size))].sort(sortSizes);
  const grouped = new Map();
  for (const item of products) {
    const key = JSON.stringify([item.model, item.color]);
    if (!grouped.has(key)) grouped.set(key, { key, model: item.model, color: item.color, bySize: new Map() });
    grouped.get(key).bySize.set(item.size, item);
  }
  const search = query.trim().toLocaleLowerCase('ru-RU');
  const visibleGroups = [...grouped.values()].filter(group =>
    `${group.model} ${group.color} ${[...group.bySize.keys()].join(' ')}`.toLocaleLowerCase('ru-RU').includes(search));
  const selectedProduct = products.find(item => item.id === selectedProductId);
  async function act(action) {
    setBusy(true); setError('');
    try { await action(); } catch (err) { setError(err.message); if (err.status === 409) await reload().catch(() => {}); }
    finally { setBusy(false); }
  }
  async function reload() { setProducts(await api('/stock/products')); }
  async function add(event) {
    event.preventDefault();
    await act(async () => {
      setProducts(await api('/stock/products', { method: 'POST', body: JSON.stringify(product) }));
      setProduct({ model: '', color: '', size: '' });
    });
  }
  async function adjust(item, sign) {
    const amount = Number(delta[item.id]);
    if (!Number.isSafeInteger(amount) || amount < 1) { setError('Укажите целое количество больше нуля.'); return; }
    const operation = `${item.id}:${sign * amount}:${note.trim()}`;
    if (adjustRequest.current?.operation !== operation) adjustRequest.current = { operation, key: crypto.randomUUID() };
    await act(async () => {
      setProducts(await api(`/stock/products/${item.id}/adjust`, { method: 'POST',
        body: JSON.stringify({ delta: sign * amount, note, requestKey: adjustRequest.current.key }) }));
      adjustRequest.current = null;
      setDelta(current => ({ ...current, [item.id]: '' }));
      setNote('');
      if (movements?.productId === item.id) setMovements({ productId: item.id, rows: await api(`/stock/products/${item.id}/movements`) });
    });
  }
  async function saveOrder() {
    if (!order) return;
    const items = [];
    for (const [id, value] of Object.entries(lines)) {
      if (value === '') continue;
      const quantity = Number(value);
      if (!Number.isSafeInteger(quantity) || quantity < 1 || quantity > 999999) { setError('Количество в заказе должно быть целым и больше нуля.'); return; }
      items.push({ productId: Number(id), quantity });
    }
    await act(async () => {
      const value = await api(`/${order.id}/stock`, { method: 'PUT', body: JSON.stringify({ stockRevision: order.stockRevision, items }) });
      onSaved(value); await reload();
    });
  }
  async function pick() {
    if (!remaining.length) return;
    await act(async () => {
      const value = await api(`/${order.id}/stock/pick`, { method: 'POST',
        body: JSON.stringify({ stockRevision: order.stockRevision, productIds: remaining.map(item => item.productId) }) });
      onSaved(value); await reload();
    });
  }
  return <div className="stock-overlay" role="presentation" onMouseDown={event => { if (event.target === event.currentTarget && !busy) onClose(); }}>
    <section className="stock-panel" role="dialog" aria-modal="true" aria-label="Склад изделий">
      <header><h2>Склад изделий{order ? ` · заказ №${order.number}` : ''}</h2><button className="button" onClick={onClose} disabled={busy} aria-label="Закрыть склад">✕</button></header>
      {error && <p className="orders-error" role="alert">{error}</p>}
      <label className="stock-search">Поиск модели, цвета или размера <input type="search" value={query} onChange={event => setQuery(event.target.value)} placeholder="Найти изделие" /></label>
      {order && <div className="stock-order">
        <h3>Сбор заказа</h3><p>Укажите количество по модели, цвету и размеру. Изделия резервируются за заказом до сборки.</p>
        <div className="stock-table-wrap"><table className="stock-matrix"><thead><tr><th>Модель</th><th>Цвет</th>{sizes.map(size => <th key={size}>{size}</th>)}</tr></thead><tbody>
          {visibleGroups.map(group => <tr key={group.key}><th scope="row">{group.model}</th><td className="stock-color"><ColorLabel color={group.color} /></td>{sizes.map(size => {
            const item = group.bySize.get(size);
            return <td key={size} className="stock-size-cell">{item ? <>
              <input aria-label={`${item.model}, ${item.color}, ${item.size}: количество в заказе`} type="number" min="1" step="1" value={lines[item.id] ?? ''} disabled={busy || picked.has(item.id)} placeholder="—"
                onChange={event => setLines(current => ({ ...current, [item.id]: event.target.value }))} />
              <small>{picked.has(item.id) ? 'Собрано' : `Своб. ${item.available}`}</small>
            </> : <span className="stock-missing">—</span>}</td>;
          })}</tr>)}
        </tbody></table></div>
        <div className="stock-actions"><button className="button" onClick={saveOrder} disabled={busy}>Сохранить состав заказа</button>
          <button className="button button-primary" onClick={pick} disabled={busy || compositionChanged || !remaining.length}
            title={compositionChanged ? 'Сначала сохраните состав заказа' : undefined}>Собрал изделия · списать {remaining.reduce((sum, item) => sum + item.quantity, 0)} шт.</button></div>
      </div>}
      <div className="stock-catalog"><h3>Остатки</h3><p>В ячейке указан остаток на складе. Нажмите размер, чтобы внести приход или списание. Свободно = остаток − резерв заказов.</p>
        <div className="stock-table-wrap"><table className="stock-matrix"><thead><tr><th>Модель</th><th>Цвет</th>{sizes.map(size => <th key={size}>{size}</th>)}</tr></thead><tbody>
          {visibleGroups.map(group => <tr key={group.key}><th scope="row">{group.model}</th><td className="stock-color"><ColorLabel color={group.color} /></td>{sizes.map(size => {
            const item = group.bySize.get(size);
            return <td key={size} className="stock-size-cell">{item ? <button type="button" className={`stock-cell-button${selectedProductId === item.id ? ' is-selected' : ''}`}
              aria-label={`${item.model}, ${item.color}, ${item.size}: ${item.onHand} шт. на складе, ${item.available} свободно`}
              onClick={() => { setSelectedProductId(item.id); setMovements(null); }}>
              <strong>{item.onHand}</strong><small>{item.reserved ? `Своб. ${item.available}` : 'Свободно'}</small>
            </button> : <span className="stock-missing">—</span>}</td>;
          })}</tr>)}
        </tbody></table></div>
        {selectedProduct && <div className="stock-editor">
          <h4>{selectedProduct.model} / <ColorLabel color={selectedProduct.color} /> / {selectedProduct.size}</h4>
          <p>На складе: {selectedProduct.onHand} · резерв: {selectedProduct.reserved} · свободно: {selectedProduct.available}</p>
          <div className="stock-editor-actions"><label>Количество <input aria-label="Количество для прихода или списания" type="number" min="1" step="1" value={delta[selectedProduct.id] ?? ''} disabled={busy}
            onChange={event => setDelta(current => ({ ...current, [selectedProduct.id]: event.target.value }))} /></label>
            <button className="button" onClick={() => adjust(selectedProduct, 1)} disabled={busy}>+ Приход</button>
            <button className="button" onClick={() => adjust(selectedProduct, -1)} disabled={busy}>− Списание</button>
            <button className="button" onClick={() => act(async () => setMovements({ productId: selectedProduct.id, rows: await api(`/stock/products/${selectedProduct.id}/movements`) }))} disabled={busy}>История</button></div>
          <label>Причина корректировки <input value={note} onChange={event => setNote(event.target.value)} maxLength={300} disabled={busy} placeholder="Например, инвентаризация" /></label>
          {movements?.productId === selectedProduct.id && <div className="stock-history"><h4>История движения</h4><ul>{movements.rows.map(row => <li key={row.id}>{new Date(row.createdAt).toLocaleString('ru-RU')} · {row.delta > 0 ? '+' : ''}{row.delta} · {row.kind === 'order_pick' ? `Заказ №${row.orderNumber || row.orderId}` : row.kind === 'receipt' ? 'Приход' : 'Корректировка'}{row.note ? ` · ${row.note}` : ''}</li>)}</ul></div>}
        </div>}
        <form onSubmit={add} className="stock-new-product"><h4>Новая позиция</h4>
          <input aria-label="Модель" placeholder="Модель" value={product.model} maxLength={120} required onChange={event => setProduct(current => ({ ...current, model: event.target.value }))} />
          <input aria-label="Цвет" placeholder="Цвет" value={product.color} maxLength={80} required onChange={event => setProduct(current => ({ ...current, color: event.target.value }))} />
          <input aria-label="Размер" placeholder="Размер" value={product.size} maxLength={40} required onChange={event => setProduct(current => ({ ...current, size: event.target.value }))} />
          <button className="button" disabled={busy}>Добавить позицию</button></form>
      </div>
    </section>
  </div>;
}
