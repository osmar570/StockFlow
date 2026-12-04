export interface PagedResult<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

export interface Category {
  id: string;
  name: string;
  description: string;
  productsCount: number;
  createdAt: string;
}

export interface CreateCategory {
  name: string;
  description: string;
}

export interface Product {
  id: string;
  name: string;
  sku: string;
  category: string;
  categoryId?: string | null;
  imageUrl?: string | null;
  price: number;
  stockQuantity: number;
  reservedQuantity: number;
  availableStock: number;
  minimumStock: number;
  isLowStock: boolean;
  createdAt: string;
}

export interface CreateProduct {
  name: string;
  sku: string;
  category: string;
  categoryId?: string | null;
  imageUrl?: string | null;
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

export type PaymentMethodType = 'Pix' | 'Boleto' | 'BankDeposit' | 'CreditCard';

export interface Order {
  id: string;
  orderNumber: string;
  status: 'Created' | 'Completed' | 'Cancelled' | 'AwaitingPayment' | 'Paid' | 'Expired';
  createdAt: string;
  totalAmount: number;
  items: OrderItem[];
  userId?: string | null;
  paymentMethod?: PaymentMethodType | string | null;
  paymentExpiresAt?: string | null;
  paidAt?: string | null;
  paymentReference?: string | null;
}

export interface CheckoutSettings {
  reservationTimeoutMinutes: number;
  paymentMethods: PaymentMethodType[];
}

export interface PaymentInstructions {
  method: PaymentMethodType;
  reference: string;
  title: string;
  instructions: string;
  expiresAtUtc: string;
}

export interface CheckoutResponse {
  order: Order;
  payment: PaymentInstructions;
}

export interface CartItem {
  product: Product;
  quantity: number;
}

export interface UserAdmin {
  id: string;
  username: string;
  email: string;
  role: 'Admin' | 'Customer' | string;
  isActive: boolean;
  createdAt: string;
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
  activeAlertsCount: number;
  processedEventsCount: number;
  brokerStatus: string;
}

export interface EventLog {
  id: string;
  eventId: string;
  eventType: string;
  routingKey: string;
  queueName: string;
  summary: string;
  payload: string;
  occurredAt: string;
  processedAt: string;
}

export interface StockAlert {
  id: string;
  productId: string;
  productName: string;
  sku: string;
  currentStock: number;
  minimumStock: number;
  status: 'Active' | 'Resolved';
  triggeredAt: string;
  resolvedAt: string | null;
}

export interface AuthResponse {
  token: string;
  expiresAt: string;
  username: string;
  email: string;
  role: string;
  refreshToken: string;
  refreshTokenExpiresAt: string;
}

export interface UserSession {
  username: string;
  email: string;
  role: string;
}

export interface DatabaseHealth {
  connected: boolean;
  status: string;
  provider: string;
  serverVersion: string;
  latencyMs: number;
  activeConnections: number;
  runningConnections: number;
  idleConnections: number;
  maxConnections: number;
  connectionUsagePercent: number;
  pendingOutboxMessages: number;
  appliedMigrationsCount: number;
  latestMigration: string | null;
  error?: string | null;
}

export interface QueueHealth {
  name: string;
  purpose: string;
  isDeadLetter: boolean;
  messageCount: number;
  consumerCount: number;
  fullThreshold: number;
  fillPercent: number;
  isFull: boolean;
  status: string;
}

export interface MessagingHealth {
  enabled: boolean;
  connected: boolean;
  status: string;
  host: string;
  exchange: string;
  deadLetterQueue: string;
  latencyMs: number;
  totalQueuedMessages: number;
  deadLetterMessages: number;
  hasFullQueue: boolean;
  queues: QueueHealth[];
  error?: string | null;
}

export interface ApiRuntimeHealth {
  status: string;
  environment: string;
  framework: string;
  startedAtUtc: string;
  uptimeSeconds: number;
}

export interface DetailedHealth {
  overallStatus: string;
  checkedAtUtc: string;
  api: ApiRuntimeHealth;
  database: DatabaseHealth;
  messaging: MessagingHealth;
}

export interface EndpointProbeResult {
  name: string;
  method: string;
  path: string;
  ok: boolean;
  statusCode: number;
  latencyMs: number;
  error?: string;
}
