import { useState } from 'react';
import type { FormEvent } from 'react';
import { api, isAuthenticated, setToken } from './api/client';
import DashboardPage from './pages/Dashboard';
import ProductsPage from './pages/Products';
import OrdersPage from './pages/Orders';

type Page = 'dashboard' | 'products' | 'orders';

function LoginPage({ onLogin }: { onLogin: () => void }) {
  const [username, setUsername] = useState('admin');
  const [password, setPassword] = useState('admin123');
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);

  async function handleSubmit(e: FormEvent) {
    e.preventDefault();
    setLoading(true);
    setError(null);
    try {
      const auth = await api.login(username, password);
      setToken(auth.token);
      onLogin();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Login failed.');
    } finally {
      setLoading(false);
    }
  }

  return (
    <div className="login">
      <h2>Log in to StockFlow</h2>
      <p className="hint">Demo user: admin / admin123</p>
      {error && <p className="error">Error: {error}</p>}
      <form onSubmit={handleSubmit} className="form">
        <label>
          Username
          <input value={username} onChange={(e) => setUsername(e.target.value)} required autoComplete="username" />
        </label>
        <label>
          Password
          <input
            type="password"
            value={password}
            onChange={(e) => setPassword(e.target.value)}
            required
            autoComplete="current-password"
          />
        </label>
        <button type="submit" disabled={loading}>
          {loading ? 'Logging in…' : 'Log in'}
        </button>
      </form>
    </div>
  );
}

export default function App() {
  const [authed, setAuthed] = useState(isAuthenticated());
  const [page, setPage] = useState<Page>('dashboard');

  if (!authed) return <LoginPage onLogin={() => setAuthed(true)} />;

  return (
    <div className="app">
      <header>
        <h1>StockFlow</h1>
        <nav>
          <button className={page === 'dashboard' ? 'active' : ''} onClick={() => setPage('dashboard')}>
            Dashboard
          </button>
          <button className={page === 'products' ? 'active' : ''} onClick={() => setPage('products')}>
            Products
          </button>
          <button className={page === 'orders' ? 'active' : ''} onClick={() => setPage('orders')}>
            Orders
          </button>
          <button
            onClick={() => {
              setToken(null);
              setAuthed(false);
            }}
          >
            Log out
          </button>
        </nav>
      </header>
      <main>
        {page === 'dashboard' && <DashboardPage />}
        {page === 'products' && <ProductsPage />}
        {page === 'orders' && <OrdersPage />}
      </main>
    </div>
  );
}
