import { useCallback, useEffect, useState } from 'react';
import type { FormEvent } from 'react';
import { api } from '../api/client';
import type { CheckoutSettings, UserAdmin } from '../types';

export default function UsersAndSettingsPage() {
  const [users, setUsers] = useState<UserAdmin[]>([]);
  const [settings, setSettings] = useState<CheckoutSettings | null>(null);
  const [timeoutMinutes, setTimeoutMinutes] = useState(60);
  const [loading, setLoading] = useState(true);
  const [savingSettings, setSavingSettings] = useState(false);
  const [updatingUserId, setUpdatingUserId] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const load = useCallback(async () => {
    try {
      const [userList, cfg] = await Promise.all([api.listUsers(), api.getCheckoutSettings()]);
      setUsers(userList);
      setSettings(cfg);
      setTimeoutMinutes(cfg.reservationTimeoutMinutes);
      setError(null);
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Failed to load users and settings.');
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void Promise.resolve().then(load);
  }, [load]);

  async function handleSaveTimeout(e: FormEvent) {
    e.preventDefault();
    setSavingSettings(true);
    setError(null);
    setNotice(null);
    try {
      const updated = await api.updateCheckoutTimeout(timeoutMinutes);
      setSettings(updated);
      setNotice(`Checkout stock hold duration updated to ${updated.reservationTimeoutMinutes} minutes.`);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to update timeout.');
    } finally {
      setSavingSettings(false);
    }
  }

  async function handleRoleChange(user: UserAdmin, nextRole: 'Admin' | 'Customer') {
    if (user.role === nextRole) return;
    if (!window.confirm(`Change role of "${user.username}" from ${user.role} to ${nextRole}?`)) return;
    setUpdatingUserId(user.id);
    setError(null);
    setNotice(null);
    try {
      const updated = await api.updateUserRole(user.id, nextRole);
      setUsers((prev) => prev.map((u) => (u.id === updated.id ? updated : u)));
      setNotice(`User "${updated.username}" is now ${updated.role}. Event user.role_changed published.`);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to update user role.');
    } finally {
      setUpdatingUserId(null);
    }
  }

  return (
    <div className="health-dashboard">
      {error && <p className="error">Error: {error}</p>}
      {notice && <p className="notice">{notice}</p>}

      {loading ? (
        <p>Loading administration settings…</p>
      ) : (
        <>
          <section className="health-panel">
            <h3>Checkout Stock Hold Configuration</h3>
            <p className="hint" style={{ marginTop: 0 }}>
              Defines how long stock stays reserved while a customer completes payment (default: 60 minutes / 1 hour).
              Expired reservations are automatically released by <code>ReservationExpirationWorker</code>.
            </p>
            <form onSubmit={handleSaveTimeout} className="toolbar" style={{ marginBottom: 0 }}>
              <label className="inline-label">
                Hold duration (minutes)
                <input
                  type="number"
                  min={1}
                  max={1440}
                  value={timeoutMinutes}
                  onChange={(e) => setTimeoutMinutes(Number(e.target.value))}
                  required
                  style={{ width: 90 }}
                />
              </label>
              <button type="submit" className="btn-primary" disabled={savingSettings}>
                {savingSettings ? 'Saving…' : 'Save Timeout'}
              </button>
              {settings && (
                <span className="hint">
                  Active payment methods: {settings.paymentMethods.join(', ')}
                </span>
              )}
            </form>
          </section>

          <section className="health-panel">
            <div className="panel-header">
              <div>
                <h3>Users &amp; Profile Role Management</h3>
                <p className="hint" style={{ margin: 0 }}>
                  New accounts always register as <strong>Customer</strong>. Only an <strong>Admin</strong> (or direct
                  PostgreSQL update) can change a user&apos;s role.
                </p>
              </div>
              <button onClick={() => void load()}>Refresh</button>
            </div>

            <table>
              <thead>
                <tr>
                  <th>Username</th>
                  <th>Email</th>
                  <th>Current Role</th>
                  <th>Created</th>
                  <th>Change Profile</th>
                </tr>
              </thead>
              <tbody>
                {users.map((u) => (
                  <tr key={u.id}>
                    <td><strong>{u.username}</strong></td>
                    <td>{u.email}</td>
                    <td>
                      <span className={`pill ${u.role === 'Admin' ? 'pill-warn' : 'pill-ok'}`}>
                        {u.role}
                      </span>
                    </td>
                    <td>{new Date(u.createdAt).toLocaleDateString()}</td>
                    <td>
                      {u.role === 'Admin' ? (
                        <button
                          disabled={updatingUserId === u.id}
                          onClick={() => void handleRoleChange(u, 'Customer')}
                        >
                          Demote to Customer
                        </button>
                      ) : (
                        <button
                          className="btn-primary"
                          disabled={updatingUserId === u.id}
                          onClick={() => void handleRoleChange(u, 'Admin')}
                        >
                          Promote to Admin
                        </button>
                      )}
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
