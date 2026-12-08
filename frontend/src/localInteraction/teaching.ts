// "Öğretme" modunda kaydedilen adımların şeması ve varsayılan adımlar.
import { z } from 'zod';

// A taught workflow stores selectors, parameter slots and checks. It never stores typed values or credentials.
const parameters = { customer: 'customer_code', product: 'product_code', quantity: 'quantity' } as const;
export const stepSchema = z.strictObject({
  control: z.enum(['customer', 'product', 'quantity', 'add']),
  action: z.enum(['type_text', 'click_element']),
  selector: z.string().regex(/^\[data-local-control="(customer|product|quantity|add)"\]$/),
  parameter: z.enum(['customer_code', 'product_code', 'quantity']).optional(),
  waitMs: z.number().int().min(0).max(5000),
  verify: z.enum(['value', 'row_added']),
});
export type Step = z.infer<typeof stepSchema>;
export type StepControl = Step['control'];

export function step(control: StepControl, waitMs = 0): Step {
  const selector = '[data-local-control="' + control + '"]';
  return control === 'add' ? { control, action: 'click_element', selector, waitMs, verify: 'row_added' }
    : { control, action: 'type_text', selector, parameter: parameters[control], waitMs, verify: 'value' };
}

export const teachingSchema = z.strictObject({
  schema: z.literal(2),
  name: z.string().trim().min(1).max(80),
  version: z.number().int().min(1).max(10000),
  window: z.literal('/orders/new'),
  precondition: z.literal('empty_order_form'),
  onError: z.literal('stop_and_ask_user'),
  steps: z.array(stepSchema).min(3).max(31),
});
export type Teaching = z.infer<typeof teachingSchema>;

export function defaultSteps(lines: number): Step[] {
  const names: StepControl[] = ['customer', ...Array.from({ length: lines }, (_, i): StepControl[] => i ? ['add', 'product', 'quantity'] : ['product', 'quantity']).flat()];
  return names.map(name => step(name));
}

/** Returns the number of order lines a well formed sequence fills. */
export function validateTeaching(steps: Step[]) {
  const rows = steps.filter(item => item.control === 'product').length;
  const expected = defaultSteps(rows);
  if (rows < 1 || rows > 10 || expected.length !== steps.length || expected.some((item, i) => item.control !== steps[i].control ||
    item.action !== steps[i].action || item.selector !== steps[i].selector || item.parameter !== steps[i].parameter || item.verify !== steps[i].verify))
    throw new Error('localTeachingSequence');
  return rows;
}

export function buildTeaching(name: string, steps: Step[], previous: Teaching[] = []): Teaching {
  const version = (previous.find(item => item.name === name.trim())?.version ?? 0) + 1;
  const workflow = teachingSchema.parse({ schema: 2, name, version, window: '/orders/new', precondition: 'empty_order_form', onError: 'stop_and_ask_user', steps });
  validateTeaching(workflow.steps);
  return workflow;
}

export function loadTeachings(storage: Pick<Storage, 'getItem'>, key: string): Teaching[] {
  try { return z.array(teachingSchema).max(10).parse(JSON.parse(storage.getItem(key) ?? '[]')); }
  catch { return []; }
}

export function storeTeaching(list: Teaching[], workflow: Teaching) {
  return [workflow, ...list.filter(item => item.name !== workflow.name)].slice(0, 10);
}
