// Snapshots supplied as size/color tables. Blank cells are omitted.
const shirt = 'Футболка оверсайз 180 г';
const heavyShirt = 'Футболка оверсайз 250 г';
const longsleeve = 'Лонгслив';
const groups = [
  [shirt, 'Чёрный', { XS: 18, S: 82, M: 100, L: 182, XL: 125, XXL: 82, '3XL': 16 }],
  [shirt, 'Белый', { XS: 7, S: 39, M: 35, L: 58, XL: 94, XXL: 92, '3XL': 17 }],
  [shirt, 'Винный', { M: 6, L: 47, XL: 34 }],
  [shirt, 'Изумрудный', { M: 2, L: 19 }],
  [shirt, 'Экрю-Молоко', { XS: 26, S: 37, M: 56, L: 78, XL: 44, XXL: 45 }],
  [shirt, 'Серый-Бетон', { S: 17, M: 11, L: 29, XL: 10 }],
  [shirt, 'Роза-Пыль', { L: 16, XL: 11 }],
  [shirt, 'Изолента', { S: 1, M: 39, L: 58, XL: 33 }],
  [shirt, 'Красный', { M: 7, L: 37, XL: 24, XXL: 21 }],
  [shirt, 'Тёмно-синий', { M: 18, L: 43, XL: 27 }],
  [shirt, 'Голубой меланж', { M: 15, L: 30, XL: 18 }],
  [shirt, 'Бежевый', { S: 3, M: 3 }],
  [shirt, 'Кофейный', { S: 46 }],
  [heavyShirt, 'Белый', { S: 1, XXL: 7 }],
  [heavyShirt, 'Чёрный', { S: 12, M: 34, L: 73, XL: 72, XXL: 54 }],
  [longsleeve, 'Светло-серый', { S: 10, M: 16, L: 26, XL: 25, XXL: 16 }],
  [longsleeve, 'Вино', { S: 9, M: 19, L: 19, XL: 16, XXL: 14 }],
  [longsleeve, 'Фиолетовый', { S: 16, M: 20, L: 8, XL: 19, XXL: 11 }],
  [longsleeve, 'Сладкая мята', { S: 15, M: 17, XXL: 10 }],
  [longsleeve, 'Холодная мята', { XS: 1, S: 1, M: 6, L: 8, XL: 11 }],
  [longsleeve, 'Розовый', { XXL: 1 }],
  [longsleeve, 'Фиалка', { S: 11, M: 22, L: 20, XL: 16, XXL: 14 }],
  [longsleeve, 'Желток', { S: 10, XXL: 9 }],
  [longsleeve, 'Зелёный', { XS: 5, S: 11, M: 35, L: 37, XL: 31, XXL: 14 }],
  [longsleeve, 'Голубой', { S: 5, M: 22, L: 23, XL: 27, XXL: 14 }],
  [longsleeve, 'Белый', { XL: 14, XXL: 16 }],
  [longsleeve, 'Чёрный', { M: 5, L: 14, XL: 15, XXL: 5 }],
  [longsleeve, 'Красный', { M: 3 }]
];

export const initialStock = groups.flatMap(([model, color, sizes]) =>
  Object.entries(sizes).map(([size, quantity]) => ({ model, color, size, quantity })));

export const initialStockTotals = Object.fromEntries([...new Set(initialStock.map(item => item.model))]
  .map(model => [model, initialStock.filter(item => item.model === model)
    .reduce((sum, item) => sum + item.quantity, 0)]));
