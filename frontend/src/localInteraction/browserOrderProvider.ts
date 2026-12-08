// Masaüstü yardımcısının tarayıcıdaki form öğelerine erişim uygulaması ve kayıt sonrası doğrulama.
import { createContext } from 'react';
import { controls, type ComputerUseProvider, DesktopHarness, type Target } from './desktopAgent';
import { defaultSteps, type Teaching, validateTeaching } from './teaching';

export const OrderReview = createContext<(() => string | undefined) | undefined>(undefined);

export type FormValues = { customerId: string; warehouseId: string; lines: { productId: string; quantity: number; price: number; total: number }[]; total: number };

const orderWindow = /^\/orders\/new$/;
const detailWindow = /^\/orders\/[0-9a-f-]{36}$/i;

const form = () => document.querySelector<HTMLFormElement>('form[data-local-order]');
function elements(control: string) {
  const root: ParentNode | null = control === 'order-number' ? document : form();
  const selector = control === 'order-number' ? '[data-local-order-number]' : '[data-local-control="' + control + '"]';
  return root ? [...root.querySelectorAll<HTMLElement>(selector)] : [];
}
function element(target: Target) {
  const found = elements(target.control)[target.index ?? 0];
  if (!found) throw new Error('localUnexpectedScreen');
  return found;
}

/** DOM provider limited to the declared markers on the DemoERP order screens. */
export const domProvider: ComputerUseProvider = {
  kind: 'browser',
  window() {
    return window.isSecureContext && (detailWindow.test(location.pathname) || (orderWindow.test(location.pathname) && form()))
      ? location.pathname : undefined;
  },
  inspect() {
    return controls.flatMap(control => elements(control).map((item, index) => ({
      control, index,
      value: item instanceof HTMLInputElement || item instanceof HTMLSelectElement ? item.value
        : item.dataset.amount ?? item.textContent?.trim() ?? '',
      enabled: item.isConnected && !item.matches(':disabled') && item.getClientRects().length > 0,
    })));
  },
  click(target) { element(target).click(); },
  setValue(target, value) {
    const item = element(target);
    if (!(item instanceof HTMLInputElement || item instanceof HTMLSelectElement)) throw new Error('localUnexpectedScreen');
    if (item instanceof HTMLSelectElement && ![...item.options].some(option => option.value === value)) throw new Error('localUnexpectedScreen');
    const prototype = item instanceof HTMLSelectElement ? HTMLSelectElement.prototype : HTMLInputElement.prototype;
    Object.getOwnPropertyDescriptor(prototype, 'value')?.set?.call(item, value);
    item.dispatchEvent(new Event(item instanceof HTMLSelectElement ? 'change' : 'input', { bubbles: true }));
  },
  pressKey(target, key) { element(target).dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true })); },
  scroll(target) { element(target).scrollIntoView({ block: 'nearest' }); },
  // The browser provider owns one tab; it can only confirm that the requested route is already shown.
  switchWindow(path) { if (location.pathname !== path) throw new Error('localUnexpectedScreen'); },
};

export const createHarness = (signal?: AbortSignal, provider: ComputerUseProvider = domProvider) =>
  new DesktopHarness(provider, { allowedWindows: [orderWindow, detailWindow], maxSteps: 300, maxMilliseconds: 60000 }, signal);

export function verifyOrder(harness: DesktopHarness, values: FormValues) {
  harness.verifyScreen(nodes => {
    const of = (control: string) => nodes.filter(node => node.control === control).map(node => node.value);
    const customers = of('customer'), warehouses = of('warehouse'), products = of('product'), quantities = of('quantity');
    const prices = of('unit-price'), totals = of('line-total'), total = of('order-total');
    return customers.length === 1 && customers[0] === values.customerId && warehouses.length === 1 && warehouses[0] === values.warehouseId &&
      [products, quantities, prices, totals].every(list => list.length === values.lines.length) &&
      total.length === 1 && Number(total[0]) === values.total &&
      values.lines.every((line, i) => products[i] === line.productId && Number(quantities[i]) === line.quantity &&
        Number(prices[i]) === line.price && Number(totals[i]) === line.total);
  });
}

/** Fills the empty order form through harness tools and returns the number of UI write actions. */
export async function fillOrder(harness: DesktopHarness, values: FormValues, learned?: Teaching) {
  const steps = learned?.steps ?? defaultSteps(values.lines.length);
  if (validateTeaching(steps) !== values.lines.length) throw new Error('localTeachingSequence');
  await harness.waitForElement({ control: 'customer' });
  await harness.waitForElement({ control: 'warehouse' }, node => node.value === values.warehouseId);
  harness.verifyScreen(nodes => nodes.filter(node => node.control === 'product').length === 1 &&
    nodes.filter(node => node.control === 'product' || node.control === 'customer').every(node => node.value === ''));
  harness.captureScreen();
  let index = 0;
  for (const item of steps) {
    if (item.waitMs) await new Promise(resolve => setTimeout(resolve, item.waitMs));
    switch (item.control) {
      case 'customer': harness.typeText({ control: 'customer' }, values.customerId); break;
      case 'product': harness.typeText({ control: 'product', index }, values.lines[index].productId); break;
      case 'quantity': harness.typeText({ control: 'quantity', index }, String(values.lines[index].quantity)); break;
      case 'add':
        harness.clickElement({ control: 'add' });
        index++;
        await harness.waitForElement({ control: 'product', index });
        break;
    }
    // Let React's change handlers render before the next screen check.
    await new Promise(resolve => setTimeout(resolve, 0));
  }
  verifyOrder(harness, values);
  return steps.length;
}

export async function readOrderNumber(harness: DesktopHarness, signal: AbortSignal, milliseconds = 15000): Promise<string> {
  const deadline = performance.now() + milliseconds;
  while (performance.now() < deadline) {
    signal.throwIfAborted();
    if (location.pathname === '/orders/new' && form()?.querySelector('[role="alert"]')) {
      const code = form()?.querySelector<HTMLElement>('[data-local-order-error]')?.dataset.localOrderError;
      throw new Error(code === 'localOrderDuplicate' || code === 'localOrderPriceChanged' ? code : 'localOrderUncertain');
    }
    if (detailWindow.test(location.pathname) && document.querySelector('[data-local-order-number]')) {
      const number = harness.readText({ control: 'order-number' });
      if (/^ORD-\d{8}-\d{6,}$/.test(number)) return number;
    }
    await new Promise(resolve => setTimeout(resolve, 60));
  }
  throw new Error('localOrderUncertain');
}
