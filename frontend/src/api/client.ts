import type { AuthResponse, CreateOrder, CreateProduct, Dashboard, Order, Product } from '../types';

const API_URL = import.meta.env.VITE_API_URL ?? 'http://localhost:5000';

let token: string | null = localStorage.getItem('stockflow-token');

export function isAuthenticated(): boolean {
  return token !== null;
}

export function setToken(value: string | null): void {
  token = value;
  if (value) localStorage.setItem('stockflow-token', value);
  else localStorage.removeItem('stockflow-token');
}

class ApiError extends Error {
  status: number;
  constructor(status: number, message: string) {
    super(message);
    this.status = status;
  }
}

async function request<T>(path: string, options: RequestInit = {}): Promise<T> {
  const headers: Record<string, string> = { 'Content-Type': 'application/json' };
  if (token) headers['Authorization'] = `Bearer ${token}`;

  const response = await fetch(`${API_URL}${path}`, { ...options, headers });
  if (response.status === 401) {
    setToken(null);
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
    request<AuthResponse>('/api/auth/login', {
      method: 'POST',
      body: JSON.stringify({ username, password }),
    }),

  getDashboard: (from?: string, to?: string) => {
    const params = new URLSearchParams();
    if (from) params.set('from', from);
    if (to) params.set('to', to);
    const query = params.toString();
    return request<Dashboard>(`/api/dashboard${query ? `?${query}` : ''}`);
  },

  listProducts: (search?: string, category?: string, lowStockOnly = false) => {
    const params = new URLSearchParams();
    if (search) params.set('search', search);
    if (category) params.set('category', category);
    if (lowStockOnly) params.set('lowStockOnly', 'true');
    const query = params.toString();
    return request<Product[]>(`/api/products${query ? `?${query}` : ''}`);
  },

  createProduct: (data: CreateProduct) =>
    request<Product>('/api/products', { method: 'POST', body: JSON.stringify(data) }),

  updateProduct: (id: string, data: CreateProduct) =>
    request<Product>(`/api/products/${id}`, { method: 'PUT', body: JSON.stringify(data) }),

  deleteProduct: (id: string) =>
    request<void>(`/api/products/${id}`, { method: 'DELETE' }),

  listOrders: (status?: string, from?: string, to?: string) => {
    const params = new URLSearchParams();
    if (status) params.set('status', status);
    if (from) params.set('from', from);
    if (to) params.set('to', to);
    const query = params.toString();
    return request<Order[]>(`/api/orders${query ? `?${query}` : ''}`);
  },

  createOrder: (items: CreateOrder) =>
    request<Order>('/api/orders', { method: 'POST', body: JSON.stringify({ items }) }),

  cancelOrder: (id: string) =>
    request<Order>(`/api/orders/${id}/cancel`, { method: 'POST' }),

  completeOrder: (id: string) =>
    request<Order>(`/api/orders/${id}/complete`, { method: 'POST' }),
};
