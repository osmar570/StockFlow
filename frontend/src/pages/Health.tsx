import { useCallback, useEffect, useState } from 'react';
import { api } from '../api/client';
import { realtime } from '../api/realtime';
import type { RealtimeStatus } from '../api/realtime';
import type { DetailedHealth, EndpointProbeResult } from '../types';

const API_PROBES: Array<{ name: string; path: string }> = [
  { name: 'Health Liveness', path: '/api/health' },
  { name: 'Health Diagnostics', path: '/api/health/details' },
  { name: 'Auth Profile', path: '/api/auth/me' },
  { name: 'Dashboard API', path: '/api/dashboard' },
  { name: 'Categories API', path: '/api/categories' },
  { name: 'Products API', path: '/api/products?page=1&pageSize=1' },
  { name: 'Orders API', path: '/api/orders?page=1&pageSize=1' },
  { name: 'Events API', path: '/api/events?page=1&pageSize=1' },
  { name: 'Alerts API', path: '/api/alerts?activeOnly=true' },
];

function formatUptime(seconds: number): string {
  const hrs = Math.floor(seconds / 3600);
  const mins = Math.floor((seconds % 3600) / 60);
  const secs = seconds % 60;
  if (hrs > 0) return `${hrs}h ${mins}m ${secs}s`;
  if (mins > 0) return `${mins}m ${secs}s`;
  return `${secs}s`;
}

function statusClass(status: string): 'ok' | 'warn' | 'err' {
  const s = status.toLowerCase();
  if (s.includes('healthy') || s.includes('empty') || s === 'connected' || s === 'normal' || s.includes('disabled')) {
    return 'ok';
  }
  if (s.includes('degraded') || s.includes('warning') || s.includes('high') || s.includes('reconnecting')) {
    return 'warn';
  }
  return 'err';
}

export default function HealthPage() {
  const [health, setHealth] = useState<DetailedHealth | null>(null);
  const [probes, setProbes] = useState<EndpointProbeResult[]>([]);
  const [rtStatus, setRtStatus] = useState<RealtimeStatus>(realtime.getStatus());
  const [refreshSeconds, setRefreshSeconds] = useState<number>(10);
  const [loading, setLoading] = useState(true);
  const [checking, setChecking] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const runCheck = useCallback(async () => {
    setChecking(true);
    try {
      const [details, probeResults] = await Promise.all([
        api.getDetailedHealth(),
        Promise.all(API_PROBES.map((p) => api.probeEndpoint(p.name, p.path))),
      ]);
      setHealth(details);
      setProbes(probeResults);
      setError(null);
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Failed to run health diagnostics.');
      const probeResults = await Promise.all(API_PROBES.map((p) => api.probeEndpoint(p.name, p.path)));
      setProbes(probeResults);
    } finally {
      setLoading(false);
      setChecking(false);
    }
  }, []);

  useEffect(() => {
    void Promise.resolve().then(runCheck);
    return realtime.onStatusChange(setRtStatus);
  }, [runCheck]);

  useEffect(() => {
    if (refreshSeconds <= 0) return;
    const id = window.setInterval(() => {
      void runCheck();
    }, refreshSeconds * 1000);
    return () => window.clearInterval(id);
  }, [refreshSeconds, runCheck]);

  const apisOnline = probes.filter((p) => p.ok).length;
  const avgApiLatency =
    probes.length > 0 ? Math.round(probes.reduce((sum, p) => sum + p.latencyMs, 0) / probes.length) : 0;

  const overallState =
    !health || probes.some((p) => !p.ok)
      ? health?.overallStatus === 'Unhealthy' || apisOnline === 0
        ? 'Unhealthy'
        : 'Degraded'
      : health.overallStatus;

  const overallTone = statusClass(overallState);
  const db = health?.database;
  const msg = health?.messaging;
  const availableConnections = db ? Math.max(0, db.maxConnections - db.activeConnections) : 0;

  return (
    <div className="health-dashboard">
      <div className={`health-banner health-banner-${overallTone}`}>
        <div className="health-banner-left">
          <span className={`pulse-dot pulse-${overallTone}`} />
          <div>
            <h2 style={{ margin: 0 }}>
              {overallState === 'Healthy'
                ? 'All Systems Operational'
                : overallState === 'Degraded'
                  ? 'Degraded Performance'
                  : 'System Health Alert'}
            </h2>
            <p className="hint" style={{ margin: '4px 0 0' }}>
              {health
                ? `Last checked: ${new Date(health.checkedAtUtc).toLocaleTimeString()} · Environment: ${health.api.environment} · Uptime: ${formatUptime(health.api.uptimeSeconds)}`
                : 'Running initial system diagnostics…'}
            </p>
          </div>
        </div>
        <div className="health-banner-actions">
          <label className="inline-label">
            Auto-refresh
            <select value={refreshSeconds} onChange={(e) => setRefreshSeconds(Number(e.target.value))}>
              <option value={0}>Off</option>
              <option value={5}>5s</option>
              <option value={10}>10s</option>
              <option value={30}>30s</option>
            </select>
          </label>
          <button onClick={() => void runCheck()} disabled={checking}>
            {checking ? 'Checking…' : 'Run Health Check'}
          </button>
        </div>
      </div>

      {error && <p className="error">Error: {error}</p>}
      {loading && !health ? (
        <p>Loading health diagnostics…</p>
      ) : (
        <>
          {/* Top KPI Summary Cards */}
          <div className="health-kpis">
            <div className={`kpi-card kpi-${db ? statusClass(db.status) : 'err'}`}>
              <div className="kpi-header">
                <span className="card-label">PostgreSQL Database</span>
                <span className={`pill pill-${db ? statusClass(db.status) : 'err'}`}>
                  {db?.connected ? db.status : 'Disconnected'}
                </span>
              </div>
              <strong className="kpi-value">{db ? `${db.latencyMs} ms` : '—'}</strong>
              <span className="kpi-sub">
                {db ? `${db.serverVersion} · ${db.appliedMigrationsCount} migration(s)` : 'Unavailable'}
              </span>
            </div>

            <div className={`kpi-card kpi-${db ? statusClass(db.status) : 'err'}`}>
              <div className="kpi-header">
                <span className="card-label">DB Active / Max Connections</span>
                <span className={`pill pill-${db ? statusClass(db.status) : 'err'}`}>
                  {db ? `${db.connectionUsagePercent}%` : '—'}
                </span>
              </div>
              <strong className="kpi-value">
                {db ? `${db.activeConnections} / ${db.maxConnections}` : '—'}
              </strong>
              <span className="kpi-sub">
                {db
                  ? `${db.runningConnections} running · ${db.idleConnections} idle · ${availableConnections} free`
                  : 'No connection data'}
              </span>
            </div>

            <div className={`kpi-card kpi-${msg ? statusClass(msg.status) : 'err'}`}>
              <div className="kpi-header">
                <span className="card-label">RabbitMQ Messaging</span>
                <span className={`pill pill-${msg ? statusClass(msg.status) : 'err'}`}>
                  {msg ? (msg.hasFullQueue ? 'Queue Full' : msg.status) : 'Disconnected'}
                </span>
              </div>
              <strong className="kpi-value">
                {msg ? `${msg.totalQueuedMessages} queued` : '—'}
              </strong>
              <span className="kpi-sub">
                {msg
                  ? `${msg.latencyMs} ms · ${msg.queues.length} queues · DLQ: ${msg.deadLetterMessages}`
                  : 'Broker unreachable'}
              </span>
            </div>

            <div className={`kpi-card kpi-${apisOnline === probes.length && probes.length > 0 ? 'ok' : 'err'}`}>
              <div className="kpi-header">
                <span className="card-label">APIs &amp; SignalR</span>
                <span className={`pill pill-${rtStatus === 'Connected' ? 'ok' : 'warn'}`}>
                  WS: {rtStatus}
                </span>
              </div>
              <strong className="kpi-value">
                {apisOnline} / {probes.length} Online
              </strong>
              <span className="kpi-sub">Average API latency: {avgApiLatency} ms</span>
            </div>
          </div>

          {/* Section 1: PostgreSQL Connections Gauge & Details */}
          {db && (
            <section className="health-panel">
              <div className="panel-header">
                <div>
                  <h3>PostgreSQL Connection Pool</h3>
                  <p className="hint" style={{ margin: 0 }}>
                    Live metrics from <code>pg_stat_activity</code> and <code>max_connections</code>
                  </p>
                </div>
                <span className={`pill pill-${statusClass(db.status)}`}>{db.status}</span>
              </div>

              {db.error && <p className="error">{db.error}</p>}

              <div className="meter-block">
                <div className="meter-labels">
                  <span>
                    Active Connections: <strong>{db.activeConnections}</strong> of{' '}
                    <strong>{db.maxConnections}</strong> supported
                  </span>
                  <strong>{db.connectionUsagePercent}% used</strong>
                </div>
                <div className="meter-track">
                  <div
                    className={`meter-fill meter-${statusClass(db.status)}`}
                    style={{ width: `${Math.min(100, Math.max(2, db.connectionUsagePercent))}%` }}
                  />
                </div>
              </div>

              <div className="mini-stats">
                <div className="mini-stat">
                  <span className="card-label">Active (Total)</span>
                  <strong>{db.activeConnections}</strong>
                </div>
                <div className="mini-stat">
                  <span className="card-label">Running Queries</span>
                  <strong>{db.runningConnections}</strong>
                </div>
                <div className="mini-stat">
                  <span className="card-label">Idle in Pool</span>
                  <strong>{db.idleConnections}</strong>
                </div>
                <div className="mini-stat">
                  <span className="card-label">Max Supported</span>
                  <strong>{db.maxConnections}</strong>
                </div>
                <div className="mini-stat">
                  <span className="card-label">Available Slots</span>
                  <strong>{availableConnections}</strong>
                </div>
                <div className="mini-stat">
                  <span className="card-label">Pending Outbox</span>
                  <strong className={db.pendingOutboxMessages > 0 ? 'warn' : ''}>{db.pendingOutboxMessages}</strong>
                </div>
              </div>

              {db.latestMigration && (
                <p className="hint" style={{ marginTop: 12, marginBottom: 0 }}>
                  Latest EF Core migration: <code>{db.latestMigration}</code> ({db.appliedMigrationsCount} applied)
                </p>
              )}
            </section>
          )}

          {/* Section 2: RabbitMQ Messaging & Queue Saturation */}
          {msg && (
            <section className="health-panel">
              <div className="panel-header">
                <div>
                  <h3>RabbitMQ Messaging &amp; Queue Health</h3>
                  <p className="hint" style={{ margin: 0 }}>
                    Broker: <code>{msg.host}</code> · Exchange: <code>{msg.exchange}</code> · DLQ:{' '}
                    <code>{msg.deadLetterQueue}</code>
                  </p>
                </div>
                <span className={`pill pill-${statusClass(msg.status)}`}>
                  {msg.hasFullQueue ? 'Queue Full / DLQ Alert' : msg.status}
                </span>
              </div>

              {msg.error && <p className="error">{msg.error}</p>}

              {msg.queues.length === 0 ? (
                <p className="hint">No queues reported ({msg.status}).</p>
              ) : (
                <table>
                  <thead>
                    <tr>
                      <th>Queue</th>
                      <th>Role</th>
                      <th>Messages / Limit</th>
                      <th>Fill Level</th>
                      <th>Consumers</th>
                      <th>Queue Status</th>
                    </tr>
                  </thead>
                  <tbody>
                    {msg.queues.map((q) => {
                      const tone = q.isFull ? 'err' : statusClass(q.status);
                      return (
                        <tr key={q.name}>
                          <td>
                            <code>{q.name}</code>
                          </td>
                          <td className="hint">{q.purpose}</td>
                          <td>
                            <strong>{q.messageCount}</strong> / {q.fullThreshold}
                          </td>
                          <td style={{ minWidth: 130 }}>
                            <div className="meter-track meter-track-sm">
                              <div
                                className={`meter-fill meter-${tone}`}
                                style={{ width: `${Math.min(100, q.fillPercent)}%` }}
                              />
                            </div>
                          </td>
                          <td>
                            <span
                              className={`pill ${
                                q.isDeadLetter
                                  ? 'pill-neutral'
                                  : q.consumerCount > 0
                                    ? 'pill-ok'
                                    : 'pill-err'
                              }`}
                            >
                              {q.consumerCount} active
                            </span>
                          </td>
                          <td>
                            <span className={`pill pill-${tone}`}>{q.status}</span>
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              )}
            </section>
          )}

          {/* Section 3: API Endpoints Live Probe */}
          <section className="health-panel">
            <div className="panel-header">
              <div>
                <h3>API Endpoints Validation</h3>
                <p className="hint" style={{ margin: 0 }}>
                  Live HTTP reachability and response latency from browser to backend APIs
                </p>
              </div>
              <span className={`pill pill-${apisOnline === probes.length ? 'ok' : 'err'}`}>
                {apisOnline}/{probes.length} Healthy
              </span>
            </div>

            <table>
              <thead>
                <tr>
                  <th>Service</th>
                  <th>Endpoint</th>
                  <th>HTTP Status</th>
                  <th>Latency</th>
                  <th>Status</th>
                </tr>
              </thead>
              <tbody>
                {probes.map((p) => (
                  <tr key={p.path}>
                    <td>
                      <strong>{p.name}</strong>
                    </td>
                    <td>
                      <code>
                        {p.method} {p.path}
                      </code>
                    </td>
                    <td>{p.statusCode > 0 ? p.statusCode : 'ERR'}</td>
                    <td>
                      <div className="latency-cell">
                        <span>{p.latencyMs} ms</span>
                        <div className="meter-track meter-track-sm" style={{ width: 80 }}>
                          <div
                            className={`meter-fill meter-${p.latencyMs < 200 ? 'ok' : p.latencyMs < 600 ? 'warn' : 'err'}`}
                            style={{ width: `${Math.min(100, Math.max(8, p.latencyMs / 5))}%` }}
                          />
                        </div>
                      </div>
                    </td>
                    <td>
                      <span className={`pill pill-${p.ok ? 'ok' : 'err'}`}>
                        {p.ok ? 'Online' : p.error ?? 'Failed'}
                      </span>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </section>
        </>
      )}
    </div>
  );
}
