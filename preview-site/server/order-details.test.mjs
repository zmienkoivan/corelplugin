import test from 'node:test';import assert from 'node:assert/strict';import {DatabaseSync} from 'node:sqlite';
import fs from 'node:fs/promises';import os from 'node:os';import path from 'node:path';import {randomUUID} from 'node:crypto';
import {createOrders} from './orders.mjs';import {createRemoteOrders} from './remote-orders.mjs';
async function fixture(t){
 const directory=await fs.mkdtemp(path.join(os.tmpdir(),'order-details-')),previous=globalThis.fetch,calls=[];let fail=false;
 globalThis.fetch=async(url,options)=>{
  const method=url.split('/').at(-1),fields=Object.fromEntries(options.body);calls.push({method,fields});
  if(fail)return Response.json({ok:false,error_code:429,description:'Too Many Requests: retry after 15',parameters:{retry_after:15}},{status:429});
  const rich=JSON.parse(fields.rich_message),convert=blocks=>blocks.map(block=>block.type==='photo'?{type:'photo',photo:[{file_id:block.photo.media}]}:{...block,...(block.blocks?{blocks:convert(block.blocks)}:{})});
  return Response.json({ok:true,result:{message_id:500,chat:{id:-1007,type:'channel'},edit_date:Math.floor(Date.now()/1000),rich_message:{blocks:convert(rich.blocks)}}});
 };
 const options={dataRoot:directory,token:'fake',channel:'-1007',startPolling:false};let orders=createOrders(options);
 const draft=orders.reserve(randomUUID()),db=new DatabaseSync(path.join(directory,'orders.sqlite'));
 db.prepare(`UPDATE orders SET customer='Иван',source='ВК',technologies='["ДТФ"]',description='Поло 50 шт.',items='50 шт.',caption='Иван ВК\nДТФ\nПоло 50 шт.',
  state='done',is_urgent=1,blanks_paused=1,application_paused=1,completed_at='2026-12-17T06:00:00Z',send_state='sent',publication_mode='rich',
  chat_id='-1007',status_message_id=500,photo_ids='[500]',rich_photo_files='["one","two"]',local_photo_files='["a.jpg","b.jpg"]' WHERE id=?`).run(draft.id);
 t.after(async()=>{orders.close();db.close();globalThis.fetch=previous;await fs.rm(directory,{recursive:true,force:true});});
 return{get orders(){return orders;},db,calls,row:orders.get(draft.id),fail:value=>fail=value,restart:()=>{orders.close();orders=createOrders(options);}};
}
const body=row=>({revision:row.revision,customer:row.customer,source:row.source,technologies:row.technologies,
 description:row.description,items:row.items,dueDate:row.dueDate,isDelivery:row.isDelivery,isCustomerTextile:row.isCustomerTextile});
test('one atomic metadata save preserves identities, original photos, completion and workflow; Telegram uses the saved revision',async t=>{
 const f=await fixture(t),before=f.row;
 const saved=await f.orders.setDetails(before.id,{...body(before),customer:'Светлана',source:'ТГ',technologies:['УФ ДТФ','ТЕРМ'],description:'Поло 40 шт.\nУпаковать отдельно.',items:'40 шт.',dueDate:'2026-12-20',isDelivery:true,isCustomerTextile:true});
 assert.equal(saved.revision,before.revision+1);assert.equal(saved.customer,'Светлана');assert.deepEqual(saved.technologies,['УФ ДТФ','ТЕРМ']);
 assert.equal(saved.items,'40 шт.');assert.equal(saved.dueDate,'2026-12-20');assert.equal(saved.isDelivery,true);assert.equal(saved.isCustomerTextile,true);
 for(const key of ['id','number','clientKey','labelToken','createdAt','state','completedAt','isUrgent','blanksPaused','applicationPaused','blanksReady','photoVersions','photoCount','statusMessageId'])assert.deepEqual(saved[key],before[key],key);
 assert.equal(f.calls.length,0);assert.equal(saved.telegramSync.pending,true);
 await f.orders.flushTelegramWorkflow();assert.equal(f.calls.length,1);assert.equal(f.calls[0].method,'editMessageText');
 const blocks=JSON.parse(f.calls[0].fields.rich_message).blocks;
 assert.deepEqual(blocks[0].blocks.map(block=>block.photo.media),['one','two']);
 assert.ok(JSON.stringify(blocks).includes('Светлана'));assert.ok(JSON.stringify(blocks).includes('УФ ДТФ'));assert.ok(JSON.stringify(blocks).includes('40 шт.'));
 assert.equal(f.orders.get(saved.id).telegramSync,null);assert.equal(f.orders.get(saved.id).revision,saved.revision);
});
test('stale and malformed edits leave the current card intact; an unchanged save keeps the original caption',async t=>{
 const f=await fixture(t),original=f.row;
 assert.deepEqual(await f.orders.setDetails(original.id,body(original)),original);
 for(const change of [{revision:original.revision-1},{technologies:['Неизвестно']},{dueDate:'2026-02-30'},{state:'new'},{customer:''},{source:'unknown'},{description:'x'.repeat(6001)},{isDelivery:'yes'}])
  await assert.rejects(f.orders.setDetails(original.id,{...body(original),...change}));
 assert.deepEqual(f.orders.get(original.id),original);assert.equal(f.calls.length,0);
 const next=await f.orders.setDetails(original.id,{...body(original),items:'40 шт.'});
 await assert.rejects(f.orders.setDetails(original.id,{...body(original),customer:'Старое имя'}),/уже изменена/u);
 assert.equal(f.orders.get(original.id).revision,next.revision);assert.equal(f.orders.get(original.id).items,'40 шт.');
 f.db.prepare("UPDATE orders SET send_state='sending' WHERE id=?").run(original.id);
 await assert.rejects(f.orders.setDetails(original.id,{...body(next),customer:'Не применять'}),/публикацию/u);
});
test('Telegram 429 keeps the saved form and durable retry across restart',async t=>{
 const f=await fixture(t);f.fail(true);
 const saved=await f.orders.setDetails(f.row.id,{...body(f.row),customer:'После правки',items:'40 шт.'});
 await f.orders.flushTelegramWorkflow();assert.equal(f.orders.get(saved.id).telegramSync.pending,true);
 f.restart();assert.equal(f.orders.get(saved.id).customer,'После правки');assert.equal(f.orders.get(saved.id).telegramSync.pending,true);
 f.fail(false);f.db.prepare('UPDATE order_telegram_sync SET retry_at=0').run();
 f.db.prepare("DELETE FROM bot_state WHERE name='telegram-edit-retry-at'").run();await f.orders.flushTelegramWorkflow();
 assert.equal(f.orders.get(saved.id).telegramSync,null);assert.equal(f.orders.get(saved.id).revision,saved.revision);
 assert.ok(f.calls.every(call=>call.method==='editMessageText'));
});
test('remote details relay requires its capability and preserves the payload and configured key',async()=>{
 const calls=[],remote=createRemoteOrders('https://orders.example','private',async(url,options)=>{calls.push({url,options});return Response.json(url.endsWith('/connection')?{detailsEnabled:true}:{ok:true});});
 const payload={revision:3,technologies:['ПУФ']};assert.equal((await remote.write('/api/orders/7/details','PATCH',payload)).status,200);
 assert.deepEqual(JSON.parse(calls.at(-1).options.body),payload);assert.equal(calls.at(-1).options.headers['X-Admin-Key'],'private');
 const disabled=createRemoteOrders('https://orders.example','private',async()=>Response.json({}));assert.equal((await disabled.write('/api/orders/7/details','PATCH',payload)).status,405);
});
