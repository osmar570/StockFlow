import { useEffect, useState } from 'react';
import { api } from '../api/client';
import type { Dashboard } from '../types';

function money(value: number): string {
  return value.toLocaleString('en-US', { style: 'currency', currency: 'USD' });
}

export default function DashboardPage() {
  const [data, setData] = useState<Dashboard | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    api
      .getDashboard()
      .then(setData)
      .catch((e: Error) => setError(e.message))
      .finally(() => setLoading(false));
  }, []);

  if (loading) return <p>Loading dashboard…</p>;
  if (error) return <p className="error">Error: {error}</p>;
  if (!data) return null;

  return (
    <div>
      <h2>Dashboard</h2>
      <div className="cards">
        <div className="card">
          <span className="card-label">Products</span>
          <strong>{data.productsCount}</strong>
        </div>
        <div className="card">
          <span className="card-label">Low stock</span>
          <strong className={data.lowStockCount > 0 ? 'warn' : ''}>{data.lowStockCount}</strong>
        </div>
        <div className="card">
          <span className="card-label">Orders</span>
          <strong>{data.ordersCount}</strong>
        </div>
        <div className="card">
          <span className="card-label">Total stock value</span>
          <strong>{money(data.totalStockValue)}</strong>
        </div>
      </div>

      <h3>Low stock products</h3>
      {data.lowStockProducts.length === 0 ? (
        <p>No products at or below minimum stock. 🎉</p>
      ) : (
        <table>
          <thead>
            <tr>
              <th>Product</th>
              <th>SKU</th>
              <th>Stock</th>
              <th>Minimum</th>
            </tr>
          </thead>
          <tbody>
            {data.lowStockProducts.map((p) => (
              <tr key={p.id}>
                <td>{p.name}</td>
                <td>{p.sku}</td>
                <td className="warn">{p.stockQuantity}</td>
                <td>{p.minimumStock}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </div>
  );
}
