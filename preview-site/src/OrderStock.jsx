import React, { useEffect, useRef, useState } from 'react';
import { ClockCounterClockwiseIcon } from '@phosphor-icons/react';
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

export default function OrderStock({ api, order, view = 'inventory', onViewChange, onSaved, onClose }) {
  const [products, setProducts] = useState([]);
  const [lines, setLines] = useState(() => Object.fromEntries((order?.stockItems || []).map(item => [item.productId, String(item.quantity)])));
  const [product, setProduct] = useState({ model: '', color: '', size: '' });
  const [stockDrafts, setStockDrafts] = useState({});
  const [editingMissing, setEditingMissing] = useState(null);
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
  const models = [...new Set(products.map(item => item.model))];
  const grouped = new Map();
  for (const item of products) {
    const key = JSON.stringify([item.model, item.color]);
    if (!grouped.has(key)) grouped.set(key, { key, model: item.model, color: item.color, bySize: new Map() });
    grouped.get(key).bySize.set(item.size, item);
  }
  const search = query.trim().toLocaleLowerCase('ru-RU');
  const visibleSections = models.map(model => ({
    model,
    sizes: [...new Set(products.filter(item => item.model === model).map(item => item.size))].sort(sortSizes),
    groups: [...grouped.values()].filter(group => group.model === model &&
      `${model} ${group.color} ${[...group.bySize.keys()].join(' ')}`.toLocaleLowerCase('ru-RU').includes(search))
  })).filter(section => section.groups.length);
  const isOrderView = view === 'order' && Boolean(order);
  async function act(action) {
    setBusy(true); setError('');
    try { await action(); } catch (err) { setError(err.message); if (err.status === 409) await reload().catch(() => {}); }
    finally { setBusy(false); }
  }
  async function reload() { setProducts(await api('/stock/products')); }
  async function add(event) {
    event.preventDefault();
    const model = product.model.trim();
    await act(async () => {
      setProducts(await api('/stock/products', { method: 'POST', body: JSON.stringify({ ...product, model }) }));
      setProduct({ model: '', color: '', size: '' });
    });
  }
  function cancelQuantity(id) {
    setStockDrafts(current => { const next = { ...current }; delete next[id]; return next; });
  }
  async function saveQuantity(item) {
    const raw = stockDrafts[item.id];
    if (raw === undefined || raw === String(item.onHand)) return;
    const target = Number(raw);
    if (String(raw).trim() === '' || !Number.isSafeInteger(target) || target < 0 || target > 999999) {
      setError('Остаток должен быть целым числом от 0 до 999999.'); return;
    }
    if (target === item.onHand) { cancelQuantity(item.id); return; }
    const operation = `${item.id}:${item.onHand}:${target}`;
    if (adjustRequest.current?.operation !== operation) adjustRequest.current = { operation, key: crypto.randomUUID() };
    await act(async () => {
      setProducts(await api(`/stock/products/${item.id}/adjust`, { method: 'POST',
        body: JSON.stringify({ delta: target - item.onHand, expectedOnHand: item.onHand,
          note: 'Изменение остатка в таблице', requestKey: adjustRequest.current.key }) }));
      adjustRequest.current = null;
      cancelQuantity(item.id);
    });
  }
  async function saveMissingQuantity(model, color, size, key) {
    const raw = stockDrafts[key];
    if (raw === undefined || String(raw).trim() === '' || Number(raw) === 0) {
      cancelQuantity(key);
      setEditingMissing(null);
      setError('');
      return;
    }
    const initialQuantity = Number(raw);
    if (!Number.isSafeInteger(initialQuantity) || initialQuantity < 0 || initialQuantity > 999999) {
      setError('Остаток должен быть целым числом от 1 до 999999.'); return;
    }
    await act(async () => {
      setProducts(await api('/stock/products', { method: 'POST',
        body: JSON.stringify({ model, color, size, initialQuantity }) }));
      cancelQuantity(key);
      setEditingMissing(null);
    });
  }
  async function showHistory(item) {
    await act(async () => setMovements({ productId: item.id, label: `${item.model} / ${item.color} / ${item.size}`,
      rows: await api(`/stock/products/${item.id}/movements`) }));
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
      <header className="stock-panel-header"><h2>Склад изделий</h2>
        {order && <nav className="stock-view-tabs" aria-label="Раздел склада">
          <button type="button" className={view === 'order' ? 'active' : ''} aria-current={view === 'order' ? 'page' : undefined} onClick={() => onViewChange('order')}>Заказ №{order.number}</button>
          <button type="button" className={view === 'inventory' ? 'active' : ''} aria-current={view === 'inventory' ? 'page' : undefined} onClick={() => onViewChange('inventory')}>Остатки</button>
        </nav>}
        <button className="button stock-close-button" onClick={onClose} disabled={busy} aria-label="Закрыть склад">✕</button></header>
      {error && <p className="orders-error" role="alert">{error}</p>}
      <div className="stock-filters">
        <label className="stock-search"><input type="search" aria-label="Поиск модели или цвета" value={query} onChange={event => setQuery(event.target.value)} placeholder="Найти модель или цвет" /></label>
      </div>
      <div className={isOrderView ? 'stock-order' : 'stock-catalog'}>
        <p className="stock-hint">{isOrderView ? 'Количество / свободно' : 'Остаток: Enter или ✓ · история: значок часов'}</p>
        <div className="stock-table-wrap">
          {visibleSections.map(({ model, sizes, groups }) => <section className="stock-model-section" key={model} aria-label={model}>
            <h3>{model}</h3>
            <table className="stock-matrix"><thead><tr><th>Цвет</th>{sizes.map(size => <th key={size}>{size}</th>)}</tr></thead><tbody>
              {groups.map(group => <tr key={group.key}><th scope="row" className="stock-color"><ColorLabel color={group.color} /></th>{sizes.map(size => {
                const item = group.bySize.get(size);
                const missingKey = JSON.stringify([model, group.color, size]);
                const draft = item && stockDrafts[item.id];
                const changed = item && draft !== undefined && draft !== String(item.onHand);
                return <td key={size} className={`stock-size-cell${!isOrderView && (changed || (!item && editingMissing === missingKey)) ? ' stock-cell-edited' : ''}`}
                  title={item ? `На складе ${item.onHand} · резерв ${item.reserved} · свободно ${item.available}` : undefined}>
                  {!item ? isOrderView ? <span className="stock-missing">—</span> : editingMissing === missingKey ? <span className="stock-cell-inline">
                    <input autoFocus type="number" min="1" max="999999" step="1" value={stockDrafts[missingKey] ?? ''} disabled={busy}
                      aria-label={`${model}, ${group.color}, ${size}: новый остаток`}
                      onChange={event => setStockDrafts(current => ({ ...current, [missingKey]: event.target.value }))}
                      onKeyDown={event => { if (event.key === 'Enter') { event.preventDefault(); saveMissingQuantity(model, group.color, size, missingKey); }
                        if (event.key === 'Escape') { event.preventDefault(); cancelQuantity(missingKey); setEditingMissing(null); } }} />
                    <span className="stock-cell-actions">
                      <button type="button" aria-label={`Сохранить остаток: ${model}, ${group.color}, ${size}`} title="Сохранить" onClick={() => saveMissingQuantity(model, group.color, size, missingKey)} disabled={busy}>✓</button>
                      <button type="button" aria-label="Отменить изменение остатка" title="Отменить" onClick={() => { cancelQuantity(missingKey); setEditingMissing(null); }} disabled={busy}>×</button>
                    </span>
                  </span> : <button type="button" className="stock-missing-button" aria-label={`${model}, ${group.color}, ${size}: указать остаток`} title="Указать остаток" onClick={() => setEditingMissing(missingKey)}>—</button>
                    : isOrderView ? <span className="stock-order-cell">
                    <input className="stock-order-input" aria-label={`${item.model}, ${item.color}, ${item.size}: количество в заказе`}
                      title={picked.has(item.id) ? 'Изделия уже собраны' : `Свободно: ${item.available}`}
                      type="number" min="1" step="1" value={lines[item.id] ?? ''} disabled={busy || picked.has(item.id)} placeholder="—"
                      onChange={event => setLines(current => ({ ...current, [item.id]: event.target.value }))} />
                    {picked.has(item.id) ? <small title="Собрано">✓</small> : <small title={`Свободно ${item.available}`}>/{item.available}</small>}
                  </span> : <>
                    <span className="stock-cell-inline"><input className="stock-on-hand-input"
                      aria-label={`${item.model}, ${item.color}, ${item.size}: остаток на складе`}
                      title="Новый остаток · Enter для сохранения" type="number" min="0" max="999999" step="1"
                      value={draft ?? String(item.onHand)} disabled={busy}
                      onChange={event => setStockDrafts(current => ({ ...current, [item.id]: event.target.value }))}
                      onKeyDown={event => { if (event.key === 'Enter') { event.preventDefault(); saveQuantity(item); }
                        if (event.key === 'Escape') { event.preventDefault(); cancelQuantity(item.id); } }} />
                    {changed ? <span className="stock-cell-actions">
                      <button type="button" aria-label={`Сохранить остаток: ${item.model}, ${item.color}, ${item.size}`} title="Сохранить" onClick={() => saveQuantity(item)} disabled={busy}>✓</button>
                      <button type="button" aria-label="Отменить изменение остатка" title="Отменить" onClick={() => cancelQuantity(item.id)} disabled={busy}>×</button>
                    </span> : <button type="button" className="stock-history-button" aria-label={`История: ${item.model}, ${item.color}, ${item.size}`} title="История движения" onClick={() => showHistory(item)} disabled={busy}><ClockCounterClockwiseIcon size={14} aria-hidden="true" /></button>}</span>
                    {item.reserved > 0 && <small className="stock-cell-caption">своб. {item.available}</small>}
                  </>}
                </td>;
              })}</tr>)}
            </tbody></table>
          </section>)}
          {!visibleSections.length && <p className="stock-empty">Позиции не найдены.</p>}
        </div>
        {isOrderView ? <div className="stock-actions"><button className="button" onClick={saveOrder} disabled={busy}>Сохранить состав заказа</button>
          <button className="button button-primary" onClick={pick} disabled={busy || compositionChanged || !remaining.length}
            title={compositionChanged ? 'Сначала сохраните состав заказа' : undefined}>Собрал изделия · списать {remaining.reduce((sum, item) => sum + item.quantity, 0)} шт.</button></div>
          : <details className="stock-new-product"><summary>+ Новая позиция</summary><form onSubmit={add}>
            <input aria-label="Модель" placeholder="Модель" list="stock-model-options" value={product.model} maxLength={120} required onChange={event => setProduct(current => ({ ...current, model: event.target.value }))} />
            <datalist id="stock-model-options">{models.map(model => <option key={model} value={model} />)}</datalist>
            <input aria-label="Цвет" placeholder="Цвет" value={product.color} maxLength={80} required onChange={event => setProduct(current => ({ ...current, color: event.target.value }))} />
            <input aria-label="Размер" placeholder="Размер" value={product.size} maxLength={40} required onChange={event => setProduct(current => ({ ...current, size: event.target.value }))} />
            <button className="button" disabled={busy}>Добавить позицию</button></form></details>}
      </div>
    </section>
    {movements && <div className="stock-history-overlay" role="presentation" onMouseDown={event => { if (event.target === event.currentTarget) setMovements(null); }}>
      <section className="stock-history-dialog" role="dialog" aria-modal="true" aria-label={`История движения: ${movements.label}`}>
        <header><h3>История · {movements.label}</h3><button className="button" aria-label="Закрыть историю" onClick={() => setMovements(null)}>✕</button></header>
        <ul>{movements.rows.map(row => <li key={row.id}>{new Date(row.createdAt).toLocaleString('ru-RU')} · {row.delta > 0 ? '+' : ''}{row.delta} · {row.kind === 'order_pick' ? `Заказ №${row.orderNumber || row.orderId}` : row.kind === 'receipt' ? 'Приход' : 'Корректировка'}{row.note ? ` · ${row.note}` : ''}</li>)}</ul>
      </section>
    </div>}
  </div>;
}
