import React, { useEffect, useRef, useState } from 'react';
import './order-stock.css';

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
  const adjustRequest = useRef(null);
  useEffect(() => { let active = true; api('/stock/products').then(value => { if (active) setProducts(value); })
    .catch(err => { if (active) setError(err.message); }); return () => { active = false; }; }, []);
  useEffect(() => { setLines(Object.fromEntries((order?.stockItems || []).map(item => [item.productId, String(item.quantity)]))); }, [order?.id, order?.stockRevision]);
  const picked = new Set((order?.stockItems || []).filter(item => item.picked).map(item => item.productId));
  const remaining = (order?.stockItems || []).filter(item => !item.picked);
  const compositionChanged = Boolean(order && products.some(item => (lines[item.id] ?? '') !==
    String(order.stockItems?.find(line => line.productId === item.id)?.quantity ?? '')));
  const visibleProducts = products.filter(item => `${item.model} ${item.color} ${item.size}`.toLocaleLowerCase('ru-RU')
    .includes(query.trim().toLocaleLowerCase('ru-RU')));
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
        <div className="stock-table-wrap"><table><thead><tr><th>Модель</th><th>Цвет</th><th>Размер</th><th>Свободно</th><th>В заказ</th><th>Сборка</th></tr></thead><tbody>
          {visibleProducts.map(item => <tr key={item.id}><td>{item.model}</td><td>{item.color}</td><td>{item.size}</td><td>{item.available}</td><td>
            <input aria-label={`${item.model}, ${item.color}, ${item.size}: количество в заказе`} type="number" min="1" step="1" value={lines[item.id] ?? ''} disabled={busy || picked.has(item.id)}
              onChange={event => setLines(current => ({ ...current, [item.id]: event.target.value }))} /></td>
            <td>{picked.has(item.id) ? 'Собрано' : remaining.some(line => line.productId === item.id) ? 'Ожидает' : '—'}</td></tr>)}
        </tbody></table></div>
        <div className="stock-actions"><button className="button" onClick={saveOrder} disabled={busy}>Сохранить состав заказа</button>
          <button className="button button-primary" onClick={pick} disabled={busy || compositionChanged || !remaining.length}
            title={compositionChanged ? 'Сначала сохраните состав заказа' : undefined}>Собрал изделия · списать {remaining.reduce((sum, item) => sum + item.quantity, 0)} шт.</button></div>
      </div>}
      <div className="stock-catalog"><h3>Остатки</h3><p>Свободно = на складе − зарезервировано за заказами.</p>
        <div className="stock-table-wrap"><table><thead><tr><th>Модель</th><th>Цвет</th><th>Размер</th><th>На складе</th><th>Резерв</th><th>Свободно</th><th>Кол-во</th><th>Действия</th></tr></thead><tbody>
          {visibleProducts.map(item => <tr key={item.id}><td>{item.model}</td><td>{item.color}</td><td>{item.size}</td><td>{item.onHand}</td><td>{item.reserved}</td><td>{item.available}</td>
            <td><input aria-label={`${item.model}, ${item.color}, ${item.size}: изменение остатка`} type="number" min="1" step="1" value={delta[item.id] ?? ''} disabled={busy}
              onChange={event => setDelta(current => ({ ...current, [item.id]: event.target.value }))} /></td>
            <td><button className="button" onClick={() => adjust(item, 1)} disabled={busy}>+ Приход</button> <button className="button" onClick={() => adjust(item, -1)} disabled={busy}>− Списание</button> <button className="button" onClick={() => act(async () => setMovements({ productId: item.id, rows: await api(`/stock/products/${item.id}/movements`) }))} disabled={busy}>История</button></td></tr>)}
        </tbody></table></div>
        <label>Причина корректировки <input value={note} onChange={event => setNote(event.target.value)} maxLength={300} disabled={busy} placeholder="Например, инвентаризация" /></label>
        {movements && <div className="stock-history"><h4>История движения</h4><ul>{movements.rows.map(row => <li key={row.id}>{new Date(row.createdAt).toLocaleString('ru-RU')} · {row.delta > 0 ? '+' : ''}{row.delta} · {row.kind === 'order_pick' ? `Заказ №${row.orderNumber || row.orderId}` : row.kind === 'receipt' ? 'Приход' : 'Корректировка'}{row.note ? ` · ${row.note}` : ''}</li>)}</ul></div>}
        <form onSubmit={add} className="stock-new-product"><h4>Новая позиция</h4>
          <input aria-label="Модель" placeholder="Модель" value={product.model} maxLength={120} required onChange={event => setProduct(current => ({ ...current, model: event.target.value }))} />
          <input aria-label="Цвет" placeholder="Цвет" value={product.color} maxLength={80} required onChange={event => setProduct(current => ({ ...current, color: event.target.value }))} />
          <input aria-label="Размер" placeholder="Размер" value={product.size} maxLength={40} required onChange={event => setProduct(current => ({ ...current, size: event.target.value }))} />
          <button className="button" disabled={busy}>Добавить позицию</button></form>
      </div>
    </section>
  </div>;
}
