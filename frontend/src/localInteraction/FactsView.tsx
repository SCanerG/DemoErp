// Cevabın dayandığı doğrulanmış rapor verilerini tablo olarak gösterir.
import { t } from '../i18n';

export type Fact = { source: string; startDate?: string | null; endDate?: string | null; currency: string; hasData: boolean; data: unknown };

const titles: Record<string, string> = {
  get_sales_summary: 'Sales summary', get_top_products: 'Top selling products', get_order_status_summary: 'Order status',
  get_low_stock_products: 'Low stock products', get_out_of_stock_products: 'Out of stock products', get_top_customers: 'Top customers',
  get_inventory_overview: 'Inventory overview', get_pending_orders: 'Pending orders', get_stock_risk: 'Stock coverage estimate',
  get_open_orders_by_destination: 'Open orders by destination',
};
const labels: Record<string, string> = {
  sales: 'Sales value', completedOrders: 'Completed orders', averageOrderValue: 'Average order value', salesChange: 'Change from previous period',
  changePercent: 'Change (%)', product: 'Product', quantitySold: 'Quantity sold', salesValue: 'Sales value', currentStock: 'Current stock',
  customer: 'Customer', quantityOnHand: 'Current stock', minimumStockLevel: 'Minimum stock', stockStatus: 'Stock status',
  totalProducts: 'Total products', inStockProducts: 'In stock', lowStockProducts: 'Low stock', outOfStockProducts: 'Out of stock',
  totalPendingOrders: 'Pending orders', orderNumber: 'Order number', orderDate: 'Order date', totalAmount: 'Total', status: 'Status', count: 'Count',
  destination: 'Destination', totalOrders: 'Open orders', recentCompletedQuantity: 'Quantity sold', dailyAverage: 'Daily average',
  estimatedDaysRemaining: 'Days of stock left', targetStock: 'Target stock', suggestedQuantity: 'Suggested replenishment',
};
const money = new Set(['sales', 'averageOrderValue', 'salesChange', 'salesValue', 'totalAmount']);
const hidden = new Set(['previousStart', 'previousEnd', 'excludedLegacyOrders', 'previous']);

// Alan türüne göre para, tarih veya sayı biçimler.
function format(key: string, value: unknown, currency: string) {
  if (value === null || value === undefined) return '—';
  if (typeof value === 'number') return money.has(key)
    ? new Intl.NumberFormat('tr-TR', { style: 'currency', currency: currency || 'USD' }).format(value)
    : new Intl.NumberFormat('tr-TR').format(value);
  if (typeof value === 'string' && /^\d{4}-\d{2}-\d{2}T/.test(value)) return new Date(value).toLocaleDateString('tr-TR');
  return t(String(value));
}

function Table({ rows, currency }: { rows: Record<string, unknown>[]; currency: string }) {
  if (!rows.length) return <p className="text-sm text-slate-500">{t('No matching records.')}</p>;
  const columns = Object.keys(rows[0]).filter(key => !hidden.has(key));
  return <div className="overflow-x-auto" role="region" tabIndex={0} aria-label={t('Report data')}><table className="w-full text-left text-sm">
    <thead><tr>{columns.map(column => <th key={column} className="p-2">{t(labels[column] ?? column)}</th>)}</tr></thead>
    <tbody>{rows.map((row, index) => <tr key={index} className="border-t border-slate-100">
      {columns.map(column => <td key={column} className="p-2 tabular-nums">{format(column, row[column], currency)}</td>)}</tr>)}</tbody>
  </table></div>;
}

/** Shows the verified report rows behind an answer, whatever report produced them. */
// Her rapor türü için başlık ve tablo. Yeni rapor eklenirse etiketleri buraya yazılır.
export function FactsView({ facts }: { facts: Fact[] }) {
  return <div className="space-y-4">{facts.map((fact, index) => {
    const data = fact.data;
    const tiles: [string, unknown][] = [];
    const tables: [string, Record<string, unknown>[]][] = [];
    if (Array.isArray(data)) tables.push(['', data as Record<string, unknown>[]]);
    else if (data && typeof data === 'object') for (const [key, value] of Object.entries(data)) {
      if (hidden.has(key)) continue;
      if (Array.isArray(value)) tables.push([key, value as Record<string, unknown>[]]);
      else if (value && typeof value === 'object') for (const [inner, innerValue] of Object.entries(value)) tiles.push([inner, innerValue]);
      else tiles.push([key, value]);
    }
    const period = fact.startDate && fact.endDate ? `${new Date(fact.startDate).toLocaleDateString('tr-TR')} – ${new Date(new Date(fact.endDate).getTime() - 1).toLocaleDateString('tr-TR')}` : '';
    return <section key={index} className="rounded-lg border border-slate-100 p-3" data-live-fact={fact.source}>
      <h3 className="text-sm font-semibold">{t(titles[fact.source] ?? 'Report query')}{period && <span className="ml-2 font-normal text-slate-500">{period}</span>}</h3>
      {!!tiles.length && <dl className="mt-2 grid gap-2 sm:grid-cols-3">{tiles.map(([key, value]) => <div key={key} className="rounded-lg bg-slate-50 p-2">
        <dt className="text-xs text-slate-500">{t(labels[key] ?? key)}</dt><dd className="font-semibold tabular-nums">{format(key, value, fact.currency)}</dd></div>)}</dl>}
      {tables.map(([key, rows]) => <div key={key} className="mt-2"><Table rows={rows} currency={fact.currency} /></div>)}
    </section>;
  })}</div>;
}
