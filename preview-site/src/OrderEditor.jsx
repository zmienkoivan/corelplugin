import React, { useEffect, useRef, useState } from 'react';
import { XIcon } from '@phosphor-icons/react';
import { orderTechnologies, orderSources } from '../server/order-details.mjs';
import ButtonProgress from './ButtonProgress';
import './order-editor.css';

const fields = order => ({ revision:order.revision, customer:order.customer || '', source:order.source || '',
  technologies:[...(order.technologies || [])], description:order.description || '', items:order.items || '',
  dueDate:order.dueDate || '', isDelivery:Boolean(order.isDelivery), isCustomerTextile:Boolean(order.isCustomerTextile) });
export default function OrderEditor({ order, api, onSaved, onClose }) {
  const dialog = useRef(null);
  const [draft,setDraft] = useState(() => fields(order));
  const [busy,setBusy] = useState(false), [error,setError] = useState(''), [conflict,setConflict] = useState(false);
  useEffect(() => { const element=dialog.current; element.showModal(); return () => element.close(); }, []);
  const change = (key,value) => setDraft(current => ({...current,[key]:value}));
  const technologies = [...new Set([...orderTechnologies,...(order.technologies || []),...draft.technologies])];
  async function save(event) {
    event.preventDefault(); if(busy)return;
    setBusy(true);setError('');setConflict(false);
    try {const value=await api(`/${order.id}/details`,{method:'PATCH',body:JSON.stringify(draft)});onSaved(value);onClose();}
    catch(failure){setError(failure.message);setConflict(failure.status===409);}
    finally{setBusy(false);}
  }
  async function reload() {
    setBusy(true);setError('');
    try{const value=await api(`/${order.id}`);setDraft(fields(value));onSaved(value);setConflict(false);}
    catch(failure){setError(failure.message);}
    finally{setBusy(false);}
  }
  return <dialog ref={dialog} className="order-edit-dialog" aria-labelledby="order-edit-heading" onCancel={event=>{if(busy)event.preventDefault();else onClose();}}>
    <header><h2 id="order-edit-heading">Карточка №{order.number}</h2><button type="button" className="button" aria-label="Закрыть редактирование" disabled={busy} onClick={onClose}><XIcon size={20}/></button></header>
    <form onSubmit={save}>
      <fieldset disabled={busy} className="order-edit-fields">
        <div className="order-edit-row order-edit-person"><label>Имя заказчика<input autoFocus value={draft.customer} maxLength={120} required={!['reserved','draft'].includes(order.sendState)} onChange={event=>change('customer',event.target.value)}/></label>
          <label>Источник<select aria-label="Источник" value={draft.source} onChange={event=>change('source',event.target.value)}><option value="">Не указан</option>{[...new Set([...orderSources,...(draft.source?[draft.source]:[])])].map(source=><option key={source}>{source}</option>)}</select></label></div>
        <fieldset className="order-edit-technologies"><legend>Технологии</legend><div>{technologies.map(technology=><button type="button" key={technology} className={`order-edit-tech ${draft.technologies.includes(technology)?'selected':''}`} aria-pressed={draft.technologies.includes(technology)}
          onClick={()=>change('technologies',draft.technologies.includes(technology)?draft.technologies.filter(value=>value!==technology):[...draft.technologies,technology])}>{technology}</button>)}</div></fieldset>
        <label>Описание задания<textarea rows={3} value={draft.description} maxLength={6000} onChange={event=>change('description',event.target.value)}/></label>
        <div className="order-edit-row"><label>Количество / изделия<input value={draft.items} maxLength={500} placeholder="Например, 40 шт." onChange={event=>change('items',event.target.value)}/></label>
          <label>Срок сдачи<input type="date" value={draft.dueDate} onChange={event=>change('dueDate',event.target.value)}/></label></div>
        <div className="order-edit-flags"><label><input type="checkbox" checked={draft.isCustomerTextile} onChange={event=>change('isCustomerTextile',event.target.checked)}/>Текстиль клиента</label>
          <label><input type="checkbox" checked={draft.isDelivery} onChange={event=>change('isDelivery',event.target.checked)}/>📦 Доставка</label></div>
      </fieldset>
      {error&&<p className="order-edit-error" role="alert">{error}</p>}
      <footer>{conflict&&<button type="button" className="button" disabled={busy} onClick={reload}>Загрузить свежую карточку</button>}<span/>
        <button type="button" className="button" disabled={busy} onClick={onClose}>Отмена</button><button type="submit" className="button primary" disabled={busy} aria-busy={busy}>{busy&&<ButtonProgress/>}Сохранить</button></footer>
    </form>
  </dialog>;
}
