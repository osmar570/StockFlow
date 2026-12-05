import { useCallback, useEffect, useState } from 'react';
import type { ChangeEvent, FormEvent } from 'react';
import { api, resolveImageUrl } from '../api/client';
import { invalidateProductCache } from '../api/productCache';
import type { Category, CreateCategory, CreateProduct, PagedResult, Product } from '../types';

const emptyForm: CreateProduct = {
  name: '',
  sku: '',
  category: '',
  categoryId: null,
  imageUrl: null,
  price: 0,
  stockQuantity: 0,
  minimumStock: 0,
};

const emptyCategoryForm: CreateCategory = {
  name: '',
  description: '',
};

function money(value: number): string {
  return value.toLocaleString('en-US', { style: 'currency', currency: 'USD' });
}

export default function ProductsPage() {
  const [paged, setPaged] = useState<PagedResult<Product>>({
    items: [],
    page: 1,
    pageSize: 10,
    totalCount: 0,
    totalPages: 1,
  });
  const [fromCache, setFromCache] = useState(false);
  const [categories, setCategories] = useState<Category[]>([]);
  const [search, setSearch] = useState('');
  const [categoryFilter, setCategoryFilter] = useState('');
  const [lowStockOnly, setLowStockOnly] = useState(false);
  const [page, setPage] = useState(1);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const [form, setForm] = useState<CreateProduct>(emptyForm);
  const [editingId, setEditingId] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const [uploading, setUploading] = useState(false);

  const [catForm, setCatForm] = useState<CreateCategory>(emptyCategoryForm);
  const [editingCatId, setEditingCatId] = useState<string | null>(null);
  const [savingCat, setSavingCat] = useState(false);

  const load = useCallback(
    async (forceRefresh = false) => {
      try {
        const [{ data: prodResult, fromCache: hit }, catList] = await Promise.all([
          api.listProductsCached(search || undefined, categoryFilter || undefined, lowStockOnly, page, 10, forceRefresh),
          api.listCategories(),
        ]);
        setPaged(prodResult);
        setFromCache(hit);
        setCategories(catList);
        setError(null);
      } catch (e) {
        setError(e instanceof Error ? e.message : 'Failed to load products.');
      } finally {
        setLoading(false);
      }
    },
    [search, categoryFilter, lowStockOnly, page],
  );

  useEffect(() => {
    void Promise.resolve().then(() => load(false));
  }, [load]);

  async function handleImageFile(e: ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0];
    if (!file) return;
    setUploading(true);
    setError(null);
    try {
      const { imageUrl } = await api.uploadProductImage(file);
      setForm((prev) => ({ ...prev, imageUrl }));
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to upload image.');
    } finally {
      setUploading(false);
      e.target.value = '';
    }
  }

  async function handleSubmit(e: FormEvent) {
    e.preventDefault();
    setSaving(true);
    setError(null);
    try {
      const selectedCat = categories.find((c) => c.id === form.categoryId);
      const payload: CreateProduct = {
        ...form,
        category: selectedCat ? selectedCat.name : form.category,
        imageUrl: form.imageUrl?.trim() ? form.imageUrl.trim() : null,
      };
      if (editingId) await api.updateProduct(editingId, payload);
      else await api.createProduct(payload);
      setForm(emptyForm);
      setEditingId(null);
      await load(true);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to save product.');
    } finally {
      setSaving(false);
    }
  }

  function startEdit(p: Product) {
    setEditingId(p.id);
    setForm({
      name: p.name,
      sku: p.sku,
      category: p.category,
      categoryId: p.categoryId ?? null,
      imageUrl: p.imageUrl ?? null,
      price: p.price,
      stockQuantity: p.stockQuantity,
      minimumStock: p.minimumStock,
    });
  }

  async function handleDelete(p: Product) {
    if (!window.confirm(`Delete product "${p.name}"?`)) return;
    setError(null);
    try {
      await api.deleteProduct(p.id);
      await load(true);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to delete product.');
    }
  }

  async function handleCategorySubmit(e: FormEvent) {
    e.preventDefault();
    setSavingCat(true);
    setError(null);
    try {
      if (editingCatId) await api.updateCategory(editingCatId, catForm);
      else await api.createCategory(catForm);
      setCatForm(emptyCategoryForm);
      setEditingCatId(null);
      invalidateProductCache();
      await load(true);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to save category.');
    } finally {
      setSavingCat(false);
    }
  }

  async function handleDeleteCategory(c: Category) {
    if (!window.confirm(`Delete category "${c.name}"?`)) return;
    setError(null);
    try {
      await api.deleteCategory(c.id);
      invalidateProductCache();
      await load(true);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to delete category.');
    }
  }

  const previewUrl = resolveImageUrl(form.imageUrl);

  return (
    <div>
      <div className="panel-header">
        <h2 style={{ margin: 0 }}>Products Management (Admin)</h2>
        <span className={`pill ${fromCache ? 'pill-ok' : 'pill-neutral'}`}>
          Page Cache: {fromCache ? 'HIT (Cached)' : 'API'}
        </span>
      </div>

      <div className="toolbar">
        <input
          type="search"
          placeholder="Search by name or SKU…"
          value={search}
          onChange={(e) => {
            setSearch(e.target.value);
            setPage(1);
          }}
        />
        <select
          value={categoryFilter}
          onChange={(e) => {
            setCategoryFilter(e.target.value);
            setPage(1);
          }}
        >
          <option value="">All categories</option>
          {categories.map((c) => (
            <option key={c.id} value={c.id}>
              {c.name} ({c.productsCount})
            </option>
          ))}
        </select>
        <label>
          <input
            type="checkbox"
            checked={lowStockOnly}
            onChange={(e) => {
              setLowStockOnly(e.target.checked);
              setPage(1);
            }}
          />
          Low stock only
        </label>
        <button onClick={() => void load(true)}>Refresh</button>
      </div>

      {error && <p className="error">Error: {error}</p>}
      {loading ? (
        <p>Loading products…</p>
      ) : paged.items.length === 0 ? (
        <p>No products found.</p>
      ) : (
        <>
          <table>
            <thead>
              <tr>
                <th>Image</th>
                <th>Name</th>
                <th>SKU</th>
                <th>Category</th>
                <th>Price</th>
                <th>Physical / Held / Avail.</th>
                <th>Min.</th>
                <th>Actions</th>
              </tr>
            </thead>
            <tbody>
              {paged.items.map((p) => {
                const img = resolveImageUrl(p.imageUrl);
                return (
                  <tr key={p.id} className={p.isLowStock ? 'low-stock' : ''}>
                    <td>
                      {img ? (
                        <img src={img} alt={p.name} className="table-thumb" />
                      ) : (
                        <span className="hint">—</span>
                      )}
                    </td>
                    <td>{p.name}</td>
                    <td>{p.sku}</td>
                    <td>{p.category}</td>
                    <td>{money(p.price)}</td>
                    <td>
                      <strong>{p.stockQuantity}</strong> /{' '}
                      <span className={p.reservedQuantity > 0 ? 'warn' : 'hint'}>{p.reservedQuantity}</span> /{' '}
                      <strong className={p.isLowStock ? 'warn' : 'ok'}>{p.availableStock}</strong>
                    </td>
                    <td>{p.minimumStock}</td>
                    <td>
                      <button onClick={() => startEdit(p)}>Edit</button>{' '}
                      <button onClick={() => void handleDelete(p)}>Delete</button>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
          <div className="pagination">
            <button disabled={paged.page <= 1} onClick={() => setPage((p) => Math.max(1, p - 1))}>
              Previous
            </button>
            <span className="hint">
              Page {paged.page} of {paged.totalPages} ({paged.totalCount} total)
            </span>
            <button disabled={paged.page >= paged.totalPages} onClick={() => setPage((p) => p + 1)}>
              Next
            </button>
          </div>
        </>
      )}

      <h3>{editingId ? 'Edit product' : 'Register new product'}</h3>
      <form onSubmit={handleSubmit} className="form">
        <label>
          Name
          <input value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} required />
        </label>
        <label>
          SKU
          <input value={form.sku} onChange={(e) => setForm({ ...form, sku: e.target.value })} required />
        </label>
        <label>
          Category
          <select
            value={form.categoryId ?? ''}
            onChange={(e) => {
              const id = e.target.value || null;
              const cat = categories.find((c) => c.id === id);
              setForm({ ...form, categoryId: id, category: cat?.name ?? '' });
            }}
            required
          >
            <option value="">Select a category…</option>
            {categories.map((c) => (
              <option key={c.id} value={c.id}>
                {c.name}
              </option>
            ))}
          </select>
        </label>
        <label>
          Product Image (optional — upload file or paste URL)
          <input type="file" accept="image/*" onChange={(e) => void handleImageFile(e)} disabled={uploading} />
          <input
            type="text"
            placeholder="Or paste an image URL (https://… or /uploads/…)"
            value={form.imageUrl ?? ''}
            onChange={(e) => setForm({ ...form, imageUrl: e.target.value || null })}
          />
          {uploading && <span className="hint">Uploading image…</span>}
          {previewUrl && (
            <div className="toolbar" style={{ margin: '6px 0 0' }}>
              <img src={previewUrl} alt="Preview" className="form-img-preview" />
              <button type="button" onClick={() => setForm({ ...form, imageUrl: null })}>
                Remove image
              </button>
            </div>
          )}
        </label>
        <label>
          Price
          <input
            type="number"
            step="0.01"
            min="0"
            value={form.price}
            onChange={(e) => setForm({ ...form, price: Number(e.target.value) })}
            required
          />
        </label>
        <label>
          Stock quantity
          <input
            type="number"
            min="0"
            value={form.stockQuantity}
            onChange={(e) => setForm({ ...form, stockQuantity: Number(e.target.value) })}
            required
          />
        </label>
        <label>
          Minimum stock
          <input
            type="number"
            min="0"
            value={form.minimumStock}
            onChange={(e) => setForm({ ...form, minimumStock: Number(e.target.value) })}
            required
          />
        </label>
        <div>
          <button type="submit" className="btn-primary" disabled={saving || uploading}>
            {saving ? 'Saving…' : editingId ? 'Save changes' : 'Create product'}
          </button>{' '}
          {editingId && (
            <button
              type="button"
              onClick={() => {
                setEditingId(null);
                setForm(emptyForm);
              }}
            >
              Cancel
            </button>
          )}
        </div>
      </form>

      <h3>Categories</h3>
      <table>
        <thead>
          <tr>
            <th>Name</th>
            <th>Description</th>
            <th>Products</th>
            <th>Actions</th>
          </tr>
        </thead>
        <tbody>
          {categories.map((c) => (
            <tr key={c.id}>
              <td>{c.name}</td>
              <td>{c.description || '—'}</td>
              <td>{c.productsCount}</td>
              <td>
                <button
                  onClick={() => {
                    setEditingCatId(c.id);
                    setCatForm({ name: c.name, description: c.description });
                  }}
                >
                  Edit
                </button>{' '}
                <button disabled={c.productsCount > 0} onClick={() => void handleDeleteCategory(c)}>
                  Delete
                </button>
              </td>
            </tr>
          ))}
        </tbody>
      </table>

      <form onSubmit={handleCategorySubmit} className="form">
        <label>
          {editingCatId ? 'Edit category name' : 'New category name'}
          <input value={catForm.name} onChange={(e) => setCatForm({ ...catForm, name: e.target.value })} required />
        </label>
        <label>
          Description
          <input
            value={catForm.description}
            onChange={(e) => setCatForm({ ...catForm, description: e.target.value })}
          />
        </label>
        <div>
          <button type="submit" disabled={savingCat}>
            {savingCat ? 'Saving…' : editingCatId ? 'Save category' : 'Add category'}
          </button>{' '}
          {editingCatId && (
            <button
              type="button"
              onClick={() => {
                setEditingCatId(null);
                setCatForm(emptyCategoryForm);
              }}
            >
              Cancel
            </button>
          )}
        </div>
      </form>
    </div>
  );
}
