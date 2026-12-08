// Masaüstü yardımcısının sınır testleri.
import { describe, expect, it } from 'vitest';
import { fillOrder, verifyOrder } from './browserOrderProvider';
import { type ComputerUseProvider, DesktopHarness, desktopTools, type UiNode } from './desktopAgent';
import { buildTeaching, defaultSteps, loadTeachings, step, storeTeaching, teachingSchema, validateTeaching } from './teaching';
import { EnergyVad } from './vad';

const values = { customerId: 'c1', warehouseId: 'w1', total: 20, lines: [{ productId: 'p1', quantity: 2, price: 5, total: 10 }, { productId: 'p2', quantity: 1, price: 10, total: 10 }] };

function fakeScreen(overrides: { price?: number; ignoreWrites?: boolean } = {}) {
  const nodes: UiNode[] = [];
  const clicks: string[] = [];
  let path: string | undefined = '/orders/new';
  const add = (control: UiNode['control'], value = '') => nodes.push({ control, index: nodes.filter(node => node.control === control).length, value, enabled: true });
  add('customer'); add('warehouse', 'w1'); add('add'); add('save'); add('order-total', '0');
  const row = () => { add('product'); add('quantity', '1'); add('unit-price', '0'); add('line-total', '0'); };
  row();
  const recalculate = (index: number) => {
    const line = values.lines[index];
    const quantity = Number(nodes.find(node => node.control === 'quantity' && node.index === index)!.value);
    const price = overrides.price ?? line.price;
    nodes.find(node => node.control === 'unit-price' && node.index === index)!.value = String(price);
    nodes.find(node => node.control === 'line-total' && node.index === index)!.value = String(price * quantity);
    nodes.find(node => node.control === 'order-total')!.value = String(nodes.filter(node => node.control === 'line-total').reduce((sum, node) => sum + Number(node.value), 0));
  };
  const provider: ComputerUseProvider = {
    kind: 'browser',
    window: () => path,
    inspect: () => nodes.map(node => ({ ...node })),
    click: target => { clicks.push(target.control); if (target.control === 'add') row(); },
    setValue: (target, value) => {
      if (overrides.ignoreWrites) return;
      nodes.find(node => node.control === target.control && node.index === (target.index ?? 0))!.value = value;
      if (target.control === 'product' || target.control === 'quantity') recalculate(target.index ?? 0);
    },
    pressKey: () => { },
    scroll: () => { },
    switchWindow: () => { },
  };
  return { provider, clicks, leave: () => { path = '/elsewhere'; } };
}
const harness = (provider: ComputerUseProvider, limits: { maxSteps?: number } = {}) =>
  new DesktopHarness(provider, { allowedWindows: [/^\/orders\/new$/], ...limits });

describe('desktop harness', () => {
  it('exposes the declared tool set', () => expect(desktopTools).toHaveLength(13));

  it('fills several lines, verifies every value and never clicks save', async () => {
    const screen = fakeScreen();
    const agent = harness(screen.provider);
    expect(await fillOrder(agent, values)).toBe(6);
    expect(screen.clicks).toEqual(['add']);
    expect(agent.log.every(item => item.ok)).toBe(true);
  });

  it('stops on a price that differs from the reviewed one', async () => {
    await expect(fillOrder(harness(fakeScreen({ price: 6 }).provider), values)).rejects.toThrow('localUnexpectedScreen');
  });

  it('stops when a write is not reflected on screen', async () => {
    await expect(fillOrder(harness(fakeScreen({ ignoreWrites: true }).provider), values)).rejects.toThrow('localUnexpectedScreen');
  });

  it('stops outside the allowed window', () => {
    const screen = fakeScreen();
    const agent = harness(screen.provider);
    screen.leave();
    expect(() => agent.inspectUi()).toThrow('localUnexpectedScreen');
    expect(() => agent.switchWindow('/users')).toThrow('localUnexpectedScreen');
  });

  it('needs one real user gesture for exactly one save click', () => {
    const screen = fakeScreen();
    const agent = harness(screen.provider);
    expect(() => agent.clickElement({ control: 'save' })).toThrow('localOrderApproval');
    expect(() => agent.grantApproval({ isTrusted: true })).toThrow('localOrderApproval'); // nothing was requested
    agent.requestUserApproval();
    expect(() => agent.grantApproval({ isTrusted: false })).toThrow('localOrderApproval');
    agent.grantApproval({ isTrusted: true });
    agent.clickElement({ control: 'save' });
    expect(() => agent.clickElement({ control: 'save' })).toThrow('localOrderApproval');
    expect(screen.clicks).toEqual(['save']);
  });

  it('enforces the step limit and the emergency stop', async () => {
    const limited = harness(fakeScreen().provider, { maxSteps: 2 });
    limited.inspectUi(); limited.inspectUi();
    expect(() => limited.inspectUi()).toThrow('localAgentLimit');
    const stopped = harness(fakeScreen().provider);
    stopped.requestUserApproval();
    stopped.stopExecution();
    expect(() => stopped.inspectUi()).toThrow('localAgentStopped');
    expect(() => stopped.grantApproval({ isTrusted: true })).toThrow('localOrderApproval');
    await expect(stopped.waitForElement({ control: 'customer' })).rejects.toThrow('localAgentStopped');
  });

  it('rejects writes to undeclared controls', () => {
    const agent = harness(fakeScreen().provider);
    expect(() => agent.typeText({ control: 'warehouse' }, 'w2')).toThrow('localUnexpectedScreen');
    expect(() => agent.pressKey({ control: 'customer' }, 'Enter' as 'Tab')).toThrow('localUnexpectedScreen');
  });

  it('replays a taught workflow and refuses a different line count', async () => {
    const workflow = buildTeaching('Two lines', defaultSteps(2));
    const screen = fakeScreen();
    await fillOrder(harness(screen.provider), values, workflow);
    verifyOrder(harness(screen.provider), values);
    await expect(fillOrder(harness(fakeScreen().provider), values, buildTeaching('One line', defaultSteps(1)))).rejects.toThrow('localTeachingSequence');
  });
});

describe('teaching workflow', () => {
  it('stores parameter slots, versions the same name and carries no values', () => {
    const first = buildTeaching('Order', defaultSteps(1));
    const second = buildTeaching('Order', [step('customer', 200), step('product'), step('quantity')], [first]);
    expect([first.version, second.version]).toEqual([1, 2]);
    expect(storeTeaching([first], second)).toEqual([second]);
    expect(second.steps.map(item => item.parameter)).toEqual(['customer_code', 'product_code', 'quantity']);
    expect(loadTeachings({ getItem: () => JSON.stringify([second]) }, 'key')).toEqual([second]);
  });

  it('rejects extra data, foreign selectors and unsafe orders', () => {
    const workflow = buildTeaching('Order', defaultSteps(1));
    expect(teachingSchema.safeParse({ ...workflow, password: 'x' }).success).toBe(false);
    expect(teachingSchema.safeParse({ ...workflow, steps: [{ ...workflow.steps[0], selector: '#password' }, ...workflow.steps.slice(1)] }).success).toBe(false);
    expect(() => validateTeaching([step('product'), step('customer'), step('quantity')])).toThrow('localTeachingSequence');
    expect(loadTeachings({ getItem: () => 'not json' }, 'key')).toEqual([]);
  });
});

describe('energy voice activity detector', () => {
  const feed = (vad: EnergyVad, rms: number, times: number) => { let state = ''; for (let i = 0; i < times; i++) state = vad.push(rms, 100); return state; };

  it('ends the turn after speech followed by silence', () => {
    const vad = new EnergyVad();
    expect(feed(vad, 0.002, 5)).toBe('waiting');
    expect(feed(vad, 0.2, 5)).toBe('speech');
    expect(feed(vad, 0.002, 11)).toBe('speech');
    expect(feed(vad, 0.002, 1)).toBe('end');
  });

  it('times out without speech and ignores a short click', () => {
    const vad = new EnergyVad();
    feed(vad, 0.3, 1);
    expect(feed(vad, 0.002, 80)).toBe('timeout');
  });
});
