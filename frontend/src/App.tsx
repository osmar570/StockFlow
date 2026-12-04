import { useEffect, useState } from 'react';
import type { FormEvent } from 'react';
import { api, getStoredUser, isAuthenticated, setAuthSession } from './api/client';
import { loadCartFor, saveCartFor, transferGuestCartToUser } from './api/cartStorage';
import { invalidateProductCache } from './api/productCache';
import { realtime } from './api/realtime';
import type { RealtimeStatus } from './api/realtime';
import type { CartItem, Product } from './types';
import DashboardPage from './pages/Dashboard';
import ProductsPage from './pages/Products';
import OrdersPage from './pages/Orders';
import EventsPage from './pages/Events';
import HealthPage from './pages/Health';
import StorePage from './pages/Store';
import type { StoreTab } from './pages/Store';
import UsersAndSettingsPage from './pages/UsersAndSettings';

type AdminPage = 'dashboard' | 'products' | 'orders' | 'users' | 'events' | 'health' | 'store';
type AuthMode = 'login' | 'register';
type LoginReason = 'manual' | 'checkout' | 'orders';

function AuthPage({
  guestCartCount,
  loginReason,
  onAuth,
  onCancel,
}: {
  guestCartCount: number;
  loginReason: LoginReason;
  onAuth: () => void;
  onCancel: () => void;
}) {
  const [mode, setMode] = useState<AuthMode>('login');
  const [username, setUsername] = useState('cliente');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('cliente123');
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);

  async function handleSubmit(e: FormEvent) {
    e.preventDefault();
    setLoading(true);
    setError(null);
    try {
      const auth =
        mode === 'login'
          ? await api.login(username, password)
          : await api.register(username, email, password);
      setAuthSession(auth);
      onAuth();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Authentication failed.');
    } finally {
      setLoading(false);
    }
  }

  function switchMode(next: AuthMode) {
    setMode(next);
    setError(null);
    if (next === 'register') {
      setUsername('');
      setEmail('');
      setPassword('');
    }
  }

  return (
    <div className="login">
      <div className="toolbar" style={{ marginTop: 0, justifyContent: 'space-between' }}>
        <button type="button" onClick={onCancel}>
          ← Back to Store
        </button>
      </div>
      <h2>{mode === 'login' ? 'Log in to StockFlow' : 'Create a Customer Account'}</h2>

      {guestCartCount > 0 && (
        <p className="notice">
          You have <strong>{guestCartCount}</strong> item(s) in your cart — they will automatically transfer to your
          account after you sign in
          {loginReason === 'checkout' ? ' so you can complete your purchase.' : '.'}
        </p>
      )}

      <div className="toolbar" style={{ marginTop: 8 }}>
        <button type="button" className={mode === 'login' ? 'active' : ''} onClick={() => switchMode('login')}>
          Log in
        </button>
        <button type="button" className={mode === 'register' ? 'active' : ''} onClick={() => switchMode('register')}>
          Register (Customer)
        </button>
      </div>
      {mode === 'login' && (
        <div className="quick-login-box">
          <span className="hint">Quick fill demo profiles:</span>
          <div className="toolbar" style={{ margin: '6px 0 0' }}>
            <button
              type="button"
              onClick={() => {
                setUsername('cliente');
                setPassword('cliente123');
              }}
            >
              Customer (cliente)
            </button>
            <button
              type="button"
              onClick={() => {
                setUsername('admin');
                setPassword('admin123');
              }}
            >
              Admin (admin)
            </button>
          </div>
        </div>
      )}
      {mode === 'register' && (
        <p className="hint">
          Public registration creates a <strong>Customer</strong> profile. Only an Admin or database update can change
          user roles.
        </p>
      )}
      {error && <p className="error">Error: {error}</p>}
      <form onSubmit={handleSubmit} className="form">
        <label>
          Username
          <input value={username} onChange={(e) => setUsername(e.target.value)} required autoComplete="username" />
        </label>
        {mode === 'register' && (
          <label>
            Email
            <input type="email" value={email} onChange={(e) => setEmail(e.target.value)} required autoComplete="email" />
          </label>
        )}
        <label>
          Password
          <input
            type="password"
            value={password}
            onChange={(e) => setPassword(e.target.value)}
            required
            minLength={6}
            autoComplete={mode === 'login' ? 'current-password' : 'new-password'}
          />
        </label>
        <button type="submit" className="btn-primary" disabled={loading}>
          {loading ? 'Please wait…' : mode === 'login' ? 'Log in' : 'Create customer account'}
        </button>
      </form>
    </div>
  );
}

export default function App() {
  const [authed, setAuthed] = useState(isAuthenticated());
  const user = authed ? getStoredUser() : null;
  const isAdmin = user?.role === 'Admin';
  const activeCartOwner = user?.username ?? null;

  const [showAuth, setShowAuth] = useState(false);
  const [loginReason, setLoginReason] = useState<LoginReason>('manual');
  const [storeNotice, setStoreNotice] = useState<string | null>(null);

  const [adminPage, setAdminPage] = useState<AdminPage>('dashboard');
  const [storeTab, setStoreTab] = useState<StoreTab>('catalog');
  const [rtStatus, setRtStatus] = useState<RealtimeStatus>('Disconnected');
  const [cart, setCart] = useState<CartItem[]>(() => loadCartFor(activeCartOwner));

  useEffect(() => {
    saveCartFor(activeCartOwner, cart);
  }, [activeCartOwner, cart]);

  useEffect(() => {
    const unsub = realtime.onStatusChange(setRtStatus);
    if (authed) {
      void realtime.start();
    } else {
      void realtime.stop();
    }
    return () => {
      unsub();
    };
  }, [authed]);

  const cartCount = cart.reduce((sum, i) => sum + i.quantity, 0);

  function openLogin(reason: LoginReason) {
    setLoginReason(reason);
    setShowAuth(true);
  }

  function handleAuthSuccess() {
    invalidateProductCache();
    const loggedInUser = getStoredUser();
    const username = loggedInUser?.username ?? null;

    if (username) {
      const { merged, transferredCount } = transferGuestCartToUser(username);
      setCart(merged);
      if (transferredCount > 0) {
        setStoreNotice(
          `Welcome, ${username}! Your guest cart (${transferredCount} item(s)) has been transferred to your account.`,
        );
      } else {
        setStoreNotice(null);
      }
    }

    setAuthed(true);
    setShowAuth(false);

    if (loginReason === 'checkout') {
      if (loggedInUser?.role === 'Admin') setAdminPage('store');
      setStoreTab('cart');
    } else if (loginReason === 'orders') {
      if (loggedInUser?.role === 'Admin') setAdminPage('store');
      setStoreTab('orders');
    } else if (loggedInUser?.role === 'Admin') {
      setAdminPage('dashboard');
    } else {
      setStoreTab('catalog');
    }
  }

  function addToCart(product: Product, quantity: number) {
    setCart((prev) => {
      const idx = prev.findIndex((i) => i.product.id === product.id);
      if (idx >= 0) {
        const next = [...prev];
        next[idx] = {
          product,
          quantity: Math.min(Math.max(1, product.availableStock), next[idx].quantity + quantity),
        };
        return next;
      }
      return [...prev, { product, quantity: Math.min(Math.max(1, product.availableStock), quantity) }];
    });
  }

  function updateCartQty(productId: string, quantity: number) {
    setCart((prev) => prev.map((i) => (i.product.id === productId ? { ...i, quantity } : i)));
  }

  function removeFromCart(productId: string) {
    setCart((prev) => prev.filter((i) => i.product.id !== productId));
  }

  function clearCart() {
    setCart([]);
  }

  async function handleLogout() {
    await api.revoke();
    await realtime.stop();
    invalidateProductCache();
    setAuthSession(null);
    setAuthed(false);
    setShowAuth(false);
    setStoreNotice(null);
    setStoreTab('catalog');
    setCart(loadCartFor(null));
  }

  if (showAuth && !authed) {
    return (
      <AuthPage
        guestCartCount={cartCount}
        loginReason={loginReason}
        onAuth={handleAuthSuccess}
        onCancel={() => setShowAuth(false)}
      />
    );
  }

  return (
    <div className="app">
      <header>
        <div className="brand">
          <h1>StockFlow</h1>
          <span className={`pill ${isAdmin ? 'pill-warn' : 'pill-ok'}`}>
            {isAdmin ? 'Admin Portal' : authed ? 'Customer Store' : 'Store'}
          </span>
          {authed && (
            <span className={`badge ${rtStatus === 'Connected' ? 'badge-ok' : 'badge-warn'}`}>
              SignalR: {rtStatus}
            </span>
          )}
          {user && <span className="hint">{user.username}</span>}
        </div>
        <nav>
          {isAdmin ? (
            <>
              <button className={adminPage === 'dashboard' ? 'active' : ''} onClick={() => setAdminPage('dashboard')}>
                Dashboard
              </button>
              <button className={adminPage === 'products' ? 'active' : ''} onClick={() => setAdminPage('products')}>
                Products
              </button>
              <button className={adminPage === 'orders' ? 'active' : ''} onClick={() => setAdminPage('orders')}>
                Orders
              </button>
              <button className={adminPage === 'users' ? 'active' : ''} onClick={() => setAdminPage('users')}>
                Users &amp; Settings
              </button>
              <button className={adminPage === 'events' ? 'active' : ''} onClick={() => setAdminPage('events')}>
                Events
              </button>
              <button className={adminPage === 'health' ? 'active' : ''} onClick={() => setAdminPage('health')}>
                Health Check
              </button>
              <button
                className={adminPage === 'store' ? 'active' : ''}
                onClick={() => {
                  setAdminPage('store');
                  setStoreTab('catalog');
                }}
              >
                Store ({cartCount})
              </button>
              <button onClick={() => void handleLogout()}>Log out</button>
            </>
          ) : (
            <>
              <button className={storeTab === 'catalog' ? 'active' : ''} onClick={() => setStoreTab('catalog')}>
                Store
              </button>
              <button className={storeTab === 'cart' ? 'active' : ''} onClick={() => setStoreTab('cart')}>
                Cart ({cartCount})
              </button>
              {authed ? (
                <>
                  <button className={storeTab === 'orders' ? 'active' : ''} onClick={() => setStoreTab('orders')}>
                    My Orders
                  </button>
                  <button onClick={() => void handleLogout()}>Log out</button>
                </>
              ) : (
                <button className="btn-primary" onClick={() => openLogin('manual')}>
                  Log in / Register
                </button>
              )}
            </>
          )}
        </nav>
      </header>
      <main>
        {isAdmin ? (
          <>
            {adminPage === 'dashboard' && <DashboardPage />}
            {adminPage === 'products' && <ProductsPage />}
            {adminPage === 'orders' && <OrdersPage />}
            {adminPage === 'users' && <UsersAndSettingsPage />}
            {adminPage === 'events' && <EventsPage />}
            {adminPage === 'health' && <HealthPage />}
            {adminPage === 'store' && (
              <StorePage
                isAuthenticated={authed}
                onRequireLogin={openLogin}
                externalNotice={storeNotice}
                onClearExternalNotice={() => setStoreNotice(null)}
                activeTab={storeTab}
                onTabChange={setStoreTab}
                cart={cart}
                onAddToCart={addToCart}
                onUpdateCartQty={updateCartQty}
                onRemoveFromCart={removeFromCart}
                onClearCart={clearCart}
              />
            )}
          </>
        ) : (
          <StorePage
            isAuthenticated={authed}
            onRequireLogin={openLogin}
            externalNotice={storeNotice}
            onClearExternalNotice={() => setStoreNotice(null)}
            activeTab={storeTab}
            onTabChange={setStoreTab}
            cart={cart}
            onAddToCart={addToCart}
            onUpdateCartQty={updateCartQty}
            onRemoveFromCart={removeFromCart}
            onClearCart={clearCart}
          />
        )}
      </main>
    </div>
  );
}
