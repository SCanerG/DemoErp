import { createContext } from 'react';
import { z } from 'zod';

export const OrderReview = createContext<(() => string | undefined) | undefined>(undefined);

const steps = z.array(z.enum(['customer', 'product', 'quantity', 'add'])).min(3).max(31);
export const teachingSchema = z.object({ version: z.literal(1), name: z.string().trim().min(1).max(80), steps });
export type Teaching = z.infer<typeof teachingSchema>;
export type Step = Teaching['steps'][number];
type FormValues = { customerId: string; warehouseId: string; lines: { productId: string; quantity: number; price: number; total: number }[]; total: number };

export interface OrderComputerUseProvider {
  fill(values: FormValues, signal: AbortSignal, learned?: Teaching): Promise<number>;
  verify(values: FormValues): void;
  save(): void;
  orderNumber(signal: AbortSignal): Promise<string>;
}

const form = () => document.querySelector<HTMLFormElement>('form[data-local-order]');
function insideOrder() {
  if (!window.isSecureContext || location.pathname !== '/orders/new' || !form()) throw new Error('localUnexpectedScreen');
  return form()!;
}
function selectAll<T extends Element>(name: string) {
  return [...insideOrder().querySelectorAll<T>('[data-local-control="' + name + '"]')];
}
function enabled(element: HTMLInputElement | HTMLSelectElement | HTMLButtonElement | undefined) {
  if (!element || !element.isConnected || element.matches(':disabled') || !element.getClientRects().length)
    throw new Error('localUnexpectedScreen');
  return element;
}
function write(element: HTMLInputElement | HTMLSelectElement | undefined, value: string) {
  const control = enabled(element);
  if (control instanceof HTMLSelectElement && ![...control.options].some(option => option.value === value))
    throw new Error('localUnexpectedScreen');
  const prototype = control instanceof HTMLSelectElement ? HTMLSelectElement.prototype : HTMLInputElement.prototype;
  Object.getOwnPropertyDescriptor(prototype, 'value')?.set?.call(control, value);
  control.dispatchEvent(new Event(control instanceof HTMLSelectElement ? 'change' : 'input', { bubbles: true }));
  if (control.value !== value) throw new Error('localUnexpectedScreen');
}

export async function waitFor<T>(read: () => T | undefined, signal: AbortSignal, milliseconds = 8000): Promise<T> {
  const deadline = performance.now() + milliseconds;
  while (performance.now() < deadline) {
    signal.throwIfAborted();
    const found = read();
    if (found !== undefined) return found;
    await new Promise(resolve => window.setTimeout(resolve, 60));
  }
  throw new Error('localUnexpectedScreen');
}

export function defaultSteps(lines: number): Step[] {
  return ['customer', ...Array.from({ length: lines }, (_, i): Step[] => i ? ['add', 'product', 'quantity'] : ['product', 'quantity']).flat()];
}

export function validateTeaching(sequence: Step[]) {
  const rows = sequence.filter(step => step === 'product').length;
  const expected = defaultSteps(rows);
  if (rows < 1 || rows > 10 || expected.length !== sequence.length || expected.some((step, i) => step !== sequence[i]))
    throw new Error('localTeachingSequence');
  return rows;
}

export const browserOrderProvider: OrderComputerUseProvider = {
  async fill(values, signal, learned) {
    await waitFor(() => location.pathname === '/orders/new' && form() ? true : undefined, signal);
    const sequence = learned?.steps ?? defaultSteps(values.lines.length);
    if (validateTeaching(sequence) !== values.lines.length) throw new Error('localTeachingSequence');
    const rows = () => selectAll<HTMLSelectElement>('product');
    if (rows().length !== 1 || rows()[0].value || selectAll<HTMLSelectElement>('customer')[0]?.value)
      throw new Error('localUnexpectedScreen');
    await waitFor(() => selectAll<HTMLSelectElement>('warehouse')[0]?.value === values.warehouseId ? true : undefined, signal);
    let index = 0;
    for (const step of sequence) {
      signal.throwIfAborted();
      switch (step) {
        case 'customer': write(selectAll<HTMLSelectElement>('customer')[0], values.customerId); break;
        case 'product': write(rows()[index], values.lines[index].productId); break;
        case 'quantity': write(selectAll<HTMLInputElement>('quantity')[index], String(values.lines[index].quantity)); break;
        case 'add':
          enabled(selectAll<HTMLButtonElement>('add')[0]).click();
          index++;
          await waitFor(() => rows().length === index + 1 ? true : undefined, signal);
          break;
      }
      // Allow React's normal change handlers to render and verify each transition.
      await new Promise(resolve => window.setTimeout(resolve, 0));
      insideOrder();
    }
    this.verify(values);
    return sequence.length;
  },

  verify(values) {
    const customers = selectAll<HTMLSelectElement>('customer');
    const warehouses = selectAll<HTMLSelectElement>('warehouse');
    const products = selectAll<HTMLSelectElement>('product');
    const quantities = selectAll<HTMLInputElement>('quantity');
    const prices = selectAll<HTMLElement>('unit-price');
    const totals = selectAll<HTMLElement>('line-total');
    const price = (element: HTMLElement) => Number(element.dataset.amount);
    if (customers.length !== 1 || warehouses.length !== 1 || customers[0].value !== values.customerId || warehouses[0].value !== values.warehouseId ||
      products.length !== values.lines.length || quantities.length !== values.lines.length || prices.length !== values.lines.length ||
      totals.length !== values.lines.length || !selectAll<HTMLElement>('order-total')[0] ||
      price(selectAll<HTMLElement>('order-total')[0]) !== values.total ||
      values.lines.some((line, i) => products[i].value !== line.productId || quantities[i].valueAsNumber !== line.quantity ||
        price(prices[i]) !== line.price || price(totals[i]) !== line.total)) throw new Error('localUnexpectedScreen');
  },

  save() {
    enabled(selectAll<HTMLButtonElement>('save')[0]).click();
  },

  orderNumber(signal) {
    return waitFor(() => {
      if (location.pathname === '/orders/new' && form()?.querySelector('[role="alert"]')) {
        const code = form()?.querySelector<HTMLElement>('[data-local-order-error]')?.dataset.localOrderError;
        throw new Error(code === 'localOrderDuplicate' || code === 'localOrderPriceChanged' ? code : 'localOrderUncertain');
      }
      if (!/^\/orders\/[0-9a-f-]{36}$/i.test(location.pathname)) return;
      const number = document.querySelector<HTMLElement>('[data-local-order-number]')?.textContent?.trim();
      return number && /^ORD-\d{8}-\d{6,}$/.test(number) ? number : undefined;
    }, signal, 15000);
  },
};
