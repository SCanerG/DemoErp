// Ekrandaki sipariş formunu sınırlı ve denetimli araçlarla dolduran yardımcı. Kaydetmek kullanıcı onayı ister.
// Provider-independent Desktop Agent harness. Tools are typed and bounded; the application, not a model, calls them.
export const desktopTools = ['capture_screen', 'inspect_ui', 'find_element', 'click_element', 'type_text', 'press_key', 'scroll',
  'read_text', 'wait_for_element', 'switch_window', 'verify_screen', 'request_user_approval', 'stop_execution'] as const;
export type DesktopTool = typeof desktopTools[number];

export const controls = ['customer', 'warehouse', 'product', 'quantity', 'add', 'save', 'unit-price', 'line-total', 'order-total', 'order-number'] as const;
export type Control = typeof controls[number];
export type Target = { control: Control; index?: number };
export type UiNode = { control: Control; index: number; value: string; enabled: boolean };
export type ScreenCapture = { window: string; capturedAt: number; nodes: UiNode[] };
export type ActionRecord = { tool: DesktopTool; control?: Control; index?: number; milliseconds: number; ok: boolean };

/** A UI surface: screen capture, screen understanding and action execution. Browser and native providers implement this. */
export interface ComputerUseProvider {
  readonly kind: 'browser' | 'windows';
  window(): string | undefined;
  inspect(): UiNode[];
  click(target: Target): void;
  setValue(target: Target, value: string): void;
  pressKey(target: Target, key: 'Tab' | 'Escape'): void;
  scroll(target: Target): void;
  switchWindow(window: string): void;
}

export type HarnessLimits = { allowedWindows: RegExp[]; maxSteps?: number; maxMilliseconds?: number };

// İzinli araçların çalıştığı, adım ve hedef sınırlarını uygulayan katman.
export class DesktopHarness {
  readonly log: ActionRecord[] = [];
  private stopped = false;
  private approval = false;
  private approvalRequested = false;
  private readonly started = performance.now();

  constructor(private readonly provider: ComputerUseProvider, private readonly limits: HarnessLimits, private readonly signal?: AbortSignal) { }

  private guard() {
    this.signal?.throwIfAborted();
    if (this.stopped) throw new Error('localAgentStopped');
    if (this.log.length >= (this.limits.maxSteps ?? 300) || performance.now() - this.started > (this.limits.maxMilliseconds ?? 60000))
      throw new Error('localAgentLimit');
    const window = this.provider.window();
    if (!window || !this.limits.allowedWindows.some(pattern => pattern.test(window))) throw new Error('localUnexpectedScreen');
    return window;
  }

  private run<T>(tool: DesktopTool, target: Target | undefined, work: (window: string) => T): T {
    const window = this.guard();
    const time = performance.now();
    let ok = false;
    try { const result = work(window); ok = true; return result; }
    finally { this.log.push({ tool, control: target?.control, index: target?.index, milliseconds: performance.now() - time, ok }); }
  }

  private node(target: Target) {
    return this.provider.inspect().find(node => node.control === target.control && node.index === (target.index ?? 0));
  }

  private ready(target: Target) {
    const node = this.node(target);
    if (!node?.enabled) throw new Error('localUnexpectedScreen');
    return node;
  }

  captureScreen(): ScreenCapture {
    return this.run('capture_screen', undefined, window => ({ window, capturedAt: Date.now(), nodes: this.provider.inspect() }));
  }
  inspectUi(control?: Control) {
    return this.run('inspect_ui', undefined, () => this.provider.inspect().filter(node => !control || node.control === control));
  }
  findElement(target: Target) {
    return this.run('find_element', target, () => this.node(target));
  }
  readText(target: Target) {
    return this.run('read_text', target, () => {
      const node = this.node(target);
      if (!node) throw new Error('localUnexpectedScreen');
      return node.value;
    });
  }
  typeText(target: Target, value: string) {
    this.run('type_text', target, () => {
      if (!['customer', 'product', 'quantity'].includes(target.control) || value.length > 100) throw new Error('localUnexpectedScreen');
      this.ready(target);
      this.provider.setValue(target, value);
      // Every write is read back before the next action.
      if (this.node(target)?.value !== value) throw new Error('localUnexpectedScreen');
    });
  }
  clickElement(target: Target) {
    this.run('click_element', target, () => {
      if (target.control === 'save') {
        if (!this.approval) throw new Error('localOrderApproval');
        this.approval = false; // One approval, one click. A save is never retried.
      } else if (target.control !== 'add') throw new Error('localUnexpectedScreen');
      this.ready(target);
      this.provider.click(target);
    });
  }
  pressKey(target: Target, key: 'Tab' | 'Escape') {
    // Enter is absent on purpose: it would submit a form without the approval gate.
    this.run('press_key', target, () => {
      if (key !== 'Tab' && key !== 'Escape') throw new Error('localUnexpectedScreen');
      this.ready(target);
      this.provider.pressKey(target, key);
    });
  }
  scroll(target: Target) {
    this.run('scroll', target, () => { this.ready(target); this.provider.scroll(target); });
  }
  switchWindow(window: string) {
    this.run('switch_window', undefined, () => {
      if (!this.limits.allowedWindows.some(pattern => pattern.test(window))) throw new Error('localUnexpectedScreen');
      this.provider.switchWindow(window);
    });
  }
  async waitForElement(target: Target, matches: (node: UiNode) => boolean = node => node.enabled, milliseconds = 8000): Promise<UiNode> {
    const deadline = performance.now() + milliseconds;
    const time = performance.now();
    let ok = false;
    try {
      while (performance.now() < deadline) {
        this.signal?.throwIfAborted();
        if (this.stopped) throw new Error('localAgentStopped');
        const window = this.provider.window();
        const node = window && this.limits.allowedWindows.some(pattern => pattern.test(window)) ? this.node(target) : undefined;
        if (node && matches(node)) { this.guard(); ok = true; return node; }
        await new Promise(resolve => setTimeout(resolve, 50));
      }
      throw new Error('localUnexpectedScreen');
    } finally {
      this.log.push({ tool: 'wait_for_element', control: target.control, index: target.index, milliseconds: performance.now() - time, ok });
    }
  }
  verifyScreen(expected: (nodes: UiNode[]) => boolean) {
    this.run('verify_screen', undefined, () => { if (!expected(this.provider.inspect())) throw new Error('localUnexpectedScreen'); });
  }
  requestUserApproval() {
    this.run('request_user_approval', undefined, () => { this.approvalRequested = true; });
  }
  /** Only a real user gesture can grant approval; scripts, model output and transcribed speech cannot. */
  grantApproval(event: { isTrusted: boolean }) {
    if (!this.approvalRequested || !event.isTrusted || this.stopped) throw new Error('localOrderApproval');
    this.approvalRequested = false;
    this.approval = true;
  }
  stopExecution() {
    this.stopped = true;
    this.approval = false;
    this.log.push({ tool: 'stop_execution', milliseconds: 0, ok: true });
  }
}
