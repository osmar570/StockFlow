import { useCallback, useEffect, useState } from 'react';
import { api } from '../api/client';
import { realtime } from '../api/realtime';
import type { EventLog, PagedResult, StockAlert } from '../types';

export default function EventsPage() {
  const [paged, setPaged] = useState<PagedResult<EventLog>>({
    items: [],
    page: 1,
    pageSize: 15,
    totalCount: 0,
    totalPages: 1,
  });
  const [alerts, setAlerts] = useState<StockAlert[]>([]);
  const [filter, setFilter] = useState('');
  const [page, setPage] = useState(1);
  const [activeOnly, setActiveOnly] = useState(true);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(async () => {
    try {
      const [evts, alts] = await Promise.all([
        api.listEvents(filter || undefined, page, 15),
        api.listAlerts(activeOnly),
      ]);
      setPaged(evts);
      setAlerts(alts);
      setError(null);
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Failed to load events.');
    } finally {
      setLoading(false);
    }
  }, [filter, page, activeOnly]);

  useEffect(() => {
    void Promise.resolve().then(load);
  }, [load]);

  // Live push from RabbitMQ consumers via SignalR WebSockets
  useEffect(() => {
    const unsubEvent = realtime.onEvent((evt) => {
      if (page !== 1) return;
      if (filter && !evt.routingKey.toLowerCase().includes(filter.toLowerCase()) && !evt.eventType.toLowerCase().includes(filter.toLowerCase())) {
        return;
      }
      setPaged((prev) => {
        if (prev.items.some((i) => i.id === evt.id)) return prev;
        const nextItems = [evt, ...prev.items].slice(0, prev.pageSize);
        const totalCount = prev.totalCount + 1;
        return {
          ...prev,
          items: nextItems,
          totalCount,
          totalPages: Math.max(1, Math.ceil(totalCount / prev.pageSize)),
        };
      });
    });

    const unsubAlert = realtime.onAlert((alert) => {
      setAlerts((prev) => {
        const filtered = prev.filter((a) => a.id !== alert.id);
        if (activeOnly && alert.status !== 'Active') return filtered;
        return [alert, ...filtered];
      });
    });

    return () => {
      unsubEvent();
      unsubAlert();
    };
  }, [page, filter, activeOnly]);

  return (
    <div>
      <h2>Events &amp; Alerts (RabbitMQ + SignalR)</h2>
      <p className="hint">
        Domain events flow through the transactional Outbox → RabbitMQ (<code>stockflow.events</code>) → consumers →
        SignalR WebSockets (live push).
      </p>

      {error && <p className="error">Error: {error}</p>}

      <h3>Stock Alerts (stockflow.alerts.queue)</h3>
      <div className="toolbar">
        <label>
          <input type="checkbox" checked={activeOnly} onChange={(e) => setActiveOnly(e.target.checked)} />
          Active alerts only
        </label>
        <button onClick={() => void load()}>Refresh</button>
      </div>

      {loading ? (
        <p>Loading…</p>
      ) : alerts.length === 0 ? (
        <p>No stock alerts matching this filter.</p>
      ) : (
        <table>
          <thead>
            <tr>
              <th>Product</th>
              <th>SKU</th>
              <th>Stock</th>
              <th>Minimum</th>
              <th>Status</th>
              <th>Triggered</th>
            </tr>
          </thead>
          <tbody>
            {alerts.map((a) => (
              <tr key={a.id} className={a.status === 'Active' ? 'low-stock' : ''}>
                <td>{a.productName}</td>
                <td>{a.sku}</td>
                <td className={a.status === 'Active' ? 'warn' : ''}>{a.currentStock}</td>
                <td>{a.minimumStock}</td>
                <td>
                  <span className={`badge ${a.status === 'Active' ? 'badge-warn' : 'badge-ok'}`}>{a.status}</span>
                </td>
                <td>{new Date(a.triggeredAt).toLocaleString()}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}

      <h3>Event Audit Stream (stockflow.audit.queue &amp; stockflow.orders.queue)</h3>
      <div className="toolbar">
        <input
          type="search"
          placeholder="Filter by routing key or type (e.g. order.created, stock.low)…"
          value={filter}
          onChange={(e) => {
            setFilter(e.target.value);
            setPage(1);
          }}
        />
        <button onClick={() => void load()}>Refresh</button>
      </div>

      {loading ? (
        <p>Loading events…</p>
      ) : paged.items.length === 0 ? (
        <p>No events recorded yet.</p>
      ) : (
        <>
          <table>
            <thead>
              <tr>
                <th>Routing Key</th>
                <th>Queue</th>
                <th>Summary</th>
                <th>Processed At</th>
              </tr>
            </thead>
            <tbody>
              {paged.items.map((e) => (
                <tr key={e.id}>
                  <td>
                    <code className="badge">{e.routingKey}</code>
                  </td>
                  <td>
                    <code>{e.queueName}</code>
                  </td>
                  <td>
                    <div>{e.summary}</div>
                    <details className="event-details">
                      <summary>Payload</summary>
                      <pre>{e.payload}</pre>
                    </details>
                  </td>
                  <td>{new Date(e.processedAt).toLocaleString()}</td>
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
    </div>
  );
}
