import { useCallback, useEffect, useState } from 'react';
import { api } from '../api/client';
import { realtime } from '../api/realtime';
import type { Dashboard } from '../types';

function money(value: number): string {
  return value.toLocaleString('en-US', { style: 'currency', currency: 'USD' });
}

export default function DashboardPage() {
  const [data, setData] = useState<Dashboard | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);

  const load = useCallback(() => {
    api
      .getDashboard()
      .then((d) => {
        setData(d);
        setError(null);
      })
      .catch((e: Error) => setError(e.message))
      .finally(() => setLoading(false));
  }, []);

  useEffect(() => {
    load();
    const unsubDash = realtime.onDashboardUpdated(load);
    const unsubAlert = realtime.onAlert(load);
    return () => {
      unsubDash();
      unsubAlert();
    };
  }, [load]);

  if (loading) return <p>Loading dashboard…</p>;
  if (error) return <p className="error">Error: {error}</p>;
  if (!data) return null;

  return (
    <div>
      <h2>Dashboard</h2>
      <p className="hint">Updates automatically in real time via RabbitMQ → SignalR WebSockets.</p>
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
        <div className="card">
          <span className="card-label">Active alerts</span>
          <strong className={data.activeAlertsCount > 0 ? 'warn' : ''}>{data.activeAlertsCount}</strong>
        </div>
        <div className="card">
          <span className="card-label">Events processed</span>
          <strong>{data.processedEventsCount}</strong>
        </div>
        <div className="card">
          <span className="card-label">RabbitMQ Broker</span>
          <strong className={data.brokerStatus === 'Connected' ? 'ok' : 'warn'} style={{ fontSize: 18 }}>
            {data.brokerStatus}
          </strong>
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
