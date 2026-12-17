export const orderTechnologies = ['ДТФ', 'Шелкография', 'Сублимация', 'Вышивка', 'ПУФ', 'Лазер', 'УФ ДТФ', 'ТЕРМ'];
export const orderSources = ['ВК', 'ТГ', 'КП', 'ВА'];
export function orderDetails(row, body) {
  if (!body || typeof body !== 'object' || Array.isArray(body)) throw new Error('Передайте поля карточки.');
  const allowed = ['revision','customer','source','technologies','description','items','dueDate','isDelivery','isCustomerTextile'];
  if (Object.keys(body).some(key => !allowed.includes(key))) throw new Error('В запросе есть неизвестные поля карточки.');
  if (!Number.isSafeInteger(body.revision) || body.revision !== row.revision)
    throw Object.assign(new Error('Карточка уже изменена. Обновите её перед сохранением.'), { status: 409 });
  const text = (key, max, multiline = false) => {
    if (typeof body[key] !== 'string' || body[key].length > max || body[key].includes('\0') || !multiline && /[\r\n]/.test(body[key]))
      throw new Error(`Некорректное поле «${{customer:'Имя',source:'Источник',description:'Описание',items:'Количество'}[key]}» (до ${max} символов).`);
    return body[key].replaceAll('\r\n','\n').trim();
  };
  const customer = text('customer',120), source = text('source',40), description = text('description',6000,true), items = text('items',500,true);
  if (!customer && !['reserved','draft'].includes(row.send_state)) throw new Error('Введите имя заказчика.');
  if (source && !orderSources.includes(source) && source !== row.source) throw new Error('Выберите источник обращения.');
  const oldTechnologies = JSON.parse(row.technologies);
  if (!Array.isArray(body.technologies) || body.technologies.length > 10 || body.technologies.some(value =>
    typeof value !== 'string' || !orderTechnologies.includes(value) && !oldTechnologies.includes(value))) throw new Error('Выберите технологии нанесения.');
  const technologies = JSON.stringify([...new Set(body.technologies)]);
  const due = body.dueDate === '' || body.dueDate === null ? null : body.dueDate;
  if (due !== null && (typeof due !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(due) ||
      !Number.isFinite(Date.parse(due+'T00:00:00Z')) || new Date(due+'T00:00:00Z').toISOString().slice(0,10) !== due))
    throw new Error('Укажите корректный срок сдачи.');
  if (typeof body.isDelivery !== 'boolean' || typeof body.isCustomerTextile !== 'boolean') throw new Error('Укажите отметки доставки и текстиля.');
  return { customer, source, technologies, description, items, due_date:due,
    is_delivery:Number(body.isDelivery), is_customer_textile:Number(body.isCustomerTextile) };
}
export function orderDetailsCaption(value) {
  return [[value.customer,value.source].filter(Boolean).join(' '), JSON.parse(value.technologies).join('\n'), value.description,
    value.items && !value.description.includes(value.items) ? value.items : ''].filter(Boolean).join('\n');
}
