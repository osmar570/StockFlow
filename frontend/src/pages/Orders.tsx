import { useCallback, useEffect, useState } from 'react';
import type { FormEvent } from 'react';
import { api } from '../api/client';
import type { CreateOrderItem, Order, PagedResult, Product } from '../types';

function money(value: number): string {
  return value.toLocaleString('en-US', { style: 'currency', currency: 'USD' });
}

export default function OrdersPage() {
  const [paged, setPaged] = useState<PagedResult<Order>>({
    items: [],
    page: 1,
    pageSize: 10,
    totalCount: 0,
    totalPages: 1,
  });
  const [products, setProducts] = useState<Product[]>([]);
  const [status, setStatus] = useState('');
  const [page, setPage] = useState(1);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [items, setItems] = useState<CreateOrderItem[]>([{ productId: '', quantity: 1 }]);
  const [creating, setCreating] = useState(false);

  const load = useCallback(async () => {
    try {
      const [o, p] = await Promise.all([
        api.listOrders(status || undefined, page, 10),
        api.listProducts(undefined, undefined, false, 1, 100),
      ]);
      setPaged(o);
      setProducts(p.items);
      setError(null);
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Failed to load orders.');
    } finally {
      setLoading(false);
    }
  }, [status, page]);

  useEffect(() => {
    void Promise.resolve().then(load);
  }, [load]);

  async function handleCreate(e: FormEvent) {
    e.preventDefault();
    const valid = items.filter((i) => i.productId && i.quantity > 0);
    if (valid.length === 0) {
      setError('Add at least one item with a product and a quantity greater than zero.');
      return;
    }
    setCreating(true);
    setError(null);
    try {
      await api.createOrder(valid);
      setItems([{ productId: '', quantity: 1 }]);
      await load();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to create order.');
    } finally {
      setCreating(false);
    }
  }

  async function changeStatus(order: Order, action: 'cancel' | 'complete') {
    setError(null);
    try {
      if (action === 'cancel') await api.cancelOrder(order.id);
      else await api.completeOrder(order.id);
      await load();
    } catch (err) {
      setError(err instanceof Error ? err.message : `Failed to ${action} order.`);
    }
  }

  return (
    <div>
      <h2>Orders</h2>

      <div className="toolbar">
        <label>
          Status
          <select
            value={status}
            onChange={(e) => {
              setStatus(e.target.value);
              setPage(1);
            }}
          >
            <option value="">All</option>
            <option value="AwaitingPayment">AwaitingPayment</option>
            <option value="Paid">Paid</option>
            <option value="Expired">Expired</option>
            <option value="Created">Created</option>
            <option value="Completed">Completed</option>
            <option value="Cancelled">Cancelled</option>
          </select>
        </label>
        <button onClick={() => void load()}>Refresh</button>
      </div>

      {error && <p className="error">Error: {error}</p>}
      {loading ? (
        <p>Loading orders…</p>
      ) : paged.items.length === 0 ? (
        <p>No orders found.</p>
      ) : (
        <>
          <table>
            <thead>
              <tr>
                <th>Order</th>
                <th>Status</th>
                <th>Created</th>
                <th>Items</th>
                <th>Total</th>
                <th>Actions</th>
              </tr>
            </thead>
            <tbody>
              {paged.items.map((o) => (
                <tr key={o.id}>
                  <td>{o.orderNumber}</td>
                  <td>{o.status}</td>
                  <td>{new Date(o.createdAt).toLocaleDateString()}</td>
                  <td>{o.items.map((i) => `${i.productName} × ${i.quantity}`).join(', ')}</td>
                  <td>{money(o.totalAmount)}</td>
                  <td>
                    {o.status === 'Created' && (
                      <>
                        <button onClick={() => void changeStatus(o, 'complete')}>Complete</button>{' '}
                        <button onClick={() => void changeStatus(o, 'cancel')}>Cancel</button>
                      </>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
          <div className="pagination">
            <button disabled={paged.page <= 1} onClick={() => setPage((p) => Math.max(1, p - 1))}>
              Previous
            </button>
            <span className="hint">
              Page {paged.page} of {paged.totalPages} ({paged.totalCount} total)
            </span>
            <button disabled={paged.page >= paged.totalPages} onClick={() => setPage((p) => p + 1)}>
              Next
            </button>
          </div>
        </>
      )}

      <h3>New order</h3>
      <p className="hint">Creating an order deducts stock and emits RabbitMQ domain events. Cancelling restores them.</p>
      <form onSubmit={handleCreate} className="form">
        {items.map((item, index) => (
          <div key={index} className="order-item-row">
            <label>
              Product
              <select
                value={item.productId}
                onChange={(e) => {
                  const next = [...items];
                  next[index] = { ...next[index], productId: e.target.value };
                  setItems(next);
                }}
                required
              >
                <option value="">Select a product…</option>
                {products.map((p) => (
                  <option key={p.id} value={p.id}>
                    {p.name} — stock {p.stockQuantity}
                  </option>
                ))}
              </select>
            </label>
            <label>
              Quantity
              <input
                type="number"
                min="1"
                value={item.quantity}
                onChange={(e) => {
                  const next = [...items];
                  next[index] = { ...next[index], quantity: Number(e.target.value) };
                  setItems(next);
                }}
                required
              />
            </label>
            <button
              type="button"
              onClick={() => setItems(items.filter((_, i) => i !== index))}
              disabled={items.length === 1}
            >
              Remove
            </button>
          </div>
        ))}
        <div>
          <button type="button" onClick={() => setItems([...items, { productId: '', quantity: 1 }])}>
            + Add item
          </button>{' '}
          <button type="submit" disabled={creating}>
            {creating ? 'Creating…' : 'Create order'}
          </button>
        </div>
      </form>
    </div>
  );
}
