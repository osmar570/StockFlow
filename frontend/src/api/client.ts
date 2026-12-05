import type {
  AuthResponse,
  Category,
  CheckoutResponse,
  CheckoutSettings,
  CreateCategory,
  CreateOrder,
  CreateProduct,
  Dashboard,
  DetailedHealth,
  EndpointProbeResult,
  EventLog,
  Order,
  PagedResult,
  PaymentMethodType,
  Product,
  StockAlert,
  UserAdmin,
  UserSession,
} from '../types';
import {
  buildProductPageCacheKey,
  getCachedProductDetail,
  getCachedProductPage,
  invalidateProductCache,
  setCachedProductDetail,
  setCachedProductPage,
} from './productCache';

export const API_URL = import.meta.env.VITE_API_URL ?? 'http://localhost:5000';

export function resolveImageUrl(imageUrl?: string | null): string | null {
  if (!imageUrl) return null;
  if (imageUrl.startsWith('http://') || imageUrl.startsWith('https://') || imageUrl.startsWith('data:')) {
    return imageUrl;
  }
  return `${API_URL}${imageUrl.startsWith('/') ? '' : '/'}${imageUrl}`;
}

const TOKEN_KEY = 'stockflow-token';
const REFRESH_KEY = 'stockflow-refresh-token';
const USER_KEY = 'stockflow-user';

let token: string | null = localStorage.getItem(TOKEN_KEY);
let refreshToken: string | null = localStorage.getItem(REFRESH_KEY);
let refreshPromise: Promise<boolean> | null = null;

export function getToken(): string | null {
  return token;
}

export function getRefreshToken(): string | null {
  return refreshToken;
}

export function isAuthenticated(): boolean {
  return token !== null;
}

export function getStoredUser(): UserSession | null {
  const raw = localStorage.getItem(USER_KEY);
  if (!raw) return null;
  try {
    return JSON.parse(raw) as UserSession;
  } catch {
    return null;
  }
}

export function setAuthSession(auth: AuthResponse | null): void {
  if (auth) {
    token = auth.token;
    refreshToken = auth.refreshToken;
    localStorage.setItem(TOKEN_KEY, auth.token);
    localStorage.setItem(REFRESH_KEY, auth.refreshToken);
    localStorage.setItem(
      USER_KEY,
      JSON.stringify({ username: auth.username, email: auth.email, role: auth.role }),
    );
  } else {
    token = null;
    refreshToken = null;
    localStorage.removeItem(TOKEN_KEY);
    localStorage.removeItem(REFRESH_KEY);
    localStorage.removeItem(USER_KEY);
  }
}

class ApiError extends Error {
  status: number;
  constructor(status: number, message: string) {
    super(message);
    this.status = status;
  }
}

async function tryRefreshSession(): Promise<boolean> {
  if (!refreshToken) return false;
  if (refreshPromise) return refreshPromise;

  refreshPromise = (async () => {
    try {
      const response = await fetch(`${API_URL}/api/auth/refresh`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ refreshToken }),
      });
      if (!response.ok) {
        setAuthSession(null);
        return false;
      }
      const auth = (await response.json()) as AuthResponse;
      setAuthSession(auth);
      return true;
    } catch {
      return false;
    } finally {
      refreshPromise = null;
    }
  })();

  return refreshPromise;
}

async function request<T>(path: string, options: RequestInit = {}, allowRefresh = true): Promise<T> {
  const extraHeaders = (options.headers as Record<string, string> | undefined) ?? {};
  const headers: Record<string, string> = { 'Content-Type': 'application/json', ...extraHeaders };
  if (token) headers['Authorization'] = `Bearer ${token}`;

  const response = await fetch(`${API_URL}${path}`, { ...options, headers });
  if (response.status === 401 && allowRefresh && refreshToken && !path.startsWith('/api/auth/')) {
    const refreshed = await tryRefreshSession();
    if (refreshed) {
      return request<T>(path, options, false);
    }
  }

  if (response.status === 401) {
    setAuthSession(null);
    throw new ApiError(401, 'Session expired. Please log in again.');
  }
  if (!response.ok) {
    let message = `Request failed (${response.status})`;
    try {
      const body = await response.json();
      if (body?.message) message = body.message;
    } catch {
      /* keep default message */
    }
    throw new ApiError(response.status, message);
  }
  if (response.status === 204) return undefined as T;
  return (await response.json()) as T;
}

export const api = {
  login: (username: string, password: string) =>
    request<AuthResponse>(
      '/api/auth/login',
      { method: 'POST', body: JSON.stringify({ username, password }) },
      false,
    ),

  register: (username: string, email: string, password: string) =>
    request<AuthResponse>(
      '/api/auth/register',
      { method: 'POST', body: JSON.stringify({ username, email, password }) },
      false,
    ),

  revoke: async () => {
    if (!refreshToken) return;
    try {
      await request<void>(
        '/api/auth/revoke',
        { method: 'POST', body: JSON.stringify({ refreshToken }) },
        false,
      );
    } catch {
      /* best-effort revoke */
    }
  },

  getDashboard: (from?: string, to?: string) => {
    const params = new URLSearchParams();
    if (from) params.set('from', from);
    if (to) params.set('to', to);
    const query = params.toString();
    return request<Dashboard>(`/api/dashboard${query ? `?${query}` : ''}`);
  },

  listCategories: () => request<Category[]>('/api/categories'),

  createCategory: (data: CreateCategory) =>
    request<Category>('/api/categories', { method: 'POST', body: JSON.stringify(data) }),

  updateCategory: (id: string, data: CreateCategory) =>
    request<Category>(`/api/categories/${id}`, { method: 'PUT', body: JSON.stringify(data) }),

  deleteCategory: (id: string) =>
    request<void>(`/api/categories/${id}`, { method: 'DELETE' }),

  listProducts: (
    search?: string,
    categoryId?: string,
    lowStockOnly = false,
    page = 1,
    pageSize = 10,
  ) => {
    const params = new URLSearchParams();
    if (search) params.set('search', search);
    if (categoryId) params.set('categoryId', categoryId);
    if (lowStockOnly) params.set('lowStockOnly', 'true');
    params.set('page', String(page));
    params.set('pageSize', String(pageSize));
    return request<PagedResult<Product>>(`/api/products?${params.toString()}`);
  },

  listProductsCached: async (
    search?: string,
    categoryId?: string,
    lowStockOnly = false,
    page = 1,
    pageSize = 10,
    forceRefresh = false,
  ): Promise<{ data: PagedResult<Product>; fromCache: boolean }> => {
    const key = buildProductPageCacheKey(search, categoryId, lowStockOnly, page, pageSize);
    if (!forceRefresh) {
      const cached = getCachedProductPage(key);
      if (cached) return { data: cached, fromCache: true };
    }
    const data = await api.listProducts(search, categoryId, lowStockOnly, page, pageSize);
    setCachedProductPage(key, data);
    return { data, fromCache: false };
  },

  getProductCached: async (id: string, forceRefresh = false): Promise<{ data: Product; fromCache: boolean }> => {
    if (!forceRefresh) {
      const cached = getCachedProductDetail(id);
      if (cached) return { data: cached, fromCache: true };
    }
    const data = await request<Product>(`/api/products/${id}`);
    setCachedProductDetail(id, data);
    return { data, fromCache: false };
  },

  uploadProductImage: async (file: File): Promise<{ imageUrl: string }> => {
    const formData = new FormData();
    formData.append('file', file);
    const headers: Record<string, string> = {};
    if (token) headers['Authorization'] = `Bearer ${token}`;
    const response = await fetch(`${API_URL}/api/products/upload-image`, {
      method: 'POST',
      headers,
      body: formData,
    });
    if (!response.ok) {
      let msg = `Image upload failed (${response.status})`;
      try {
        const body = await response.json();
        if (body?.message) msg = body.message;
      } catch {
        /* ignore */
      }
      throw new ApiError(response.status, msg);
    }
    return (await response.json()) as { imageUrl: string };
  },

  createProduct: async (data: CreateProduct) => {
    const created = await request<Product>('/api/products', { method: 'POST', body: JSON.stringify(data) });
    invalidateProductCache();
    return created;
  },

  updateProduct: async (id: string, data: CreateProduct) => {
    const updated = await request<Product>(`/api/products/${id}`, { method: 'PUT', body: JSON.stringify(data) });
    invalidateProductCache();
    return updated;
  },

  deleteProduct: async (id: string) => {
    await request<void>(`/api/products/${id}`, { method: 'DELETE' });
    invalidateProductCache();
  },

  getCheckoutConfig: () => request<CheckoutSettings>('/api/checkout/config'),

  initiateCheckout: async (
    paymentMethod: PaymentMethodType,
    items: CreateOrder,
    idempotencyKey?: string,
  ) => {
    const res = await request<CheckoutResponse>('/api/checkout/initiate', {
      method: 'POST',
      headers: idempotencyKey ? { 'Idempotency-Key': idempotencyKey } : undefined,
      body: JSON.stringify({ paymentMethod, items }),
    });
    invalidateProductCache();
    return res;
  },

  confirmPayment: async (
    orderId: string,
    payload: { cardHolderName?: string; cardLast4?: string; payerDocument?: string } = {},
    idempotencyKey?: string,
  ) => {
    const res = await request<Order>(`/api/checkout/${orderId}/confirm-payment`, {
      method: 'POST',
      headers: idempotencyKey ? { 'Idempotency-Key': idempotencyKey } : undefined,
      body: JSON.stringify(payload),
    });
    invalidateProductCache();
    return res;
  },

  cancelCheckout: async (orderId: string) => {
    const res = await request<Order>(`/api/checkout/${orderId}/cancel`, { method: 'POST' });
    invalidateProductCache();
    return res;
  },

  listMyOrders: (page = 1, pageSize = 10) =>
    request<PagedResult<Order>>(`/api/checkout/my-orders?page=${page}&pageSize=${pageSize}`),

  listUsers: () => request<UserAdmin[]>('/api/users'),

  updateUserRole: (id: string, role: 'Admin' | 'Customer') =>
    request<UserAdmin>(`/api/users/${id}/role`, { method: 'PUT', body: JSON.stringify({ role }) }),

  getCheckoutSettings: () => request<CheckoutSettings>('/api/settings/checkout'),

  updateCheckoutTimeout: (reservationTimeoutMinutes: number) =>
    request<CheckoutSettings>('/api/settings/checkout', {
      method: 'PUT',
      body: JSON.stringify({ reservationTimeoutMinutes }),
    }),

  listOrders: (status?: string, page = 1, pageSize = 10) => {
    const params = new URLSearchParams();
    if (status) params.set('status', status);
    params.set('page', String(page));
    params.set('pageSize', String(pageSize));
    return request<PagedResult<Order>>(`/api/orders?${params.toString()}`);
  },

  createOrder: (items: CreateOrder) =>
    request<Order>('/api/orders', { method: 'POST', body: JSON.stringify({ items }) }),

  cancelOrder: (id: string) =>
    request<Order>(`/api/orders/${id}/cancel`, { method: 'POST' }),

  completeOrder: (id: string) =>
    request<Order>(`/api/orders/${id}/complete`, { method: 'POST' }),

  listEvents: (eventType?: string, page = 1, pageSize = 15) => {
    const params = new URLSearchParams();
    if (eventType) params.set('eventType', eventType);
    params.set('page', String(page));
    params.set('pageSize', String(pageSize));
    return request<PagedResult<EventLog>>(`/api/events?${params.toString()}`);
  },

  listAlerts: (activeOnly = false) =>
    request<StockAlert[]>(`/api/alerts?activeOnly=${activeOnly ? 'true' : 'false'}`),

  getDetailedHealth: () => request<DetailedHealth>('/api/health/details'),

  probeEndpoint: async (name: string, path: string): Promise<EndpointProbeResult> => {
    const start = performance.now();
    const headers: Record<string, string> = {};
    if (token) headers['Authorization'] = `Bearer ${token}`;
    try {
      const response = await fetch(`${API_URL}${path}`, { method: 'GET', headers });
      const latencyMs = Math.round(performance.now() - start);
      return {
        name,
        method: 'GET',
        path,
        ok: response.ok,
        statusCode: response.status,
        latencyMs,
        error: response.ok ? undefined : `HTTP ${response.status}`,
      };
    } catch (err) {
      const latencyMs = Math.round(performance.now() - start);
      return {
        name,
        method: 'GET',
        path,
        ok: false,
        statusCode: 0,
        latencyMs,
        error: err instanceof Error ? err.message : 'Network error',
      };
    }
  },
};
