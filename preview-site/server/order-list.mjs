// The browser filters and searches this collection, so every non-archived order
// must be included. A recent-order limit silently hides older unfinished work.
export function listOrders(db){
  return db.prepare(`SELECT * FROM orders WHERE deleted_at IS NULL
    ORDER BY CASE WHEN is_urgent=1 AND state<>'done' THEN 0 ELSE 1 END,id DESC`)
    .all();
}
