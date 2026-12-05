import * as signalR from '@microsoft/signalr';
import { API_URL, getToken } from './client';
import type { EventLog, StockAlert } from '../types';

export type RealtimeStatus = 'Connected' | 'Connecting' | 'Reconnecting' | 'Disconnected';

export interface UserOrderNotification {
  orderId: string;
  orderNumber: string;
  eventType: string;
  summary: string;
  occurredAt: string;
}

type EventListener = (event: EventLog) => void;
type AlertListener = (alert: StockAlert) => void;
type DashboardListener = () => void;
type OrderUpdatedListener = (notification: UserOrderNotification) => void;
type StatusListener = (status: RealtimeStatus) => void;

class RealtimeClient {
  private connection: signalR.HubConnection | null = null;
  private status: RealtimeStatus = 'Disconnected';
  private eventListeners = new Set<EventListener>();
  private alertListeners = new Set<AlertListener>();
  private dashboardListeners = new Set<DashboardListener>();
  private orderListeners = new Set<OrderUpdatedListener>();
  private statusListeners = new Set<StatusListener>();

  private setStatus(next: RealtimeStatus) {
    this.status = next;
    this.statusListeners.forEach((fn) => fn(next));
  }

  getStatus(): RealtimeStatus {
    return this.status;
  }

  async start(): Promise<void> {
    if (this.connection) return;
    if (!getToken()) return;

    this.setStatus('Connecting');
    const conn = new signalR.HubConnectionBuilder()
      .withUrl(`${API_URL}/hubs/stockflow`, {
        accessTokenFactory: () => getToken() ?? '',
      })
      .withAutomaticReconnect([0, 2000, 5000, 10000])
      .configureLogging(signalR.LogLevel.Warning)
      .build();

    conn.on('EventReceived', (evt: EventLog) => {
      this.eventListeners.forEach((fn) => fn(evt));
    });

    conn.on('AlertUpdated', (alert: StockAlert) => {
      this.alertListeners.forEach((fn) => fn(alert));
    });

    conn.on('DashboardUpdated', () => {
      this.dashboardListeners.forEach((fn) => fn());
    });

    conn.on('OrderUpdated', (notification: UserOrderNotification) => {
      this.orderListeners.forEach((fn) => fn(notification));
    });

    conn.onreconnecting(() => this.setStatus('Reconnecting'));
    conn.onreconnected(() => this.setStatus('Connected'));
    conn.onclose(() => this.setStatus('Disconnected'));

    this.connection = conn;

    try {
      await conn.start();
      this.setStatus('Connected');
    } catch {
      this.setStatus('Disconnected');
    }
  }

  async stop(): Promise<void> {
    if (!this.connection) return;
    const conn = this.connection;
    this.connection = null;
    try {
      await conn.stop();
    } catch {
      /* ignore */
    }
    this.setStatus('Disconnected');
  }

  onEvent(listener: EventListener): () => void {
    this.eventListeners.add(listener);
    return () => this.eventListeners.delete(listener);
  }

  onAlert(listener: AlertListener): () => void {
    this.alertListeners.add(listener);
    return () => this.alertListeners.delete(listener);
  }

  onDashboardUpdated(listener: DashboardListener): () => void {
    this.dashboardListeners.add(listener);
    return () => this.dashboardListeners.delete(listener);
  }

  onOrderUpdated(listener: OrderUpdatedListener): () => void {
    this.orderListeners.add(listener);
    return () => this.orderListeners.delete(listener);
  }

  onStatusChange(listener: StatusListener): () => void {
    this.statusListeners.add(listener);
    listener(this.status);
    return () => this.statusListeners.delete(listener);
  }
}

export const realtime = new RealtimeClient();
