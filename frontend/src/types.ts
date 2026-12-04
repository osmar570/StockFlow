export interface Product {
  id: string;
  name: string;
  sku: string;
  category: string;
  price: number;
  stockQuantity: number;
  minimumStock: number;
  isLowStock: boolean;
  createdAt: string;
}

export interface CreateProduct {
  name: string;
  sku: string;
  category: string;
  price: number;
  stockQuantity: number;
  minimumStock: number;
}

export interface OrderItem {
  productId: string;
  productName: string;
  unitPrice: number;
  quantity: number;
  subtotal: number;
}

export interface Order {
  id: string;
  orderNumber: string;
  status: 'Created' | 'Completed' | 'Cancelled';
  createdAt: string;
  totalAmount: number;
  items: OrderItem[];
}

export interface CreateOrderItem {
  productId: string;
  quantity: number;
}

export type CreateOrder = CreateOrderItem[];

export interface Dashboard {
  productsCount: number;
  lowStockCount: number;
  ordersCount: number;
  totalStockValue: number;
  lowStockProducts: Product[];
}

export interface AuthResponse {
  token: string;
  expiresAt: string;
  username: string;
}
