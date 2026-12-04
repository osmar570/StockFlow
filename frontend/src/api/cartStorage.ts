import type { CartItem } from '../types';

const GUEST_CART_KEY = 'stockflow-cart:guest';
const USER_CART_PREFIX = 'stockflow-cart:user:';

function keyFor(username: string | null): string {
  return username ? `${USER_CART_PREFIX}${username.toLowerCase()}` : GUEST_CART_KEY;
}

export function loadCartFor(username: string | null): CartItem[] {
  try {
    const raw = localStorage.getItem(keyFor(username));
    return raw ? (JSON.parse(raw) as CartItem[]) : [];
  } catch {
    return [];
  }
}

export function saveCartFor(username: string | null, items: CartItem[]): void {
  try {
    localStorage.setItem(keyFor(username), JSON.stringify(items));
  } catch {
    /* ignore storage quota errors */
  }
}

/**
 * Transfers any items created while browsing as a guest into the authenticated user's cart,
 * merging quantities by product ID and clearing the guest cart.
 */
export function transferGuestCartToUser(username: string): { merged: CartItem[]; transferredCount: number } {
  const guestItems = loadCartFor(null);
  const userItems = loadCartFor(username);

  if (guestItems.length === 0) {
    return { merged: userItems, transferredCount: 0 };
  }

  const byProductId = new Map<string, CartItem>();
  for (const item of userItems) {
    byProductId.set(item.product.id, { ...item });
  }

  let transferredCount = 0;
  for (const guestItem of guestItems) {
    transferredCount += guestItem.quantity;
    const existing = byProductId.get(guestItem.product.id);
    const maxStock = Math.max(1, guestItem.product.availableStock || guestItem.quantity);
    if (existing) {
      existing.product = guestItem.product;
      existing.quantity = Math.min(maxStock, existing.quantity + guestItem.quantity);
    } else {
      byProductId.set(guestItem.product.id, {
        product: guestItem.product,
        quantity: Math.min(maxStock, guestItem.quantity),
      });
    }
  }

  const merged = Array.from(byProductId.values());
  saveCartFor(username, merged);
  try {
    localStorage.removeItem(GUEST_CART_KEY);
  } catch {
    /* ignore */
  }

  return { merged, transferredCount };
}
