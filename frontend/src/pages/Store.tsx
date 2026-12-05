import { useCallback, useEffect, useState } from 'react';
import type { FormEvent } from 'react';
import { api, resolveImageUrl } from '../api/client';
import { getProductCacheStats, invalidateProductCache } from '../api/productCache';
import { realtime } from '../api/realtime';
import type {
  CartItem,
  Category,
  CheckoutResponse,
  CheckoutSettings,
  Order,
  PagedResult,
  PaymentMethodType,
  Product,
} from '../types';

export type StoreTab = 'catalog' | 'cart' | 'orders';

interface StorePageProps {
  isAuthenticated: boolean;
  onRequireLogin: (reason: 'checkout' | 'orders') => void;
  externalNotice?: string | null;
  onClearExternalNotice?: () => void;
  activeTab: StoreTab;
  onTabChange: (tab: StoreTab) => void;
  cart: CartItem[];
  onAddToCart: (product: Product, quantity: number) => void;
  onUpdateCartQty: (productId: string, quantity: number) => void;
  onRemoveFromCart: (productId: string) => void;
  onClearCart: () => void;
}

const PAYMENT_LABELS: Record<PaymentMethodType, { label: string; desc: string }> = {
  Pix: { label: 'PIX', desc: 'Instantâneo via código PIX Copia e Cola' },
  Boleto: { label: 'Boleto Bancário', desc: 'Linha digitável para pagamento bancário' },
  BankDeposit: { label: 'Depósito Bancário', desc: 'Transferência / depósito identificado' },
  CreditCard: { label: 'Cartão de Crédito', desc: 'Pré-autorização e captura imediata' },
};

function money(value: number): string {
  return value.toLocaleString('en-US', { style: 'currency', currency: 'USD' });
}

function formatCountdown(expiresAtIso: string | null | undefined, nowMs: number): string {
  if (!expiresAtIso) return '—';
  const diff = Math.floor((new Date(expiresAtIso).getTime() - nowMs) / 1000);
  if (diff <= 0) return 'Expired';
  const hrs = Math.floor(diff / 3600);
  const mins = Math.floor((diff % 3600) / 60);
  const secs = diff % 60;
  if (hrs > 0) return `${hrs}h ${String(mins).padStart(2, '0')}m ${String(secs).padStart(2, '0')}s`;
  return `${String(mins).padStart(2, '0')}m ${String(secs).padStart(2, '0')}s`;
}

function ProductImage({ src, alt, className }: { src?: string | null; alt: string; className?: string }) {
  const resolved = resolveImageUrl(src);
  if (!resolved) {
    return (
      <div className={`product-img-placeholder ${className ?? ''}`}>
        <span>{alt.slice(0, 2).toUpperCase()}</span>
      </div>
    );
  }
  return <img src={resolved} alt={alt} className={`product-img ${className ?? ''}`} loading="lazy" />;
}

export default function StorePage({
  isAuthenticated,
  onRequireLogin,
  externalNotice,
  onClearExternalNotice,
  activeTab,
  onTabChange,
  cart,
  onAddToCart,
  onUpdateCartQty,
  onRemoveFromCart,
  onClearCart,
}: StorePageProps) {
  const [paged, setPaged] = useState<PagedResult<Product>>({
    items: [],
    page: 1,
    pageSize: 6,
    totalCount: 0,
    totalPages: 1,
  });
  const [categories, setCategories] = useState<Category[]>([]);
  const [search, setSearch] = useState('');
  const [categoryId, setCategoryId] = useState('');
  const [page, setPage] = useState(1);
  const [fromCache, setFromCache] = useState(false);
  const [cacheStats, setCacheStats] = useState(getProductCacheStats());
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  // Selected product detail page (cached individually per product!)
  const [selectedProduct, setSelectedProduct] = useState<Product | null>(null);
  const [detailFromCache, setDetailFromCache] = useState(false);
  const [detailQty, setDetailQty] = useState(1);

  // Checkout & payment gateway placeholder
  const [checkoutConfig, setCheckoutConfig] = useState<CheckoutSettings>({
    reservationTimeoutMinutes: 60,
    paymentMethods: ['Pix', 'Boleto', 'BankDeposit', 'CreditCard'],
  });
  const [paymentMethod, setPaymentMethod] = useState<PaymentMethodType>('Pix');
  const [activeCheckout, setActiveCheckout] = useState<CheckoutResponse | null>(null);
  const [cardHolder, setCardHolder] = useState('');
  const [cardLast4, setCardLast4] = useState('4242');
  const [payerDoc, setPayerDoc] = useState('');
  const [busyCheckout, setBusyCheckout] = useState(false);
  const [checkoutKey, setCheckoutKey] = useState(() => crypto.randomUUID());

  // Customer's own orders
  const [myOrders, setMyOrders] = useState<PagedResult<Order>>({
    items: [],
    page: 1,
    pageSize: 10,
    totalCount: 0,
    totalPages: 1,
  });
  const [ordersPage, setOrdersPage] = useState(1);
  const [nowMs, setNowMs] = useState(() => Date.now());

  // Tick every second when a payment hold countdown is visible
  useEffect(() => {
    const id = window.setInterval(() => setNowMs(Date.now()), 1000);
    return () => window.clearInterval(id);
  }, []);

  const loadCatalog = useCallback(
    async (forceRefresh = false) => {
      try {
        const [{ data, fromCache: hit }, cats, cfg] = await Promise.all([
          api.listProductsCached(search || undefined, categoryId || undefined, false, page, 6, forceRefresh),
          api.listCategories(),
          api.getCheckoutConfig(),
        ]);
        setPaged(data);
        setFromCache(hit);
        setCategories(cats);
        setCheckoutConfig(cfg);
        setCacheStats(getProductCacheStats());
        setError(null);
      } catch (e) {
        setError(e instanceof Error ? e.message : 'Failed to load store catalog.');
      } finally {
        setLoading(false);
      }
    },
    [search, categoryId, page],
  );

  const loadMyOrders = useCallback(async () => {
    if (!isAuthenticated) return;
    try {
      const data = await api.listMyOrders(ordersPage, 10);
      setMyOrders(data);
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Failed to load your orders.');
    }
  }, [isAuthenticated, ordersPage]);

  useEffect(() => {
    if (activeTab === 'catalog') void Promise.resolve().then(() => loadCatalog(false));
    if (activeTab === 'orders' && isAuthenticated) void Promise.resolve().then(loadMyOrders);
    if (activeTab === 'cart') {
      void api.getCheckoutConfig().then(setCheckoutConfig).catch(() => {});
    }
  }, [activeTab, isAuthenticated, loadCatalog, loadMyOrders]);

  // Invalidate frontend product cache automatically when SignalR notifies of stock/order changes
  useEffect(() => {
    const refreshFromRealtime = () => {
      invalidateProductCache();
      setCacheStats(getProductCacheStats());
      if (activeTab === 'catalog' && !selectedProduct) void loadCatalog(true);
      if (activeTab === 'orders') void loadMyOrders();
    };
    const unsubDash = realtime.onDashboardUpdated(refreshFromRealtime);
    const unsubOrder = realtime.onOrderUpdated(refreshFromRealtime);
    return () => {
      unsubDash();
      unsubOrder();
    };
  }, [activeTab, selectedProduct, loadCatalog, loadMyOrders]);

  async function openProductDetail(productId: string, forceRefresh = false) {
    setError(null);
    try {
      const { data, fromCache: hit } = await api.getProductCached(productId, forceRefresh);
      setSelectedProduct(data);
      setDetailFromCache(hit);
      setDetailQty(1);
      setCacheStats(getProductCacheStats());
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Failed to load product details.');
    }
  }

  async function handleStartCheckout(e: FormEvent) {
    e.preventDefault();
    if (cart.length === 0) return;
    if (!isAuthenticated) {
      onRequireLogin('checkout');
      return;
    }
    setBusyCheckout(true);
    setError(null);
    setNotice(null);
    onClearExternalNotice?.();
    try {
      const res = await api.initiateCheckout(
        paymentMethod,
        cart.map((c) => ({ productId: c.product.id, quantity: c.quantity })),
        checkoutKey,
      );
      setCheckoutKey(crypto.randomUUID());
      setActiveCheckout(res);
      onClearCart();
      setCacheStats(getProductCacheStats());
      setNotice(
        `Order ${res.order.orderNumber} created! Stock is held for ${checkoutConfig.reservationTimeoutMinutes} min while you complete payment.`,
      );
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not initiate checkout.');
    } finally {
      setBusyCheckout(false);
    }
  }

  async function handleConfirmPayment(orderId: string) {
    setBusyCheckout(true);
    setError(null);
    setNotice(null);
    try {
      const paid = await api.confirmPayment(
        orderId,
        {
          cardHolderName: cardHolder || undefined,
          cardLast4: cardLast4 || undefined,
          payerDocument: payerDoc || undefined,
        },
        `confirm-${orderId}`,
      );
      setActiveCheckout(null);
      setNotice(
        `Payment confirmed for ${paid.orderNumber}! Stock deducted and all purchase events dispatched to RabbitMQ.`,
      );
      setCacheStats(getProductCacheStats());
      onTabChange('orders');
      await loadMyOrders();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Payment confirmation failed.');
    } finally {
      setBusyCheckout(false);
    }
  }

  async function handleCancelCheckout(orderId: string) {
    setBusyCheckout(true);
    setError(null);
    setNotice(null);
    try {
      const cancelled = await api.cancelCheckout(orderId);
      if (activeCheckout?.order.id === orderId) setActiveCheckout(null);
      setNotice(`Checkout ${cancelled.orderNumber} cancelled and reserved stock released immediately.`);
      setCacheStats(getProductCacheStats());
      if (activeTab === 'orders') await loadMyOrders();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to cancel checkout.');
    } finally {
      setBusyCheckout(false);
    }
  }

  function resumeOrderPayment(order: Order) {
    const method = (order.paymentMethod as PaymentMethodType) || 'Pix';
    setActiveCheckout({
      order,
      payment: {
        method,
        reference: order.paymentReference ?? order.orderNumber,
        title: `${PAYMENT_LABELS[method]?.label ?? method} (Gateway Placeholder)`,
        instructions: `Complete your pending payment for ${order.orderNumber} before the hold timer expires.`,
        expiresAtUtc: order.paymentExpiresAt ?? new Date().toISOString(),
      },
    });
    onTabChange('cart');
  }

  const cartTotal = cart.reduce((sum, item) => sum + item.product.price * item.quantity, 0);

  return (
    <div>
      {error && <p className="error">Error: {error}</p>}
      {externalNotice && <p className="notice">{externalNotice}</p>}
      {notice && <p className="notice">{notice}</p>}

      {/* Active Payment Gateway Placeholder Panel */}
      {activeCheckout && (
        <section className="gateway-panel">
          <div className="panel-header">
            <div>
              <h3 style={{ margin: 0 }}>Payment Gateway — {activeCheckout.payment.title}</h3>
              <p className="hint" style={{ margin: '4px 0 0' }}>
                Order <strong>{activeCheckout.order.orderNumber}</strong> · Total:{' '}
                <strong>{money(activeCheckout.order.totalAmount)}</strong>
              </p>
            </div>
            <span className="pill pill-warn">
              Stock Held · Time left: {formatCountdown(activeCheckout.payment.expiresAtUtc, nowMs)}
            </span>
          </div>

          <p>{activeCheckout.payment.instructions}</p>

          <div className="payment-ref-box">
            <span className="card-label">Payment Code / Reference ({activeCheckout.payment.method})</span>
            <code>{activeCheckout.payment.reference}</code>
          </div>

          {activeCheckout.payment.method === 'CreditCard' && (
            <div className="gateway-fields">
              <label>
                Cardholder Name (placeholder)
                <input
                  value={cardHolder}
                  onChange={(e) => setCardHolder(e.target.value)}
                  placeholder="Nome impresso no cartão"
                />
              </label>
              <label>
                Last 4 Digits
                <input
                  value={cardLast4}
                  maxLength={4}
                  onChange={(e) => setCardLast4(e.target.value)}
                  placeholder="4242"
                />
              </label>
            </div>
          )}

          {activeCheckout.payment.method !== 'CreditCard' && (
            <div className="gateway-fields">
              <label>
                CPF / Document (optional placeholder)
                <input
                  value={payerDoc}
                  onChange={(e) => setPayerDoc(e.target.value)}
                  placeholder="000.000.000-00"
                />
              </label>
            </div>
          )}

          <div className="gateway-items">
            <strong>Reserved Items:</strong>{' '}
            {activeCheckout.order.items.map((i) => `${i.productName} × ${i.quantity}`).join(', ')}
          </div>

          <div className="toolbar" style={{ marginBottom: 0 }}>
            <button
              className="btn-primary"
              disabled={busyCheckout}
              onClick={() => void handleConfirmPayment(activeCheckout.order.id)}
            >
              {busyCheckout ? 'Processing…' : 'Confirm Payment (Approve & Dispatch Events)'}
            </button>
            <button
              disabled={busyCheckout}
              onClick={() => void handleCancelCheckout(activeCheckout.order.id)}
            >
              Cancel Payment &amp; Release Stock
            </button>
          </div>
        </section>
      )}

      {/* TAB 1: STORE CATALOG & PER-PRODUCT DETAIL VIEW */}
      {activeTab === 'catalog' && (
        <div>
          {selectedProduct ? (
            <div className="product-detail-card">
              <div className="toolbar" style={{ marginTop: 0, justifyContent: 'space-between' }}>
                <button onClick={() => setSelectedProduct(null)}>← Back to Store</button>
                <div className="brand">
                  <span className={`pill ${detailFromCache ? 'pill-ok' : 'pill-neutral'}`}>
                    Product Page Cache: {detailFromCache ? 'HIT (Cached)' : 'MISS (Fetched API)'}
                  </span>
                  <button onClick={() => void openProductDetail(selectedProduct.id, true)}>Refresh Product</button>
                </div>
              </div>

              <div className="product-detail-grid">
                <ProductImage src={selectedProduct.imageUrl} alt={selectedProduct.name} className="product-img-lg" />
                <div>
                  <span className="badge">{selectedProduct.category}</span>
                  <h2 style={{ margin: '8px 0 4px' }}>{selectedProduct.name}</h2>
                  <p className="hint" style={{ marginTop: 0 }}>SKU: {selectedProduct.sku}</p>
                  <p className="price-lg">{money(selectedProduct.price)}</p>
                  <p className="hint">
                    Available to buy: <strong>{selectedProduct.availableStock}</strong>
                    {selectedProduct.reservedQuantity > 0 && (
                      <> · ({selectedProduct.reservedQuantity} temporarily held in active checkouts)</>
                    )}
                  </p>
                  <div className="toolbar">
                    <label className="inline-label">
                      Qty
                      <input
                        type="number"
                        min={1}
                        max={Math.max(1, selectedProduct.availableStock)}
                        value={detailQty}
                        onChange={(e) => setDetailQty(Math.max(1, Number(e.target.value)))}
                        style={{ width: 70 }}
                      />
                    </label>
                    <button
                      className="btn-primary"
                      disabled={selectedProduct.availableStock <= 0}
                      onClick={() => {
                        onAddToCart(selectedProduct, detailQty);
                        setNotice(`Added ${detailQty} × "${selectedProduct.name}" to your cart (stock not allocated yet).`);
                      }}
                    >
                      {selectedProduct.availableStock > 0 ? 'Add to Cart' : 'Out of Stock'}
                    </button>
                  </div>
                </div>
              </div>
            </div>
          ) : (
            <>
              <div className="panel-header">
                <div>
                  <h2 style={{ margin: 0 }}>StockFlow Store</h2>
                  <p className="hint" style={{ margin: '4px 0 0' }}>
                    Add items to your cart freely — stock is only reserved when you start payment (held for{' '}
                    <strong>{checkoutConfig.reservationTimeoutMinutes} min</strong>).
                  </p>
                </div>
                <div className="brand">
                  <span className={`pill ${fromCache ? 'pill-ok' : 'pill-neutral'}`}>
                    Page {page} Cache: {fromCache ? 'HIT' : 'API'} ({cacheStats.cachedPages}p / {cacheStats.cachedProducts} items)
                  </span>
                  <button
                    onClick={() => {
                      invalidateProductCache();
                      void loadCatalog(true);
                    }}
                  >
                    Clear Cache &amp; Refresh
                  </button>
                </div>
              </div>

              <div className="toolbar">
                <input
                  type="search"
                  placeholder="Search products by name or SKU…"
                  value={search}
                  onChange={(e) => {
                    setSearch(e.target.value);
                    setPage(1);
                  }}
                />
                <select
                  value={categoryId}
                  onChange={(e) => {
                    setCategoryId(e.target.value);
                    setPage(1);
                  }}
                >
                  <option value="">All categories</option>
                  {categories.map((c) => (
                    <option key={c.id} value={c.id}>
                      {c.name}
                    </option>
                  ))}
                </select>
              </div>

              {loading ? (
                <p>Loading catalog…</p>
              ) : paged.items.length === 0 ? (
                <p>No products found.</p>
              ) : (
                <>
                  <div className="store-grid">
                    {paged.items.map((p) => (
                      <article key={p.id} className="store-card">
                        <div className="store-card-media" onClick={() => void openProductDetail(p.id)}>
                          <ProductImage src={p.imageUrl} alt={p.name} />
                        </div>
                        <div className="store-card-body">
                          <div className="kpi-header">
                            <span className="badge">{p.category}</span>
                            <span className="hint">{p.sku}</span>
                          </div>
                          <h3 className="store-card-title" onClick={() => void openProductDetail(p.id)}>
                            {p.name}
                          </h3>
                          <strong className="store-card-price">{money(p.price)}</strong>
                          <span className="hint">
                            {p.availableStock > 0
                              ? `${p.availableStock} available`
                              : 'Out of stock'}
                            {p.reservedQuantity > 0 ? ` (${p.reservedQuantity} held)` : ''}
                          </span>
                          <div className="store-card-actions">
                            <button onClick={() => void openProductDetail(p.id)}>Details</button>
                            <button
                              className="btn-primary"
                              disabled={p.availableStock <= 0}
                              onClick={() => {
                                onAddToCart(p, 1);
                                setNotice(`Added "${p.name}" to your cart (no stock allocated yet).`);
                              }}
                            >
                              + Cart
                            </button>
                          </div>
                        </div>
                      </article>
                    ))}
                  </div>
                  <div className="pagination">
                    <button disabled={paged.page <= 1} onClick={() => setPage((p) => Math.max(1, p - 1))}>
                      Previous
                    </button>
                    <span className="hint">
                      Page {paged.page} of {paged.totalPages} ({paged.totalCount} products)
                    </span>
                    <button disabled={paged.page >= paged.totalPages} onClick={() => setPage((p) => p + 1)}>
                      Next
                    </button>
                  </div>
                </>
              )}
            </>
          )}
        </div>
      )}

      {/* TAB 2: SHOPPING CART & CHECKOUT INITIATION */}
      {activeTab === 'cart' && (
        <div>
          <h2>Shopping Cart</h2>
          <p className="hint">
            Items in your cart do <strong>not</strong> allocate or lock stock. Once you click{' '}
            <strong>Proceed to Payment</strong>, StockFlow reserves the units for{' '}
            <strong>{checkoutConfig.reservationTimeoutMinutes} minutes</strong> until payment is confirmed or expires.
          </p>

          {cart.length === 0 ? (
            <div className="health-panel">
              <p>Your cart is empty.</p>
              <button onClick={() => onTabChange('catalog')}>Browse Store</button>
            </div>
          ) : (
            <form onSubmit={handleStartCheckout}>
              <table>
                <thead>
                  <tr>
                    <th>Product</th>
                    <th>Unit Price</th>
                    <th>Quantity</th>
                    <th>Subtotal</th>
                    <th>Actions</th>
                  </tr>
                </thead>
                <tbody>
                  {cart.map((item) => (
                    <tr key={item.product.id}>
                      <td>
                        <strong>{item.product.name}</strong> <span className="hint">({item.product.sku})</span>
                      </td>
                      <td>{money(item.product.price)}</td>
                      <td>
                        <input
                          type="number"
                          min={1}
                          max={Math.max(1, item.product.availableStock)}
                          value={item.quantity}
                          onChange={(e) =>
                            onUpdateCartQty(item.product.id, Math.max(1, Number(e.target.value)))
                          }
                          style={{ width: 70 }}
                        />
                      </td>
                      <td>{money(item.product.price * item.quantity)}</td>
                      <td>
                        <button type="button" onClick={() => onRemoveFromCart(item.product.id)}>
                          Remove
                        </button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>

              <div className="health-panel" style={{ marginTop: 16 }}>
                <h3>Select Payment Method</h3>
                <div className="payment-methods-grid">
                  {(['Pix', 'Boleto', 'BankDeposit', 'CreditCard'] as PaymentMethodType[]).map((m) => (
                    <label key={m} className={`payment-option ${paymentMethod === m ? 'payment-option-active' : ''}`}>
                      <input
                        type="radio"
                        name="paymentMethod"
                        value={m}
                        checked={paymentMethod === m}
                        onChange={() => setPaymentMethod(m)}
                      />
                      <div>
                        <strong>{PAYMENT_LABELS[m].label}</strong>
                        <div className="hint">{PAYMENT_LABELS[m].desc}</div>
                      </div>
                    </label>
                  ))}
                </div>

                <div className="panel-header" style={{ marginTop: 16, marginBottom: 0 }}>
                  <div>
                    <span className="card-label">Order Total</span>
                    <div className="price-lg">{money(cartTotal)}</div>
                  </div>
                  <button type="submit" className="btn-primary" disabled={busyCheckout}>
                    {!isAuthenticated
                      ? 'Log in to Complete Purchase'
                      : busyCheckout
                        ? 'Reserving Stock…'
                        : `Proceed to Payment (Hold Stock for ${checkoutConfig.reservationTimeoutMinutes} min)`}
                  </button>
                </div>
                {!isAuthenticated && (
                  <p className="hint" style={{ marginTop: 10, marginBottom: 0 }}>
                    You must be logged in to reserve stock and complete payment. Your cart items will automatically move
                    to your account as soon as you sign in.
                  </p>
                )}
              </div>
            </form>
          )}
        </div>
      )}

      {/* TAB 3: CUSTOMER ORDERS */}
      {activeTab === 'orders' && (
        <div>
          <div className="panel-header">
            <h2 style={{ margin: 0 }}>My Orders</h2>
            {isAuthenticated && <button onClick={() => void loadMyOrders()}>Refresh</button>}
          </div>

          {!isAuthenticated ? (
            <div className="health-panel">
              <p>Log in to view your orders and active payment reservations.</p>
              <button className="btn-primary" onClick={() => onRequireLogin('orders')}>
                Log in / Register
              </button>
            </div>
          ) : myOrders.items.length === 0 ? (
            <p>You have not placed any orders yet.</p>
          ) : (
            <>
              <table>
                <thead>
                  <tr>
                    <th>Order</th>
                    <th>Status</th>
                    <th>Payment</th>
                    <th>Items</th>
                    <th>Total</th>
                    <th>Actions</th>
                  </tr>
                </thead>
                <tbody>
                  {myOrders.items.map((o) => (
                    <tr key={o.id}>
                      <td><strong>{o.orderNumber}</strong></td>
                      <td>
                        <span
                          className={`pill ${
                            o.status === 'Paid' || o.status === 'Completed'
                              ? 'pill-ok'
                              : o.status === 'AwaitingPayment'
                                ? 'pill-warn'
                                : 'pill-err'
                          }`}
                        >
                          {o.status}
                        </span>
                        {o.status === 'AwaitingPayment' && o.paymentExpiresAt && (
                          <div className="hint">
                            Expires: {formatCountdown(o.paymentExpiresAt, nowMs)}
                          </div>
                        )}
                      </td>
                      <td>{o.paymentMethod ?? '—'}</td>
                      <td>{o.items.map((i) => `${i.productName} × ${i.quantity}`).join(', ')}</td>
                      <td>{money(o.totalAmount)}</td>
                      <td>
                        {o.status === 'AwaitingPayment' && (
                          <>
                            <button className="btn-primary" onClick={() => resumeOrderPayment(o)}>
                              Pay Now
                            </button>{' '}
                            <button onClick={() => void handleCancelCheckout(o.id)}>Cancel</button>
                          </>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
              <div className="pagination">
                <button disabled={myOrders.page <= 1} onClick={() => setOrdersPage((p) => Math.max(1, p - 1))}>
                  Previous
                </button>
                <span className="hint">
                  Page {myOrders.page} of {myOrders.totalPages} ({myOrders.totalCount} total)
                </span>
                <button
                  disabled={myOrders.page >= myOrders.totalPages}
                  onClick={() => setOrdersPage((p) => p + 1)}
                >
                  Next
                </button>
              </div>
            </>
          )}
        </div>
      )}
    </div>
  );
}
