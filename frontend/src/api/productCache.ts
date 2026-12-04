import type { PagedResult, Product } from '../types';

const TTL_MS = 60_000;
const PAGE_STORAGE_PREFIX = 'stockflow-cache-page:';
const DETAIL_STORAGE_PREFIX = 'stockflow-cache-product:';

interface CacheEntry<T> {
  value: T;
  expiresAt: number;
}

const pageCache = new Map<string, CacheEntry<PagedResult<Product>>>();
const detailCache = new Map<string, CacheEntry<Product>>();

function now(): number {
  return Date.now();
}

export function buildProductPageCacheKey(
  search?: string,
  categoryId?: string,
  lowStockOnly = false,
  page = 1,
  pageSize = 10,
): string {
  return JSON.stringify({
    s: search?.trim().toLowerCase() ?? '',
    c: categoryId ?? '',
    l: lowStockOnly,
    p: page,
    ps: pageSize,
  });
}

export function getCachedProductPage(key: string): PagedResult<Product> | null {
  const mem = pageCache.get(key);
  if (mem && mem.expiresAt > now()) {
    return mem.value;
  }
  pageCache.delete(key);

  try {
    const raw = sessionStorage.getItem(`${PAGE_STORAGE_PREFIX}${key}`);
    if (!raw) return null;
    const parsed = JSON.parse(raw) as CacheEntry<PagedResult<Product>>;
    if (parsed.expiresAt > now()) {
      pageCache.set(key, parsed);
      return parsed.value;
    }
    sessionStorage.removeItem(`${PAGE_STORAGE_PREFIX}${key}`);
  } catch {
    /* ignore storage errors */
  }
  return null;
}

export function setCachedProductPage(key: string, data: PagedResult<Product>): void {
  const entry: CacheEntry<PagedResult<Product>> = { value: data, expiresAt: now() + TTL_MS };
  pageCache.set(key, entry);
  try {
    sessionStorage.setItem(`${PAGE_STORAGE_PREFIX}${key}`, JSON.stringify(entry));
  } catch {
    /* ignore storage quota */
  }
  // Also warm per-product detail cache for each product in the page
  for (const product of data.items) {
    setCachedProductDetail(product.id, product);
  }
}

export function getCachedProductDetail(id: string): Product | null {
  const mem = detailCache.get(id);
  if (mem && mem.expiresAt > now()) {
    return mem.value;
  }
  detailCache.delete(id);

  try {
    const raw = sessionStorage.getItem(`${DETAIL_STORAGE_PREFIX}${id}`);
    if (!raw) return null;
    const parsed = JSON.parse(raw) as CacheEntry<Product>;
    if (parsed.expiresAt > now()) {
      detailCache.set(id, parsed);
      return parsed.value;
    }
    sessionStorage.removeItem(`${DETAIL_STORAGE_PREFIX}${id}`);
  } catch {
    /* ignore */
  }
  return null;
}

export function setCachedProductDetail(id: string, product: Product): void {
  const entry: CacheEntry<Product> = { value: product, expiresAt: now() + TTL_MS };
  detailCache.set(id, entry);
  try {
    sessionStorage.setItem(`${DETAIL_STORAGE_PREFIX}${id}`, JSON.stringify(entry));
  } catch {
    /* ignore */
  }
}

export function invalidateProductCache(): void {
  pageCache.clear();
  detailCache.clear();
  try {
    const keysToRemove: string[] = [];
    for (let i = 0; i < sessionStorage.length; i++) {
      const k = sessionStorage.key(i);
      if (k && (k.startsWith(PAGE_STORAGE_PREFIX) || k.startsWith(DETAIL_STORAGE_PREFIX))) {
        keysToRemove.push(k);
      }
    }
    keysToRemove.forEach((k) => sessionStorage.removeItem(k));
  } catch {
    /* ignore */
  }
}

export function getProductCacheStats(): { cachedPages: number; cachedProducts: number } {
  const ts = now();
  let pages = 0;
  for (const [k, v] of pageCache.entries()) {
    if (v.expiresAt > ts) pages++;
    else pageCache.delete(k);
  }
  let products = 0;
  for (const [k, v] of detailCache.entries()) {
    if (v.expiresAt > ts) products++;
    else detailCache.delete(k);
  }
  return { cachedPages: pages, cachedProducts: products };
}
